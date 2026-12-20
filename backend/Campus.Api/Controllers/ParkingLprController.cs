using System.Security.Cryptography;
using System.Text;
using Campus.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Campus.Api.Controllers;

// Dedicated device credential, independent from biometric import and service keys.
// Raw-image ingress only; no cookies, registration lookup, occupancy or actuation.
[ApiController]
[Route("api/parking/lpr/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ParkingLprController(ParkingLprClient client, IConfiguration configuration) : ControllerBase
{
    private static readonly SemaphoreSlim Slots = new(4, 4);

    [HttpPost("recognize")]
    [RequestSizeLimit(ParkingLprClient.MaxImageBytes)]
    public async Task<IActionResult> Recognize(CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("ParkingLpr:Enabled"))
            return NotFound();
        var expected = configuration["ParkingLpr:ClientKey"];
        var serviceKey = configuration["ParkingLpr:ServiceKey"];
        if (!ParkingLprClient.ValidKey(expected) || !ParkingLprClient.ValidKey(serviceKey) ||
            string.Equals(expected, serviceKey, StringComparison.Ordinal))
            return StatusCode(503, new { error = "recognizer_not_configured" });

        if (!Request.Headers.TryGetValue("X-Lpr-Client-Key", out var provided) ||
            provided.Count != 1 || !ParkingLprClient.ValidKey(provided[0]) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided[0]!),
                Encoding.UTF8.GetBytes(expected!)))
            return Unauthorized(new { error = "unauthorized" });

        // Require direct loopback traffic in this local-only stage.
        var remote = HttpContext.Connection.RemoteIpAddress;
        if (remote is null || !System.Net.IPAddress.IsLoopback(remote))
            return StatusCode(403, new { error = "local_only" });
        if (Request.Headers.ContainsKey("Content-Encoding"))
            return StatusCode(415, new { error = "unsupported_encoding" });
        if (!ParkingLprClient.SupportedMime(Request.ContentType))
            return StatusCode(415, new { error = "unsupported_media_type" });
        if (Request.ContentLength is null or <= 0)
            return BadRequest(new { error = "invalid_content_length" });
        if (Request.ContentLength > ParkingLprClient.MaxImageBytes)
            return StatusCode(413, new { error = "image_too_large" });

        if (!Slots.Wait(0))
            return StatusCode(503, new { error = "recognizer_busy" });

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var bytes = await ParkingLprClient.ReadBoundedAsync(Request.Body,
                ParkingLprClient.MaxImageBytes, deadline.Token);
            if (bytes.Length != Request.ContentLength)
                return BadRequest(new { error = "incomplete_image" });
            return Ok(await client.RecognizeAsync(bytes, Request.ContentType!, deadline.Token));
        }
        catch (LprRequestException e)
        {
            return StatusCode(e.Status, new { error = e.Code });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return StatusCode(504, new { error = "recognition_timeout" });
        }
        catch (IOException)
        {
            return BadRequest(new { error = "invalid_image" });
        }
        finally { Slots.Release(); }
    }
}
