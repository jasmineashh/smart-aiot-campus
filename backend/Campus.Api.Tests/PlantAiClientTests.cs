using System.Net;
using System.Text;
using Campus.Api.Services;
using Microsoft.Extensions.Configuration;

namespace Campus.Api.Tests;

public sealed class PlantAiClientTests
{
    private const string ServiceKey = "test-service-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx";
    private const string Valid = """
        {"version":1,"status":"ok","plant":"Mint","plantConfidence":0.95,"symptom":"Rust","symptomConfidence":0.66,"top2":[{"symptom":"Rust","confidence":0.66},{"symptom":"Leaf_Spot","confidence":0.17}],"note":null,"modelVersion":"m1+m2","latencyMs":180.4}
        """;
    private const string NotSupported = """
        {"version":1,"status":"not_supported_plant","plant":"Other","plantConfidence":0.8,"symptom":null,"symptomConfidence":null,"top2":[],"note":null,"modelVersion":"m1+m2","latencyMs":90}
        """;

    private static IConfiguration Config(bool enabled = true, string key = ServiceKey) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> {
            ["PlantAi:Enabled"] = enabled.ToString(), ["PlantAi:ServiceKey"] = key }).Build();

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    private static HttpResponseMessage Response(string json = Valid, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static byte[] Jpeg => [0xff, 0xd8, 0xff, 0xe0, 1, 2, 3];

    [Fact]
    public async Task SuccessUsesFixedEndpointServiceKeyAndMime()
    {
        using var http = new HttpClient(new Handler((r, _) => {
            Assert.Equal("http://127.0.0.1:8767/v1/diagnose", r.RequestUri!.ToString());
            Assert.Equal(ServiceKey, r.Headers.GetValues("X-Plant-Service-Key").Single());
            Assert.Equal("image/jpeg", r.Content!.Headers.ContentType!.MediaType);
            return Task.FromResult(Response());
        }));
        var dx = await new PlantAiClient(http, Config()).DiagnoseAsync(Jpeg, "image/jpeg");
        Assert.Equal(("ok", "Mint", "Rust"), (dx.Status, dx.Plant, dx.Symptom));
        Assert.Equal(2, dx.Top2.Length);
        Assert.Equal("Leaf_Spot", dx.Top2[1].Symptom);
    }

    [Fact]
    public void NotSupportedPlantHasNoSymptom()
    {
        var dx = PlantAiClient.ParseResponse(Encoding.UTF8.GetBytes(NotSupported));
        Assert.Equal(("not_supported_plant", "Other"), (dx.Status, dx.Plant));
        Assert.Null(dx.Symptom);
        Assert.Empty(dx.Top2);
    }

    [Theory]
    [InlineData("\"plant\":\"Mint\"", "\"plant\":\"Cactus\"")]                       // unknown plant
    [InlineData("\"status\":\"ok\"", "\"status\":\"maybe\"")]                         // unknown status
    [InlineData("\"plantConfidence\":0.95", "\"plantConfidence\":1.5")]               // not a probability
    [InlineData("\"symptom\":\"Rust\",", "\"symptom\":\"Rash\",")]                    // unknown symptom
    [InlineData("\"symptom\":\"Rust\",", "\"symptom\":null,")]                        // ok without symptom
    [InlineData("{\"symptom\":\"Leaf_Spot\",\"confidence\":0.17}", "")]               // only one of top-2
    [InlineData("\"version\":1", "\"version\":2")]                                    // unknown version
    [InlineData("\"latencyMs\":180.4", "\"latencyMs\":-1")]                           // bad latency
    public void InvalidResponsesAreRejected(string from, string to)
    {
        var json = Valid.Replace(from, to).Replace(",]", "]");
        var ex = Assert.Throws<PlantAiRequestException>(() => PlantAiClient.ParseResponse(Encoding.UTF8.GetBytes(json)));
        Assert.Equal(502, ex.Status);
    }

    [Fact]
    public void OtherPlantMustBeNotSupported()
    {
        var json = NotSupported.Replace("\"status\":\"not_supported_plant\"", "\"status\":\"unsure_plant\"");
        Assert.Throws<PlantAiRequestException>(() => PlantAiClient.ParseResponse(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public async Task MissingKeyIsNotConfigured()
    {
        using var http = new HttpClient(new Handler((_, _) => throw new InvalidOperationException("must not call")));
        var ex = await Assert.ThrowsAsync<PlantAiRequestException>(() =>
            new PlantAiClient(http, Config(key: "short")).DiagnoseAsync(Jpeg, "image/jpeg"));
        Assert.Equal(503, ex.Status);
    }

    [Fact]
    public async Task UnsupportedMimeIsRejectedBeforeCalling()
    {
        using var http = new HttpClient(new Handler((_, _) => throw new InvalidOperationException("must not call")));
        var ex = await Assert.ThrowsAsync<PlantAiRequestException>(() =>
            new PlantAiClient(http, Config()).DiagnoseAsync(Jpeg, "image/gif"));
        Assert.Equal(415, ex.Status);
    }

    [Fact]
    public async Task ServiceDownMapsTo503()
    {
        using var http = new HttpClient(new Handler((_, _) => throw new HttpRequestException("refused")));
        var ex = await Assert.ThrowsAsync<PlantAiRequestException>(() =>
            new PlantAiClient(http, Config()).DiagnoseAsync(Jpeg, "image/jpeg"));
        Assert.Equal(503, ex.Status);
    }

    [Fact]
    public async Task BadImageFromServiceMapsTo400()
    {
        using var http = new HttpClient(new Handler((_, _) =>
            Task.FromResult(Response("{\"error\":\"invalid_image\"}", HttpStatusCode.BadRequest))));
        var ex = await Assert.ThrowsAsync<PlantAiRequestException>(() =>
            new PlantAiClient(http, Config()).DiagnoseAsync(Jpeg, "image/jpeg"));
        Assert.Equal(400, ex.Status);
    }

    [Fact]
    public void DisabledByDefault()
    {
        using var http = new HttpClient();
        Assert.False(new PlantAiClient(http, new ConfigurationBuilder().Build()).Enabled);
        Assert.True(new PlantAiClient(http, Config()).Enabled);
    }
}
