using System.Net;
using System.Text;
using System.Text.Json;
using Campus.Api.Controllers;
using Campus.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Campus.Api.Tests;

public sealed class ParkingForecastTests
{
    private static readonly Guid ZoneId=Guid.Parse("a3000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now=new(2026,12,21,10,0,0,TimeSpan.Zero);
    private static ForecastZone Zone(ForecastObservation? last=null)=>new(ZoneId,"P1","Main Gate",200,last,last is null?0:1);

    [Fact]
    public void VerifiedCountBounds()
    {
        Assert.False(PostgresParkingForecastStore.ValidCount(new(200,1,false)));
        Assert.False(PostgresParkingForecastStore.ValidCount(new(200,null,true)));
        Assert.False(PostgresParkingForecastStore.ValidCount(new(200,201,true)));
        Assert.False(PostgresParkingForecastStore.ValidCount(new(200,-1,true)));
        Assert.True(PostgresParkingForecastStore.ValidCount(new(200,0,true)));
        Assert.True(PostgresParkingForecastStore.ValidCount(new(200,200,true)));
    }

    [Fact]
    public void RejectsInvalidPrediction()
    {
        var zone=Zone(new(Now,200,30));
        var good=new ForecastModelResult(1,"Available",Now,200,
            [new(30,Now.AddMinutes(30),60),new(60,Now.AddMinutes(60),80)],false,false);
        Assert.True(ParkingForecastClient.ValidResponse(good,zone));
        Assert.False(ParkingForecastClient.ValidResponse(good with { Estimates=[new(30,Now.AddMinutes(30),201),new(60,Now.AddMinutes(60),80)] },zone));
        Assert.False(ParkingForecastClient.ValidResponse(good with { Status="InsufficientHistory" },zone));
        Assert.False(ParkingForecastClient.ValidResponse(good with { AsOf=Now.AddSeconds(-1) },zone));
        Assert.False(ParkingForecastClient.ValidResponse(good with { Estimates=[new(30,Now.AddMinutes(30),30),new(30,Now.AddMinutes(30),30)] },zone));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    private sealed class NoCall : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct) =>
            throw new InvalidOperationException("Upstream must not be called");
    }
    private static ParkingForecastClient Client(HttpClient client)=>
        new(client,new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {["ParkingForecast:ServiceKey"]=new string('a',64)}).Build(),new FixedClock());

    [Fact]
    public async Task MissingObservationsAreNotZeroOccupancy()
    {
        using var http=new HttpClient(new NoCall());
        var result=await Client(http).PredictAsync(Zone(),[],default);
        Assert.Equal("NoObservations",result.Status);
        Assert.Null(result.Zone.Latest);
        Assert.Null(result.Prediction);
    }

    [Fact]
    public async Task StaleAndCapacityChangedDoNotInfer()
    {
        using var http=new HttpClient(new NoCall());
        var client=Client(http);
        var stale=new ForecastObservation(Now.AddMinutes(-11),200,0);
        Assert.Equal("Stale",(await client.PredictAsync(Zone(stale),[stale],default)).Status);
        var changed=new ForecastObservation(Now,199,0);
        Assert.Equal("CapacityChanged",(await client.PredictAsync(Zone(changed),[changed],default)).Status);
    }

    private sealed class Policy : IParkingAccessPolicy
    {
        public Task<AccessEligibility> EvaluateAsync(string registration,Guid zoneId,CancellationToken ct)=>throw new NotSupportedException();
        public Task<bool> IsActiveAdministratorAsync(string id,CancellationToken ct)=>Task.FromResult(id=="mock-admin");
    }
    private sealed class Store : IParkingForecastStore
    {
        public int Writes;
        public Task<IReadOnlyList<ForecastZone>> ZonesAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<ForecastZone>>([Zone()]);
        public Task<IReadOnlyList<ForecastObservation>> HistoryAsync(Guid zone,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ForecastObservation>>([]);
        public Task<ForecastObservation> RecordAsync(Guid zone,string admin,ForecastCountRequest count,CancellationToken ct)
        {
            Writes++;
            return Task.FromResult(new ForecastObservation(Now,count.Capacity!.Value,count.Occupied!.Value));
        }
    }

    [Fact]
    public async Task ActualRoutesRequireAdminCsrfAndAttestation()
    {
        var builder=WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{["ParkingForecast:Enabled"]="true"});
        builder.Services.AddControllers().AddApplicationPart(typeof(ParkingForecastController).Assembly);
        var store=new Store();
        builder.Services.AddSingleton<IParkingForecastStore>(store);
        builder.Services.AddSingleton<IParkingAccessPolicy>(new Policy());
        using var upstream=new HttpClient(new NoCall());
        builder.Services.AddSingleton(Client(upstream));
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions,ParkingAccessRouteTests.TestAuth>("test",_=>{});
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery(o=>o.HeaderName="X-CSRF-TOKEN");
        await using var app=builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.UseAuthentication();app.UseAuthorization();app.MapControllers();
        app.MapGet("/test-csrf",(HttpContext ctx,IAntiforgery af)=>Results.Ok(new{requestToken=af.GetAndStoreTokens(ctx).RequestToken})).RequireAuthorization();
        await app.StartAsync();
        try
        {
            using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
            const string root="/api/parking/admin/forecast/v1/zones";
            var uri=$"{root}/{ZoneId}/observations";
            Assert.Equal(HttpStatusCode.Unauthorized,(await http.GetAsync(root)).StatusCode);
            http.DefaultRequestHeaders.Add("X-Test-Role","Student");
            Assert.Equal(HttpStatusCode.Forbidden,(await http.GetAsync(root)).StatusCode);
            http.DefaultRequestHeaders.Remove("X-Test-Role");
            http.DefaultRequestHeaders.Add("X-Test-Role","Admin");
            Assert.Equal(HttpStatusCode.OK,(await http.GetAsync(root)).StatusCode);
            using(var status=await http.GetAsync($"{root}/{ZoneId}"))
            {
                Assert.Equal(HttpStatusCode.OK,status.StatusCode);
                using var data=JsonDocument.Parse(await status.Content.ReadAsStringAsync());
                Assert.Equal("NoObservations",data.RootElement.GetProperty("status").GetString());
            }
            using var bad=new StringContent("""{"capacity":200,"occupied":4,"verified":true}""",Encoding.UTF8,"application/json");
            Assert.Equal(HttpStatusCode.BadRequest,(await http.PostAsync(uri,bad)).StatusCode);
            using var tokenResponse=await http.GetAsync("/test-csrf");
            using var doc=JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
            http.DefaultRequestHeaders.Add("X-CSRF-TOKEN",doc.RootElement.GetProperty("requestToken").GetString());
            using var unverified=new StringContent("""{"capacity":200,"occupied":4,"verified":false}""",Encoding.UTF8,"application/json");
            Assert.Equal(HttpStatusCode.BadRequest,(await http.PostAsync(uri,unverified)).StatusCode);
            Assert.Equal(0,store.Writes);
            using var verified=new StringContent("""{"capacity":200,"occupied":4,"verified":true}""",Encoding.UTF8,"application/json");
            Assert.Equal(HttpStatusCode.OK,(await http.PostAsync(uri,verified)).StatusCode);
            Assert.Equal(1,store.Writes);
        }
        finally{await app.StopAsync();}
    }
}
