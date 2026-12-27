using System.Security.Claims;
using Campus.Api.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Campus.Api.Tests;

public class IrrigationZoneAccessTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData("Student", true, false)]
    [InlineData("Professor", true, false)]
    [InlineData("Staff", true, true)]
    [InlineData("Admin", true, true)]
    [InlineData("UnrelatedRole", false, false)]
    public async Task ReportingLookupPreservesOperationalAccess(string? role, bool reporting, bool operational)
    {
        // Map only the irrigation routes, without starting the campus host or opening a database.
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery();
        await using var app = builder.Build();
        app.MapPlantIssueReportEndpoints();
        app.MapIrrigationEndpoints();

        var identity = role is null ? new ClaimsIdentity() :
            new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test");
        var user = new ClaimsPrincipal(identity);
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>().ToList();
        var authorization = app.Services.GetRequiredService<IAuthorizationService>();
        var provider = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();

        async Task<bool> CanRead(string path)
        {
            var endpoint = Assert.Single(endpoints, e => e.RoutePattern.RawText == path);
            Assert.Contains("GET", endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods);
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            var policy = await AuthorizationPolicy.CombineAsync(provider,
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
            Assert.NotNull(policy);
            return (await authorization.AuthorizeAsync(user, endpoint, policy)).Succeeded;
        }

        Assert.Equal(reporting, await CanRead("/api/irrigation/reports/zones"));
        Assert.Equal(operational, await CanRead("/api/irrigation/zones"));
    }
}
