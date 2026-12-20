using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Campus.Api.Controllers;
using Campus.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Campus.Api.Tests;

public sealed class ParkingAccessRouteTests
{
    private static readonly string Key = new string('d',64);
    private static readonly Guid Zone = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private sealed class FakePolicy : IParkingAccessPolicy
    {
        public Task<AccessEligibility> EvaluateAsync(string registration, Guid zoneId, CancellationToken ct) =>
            Task.FromResult(new AccessEligibility("Eligible",Guid.Parse("11111111-1111-1111-1111-111111111111"),"owner-1"));
        public Task<bool> IsActiveAdministratorAsync(string userId, CancellationToken ct) =>
            Task.FromResult(userId == "mock-admin");
    }
    private sealed class MockRecognizer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                """{"version":1,"detectedPlates":1,"registrations":[{"status":"Candidate","registration":"اب 123","validFormat":true,"detectorBox":[0,0,20,10],"plateConfidence":0.95,"minCharacterConfidence":0.8}],"latencyMs":12,"authorizationEnabled":false}""",
                Encoding.UTF8,"application/json") });
    }
    // This authentication scheme exists ONLY in this test assembly.
    public sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].ToString();
            if (role is not ("Admin" or "Student")) return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier,role=="Admin"?"mock-admin":"mock-student"),
                new Claim(ClaimTypes.Role,role) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }

    [Fact]
    public async Task ActualRoutesEnforceDeviceCredentialAdminRoleAndCsrf()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?> {
            ["ParkingAccess:Enabled"]="true", ["ParkingAccess:Devices:entry:Key"]=Key,
            ["ParkingAccess:Devices:entry:ZoneId"]=Zone.ToString(),
            ["ParkingAccess:Devices:entry:Direction"]="Entry",
            ["ParkingLpr:ServiceKey"]=new string('s',64)
        });
        builder.Services.AddControllers().AddApplicationPart(typeof(ParkingAccessController).Assembly);
        builder.Services.AddSingleton(new ParkingAccessWorkflow(TimeProvider.System,new TestParkingAccessJournal(TimeProvider.System)));
        builder.Services.AddSingleton<IParkingAccessPolicy>(new FakePolicy());
        using var upstream = new HttpClient(new MockRecognizer());
        builder.Services.AddSingleton(new ParkingLprClient(upstream,builder.Configuration));
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions,TestAuth>("test",_=>{});
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery(o=>o.HeaderName="X-CSRF-TOKEN");
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.UseAuthentication(); app.UseAuthorization();
        app.MapControllers();
        // Test host only: mirror the application's CSRF token exchange.
        app.MapGet("/test-csrf", (HttpContext ctx, IAntiforgery af) =>
            Results.Ok(new { requestToken = af.GetAndStoreTokens(ctx).RequestToken }))
            .RequireAuthorization();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            const string dev = "/api/parking/access/v1/devices/entry/sessions";
            const string admin = "/api/parking/admin/access/v1/events";
            Assert.Equal(HttpStatusCode.Unauthorized,(await http.PostAsync(dev,null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,(await http.GetAsync(admin)).StatusCode);
            http.DefaultRequestHeaders.Add("X-Test-Role","Student");
            Assert.Equal(HttpStatusCode.Forbidden,(await http.GetAsync(admin)).StatusCode);
            http.DefaultRequestHeaders.Remove("X-Test-Role");
            http.DefaultRequestHeaders.Add("X-Parking-Device-Key",Key);
            using var opened = await http.PostAsync(dev,null);
            Assert.Equal(HttpStatusCode.OK,opened.StatusCode);
            using var session = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
            var id = session.RootElement.GetProperty("sessionId").GetGuid();
            Guid eventId = Guid.Empty;
            for (int seq=1;seq<=3;seq++)
            {
                using var bytes = new ByteArrayContent([(byte)seq]);
                bytes.Headers.ContentType = new("image/png");
                using var frame = await http.PostAsync($"{dev}/{id}/frames/{seq}",bytes);
                Assert.Equal(HttpStatusCode.OK,frame.StatusCode);
                using var data = JsonDocument.Parse(await frame.Content.ReadAsStringAsync());
                Assert.False(data.RootElement.GetProperty("gateActuationEnabled").GetBoolean());
                if (seq==3)
                {
                    Assert.Equal("AwaitingReview",data.RootElement.GetProperty("status").GetString());
                    eventId=data.RootElement.GetProperty("eventId").GetGuid();
                }
                await Task.Delay(150);
            }
            http.DefaultRequestHeaders.Remove("X-Parking-Device-Key");
            http.DefaultRequestHeaders.Add("X-Test-Role","Admin");
            Assert.Equal(HttpStatusCode.OK,(await http.GetAsync(admin)).StatusCode);
            using var review = new StringContent("""{"decision":"confirm"}""",Encoding.UTF8,"application/json");
            Assert.Equal(HttpStatusCode.BadRequest,(await http.PostAsync($"{admin}/{eventId}/review",review)).StatusCode);
            Assert.Equal(0,(await app.Services.GetRequiredService<ParkingAccessWorkflow>().SnapshotAsync(default)).ActiveVisitCount);
            using var tokenResponse = await http.GetAsync("/test-csrf");
            tokenResponse.EnsureSuccessStatusCode();
            using var tokenDoc = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
            http.DefaultRequestHeaders.Add("X-CSRF-TOKEN",tokenDoc.RootElement.GetProperty("requestToken").GetString());
            using var confirmedBody = new StringContent("""{"decision":"confirm"}""",Encoding.UTF8,"application/json");
            using var confirmed = await http.PostAsync($"{admin}/{eventId}/review",confirmedBody);
            Assert.Equal(HttpStatusCode.OK,confirmed.StatusCode);
            using var confirmedDoc = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync());
            Assert.Equal("EntryConfirmed",confirmedDoc.RootElement.GetProperty("status").GetString());
            Assert.False(confirmedDoc.RootElement.GetProperty("gateActuationEnabled").GetBoolean());
            Assert.Equal(1,(await app.Services.GetRequiredService<ParkingAccessWorkflow>().SnapshotAsync(default)).ActiveVisitCount);
        }
        finally { await app.StopAsync(); }
    }
}
