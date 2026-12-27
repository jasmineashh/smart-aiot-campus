using System.Security.Claims;
using Campus.Api.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Campus.Api.Tests;

public class PlantIssueAiEndpointTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("Student", false)]
    [InlineData("Professor", false)]
    [InlineData("Staff", false)]
    [InlineData("Admin", true)]
    public async Task AiRoutesAreAdminOnlyAndMapWithoutAiService(string? role, bool canUseAi)
    {
        // Same setup as IrrigationZoneAccessTests: PlantAiClient is NOT registered here,
        // so mapping must still work ([FromServices] parameters resolve only at request time).
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery();
        await using var app = builder.Build();
        app.MapPlantIssueReportEndpoints();

        var identity = role is null ? new ClaimsIdentity() :
            new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test");
        var user = new ClaimsPrincipal(identity);
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>().ToList();
        var authorization = app.Services.GetRequiredService<IAuthorizationService>();
        var provider = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();

        async Task<bool> Can(string method, string path)
        {
            var endpoint = Assert.Single(endpoints, e => e.RoutePattern.RawText == path &&
                e.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Contains(method));
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            var policy = await AuthorizationPolicy.CombineAsync(provider,
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
            Assert.NotNull(policy);
            return (await authorization.AuthorizeAsync(user, endpoint, policy)).Succeeded;
        }

        Assert.Equal(canUseAi, await Can("GET", "/api/irrigation/reports/ai-status"));
        Assert.Equal(canUseAi, await Can("POST", "/api/irrigation/reports/{id:guid}/diagnose"));
    }
}
