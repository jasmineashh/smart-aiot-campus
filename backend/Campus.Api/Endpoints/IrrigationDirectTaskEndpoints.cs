using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using NpgsqlTypes;

namespace Campus.Api.Endpoints;

// Admin-only assignment of independent irrigation staff work.
// This endpoint does not issue any physical irrigation command.
public static class IrrigationDirectTaskEndpoints
{
    public sealed record CreateDirectTaskInput(
        string? Title,
        string? Location,
        string? Instructions,
        string? Priority,
        DateTimeOffset? DueAt,
        string? StaffUserId,
        string? ZoneCode = null);

    public static IEndpointRouteBuilder MapIrrigationDirectTaskEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api/irrigation/workflow")
            .RequireAuthorization(policy => policy.RequireRole("Admin"));

        routes.MapPost("/direct-tasks", async Task<IResult> (
            CreateDirectTaskInput input,
            HttpContext http,
            IAntiforgery antiforgery,
            IConfiguration configuration,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(new { message = "Missing or invalid CSRF token." });
            }

            var title = input.Title?.Trim() ?? "";
            var location = input.Location?.Trim() ?? "";
            var instructions = input.Instructions?.Trim() ?? "";
            var priority = input.Priority?.Trim() ?? "Normal";
            var staffUserId = input.StaffUserId?.Trim() ?? "";
            var actorId = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (actorId is null) return Results.Unauthorized();
            if (title.Length is < 3 or > 160 || location.Length is < 3 or > 120 ||
                instructions.Length > 700 || staffUserId.Length == 0 ||
                priority is not ("Low" or "Normal" or "High") ||
                (input.DueAt.HasValue && input.DueAt.Value < DateTimeOffset.UtcNow.AddMinutes(-1)))
            {
                return Results.BadRequest(new { message = "Check task title, location, staff, priority and due date." });
            }

            try
            {
                var connectionString = configuration.GetConnectionString("IrrigationDatabase")
                    ?? configuration.GetConnectionString("CampusDatabase")
                    ?? throw new InvalidOperationException("Irrigation database connection is missing.");

                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(ct);
                await using var transaction = await connection.BeginTransactionAsync(ct);

                const string staffCheck = """
                    SELECT EXISTS(
                        SELECT 1 FROM public."AspNetUsers" u
                        JOIN public."AspNetUserRoles" ur ON ur."UserId" = u."Id"
                        JOIN public."AspNetRoles" r ON r."Id" = ur."RoleId"
                        WHERE u."Id" = @staff AND u."IsActive" = TRUE AND r."Name" = 'Staff'
                    )
                    """;
                await using (var check = new NpgsqlCommand(staffCheck, connection, transaction))
                {
                    check.Parameters.AddWithValue("staff", staffUserId);
                    if (await check.ExecuteScalarAsync(ct) is not true)
                    {
                        return Results.BadRequest(new { message = "Select an active Staff account." });
                    }
                }

                const string createSource = $"""
                    INSERT INTO irrigation.admin_tasks
                        (created_by, title, location, instructions, priority, due_at, zone_id)
                    SELECT @actor, @title, @location, @instructions, @priority, @dueAt, zone.id
                    FROM ({ReportingZones.SelectionSql}) zone
                    RETURNING id, zone_id
                    """;
                Guid sourceId;
                Guid? zoneId;
                await using (var create = new NpgsqlCommand(createSource, connection, transaction))
                {
                    create.Parameters.AddWithValue("actor", actorId);
                    create.Parameters.AddWithValue("title", title);
                    create.Parameters.AddWithValue("location", location);
                    create.Parameters.AddWithValue("instructions", instructions);
                    create.Parameters.AddWithValue("priority", priority);
                    create.Parameters.Add("dueAt", NpgsqlDbType.TimestampTz).Value = input.DueAt.HasValue
                        ? (object)input.DueAt.Value.UtcDateTime
                        : DBNull.Value;
                    ReportingZones.BindSelection(create, input.ZoneCode);
                    await using var reader = await create.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct)) return ReportingZones.InvalidSelection();
                    sourceId = reader.GetGuid(0);
                    zoneId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                }

                const string createTask = """
                    INSERT INTO irrigation.staff_tasks
                        (source_type, source_id, title, location, assigned_staff_id, assigned_by, zone_id)
                    VALUES ('Admin Task', @source, @title, @location, @staff, @actor, @zoneId)
                    RETURNING id
                    """;
                Guid taskId;
                await using (var create = new NpgsqlCommand(createTask, connection, transaction))
                {
                    create.Parameters.AddWithValue("source", sourceId);
                    create.Parameters.Add("zoneId", NpgsqlDbType.Uuid).Value = (object?)zoneId ?? DBNull.Value;
                    create.Parameters.AddWithValue("title", title);
                    create.Parameters.AddWithValue("location", location);
                    create.Parameters.AddWithValue("staff", staffUserId);
                    create.Parameters.AddWithValue("actor", actorId);
                    taskId = (Guid)(await create.ExecuteScalarAsync(ct))!;
                }

                await transaction.CommitAsync(ct);
                return Results.Created($"/api/irrigation/workflow/tasks/{taskId}", new
                {
                    id = taskId,
                    status = "Assigned",
                    sourceType = "Admin Task"
                });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("IrrigationDirectTasks")
                    .LogError(ex, "Could not create direct irrigation task");
                return Results.Problem("Unable to create irrigation task.", statusCode: 503);
            }
        });
        return app;
    }
}
