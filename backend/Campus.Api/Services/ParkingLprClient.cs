using System.Net;
using System.Text.Json;

namespace Campus.Api.Services;

public sealed record LprPlate(string Status, string? Registration, bool ValidFormat,
    double[] DetectorBox, double PlateConfidence, double MinCharacterConfidence);

public sealed record LprFrame(int Version, int DetectedPlates, LprPlate[] Registrations,
    double LatencyMs, bool AuthorizationEnabled);

public sealed class LprRequestException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public sealed class ParkingLprClient(HttpClient http, IConfiguration configuration)
{
    public const int MaxImageBytes = 4 * 1024 * 1024;
    public const int MaxResponseBytes = 64 * 1024;

    public static bool ValidKey(string? key) =>
        key is { Length: >= 32 and <= 256 } &&
        key.All(c => c >= '!' && c <= '~');

    public static bool SupportedMime(string? mime) =>
        mime is "image/jpeg" or "image/png";

    public static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximum,
        CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            if (output.Length + count > maximum)
                throw new LprRequestException(413, "payload_too_large");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public async Task<LprFrame> RecognizeAsync(byte[] image, string mime,
        CancellationToken cancellationToken = default)
    {
        if (!SupportedMime(mime))
            throw new LprRequestException(415, "unsupported_media_type");
        if (image.Length == 0)
            throw new LprRequestException(400, "invalid_image");
        if (image.Length > MaxImageBytes)
            throw new LprRequestException(413, "image_too_large");
        var key = configuration["ParkingLpr:ServiceKey"];
        if (!ValidKey(key))
            throw new LprRequestException(503, "recognizer_not_configured");

        // Fixed loopback address, no user-controlled host, path, redirects or proxy.
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "http://127.0.0.1:8765/v1/recognize");
        request.Headers.Add("X-Lpr-Service-Key", key!);
        request.Content = new ByteArrayContent(image);
        request.Content.Headers.ContentType = new(mime);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw response.StatusCode switch
                {
                    HttpStatusCode.BadRequest => new LprRequestException(400, "invalid_image"),
                    HttpStatusCode.RequestEntityTooLarge => new LprRequestException(413, "image_too_large"),
                    HttpStatusCode.UnsupportedMediaType => new LprRequestException(415, "unsupported_media_type"),
                    HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout =>
                        new LprRequestException(504, "recognition_timeout"),
                    _ => new LprRequestException(503, "recognizer_unavailable")
                };
            }
            if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new LprRequestException(502, "invalid_recognizer_response");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            byte[] bytes;
            try { bytes = await ReadBoundedAsync(stream, MaxResponseBytes, timeout.Token); }
            catch (LprRequestException) { throw new LprRequestException(502, "invalid_recognizer_response"); }
            return ParseResponse(bytes);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LprRequestException(504, "recognition_timeout");
        }
        catch (HttpRequestException)
        {
            throw new LprRequestException(503, "recognizer_unavailable");
        }
        catch (IOException)
        {
            throw new LprRequestException(503, "recognizer_unavailable");
        }
    }

    public static LprFrame ParseResponse(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            int version = root.GetProperty("version").GetInt32();
            int count = root.GetProperty("detectedPlates").GetInt32();
            double latency = root.GetProperty("latencyMs").GetDouble();
            var rows = root.GetProperty("registrations");
            if (version != 1 || root.GetProperty("authorizationEnabled").GetBoolean() ||
                count < 0 || count > 20 || rows.GetArrayLength() != count ||
                !double.IsFinite(latency) || latency < 0)
                throw new FormatException();
            var plates = new List<LprPlate>();
            foreach (var row in rows.EnumerateArray())
            {
                var status = row.GetProperty("status").GetString();
                if (status is not ("Candidate" or "InvalidFormat" or "UnsupportedCharacter" or "NoCharacters" or "InvalidCrop"))
                    throw new FormatException();
                bool valid = row.GetProperty("validFormat").GetBoolean();
                var registration = row.GetProperty("registration").GetString();
                if (status == "Candidate")
                {
                    if (!valid || string.IsNullOrEmpty(registration) || registration.Length > 20 ||
                        LicensePlateService.NormalizePlate(registration) != registration ||
                        registration.Split(' ')[0].Any(c => !"ابجدرسصطعفقلمنهوي".Contains(c)) ||
                        registration.Split(' ')[1].Contains('0'))
                        throw new FormatException();
                }
                else if (registration is not null)
                    throw new FormatException();

                var box = row.GetProperty("detectorBox").EnumerateArray().Select(x => x.GetDouble()).ToArray();
                double plate = row.GetProperty("plateConfidence").GetDouble();
                double character = row.GetProperty("minCharacterConfidence").GetDouble();
                if (box.Length != 4 || box.Any(x => !double.IsFinite(x) || x < 0 || x > 4096) ||
                    box[2] <= box[0] || box[3] <= box[1] ||
                    !double.IsFinite(plate) || plate < 0 || plate > 1 ||
                    !double.IsFinite(character) || character < 0 || character > 1 ||
                    (status == "Candidate" && (plate < .8029 || character < .5999)))
                    throw new FormatException();
                plates.Add(new LprPlate(status, registration, valid, box, plate, character));
            }
            return new LprFrame(version, count, plates.ToArray(), latency, false);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException or OverflowException or IndexOutOfRangeException)
        {
            throw new LprRequestException(502, "invalid_recognizer_response");
        }
    }
}
