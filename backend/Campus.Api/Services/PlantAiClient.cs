using System.Net;
using System.Text.Json;

namespace Campus.Api.Services;

public sealed record PlantAiSymptom(string Symptom, double Confidence);

public sealed record PlantAiDiagnosis(string Status, string Plant, double PlantConfidence,
    string? Symptom, double? SymptomConfidence, PlantAiSymptom[] Top2, string? Note,
    string ModelVersion, double LatencyMs);

public sealed class PlantAiRequestException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

// Bridge to the local plant-ai service (plant-ai/plant_api.py). Same rules as ParkingLprClient:
// fixed loopback address, service key header, bounded response, strict response validation.
public sealed class PlantAiClient(HttpClient http, IConfiguration configuration)
{
    public const int MaxImageBytes = 4 * 1024 * 1024;
    public const int MaxResponseBytes = 16 * 1024;

    public static readonly string[] Plants = ["Grass", "Mint", "Other", "Rose"];
    public static readonly string[] Symptoms =
        ["Downy_Mildew", "Healthy", "Insect_Damage", "Leaf_Spot", "Mosaic", "Powdery_Mildew", "Rust"];
    public static readonly string[] Statuses = ["ok", "unsure_symptom", "unsure_plant", "not_supported_plant"];

    // Off unless PlantAi:Enabled=true, so the existing report flow is unchanged by default.
    public bool Enabled => configuration.GetValue<bool>("PlantAi:Enabled");

    public static bool ValidKey(string? key) => ParkingLprClient.ValidKey(key);

    public static bool SupportedMime(string? mime) =>
        mime is "image/jpeg" or "image/png" or "image/webp";

    public async Task<PlantAiDiagnosis> DiagnoseAsync(byte[] image, string mime,
        CancellationToken cancellationToken = default)
    {
        if (!SupportedMime(mime))
            throw new PlantAiRequestException(415, "unsupported_media_type");
        if (image.Length == 0)
            throw new PlantAiRequestException(400, "invalid_image");
        if (image.Length > MaxImageBytes)
            throw new PlantAiRequestException(413, "image_too_large");
        var key = configuration["PlantAi:ServiceKey"];
        if (!ValidKey(key))
            throw new PlantAiRequestException(503, "plant_ai_not_configured");

        // Fixed loopback address, no user-controlled host, path, redirects or proxy.
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:8767/v1/diagnose");
        request.Headers.Add("X-Plant-Service-Key", key!);
        request.Content = new ByteArrayContent(image);
        request.Content.Headers.ContentType = new(mime);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw response.StatusCode switch
                {
                    HttpStatusCode.BadRequest => new PlantAiRequestException(400, "invalid_image"),
                    HttpStatusCode.RequestEntityTooLarge => new PlantAiRequestException(413, "image_too_large"),
                    HttpStatusCode.UnsupportedMediaType => new PlantAiRequestException(415, "unsupported_media_type"),
                    HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout =>
                        new PlantAiRequestException(504, "diagnosis_timeout"),
                    _ => new PlantAiRequestException(503, "plant_ai_unavailable")
                };
            }
            if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new PlantAiRequestException(502, "invalid_plant_ai_response");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = await ReadBoundedAsync(stream, MaxResponseBytes, timeout.Token);
            return ParseResponse(bytes);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PlantAiRequestException(504, "diagnosis_timeout");
        }
        catch (HttpRequestException)
        {
            throw new PlantAiRequestException(503, "plant_ai_unavailable");
        }
        catch (IOException)
        {
            throw new PlantAiRequestException(503, "plant_ai_unavailable");
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximum,
        CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            if (output.Length + count > maximum)
                throw new PlantAiRequestException(502, "invalid_plant_ai_response");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public static PlantAiDiagnosis ParseResponse(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            var status = root.GetProperty("status").GetString();
            var plant = root.GetProperty("plant").GetString();
            double plantConfidence = root.GetProperty("plantConfidence").GetDouble();
            double latency = root.GetProperty("latencyMs").GetDouble();
            var modelVersion = root.GetProperty("modelVersion").GetString();
            var note = OptionalString(root.GetProperty("note"));
            if (root.GetProperty("version").GetInt32() != 1 ||
                status is null || !Statuses.Contains(status) ||
                plant is null || !Plants.Contains(plant) ||
                !Probability(plantConfidence) ||
                !double.IsFinite(latency) || latency < 0 ||
                string.IsNullOrEmpty(modelVersion) || modelVersion.Length > 200 ||
                note is { Length: > 200 })
                throw new FormatException();

            var top2 = new List<PlantAiSymptom>();
            foreach (var row in root.GetProperty("top2").EnumerateArray())
            {
                var name = row.GetProperty("symptom").GetString();
                double confidence = row.GetProperty("confidence").GetDouble();
                if (name is null || !Symptoms.Contains(name) || !Probability(confidence))
                    throw new FormatException();
                top2.Add(new PlantAiSymptom(name, confidence));
            }

            var symptom = OptionalString(root.GetProperty("symptom"));
            double? symptomConfidence = root.GetProperty("symptomConfidence").ValueKind == JsonValueKind.Null
                ? null
                : root.GetProperty("symptomConfidence").GetDouble();
            bool modelTwoRan = status is "ok" or "unsure_symptom";
            if (modelTwoRan)
            {
                // Model 2 ran: top-1 symptom must be present and equal to the first of the top-2.
                if (symptom is null || symptomConfidence is not double sc || !Probability(sc) ||
                    top2.Count != 2 || top2[0].Symptom != symptom || top2[0].Confidence != sc)
                    throw new FormatException();
            }
            else if (symptom is not null || symptomConfidence is not null || top2.Count != 0)
            {
                throw new FormatException();
            }
            if ((plant == "Other") != (status == "not_supported_plant"))
                throw new FormatException();

            return new PlantAiDiagnosis(status, plant, plantConfidence, symptom, symptomConfidence,
                top2.ToArray(), note, modelVersion, latency);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException or OverflowException or IndexOutOfRangeException)
        {
            throw new PlantAiRequestException(502, "invalid_plant_ai_response");
        }
    }

    private static bool Probability(double value) => double.IsFinite(value) && value >= 0 && value <= 1;

    private static string? OptionalString(JsonElement element) =>
        element.ValueKind == JsonValueKind.Null ? null : element.GetString();
}
