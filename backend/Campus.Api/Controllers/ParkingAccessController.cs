using System.Security.Cryptography;
using System.Text;
using Campus.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Campus.Api.Controllers;

[ApiController]
[Route("api/parking/access/v1/devices/{deviceId}")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ParkingAccessController(ParkingAccessWorkflow workflow, ParkingLprClient lpr,
    IParkingAccessPolicy policy, IConfiguration config) : ControllerBase
{
    private static readonly SemaphoreSlim Uploads = new(4, 4);

    private static bool ValidId(string id) => id.Length is > 0 and <= 40 &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private ParkingCaptureDevice Authenticate(string deviceId)
    {
        if (!config.GetValue<bool>("ParkingAccess:Enabled"))
            throw new AccessWorkflowException(404, "access_simulation_disabled");
        var remote = HttpContext.Connection.RemoteIpAddress;
        if (remote is null || !System.Net.IPAddress.IsLoopback(remote))
            throw new AccessWorkflowException(403, "local_only");
        if (!ValidId(deviceId)) throw new AccessWorkflowException(401, "unauthorized");
        var devices = config.GetSection("ParkingAccess:Devices").GetChildren().Take(33).ToArray();
        var device = devices.SingleOrDefault(d => d.Key == deviceId);
        string? expected = device?["Key"];
        if (!ParkingLprClient.ValidKey(expected) ||
            !Request.Headers.TryGetValue("X-Parking-Device-Key", out var supplied) ||
            supplied.Count != 1 || !ParkingLprClient.ValidKey(supplied[0]) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied[0]!), Encoding.UTF8.GetBytes(expected!)))
            throw new AccessWorkflowException(401, "unauthorized");
        var serviceKey = config["ParkingLpr:ServiceKey"];
        if (devices.Length > 32 || devices.Count(d => d["Key"] == expected) != 1 ||
            !ParkingLprClient.ValidKey(serviceKey) || expected == serviceKey ||
            expected == config["ParkingLpr:ClientKey"] || expected == config["Security:DeviceApiKey"] ||
            !Guid.TryParse(device?["ZoneId"], out var zone) || zone == Guid.Empty ||
            device?["Direction"] is not ("Entry" or "Exit"))
            throw new AccessWorkflowException(503, "device_misconfigured");
        return new(deviceId, zone, device["Direction"]!);
    }

    [HttpPost("sessions")]
    public IActionResult Open(string deviceId)
    {
        try { return Ok(workflow.Open(Authenticate(deviceId))); }
        catch (AccessWorkflowException e) { return StatusCode(e.Status, new { error = e.Code }); }
    }

    [HttpPost("sessions/{sessionId:guid}/frames/{sequence:int}")]
    [RequestSizeLimit(ParkingLprClient.MaxImageBytes)]
    public async Task<IActionResult> Observe(string deviceId, Guid sessionId, int sequence, CancellationToken ct)
    {
        try
        {
            var device = Authenticate(deviceId);
            if (Request.Headers.ContainsKey("Content-Encoding") || !ParkingLprClient.SupportedMime(Request.ContentType))
                return StatusCode(415, new { error = "unsupported_media_type" });
            if (Request.ContentLength is null or <= 0) return BadRequest(new { error = "invalid_content_length" });
            if (Request.ContentLength > ParkingLprClient.MaxImageBytes)
                return StatusCode(413, new { error = "image_too_large" });
            if (!Uploads.Wait(0)) return StatusCode(503, new { error = "recognizer_busy" });
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                var image = await ParkingLprClient.ReadBoundedAsync(Request.Body, ParkingLprClient.MaxImageBytes, deadline.Token);
                if (image.Length != Request.ContentLength) return BadRequest(new { error = "incomplete_image" });
                var result = await workflow.ObserveAsync(device, sessionId, sequence, image,
                    token => lpr.RecognizeAsync(image, Request.ContentType!, token), policy, deadline.Token);
                return Ok(result);
            }
            finally { Uploads.Release(); }
        }
        catch (AccessWorkflowException e) { return StatusCode(e.Status, new { error = e.Code }); }
        catch (LprRequestException e) { return StatusCode(e.Status, new { error = e.Code }); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return StatusCode(504, new { error = "recognition_timeout" }); }
        catch (IOException) { return BadRequest(new { error = "invalid_image" }); }
    }
}
