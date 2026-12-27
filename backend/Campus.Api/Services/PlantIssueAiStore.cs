using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Campus.Api.Services;

// AI suggestion attached to a plant issue report (table irrigation.plant_issue_ai_diagnoses,
// script backend/database/irrigation/08_plant_issue_ai_diagnoses.sql).
// A suggestion for reviewers only: it never changes the report status.
public static class PlantIssueAiStore
{
    // Columns to add to a report query that has "irrigation.plant_issue_reports p" + JoinSql.
    public const string SelectColumnsSql = """
        d.diagnosis_status, d.plant, d.plant_confidence, d.symptom, d.symptom_confidence,
        d.top2::text, d.note, d.model_version, d.diagnosed_at
        """;
    public const int ColumnCount = 9;

    public const string JoinSql =
        "LEFT JOIN irrigation.plant_issue_ai_diagnoses d ON d.report_id = p.id";

    public static async Task SaveAsync(NpgsqlConnection conn, Guid reportId, PlantAiDiagnosis dx,
        CancellationToken ct)
    {
        const string sql = """
            INSERT INTO irrigation.plant_issue_ai_diagnoses
                (report_id, diagnosis_status, plant, plant_confidence, symptom, symptom_confidence,
                 top2, note, model_version, latency_ms, diagnosed_at)
            VALUES (@id, @status, @plant, @plantConfidence, @symptom, @symptomConfidence,
                    @top2, @note, @modelVersion, @latency, now())
            ON CONFLICT (report_id) DO UPDATE SET
                diagnosis_status = EXCLUDED.diagnosis_status, plant = EXCLUDED.plant,
                plant_confidence = EXCLUDED.plant_confidence, symptom = EXCLUDED.symptom,
                symptom_confidence = EXCLUDED.symptom_confidence, top2 = EXCLUDED.top2,
                note = EXCLUDED.note, model_version = EXCLUDED.model_version,
                latency_ms = EXCLUDED.latency_ms, diagnosed_at = EXCLUDED.diagnosed_at
            """;
        var top2 = JsonSerializer.Serialize(dx.Top2.Select(t => new { symptom = t.Symptom, confidence = t.Confidence }));
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("id", NpgsqlDbType.Uuid).Value = reportId;
        cmd.Parameters.Add("status", NpgsqlDbType.Varchar).Value = dx.Status;
        cmd.Parameters.Add("plant", NpgsqlDbType.Varchar).Value = dx.Plant;
        cmd.Parameters.Add("plantConfidence", NpgsqlDbType.Numeric).Value = Round4(dx.PlantConfidence);
        cmd.Parameters.Add("symptom", NpgsqlDbType.Varchar).Value = (object?)dx.Symptom ?? DBNull.Value;
        cmd.Parameters.Add("symptomConfidence", NpgsqlDbType.Numeric).Value =
            dx.SymptomConfidence is double sc ? (object)Round4(sc) : DBNull.Value;
        cmd.Parameters.Add("top2", NpgsqlDbType.Jsonb).Value = top2;
        cmd.Parameters.Add("note", NpgsqlDbType.Varchar).Value = (object?)dx.Note ?? DBNull.Value;
        cmd.Parameters.Add("modelVersion", NpgsqlDbType.Varchar).Value = dx.ModelVersion;
        cmd.Parameters.Add("latency", NpgsqlDbType.Numeric).Value = Math.Round((decimal)dx.LatencyMs, 1);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Calls plant-ai and stores the result. Never throws for AI problems: a report must still be
    // saved when the AI service is off or down. Returns null when no diagnosis was stored.
    public static async Task<PlantAiDiagnosis?> TryDiagnoseAndSaveAsync(PlantAiClient ai,
        NpgsqlConnection conn, Guid reportId, byte[] image, string mime, ILogger logger,
        CancellationToken ct)
    {
        if (!ai.Enabled) return null;
        try
        {
            var dx = await ai.DiagnoseAsync(image, mime, ct);
            await SaveAsync(conn, reportId, dx, ct);
            return dx;
        }
        catch (PlantAiRequestException ex)
        {
            logger.LogWarning("Plant AI diagnosis skipped for report {ReportId}: {Code}", reportId, ex.Code);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The report itself is already saved; never turn an AI/storage problem into a failed upload.
            logger.LogError(ex, "Unable to run or save plant AI diagnosis for report {ReportId}", reportId);
            return null;
        }
    }

    // Reads the AI columns starting at ordinal "start"; null when the report has no diagnosis yet.
    public static object? Read(NpgsqlDataReader reader, int start)
    {
        if (reader.IsDBNull(start)) return null;
        string? Text(int i) => reader.IsDBNull(start + i) ? null : reader.GetString(start + i);
        double? Number(int i) => reader.IsDBNull(start + i) ? null : (double)reader.GetDecimal(start + i);
        using var top2 = JsonDocument.Parse(reader.GetString(start + 5));
        return new
        {
            status = reader.GetString(start),
            plant = reader.GetString(start + 1),
            plantConfidence = Number(2),
            symptom = Text(3),
            symptomConfidence = Number(4),
            top2 = top2.RootElement.Clone(),
            note = Text(6),
            modelVersion = reader.GetString(start + 7),
            diagnosedAt = reader.GetFieldValue<DateTime>(start + 8)
        };
    }

    public static object ToResponse(PlantAiDiagnosis dx) => new
    {
        status = dx.Status,
        plant = dx.Plant,
        plantConfidence = dx.PlantConfidence,
        symptom = dx.Symptom,
        symptomConfidence = dx.SymptomConfidence,
        top2 = dx.Top2.Select(t => new { symptom = t.Symptom, confidence = t.Confidence }),
        note = dx.Note,
        modelVersion = dx.ModelVersion,
        diagnosedAt = DateTime.UtcNow
    };

    private static decimal Round4(double value) => Math.Round((decimal)value, 4);
}
