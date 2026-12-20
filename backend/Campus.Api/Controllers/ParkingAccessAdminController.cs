using System.Security.Claims;
using Campus.Api.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Campus.Api.Controllers;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/parking/admin/access/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ParkingAccessAdminController(ParkingAccessWorkflow workflow,
    IParkingAccessPolicy policy, IConfiguration config, IAntiforgery antiforgery) : ControllerBase
{
    public sealed record ReviewRequest(string Decision);

    [HttpGet("events")]
    public async Task<IActionResult> Events(CancellationToken ct)
    {
        if (!config.GetValue<bool>("ParkingAccess:Enabled")) return NotFound();
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(id)) return Unauthorized();
        try
        {
            if (!await policy.IsActiveAdministratorAsync(id, ct)) return Unauthorized();
            return Ok(await workflow.SnapshotAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return StatusCode(503, new { error = "policy_unavailable" }); }
    }

    [HttpPost("events/{eventId:guid}/review")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> Review(Guid eventId, ReviewRequest request, CancellationToken ct)
    {
        if (!config.GetValue<bool>("ParkingAccess:Enabled")) return NotFound();
        try { await antiforgery.ValidateRequestAsync(HttpContext); }
        catch (AntiforgeryValidationException) { return BadRequest(new { error = "invalid_csrf_token" }); }
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(id)) return Unauthorized();
        if (request.Decision is not ("confirm" or "reject")) return BadRequest(new { error = "invalid_decision" });
        try { return Ok(await workflow.ReviewAsync(eventId, id, request.Decision == "confirm", policy, ct)); }
        catch (AccessWorkflowException e) { return StatusCode(e.Status, new { error = e.Code }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return StatusCode(503, new { error = "policy_unavailable" }); }
    }
}
