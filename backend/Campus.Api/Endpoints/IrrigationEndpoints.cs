using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using NpgsqlTypes;

namespace Campus.Api.Endpoints;

// Smart Irrigation lives in its own PostgreSQL schema and does not modify CampusDbContext.
// Read routes require campus login. Simulated writes are admin-only and development-only.
public static class IrrigationEndpoints
{
    public static IEndpointRouteBuilder MapIrrigationEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api/irrigation").RequireAuthorization(policy => policy.RequireRole("Staff", "Admin"));

        routes.MapGet("/zones", async (IConfiguration config, ILoggerFactory factory, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(config, ct);
                await using var cmd = new NpgsqlCommand("SELECT code, name FROM irrigation.zones WHERE active = true ORDER BY name", conn);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var zones = new List<object>();
                while (await reader.ReadAsync(ct))
                    zones.Add(new { code = reader.GetString(0), name = reader.GetString(1) });
                return Results.Ok(zones);
            }
            catch (Exception ex)
            {
                factory.CreateLogger("IrrigationApi").LogError(ex, "Could not get irrigation zones");
                return Results.Problem("Irrigation data is unavailable. Verify that the irrigation schema exists on the configured Neon branch.", statusCode: 503);
            }
        });

        routes.MapGet("/readings", (string? zoneCode, int? limit, IConfiguration config, ILoggerFactory factory, CancellationToken ct) =>
            GetReadingsAsync(zoneCode, limit ?? 24, config, factory, ct));

        routes.MapGet("/readings/latest", (string? zoneCode, IConfiguration config, ILoggerFactory factory, CancellationToken ct) =>
            GetReadingsAsync(zoneCode, 1, config, factory, ct));

        routes.MapGet("/db-status", async (IConfiguration config, ILoggerFactory factory, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(config, ct);
                await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM irrigation.sensor_readings", conn);
                var count = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
                return Results.Ok(new { status = "connected", system = "Smart Irrigation", readings = count });
            }
            catch (Exception ex)
            {
                factory.CreateLogger("IrrigationApi").LogError(ex, "Irrigation database status failed");
                return Results.Problem("Irrigation database not accessible.", statusCode: 503);
            }
        });

        if (app.Environment.IsDevelopment())
        {
            routes.MapPost("/readings", async (SimulatedReading input, HttpContext http,
                IAntiforgery antiforgery, IConfiguration config, ILoggerFactory factory, CancellationToken ct) =>
            {
                try { await antiforgery.ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "Invalid CSRF token." }); }

                if (string.IsNullOrWhiteSpace(input.ZoneCode) || input.ZoneCode.Length > 60 ||
                    input.TemperatureC is < -50 or > 100 || input.HumidityPct is < 0 or > 100 ||
                    input.SoilMoisturePct is < 0 or > 100 || input.SoilRaw is < 0 ||
                    (input.TemperatureC is null && input.HumidityPct is null && input.SoilMoisturePct is null))
                    return Results.BadRequest(new { error = "Invalid simulated sensor reading." });

                try
                {
                    await using var conn = await OpenAsync(config, ct);
                    const string sql = """
                        INSERT INTO irrigation.sensor_readings
                            (zone_id, source, source_event_id, temperature_c, humidity_pct, soil_moisture_pct, soil_raw, raw_payload)
                        SELECT id, 'SIMULATOR', @eventId, @temperature, @humidity, @soil, @soilRaw, @raw
                        FROM irrigation.zones WHERE code = @zoneCode
                        RETURNING id
                        """;
                    await using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.Add("zoneCode", NpgsqlDbType.Varchar).Value = input.ZoneCode.Trim();
                    cmd.Parameters.Add("eventId", NpgsqlDbType.Varchar).Value = "campus-simulator-" + Guid.NewGuid().ToString("N");
                    cmd.Parameters.Add("temperature", NpgsqlDbType.Numeric).Value = (object?)input.TemperatureC ?? DBNull.Value;
                    cmd.Parameters.Add("humidity", NpgsqlDbType.Numeric).Value = (object?)input.HumidityPct ?? DBNull.Value;
                    cmd.Parameters.Add("soil", NpgsqlDbType.Numeric).Value = (object?)input.SoilMoisturePct ?? DBNull.Value;
                    cmd.Parameters.Add("soilRaw", NpgsqlDbType.Integer).Value = (object?)input.SoilRaw ?? DBNull.Value;
                    cmd.Parameters.Add("raw", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(new { simulated = true, origin = "smart-campus-admin-demo" });
                    var id = await cmd.ExecuteScalarAsync(ct);
                    if (id is null)
                        return Results.NotFound(new { error = "Zone not found." });
                    return Results.Created("/api/irrigation/readings/latest?zoneCode=" + Uri.EscapeDataString(input.ZoneCode),
                        new { id, zoneCode = input.ZoneCode, source = "SIMULATOR" });
                }
                catch (Exception ex)
                {
                    factory.CreateLogger("IrrigationApi").LogError(ex, "Could not save simulated irrigation reading");
                    return Results.Problem("Could not save simulated reading.", statusCode: 503);
                }
            }).RequireAuthorization(policy => policy.RequireRole("Admin"));
        }

        return app;
    }

    private static async Task<NpgsqlConnection> OpenAsync(IConfiguration config, CancellationToken ct)
    {
        // Optional separate dev branch; in a merged deployment both modules use CampusDatabase.
        var cs = config.GetConnectionString("IrrigationDatabase") ?? config.GetConnectionString("CampusDatabase");
        if (string.IsNullOrWhiteSpace(cs)) throw new InvalidOperationException("Neon connection string not configured.");
        var connection = new NpgsqlConnection(cs);
        try { await connection.OpenAsync(ct); return connection; }
        catch { await connection.DisposeAsync(); throw; }
    }

    private static async Task<IResult> GetReadingsAsync(string? zoneCode, int limit, IConfiguration config,
        ILoggerFactory factory, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(zoneCode) && zoneCode.Length > 60)
            return Results.BadRequest(new { error = "Zone code too long." });
        try
        {
            await using var conn = await OpenAsync(config, ct);
            const string sql = """
                SELECT r.id, z.code, r.received_at, r.recorded_at, r.source,
                       r.temperature_c, r.humidity_pct, r.soil_moisture_pct, r.soil_raw,
                       r.light_status, r.rain_status
                FROM irrigation.sensor_readings r
                JOIN irrigation.zones z ON z.id = r.zone_id
                WHERE z.code = @zoneCode
                ORDER BY r.received_at DESC, r.id DESC
                LIMIT @limit
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.Add("zoneCode", NpgsqlDbType.Varchar).Value = string.IsNullOrWhiteSpace(zoneCode) ? "IRRIGATION-DEMO" : zoneCode.Trim();
            cmd.Parameters.Add("limit", NpgsqlDbType.Integer).Value = Math.Clamp(limit, 1, 100);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<object>();
            while (await reader.ReadAsync(ct))
                rows.Add(new
                {
                    id = reader.GetInt64(0),
                    zoneCode = reader.GetString(1),
                    receivedAt = reader.GetFieldValue<DateTime>(2),
                    recordedAt = reader.IsDBNull(3) ? (DateTime?)null : reader.GetFieldValue<DateTime>(3),
                    source = reader.GetString(4),
                    temperatureC = reader.IsDBNull(5) ? (decimal?)null : reader.GetDecimal(5),
                    humidityPct = reader.IsDBNull(6) ? (decimal?)null : reader.GetDecimal(6),
                    soilMoisturePct = reader.IsDBNull(7) ? (decimal?)null : reader.GetDecimal(7),
                    soilRaw = reader.IsDBNull(8) ? (int?)null : reader.GetInt32(8),
                    lightStatus = reader.IsDBNull(9) ? null : reader.GetString(9),
                    rainStatus = reader.IsDBNull(10) ? null : reader.GetString(10)
                });
            return Results.Ok(rows);
        }
        catch (Exception ex)
        {
            factory.CreateLogger("IrrigationApi").LogError(ex, "Could not get irrigation sensor readings");
            return Results.Problem("Irrigation readings unavailable. Check Neon branch and irrigation schema.", statusCode: 503);
        }
    }
}

public sealed record SimulatedReading(
    string ZoneCode,
    decimal? TemperatureC,
    decimal? HumidityPct,
    decimal? SoilMoisturePct,
    int? SoilRaw);
