using System.Net;
using System.Text;
using Campus.Api.Controllers;
using Campus.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace Campus.Api.Tests;

public sealed class ParkingLprTests
{
    private const string ServiceKey = "test-service-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx";
    private const string ClientKey = "test-client-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx";
    private const string Valid = """
        {"version":1,"detectedPlates":1,"registrations":[{"status":"Candidate","registration":"اب 123","validFormat":true,"detectorBox":[0,0,20,10],"plateConfidence":0.95,"minCharacterConfidence":0.8}],"latencyMs":12,"authorizationEnabled":false}
        """;

    private static IConfiguration Config(bool enabled = true) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string,string?> {
            ["ParkingLpr:Enabled"] = enabled.ToString(), ["ParkingLpr:ServiceKey"] = ServiceKey,
            ["ParkingLpr:ClientKey"] = ClientKey }).Build();

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    private static HttpResponseMessage Response(string json = Valid) => new(HttpStatusCode.OK)
        { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task SuccessUsesFixedEndpointAndServiceKey()
    {
        using var http = new HttpClient(new Handler((r, _) => {
            Assert.Equal("http://127.0.0.1:8765/v1/recognize", r.RequestUri!.ToString());
            Assert.Equal(ServiceKey, r.Headers.GetValues("X-Lpr-Service-Key").Single());
            return Task.FromResult(Response());
        }));
        var result = await new ParkingLprClient(http, Config()).RecognizeAsync([1,2], "image/png");
        Assert.False(result.AuthorizationEnabled);
        Assert.Equal("اب 123", result.Registrations.Single().Registration);
    }

    [Theory]
    [InlineData("authorizationEnabled\":false", "authorizationEnabled\":true")]
    [InlineData("detectedPlates\":1", "detectedPlates\":2")]
    [InlineData("version\":1", "version\":2")]
    [InlineData("اب 123", "ab 123")]
    [InlineData("اب 123", "اب 120")]
    [InlineData("0.95", "2.0")]
    public void RejectMalformed(string oldValue, string newValue)
    {
        var ex = Assert.Throws<LprRequestException>(() =>
            ParkingLprClient.ParseResponse(Encoding.UTF8.GetBytes(Valid.Replace(oldValue, newValue))));
        Assert.Equal(502, ex.Status);
    }

    [Theory]
    [InlineData(400,400)]
    [InlineData(413,413)]
    [InlineData(415,415)]
    [InlineData(401,503)]
    [InlineData(503,503)]
    [InlineData(504,504)]
    public async Task MapErrors(int upstream, int expected)
    {
        using var http = new HttpClient(new Handler((_,_) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)upstream))));
        var ex = await Assert.ThrowsAsync<LprRequestException>(() =>
            new ParkingLprClient(http, Config()).RecognizeAsync([1], "image/png"));
        Assert.Equal(expected, ex.Status);
    }

    [Fact]
    public async Task Unavailable()
    {
        using var http = new HttpClient(new Handler((_,_) => throw new HttpRequestException()));
        var ex = await Assert.ThrowsAsync<LprRequestException>(() =>
            new ParkingLprClient(http, Config()).RecognizeAsync([1], "image/png"));
        Assert.Equal(503, ex.Status);
    }

    [Fact]
    public async Task Timeout()
    {
        using var http = new HttpClient(new Handler((_,_) => throw new TaskCanceledException()));
        var ex = await Assert.ThrowsAsync<LprRequestException>(() =>
            new ParkingLprClient(http, Config()).RecognizeAsync([1], "image/png"));
        Assert.Equal(504, ex.Status);
    }

    [Fact]
    public async Task TooLargeResponse()
    {
        using var http = new HttpClient(new Handler((_,_) =>
            Task.FromResult(Response(new string('x', ParkingLprClient.MaxResponseBytes + 1)))));
        var ex = await Assert.ThrowsAsync<LprRequestException>(() =>
            new ParkingLprClient(http, Config()).RecognizeAsync([1], "image/png"));
        Assert.Equal(502, ex.Status);
    }

    [Theory]
    [InlineData(null, true, 401)]
    [InlineData("wrong", true, 401)]
    [InlineData(null, false, 404)]
    public async Task ControllerDeniesBeforeInference(string? supplied, bool enabled, int status)
    {
        using var http = new HttpClient(new Handler((_,_) => throw new Exception("Must not invoke inference")));
        var config = Config(enabled);
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        if (supplied is not null) context.Request.Headers["X-Lpr-Client-Key"] = supplied;
        var controller = new ParkingLprController(new ParkingLprClient(http, config), config)
            { ControllerContext = new ControllerContext { HttpContext = context } };
        var result = await controller.Recognize(default);
        Assert.Equal(status, ((Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult)result).StatusCode);
    }

    [Theory]
    [InlineData("image/png", 4194305, 413)]
    [InlineData("text/plain", 2, 415)]
    [InlineData("image/png", 0, 400)]
    public async Task ControllerRejectsInvalidUpload(string mime, long length, int status)
    {
        using var http = new HttpClient(new Handler((_,_) => throw new Exception("Must not invoke inference")));
        var config = Config();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-Lpr-Client-Key"] = ClientKey;
        context.Request.ContentType = mime;
        context.Request.ContentLength = length;
        var controller = new ParkingLprController(new ParkingLprClient(http, config), config)
            { ControllerContext = new ControllerContext { HttpContext = context } };
        var result = await controller.Recognize(default);
        Assert.Equal(status, ((Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult)result).StatusCode);
    }

    [Fact]
    public async Task ControllerSuccess()
    {
        using var http = new HttpClient(new Handler((_,_) => Task.FromResult(Response())));
        var config = Config();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-Lpr-Client-Key"] = ClientKey;
        context.Request.ContentType = "image/png";
        context.Request.ContentLength = 2;
        context.Request.Body = new MemoryStream([1,2]);
        var controller = new ParkingLprController(new ParkingLprClient(http, config), config)
            { ControllerContext = new ControllerContext { HttpContext = context } };
        var result = Assert.IsType<OkObjectResult>(await controller.Recognize(default));
        Assert.False(Assert.IsType<LprFrame>(result.Value).AuthorizationEnabled);
    }
}
