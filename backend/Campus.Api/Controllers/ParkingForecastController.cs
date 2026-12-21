using System.Security.Claims;
using Campus.Api.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Campus.Api.Controllers;

[ApiController]
[Authorize(Roles="Admin")]
[Route("api/parking/admin/forecast/v1")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class ParkingForecastController(IParkingForecastStore store,ParkingForecastClient client,
    IParkingAccessPolicy policy,IConfiguration config,IAntiforgery antiforgery) : ControllerBase
{
    private string? AdminId()=>User.FindFirstValue(ClaimTypes.NameIdentifier);
    private bool Enabled()=>config.GetValue<bool>("ParkingForecast:Enabled");
    private async Task<bool> Active(CancellationToken ct)=>AdminId() is string id && await policy.IsActiveAdministratorAsync(id,ct);

    [HttpGet("zones")]
    public async Task<IActionResult> Zones(CancellationToken ct)
    {
        if(!Enabled())return NotFound();
        try
        {
            if(!await Active(ct))return Unauthorized();
            return Ok(await store.ZonesAsync(ct));
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return StatusCode(503,new {error="forecast_database_unavailable"});}
    }

    [HttpGet("zones/{zoneId:guid}")]
    public async Task<IActionResult> Forecast(Guid zoneId,CancellationToken ct)
    {
        if(!Enabled())return NotFound();
        try
        {
            if(!await Active(ct))return Unauthorized();
            var zone=(await store.ZonesAsync(ct)).SingleOrDefault(z=>z.Id==zoneId);
            if(zone is null)return NotFound();
            var history=await store.HistoryAsync(zoneId,ct);
            return Ok(await client.PredictAsync(zone,history,ct));
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return StatusCode(503,new {error="forecast_database_unavailable"});}
    }

    [HttpPost("zones/{zoneId:guid}/observations")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> Record(Guid zoneId,ForecastCountRequest count,CancellationToken ct)
    {
        if(!Enabled())return NotFound();
        try{await antiforgery.ValidateRequestAsync(HttpContext);}
        catch(AntiforgeryValidationException){return BadRequest(new {error="invalid_csrf_token"});}
        if(!PostgresParkingForecastStore.ValidCount(count))return BadRequest(new {error="invalid_verified_count"});
        try
        {
            if(!await Active(ct))return Unauthorized();
            return Ok(await store.RecordAsync(zoneId,AdminId()!,count,ct));
        }
        catch(ForecastException e){return StatusCode(e.Status,new {error=e.Code});}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return StatusCode(503,new {error="forecast_database_unavailable"});}
    }
}
