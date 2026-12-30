using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Campus.Api.Endpoints;

namespace Campus.Api.Tests;

public class IrrigationZoneAccessTests
{
    private static WebApplication TestServer()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("Test").AddCookie("Test", options =>
        {
            options.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddAntiforgery();
        var app = builder.Build();
        // Test-only principals. No campus host, seeders, database or real sign-in.
        app.UseAuthentication();
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Headers.TryGetValue("Test-Role", out var role))
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim(ClaimTypes.Role, role.ToString()),
                    new Claim(ClaimTypes.NameIdentifier, "test-user")
                ], "Test"));
            await next();
        });
        app.UseAuthorization();
        app.MapPlantIssueReportEndpoints();
        app.MapIrrigationEndpoints();
        app.MapIrrigationWorkflowEndpoints();
        app.MapIrrigationDirectTaskEndpoints();
        return app;
    }

    private static IEnumerable<RouteEndpoint> Routes(WebApplication app) =>
        ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>();

    [Fact]
    public async Task EveryRouteRejectsAnonymousAndCommunityRequestsBeforeReadingInputs()
    {
        await using var app = TestServer();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var routes = Routes(app).ToArray();
        Assert.Contains(routes, e => e.RoutePattern.RawText == "/api/irrigation/reports/{id:guid}/photo");
        Assert.Contains(routes, e => e.RoutePattern.RawText == "/api/irrigation/workflow/direct-tasks");
        foreach (var endpoint in routes)
        {
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            var path = endpoint.RoutePattern.RawText!.Replace("{id:guid}", Guid.Empty.ToString()).Replace("{zoneCode}", "test");
            foreach (var method in endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods)
            foreach (var role in new[] { null, "Student", "Professor", "Resident", "UnrelatedRole" })
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                if (role != null) request.Headers.Add("Test-Role", role);
                using var response = await client.SendAsync(request);
                var expected = role == null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
                Assert.True(response.StatusCode == expected, $"{role} {method} {path} returned {response.StatusCode}");
            }
        }
    }

    [Theory]
    [InlineData("Staff")]
    [InlineData("Admin")]
    public async Task OperatorsKeepDashboardAccessAndSubmissionsStayRetired(string role)
    {
        await using var app = TestServer();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Add("Test-Role", role);
        foreach (var path in new[] { "reports", "workflow/care-requests" })
        {
            using var retired = await client.PostAsync("/api/irrigation/" + path, null);
            Assert.Equal(HttpStatusCode.Gone, retired.StatusCode);
        }
        if (role == "Staff")
        {
            using var threshold = await client.PutAsJsonAsync("/api/irrigation/workflow/mode/test",
                new { mode = "AUTO", soilThresholdPct = 40 });
            Assert.Equal(HttpStatusCode.Forbidden, threshold.StatusCode);
            foreach (var path in new[] { "staff", "devices", "care-requests", "reports" })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/irrigation/workflow/" + path)).StatusCode);
            foreach (var path in new[] { "schedules", "tasks", "direct-tasks" })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/irrigation/workflow/" + path, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/irrigation/workflow/schedules/{Guid.Empty}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/irrigation/reports/ai-status")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/irrigation/reports/{Guid.Empty}/diagnose", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PatchAsync($"/api/irrigation/reports/{Guid.Empty}/status", null)).StatusCode);
        }
        var authorization = app.Services.GetRequiredService<IAuthorizationService>();
        var provider = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test"));
        foreach (var path in new[] { "zones", "reports/zones", "workflow/overview", "workflow/tasks", "workflow/alerts", "reports" })
        {
            var endpoint = Assert.Single(Routes(app), e => e.RoutePattern.RawText?.TrimEnd('/') == "/api/irrigation/" + path &&
                e.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Contains("GET"));
            var policy = await AuthorizationPolicy.CombineAsync(provider,
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
            Assert.NotNull(policy);
            Assert.True((await authorization.AuthorizeAsync(user, endpoint, policy)).Succeeded);
        }
    }
}
