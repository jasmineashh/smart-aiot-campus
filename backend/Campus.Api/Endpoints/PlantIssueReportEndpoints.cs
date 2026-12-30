using System.Security.Claims;
using Campus.Api.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;

namespace Campus.Api.Endpoints;

// Historical photos and saved suggestions remain available to authorized reviewers.
public static class PlantIssueReportEndpoints
{
    public sealed record UpdatePlantIssueStatus(string? Status);

    public static IEndpointRouteBuilder MapPlantIssueReportEndpoints(this WebApplication app)
    {
        var reports = app.MapGroup("/api/irrigation/reports")
            .RequireAuthorization(policy => policy.RequireRole("Staff", "Admin"));

        reports.MapGet("/zones", async Task<IResult> (IConfiguration config, ILoggerFactory loggers, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(config, ct);
                await using var cmd = new NpgsqlCommand(ReportingZones.ListSql, conn);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var zones = new List<object>();
                while (await reader.ReadAsync(ct))
                    zones.Add(new { code = reader.GetString(0), name = reader.GetString(1) });
                return Results.Ok(zones);
            }
            catch (Exception ex)
            {
                loggers.CreateLogger("PlantIssueReports").LogError(ex, "Unable to list reporting zones");
                return Results.Problem("Reporting zones are unavailable.", statusCode: 503);
            }
        });

        // Staff see only assigned reports. Admin can review the complete archive.
        reports.MapGet("", async Task<IResult> (HttpContext http, IConfiguration config,
            ILoggerFactory loggers, CancellationToken ct) =>
        {
            var userId = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            var reviewer = http.User.IsInRole("Admin");
            try
            {
                await using var conn = await OpenAsync(config, ct);
                // Inference may be disabled while previously saved results are still available.
                await using var check = new NpgsqlCommand(
                    "SELECT to_regclass('irrigation.plant_issue_ai_diagnoses') IS NOT NULL", conn);
                var withAi = await check.ExecuteScalarAsync(ct) is true;
                const string columns = """
                    p.id, p.campus_location, p.description, p.status, p.created_at,
                           p.updated_at, p.reporter_user_id, z.code, z.name, u."FullName"
                    """;
                const string from = """
                    FROM irrigation.plant_issue_reports p
                    LEFT JOIN irrigation.zones z ON z.id = p.zone_id
                    LEFT JOIN public."AspNetUsers" u ON @reviewer AND u."Id" = p.reporter_user_id
                    """;
                const string where = """
                    WHERE (@reviewer OR (@isStaff AND EXISTS (
                        SELECT 1 FROM irrigation.staff_tasks t
                        WHERE t.source_type = 'Plant Issue'
                          AND t.source_id = p.id
                          AND t.assigned_staff_id = @userId)))
                    ORDER BY p.created_at DESC
                    LIMIT 100
                    """;
                const string sql = $"SELECT {columns}\n{from}\n{where}";
                const string sqlWithAi = $"SELECT {columns},\n{PlantIssueAiStore.SelectColumnsSql}\n{from}\n{PlantIssueAiStore.JoinSql}\n{where}";
                await using var cmd = new NpgsqlCommand(withAi ? sqlWithAi : sql, conn);
                cmd.Parameters.Add("reviewer", NpgsqlDbType.Boolean).Value = reviewer;
                cmd.Parameters.Add("isStaff", NpgsqlDbType.Boolean).Value = http.User.IsInRole("Staff");
                cmd.Parameters.Add("userId", NpgsqlDbType.Text).Value = userId;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<object>();
                while (await reader.ReadAsync(ct))
                {
                    var id = reader.GetGuid(0);
                    rows.Add(new
                    {
                        id,
                        location = reader.GetString(1),
                        description = reader.IsDBNull(2) ? null : reader.GetString(2),
                        status = reader.GetString(3),
                        createdAt = reader.GetFieldValue<DateTime>(4),
                        updatedAt = reader.GetFieldValue<DateTime>(5),
                        isMine = reader.GetString(6) == userId,
                        zoneCode = reader.IsDBNull(7) ? null : reader.GetString(7),
                        zoneName = reader.IsDBNull(8) ? null : reader.GetString(8),
                        photoUrl = $"/api/irrigation/reports/{id}/photo",
                        requesterName = reader.IsDBNull(9) ? null : reader.GetString(9),
                        ai = withAi ? PlantIssueAiStore.Read(reader, 10) : null
                    });
                }
                return Results.Ok(rows);
            }
            catch (Exception ex)
            {
                loggers.CreateLogger("PlantIssueReports").LogError(ex, "Unable to list plant reports");
                return Results.Problem("Plant report archive unavailable.", statusCode: 503);
            }
        });

        // Keep an explicit, authorized response for clients that still use the retired form.
        reports.MapPost("", () => Results.StatusCode(StatusCodes.Status410Gone));

        // Photos must never be publicly served as static files.
        reports.MapGet("/{id:guid}/photo", async Task<IResult> (Guid id, HttpContext http,
            IConfiguration config, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var userId = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            try
            {
                await using var conn = await OpenAsync(config, ct);
                const string sql = """
                    SELECT reporter_user_id, image_mime, image_bytes
                    FROM irrigation.plant_issue_reports p
                    WHERE p.id = @id AND (
                        @isAdmin OR
                        (@isStaff AND EXISTS (
                            SELECT 1 FROM irrigation.staff_tasks t
                            WHERE t.source_type = 'Plant Issue'
                              AND t.source_id = p.id
                              AND t.assigned_staff_id = @userId)))
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.Add("id", NpgsqlDbType.Uuid).Value = id;
                cmd.Parameters.Add("userId", NpgsqlDbType.Text).Value = userId;
                cmd.Parameters.Add("isAdmin", NpgsqlDbType.Boolean).Value = http.User.IsInRole("Admin");
                cmd.Parameters.Add("isStaff", NpgsqlDbType.Boolean).Value = http.User.IsInRole("Staff");
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct)) return Results.NotFound();
                http.Response.Headers.CacheControl = "private, no-store";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                return Results.File((byte[])reader.GetValue(2), reader.GetString(1));
            }
            catch (Exception ex)
            {
                loggers.CreateLogger("PlantIssueReports").LogError(ex, "Unable to get plant report photo");
                return Results.Problem("Photo unavailable.", statusCode: 503);
            }
        });

        // Lets the admin page show the "AI check" button only when plant-ai is enabled.
        reports.MapGet("/ai-status", ([FromServices] PlantAiClient ai) => Results.Ok(new { enabled = ai.Enabled }))
            .RequireAuthorization(policy => policy.RequireRole("Admin"));

        // Admin runs (or re-runs) the AI suggestion, e.g. for reports sent before plant-ai was enabled.
        reports.MapPost("/{id:guid}/diagnose", async Task<IResult> (Guid id, HttpContext http,
            IAntiforgery antiforgery, [FromServices] PlantAiClient ai, IConfiguration config,
            ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (!await IsValidCsrfAsync(http, antiforgery))
                return Results.BadRequest(new { message = "Invalid request token." });
            if (!ai.Enabled)
                return Results.Problem("Plant AI is not enabled on this server.", statusCode: 503);
            try
            {
                await using var conn = await OpenAsync(config, ct);
                byte[] image;
                string mime;
                await using (var cmd = new NpgsqlCommand(
                    "SELECT image_mime, image_bytes FROM irrigation.plant_issue_reports WHERE id = @id", conn))
                {
                    cmd.Parameters.Add("id", NpgsqlDbType.Uuid).Value = id;
                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct)) return Results.NotFound();
                    mime = reader.GetString(0);
                    image = (byte[])reader.GetValue(1);
                }
                var dx = await ai.DiagnoseAsync(image, mime, ct);
                await PlantIssueAiStore.SaveAsync(conn, id, dx, ct);
                return Results.Ok(new { id, ai = PlantIssueAiStore.ToResponse(dx) });
            }
            catch (PlantAiRequestException ex)
            {
                return Results.Problem($"Plant AI could not analyse this photo ({ex.Code}).",
                    statusCode: ex.Status is 400 or 413 or 415 ? 422 : 503);
            }
            catch (Exception ex)
            {
                loggers.CreateLogger("PlantIssueReports").LogError(ex, "Unable to run plant AI diagnosis");
                return Results.Problem("Could not run the AI check.", statusCode: 503);
            }
        }).RequireAuthorization(policy => policy.RequireRole("Admin"));

        // Reviewer moves a human-submitted ticket through workflow states (the AI suggestion never does).
        reports.MapPatch("/{id:guid}/status", async Task<IResult> (Guid id, UpdatePlantIssueStatus input,
            HttpContext http, IAntiforgery antiforgery, IConfiguration config,
            ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (!await IsValidCsrfAsync(http, antiforgery))
                return Results.BadRequest(new { message = "Invalid request token." });
            var reviewerId = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrWhiteSpace(reviewerId)) return Results.Unauthorized();
            if (input.Status is not ("Pending" or "In Progress" or "Resolved"))
                return Results.BadRequest(new { message = "Invalid report status." });
            try
            {
                await using var conn = await OpenAsync(config, ct);
                const string sql = """
                    UPDATE irrigation.plant_issue_reports
                    SET status = @status, updated_at = now(), reviewed_by = @reviewer
                    WHERE id = @id
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.Add("id", NpgsqlDbType.Uuid).Value = id;
                cmd.Parameters.Add("status", NpgsqlDbType.Varchar).Value = input.Status;
                cmd.Parameters.Add("reviewer", NpgsqlDbType.Text).Value = reviewerId;
                return await cmd.ExecuteNonQueryAsync(ct) == 0
                    ? Results.NotFound()
                    : Results.Ok(new { id, status = input.Status });
            }
            catch (Exception ex)
            {
                loggers.CreateLogger("PlantIssueReports").LogError(ex, "Unable to update plant report status");
                return Results.Problem("Could not update report status.", statusCode: 503);
            }
        }).RequireAuthorization(policy => policy.RequireRole("Admin"));

        return app;
    }

    private static async Task<bool> IsValidCsrfAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(http); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }

    private static async Task<NpgsqlConnection> OpenAsync(IConfiguration config, CancellationToken ct)
    {
        // Same isolated irrigation connection used by existing sensor endpoints.
        var connectionString = config.GetConnectionString("IrrigationDatabase")
            ?? config.GetConnectionString("CampusDatabase")
            ?? throw new InvalidOperationException("Neon connection string not set.");
        var conn = new NpgsqlConnection(connectionString);
        try { await conn.OpenAsync(ct); return conn; }
        catch { await conn.DisposeAsync(); throw; }
    }
}
