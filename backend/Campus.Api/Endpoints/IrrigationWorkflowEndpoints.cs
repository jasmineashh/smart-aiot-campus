using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using NpgsqlTypes;

namespace Campus.Api.Endpoints;

// Isolated campus irrigation workflow. Nothing here controls an ESP32, pump or valve.
public static class IrrigationWorkflowEndpoints
{
    public sealed record AssignTaskInput(string? SourceType, Guid? SourceId, string? StaffUserId);
    public sealed record TaskStatusInput(string? Status);
    public sealed record ModeInput(string? Mode, decimal? SoilThresholdPct, decimal? MinimumTankPct);
    public sealed record ScheduleInput(string? ZoneCode, string? Label, string? LocalTime, int[]? Days, int DurationMinutes);
    public sealed record ManualPreviewInput(string? ZoneCode, string? Action);

    public static IEndpointRouteBuilder MapIrrigationWorkflowEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/irrigation/workflow")
            .RequireAuthorization(policy => policy.RequireRole("Staff", "Admin"));
        var management = api.MapGroup("").RequireAuthorization(policy => policy.RequireRole("Admin"));

        management.MapGet("/care-requests", async Task<IResult> (IConfiguration cfg,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(cfg, ct);
                const string sql = """
                    SELECT q.id, q.location, q.service, q.frequency, q.weekday, q.notes,
                           q.status, q.created_at, q.requester_user_id, COALESCE(u."FullName",q.requester_user_id)
                    FROM irrigation.office_care_requests q
                    LEFT JOIN public."AspNetUsers" u ON u."Id"=q.requester_user_id
                    ORDER BY q.created_at DESC LIMIT 150
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var result = new List<object>();
                while (await r.ReadAsync(ct)) result.Add(new
                {
                    id = r.GetGuid(0), location = r.GetString(1), service = r.GetString(2),
                    frequency = r.GetString(3), weekday = r.IsDBNull(4) ? (int?)null : r.GetInt16(4),
                    notes = r.IsDBNull(5) ? null : r.GetString(5), status = r.GetString(6),
                    createdAt = r.GetDateTime(7), requesterUserId = r.GetString(8), requesterName = r.GetString(9)
                });
                return Results.Ok(result);
            }
            catch (Exception ex) { return Failure(logs, ex, "List care requests"); }
        });

        api.MapPost("/care-requests", () => Results.StatusCode(StatusCodes.Status410Gone));

        management.MapGet("/staff", async Task<IResult> (IConfiguration cfg,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(cfg, ct);
                const string sql = """
                    SELECT u."Id",u."FullName",u."UniversityId"
                    FROM public."AspNetUsers" u JOIN public."AspNetUserRoles" ur ON u."Id"=ur."UserId"
                    JOIN public."AspNetRoles" r ON r."Id"=ur."RoleId"
                    WHERE r."Name"='Staff' AND u."IsActive"=true ORDER BY u."FullName"
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<object>();
                while (await r.ReadAsync(ct)) rows.Add(new { id = r.GetString(0), fullName = r.GetString(1), universityId = r.GetString(2) });
                return Results.Ok(rows);
            }
            catch (Exception ex) { return Failure(logs, ex, "Get staff"); }
        });

        management.MapGet("/reports", async Task<IResult> (IConfiguration cfg,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(cfg, ct);
                const string sql = """
                    SELECT r.id,r.campus_location,r.status,r.created_at,r.reporter_user_id,
                           COALESCE(u."FullName",r.reporter_user_id),r.description,z.code,z.name
                    FROM irrigation.plant_issue_reports r LEFT JOIN public."AspNetUsers" u ON u."Id"=r.reporter_user_id
                    LEFT JOIN irrigation.zones z ON z.id=r.zone_id
                    ORDER BY r.created_at DESC LIMIT 150
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<object>();
                while (await r.ReadAsync(ct)) rows.Add(new {
                    id=r.GetGuid(0), location=r.GetString(1), status=r.GetString(2), createdAt=r.GetDateTime(3),
                    requesterUserId=r.GetString(4), requesterName=r.GetString(5),
                    zoneCode=r.IsDBNull(7)?null:r.GetString(7), zoneName=r.IsDBNull(8)?null:r.GetString(8),
                    description=r.IsDBNull(6)?null:r.GetString(6), photoUrl=$"/api/irrigation/reports/{r.GetGuid(0)}/photo"
                });
                return Results.Ok(rows);
            }
            catch (Exception ex) { return Failure(logs, ex, "Get reports for assignment"); }
        });

        api.MapGet("/tasks", async Task<IResult> (HttpContext http, IConfiguration cfg,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            var userId = UserId(http);
            if (userId is null) return Results.Unauthorized();
            try
            {
                await using var conn = await OpenAsync(cfg, ct);
                const string sql = """
                    SELECT t.id,t.source_type,t.source_id,t.title,t.location,t.status,t.created_at,
                           t.assigned_staff_id,COALESCE(st."FullName",t.assigned_staff_id),
                           COALESCE(CASE WHEN t.source_type='Plant Issue' THEN rp."FullName"
                               WHEN t.source_type='Office Care' THEN cp."FullName"
                               WHEN t.source_type='Admin Task' THEN adu."FullName" END,'Unknown'),
                           ad.instructions, ad.priority, ad.due_at, z.code, z.name, t.completed_at
                    FROM irrigation.staff_tasks t
                    LEFT JOIN irrigation.zones z ON z.id=t.zone_id
                    LEFT JOIN public."AspNetUsers" st ON st."Id"=t.assigned_staff_id
                    LEFT JOIN irrigation.plant_issue_reports p ON p.id=t.source_id AND t.source_type='Plant Issue'
                    LEFT JOIN irrigation.office_care_requests c ON c.id=t.source_id AND t.source_type='Office Care'
                    LEFT JOIN public."AspNetUsers" rp ON rp."Id"=p.reporter_user_id
                    LEFT JOIN public."AspNetUsers" cp ON cp."Id"=c.requester_user_id
                    LEFT JOIN irrigation.admin_tasks ad ON ad.id=t.source_id AND t.source_type='Admin Task'
                    LEFT JOIN public."AspNetUsers" adu ON adu."Id"=ad.created_by
                    WHERE (@isAdmin OR t.assigned_staff_id=@userId)
                    ORDER BY CASE t.status WHEN 'Assigned' THEN 0 WHEN 'In Progress' THEN 1 ELSE 2 END,t.created_at DESC
                    LIMIT 200
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("isAdmin", http.User.IsInRole("Admin"));
                cmd.Parameters.AddWithValue("userId", userId);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<object>();
                while (await r.ReadAsync(ct)) rows.Add(new {
                    id=r.GetGuid(0), sourceType=r.GetString(1), sourceId=r.GetGuid(2), title=r.GetString(3),
                    location=r.GetString(4), status=r.GetString(5), createdAt=r.GetDateTime(6),
                    assignedStaffId=r.GetString(7), assignedStaffName=r.GetString(8), requesterName=r.GetString(9),
                    photoUrl=r.GetString(1)=="Plant Issue"?$"/api/irrigation/reports/{r.GetGuid(2)}/photo":(string?)null,
                    details=r.IsDBNull(10)?null:r.GetString(10),
                    priority=r.IsDBNull(11)?null:r.GetString(11),
                    dueAt=r.IsDBNull(12)?(DateTime?)null:r.GetDateTime(12),
                    zoneCode=r.IsDBNull(13)?null:r.GetString(13), zoneName=r.IsDBNull(14)?null:r.GetString(14),
                    completedAt=r.IsDBNull(15)?null:(DateTime?)r.GetDateTime(15)
                });
                return Results.Ok(rows);
            }
            catch (Exception ex) { return Failure(logs, ex, "Get assigned tasks"); }
        });

        management.MapPost("/tasks", async Task<IResult> (AssignTaskInput input,
            HttpContext http, IAntiforgery csrf, IConfiguration cfg, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (!await ValidCsrf(http, csrf)) return BadCsrf();
            if (input.SourceType is not ("Plant Issue" or "Office Care") || input.SourceId is null ||
                string.IsNullOrWhiteSpace(input.StaffUserId))
                return Results.BadRequest(new { message="Select request and staff member." });
            string? adminId = UserId(http);
            if (adminId is null) return Results.Unauthorized();
            try
            {
                await using var conn = await OpenAsync(cfg, ct);
                await using var tx = await conn.BeginTransactionAsync(ct);
                const string staffSql = """
                    SELECT EXISTS(SELECT 1 FROM public."AspNetUsers" u
                        JOIN public."AspNetUserRoles" ur ON ur."UserId"=u."Id"
                        JOIN public."AspNetRoles" r ON r."Id"=ur."RoleId"
                        WHERE u."Id"=@staff AND u."IsActive"=true AND r."Name"='Staff')
                    """;
                await using (var check = new NpgsqlCommand(staffSql, conn, tx))
                {
                    check.Parameters.AddWithValue("staff", input.StaffUserId);
                    if ((bool)(await check.ExecuteScalarAsync(ct))! == false)
                        return Results.BadRequest(new { message="Selected user is not active irrigation staff." });
                }
                var sourceSql = input.SourceType == "Plant Issue"
                    ? "SELECT campus_location, zone_id FROM irrigation.plant_issue_reports WHERE id=@id FOR UPDATE"
                    : "SELECT location, NULL::uuid FROM irrigation.office_care_requests WHERE id=@id FOR UPDATE";
                string location;
                Guid? zoneId;
                await using (var source = new NpgsqlCommand(sourceSql, conn, tx))
                {
                    source.Parameters.AddWithValue("id", input.SourceId.Value);
                    await using var reader = await source.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct)) return Results.NotFound(new { message="Request not found." });
                    location = reader.GetString(0);
                    zoneId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                }
                var title = input.SourceType=="Plant Issue"?"Inspect reported plant":"Office plant care request";
                const string insert = """
                    INSERT INTO irrigation.staff_tasks(source_type,source_id,title,location,assigned_staff_id,assigned_by,zone_id)
                    VALUES(@type,@source,@title,@location,@staff,@admin,@zoneId)
                    ON CONFLICT (source_type,source_id) DO NOTHING RETURNING id
                    """;
                await using var cmd = new NpgsqlCommand(insert,conn,tx);
                cmd.Parameters.AddWithValue("type",input.SourceType);
                cmd.Parameters.AddWithValue("source",input.SourceId.Value);
                cmd.Parameters.AddWithValue("title",title);
                cmd.Parameters.AddWithValue("location",location);
                cmd.Parameters.Add("zoneId", NpgsqlDbType.Uuid).Value = (object?)zoneId ?? DBNull.Value;
                cmd.Parameters.AddWithValue("staff",input.StaffUserId);
                cmd.Parameters.AddWithValue("admin",adminId);
                var taskId = await cmd.ExecuteScalarAsync(ct);
                if (taskId is null) return Results.Conflict(new { message="This request already has an assigned task." });
                if (input.SourceType=="Office Care")
                {
                    await using var update = new NpgsqlCommand("UPDATE irrigation.office_care_requests SET status='Assigned',updated_at=now() WHERE id=@id",conn,tx);
                    update.Parameters.AddWithValue("id",input.SourceId.Value);
                    await update.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Results.Created($"/api/irrigation/workflow/tasks/{taskId}",new { id=taskId, status="Assigned" });
            }
            catch(Exception ex){return Failure(logs,ex,"Assign care task");}
        });

        api.MapPatch("/tasks/{id:guid}/status", async Task<IResult> (Guid id, TaskStatusInput input,
            HttpContext http, IAntiforgery csrf, IConfiguration cfg, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (!await ValidCsrf(http,csrf)) return BadCsrf();
            if (input.Status is not ("In Progress" or "Completed"))
                return Results.BadRequest(new { message="Invalid next status." });
            string? actor = UserId(http);
            if (actor is null) return Results.Unauthorized();
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                await using var tx=await conn.BeginTransactionAsync(ct);
                await using var get = new NpgsqlCommand("SELECT source_type,source_id,status,assigned_staff_id FROM irrigation.staff_tasks WHERE id=@id FOR UPDATE",conn,tx);
                get.Parameters.AddWithValue("id",id);
                string sourceType,oldStatus,assignedTo; Guid sourceId;
                await using (var r=await get.ExecuteReaderAsync(ct))
                {
                    if (!await r.ReadAsync(ct))return Results.NotFound();
                    sourceType=r.GetString(0);sourceId=r.GetGuid(1);oldStatus=r.GetString(2);assignedTo=r.GetString(3);
                }
                if (!http.User.IsInRole("Admin") && assignedTo!=actor) return Results.Forbid();
                if (!((oldStatus=="Assigned"&&input.Status=="In Progress") ||
                      (oldStatus=="In Progress"&&input.Status=="Completed")))
                    return Results.Conflict(new { message="Task must progress from Assigned to In Progress to Completed." });
                await using (var update=new NpgsqlCommand("UPDATE irrigation.staff_tasks SET status=@status,updated_at=now(),completed_at=CASE WHEN @status='Completed' THEN now() ELSE NULL END WHERE id=@id",conn,tx))
                {
                    update.Parameters.AddWithValue("status",input.Status);
                    update.Parameters.AddWithValue("id",id);
                    await update.ExecuteNonQueryAsync(ct);
                }
                var sourceStatus = input.Status=="Completed" ? "Resolved":"In Progress";
                // Direct Admin tasks do not have a plant report or office care request to update.
                if (sourceType is "Plant Issue" or "Office Care")
                {
                    string sql=sourceType=="Plant Issue"
                        ? "UPDATE irrigation.plant_issue_reports SET status=@status,updated_at=now(),reviewed_by=@actor WHERE id=@id"
                        : "UPDATE irrigation.office_care_requests SET status=@status,updated_at=now() WHERE id=@id";
                    if (sourceType=="Office Care"&&input.Status=="Completed") sourceStatus="Completed";
                    await using var updateSource=new NpgsqlCommand(sql,conn,tx);
                    updateSource.Parameters.AddWithValue("status",sourceStatus);
                    updateSource.Parameters.AddWithValue("id",sourceId);
                    if(sourceType=="Plant Issue")updateSource.Parameters.AddWithValue("actor",actor);
                    await updateSource.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new{id,status=input.Status});
            }
            catch(Exception ex){return Failure(logs,ex,"Update task status");}
        });

        // Read-only inventory. Registration is independent of live device health.
        management.MapGet("/devices", async Task<IResult> (IConfiguration cfg, ILoggerFactory logs, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(cfg, ct);
                const string sql = """
                    SELECT d.device_code, d.display_name, d.device_type, z.name, d.active, d.last_seen_at
                    FROM irrigation.devices d LEFT JOIN irrigation.zones z ON z.id=d.zone_id
                    ORDER BY d.display_name, d.device_code
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<object>();
                while (await r.ReadAsync(ct)) rows.Add(new {
                    code = r.GetString(0), name = r.GetString(1), type = r.GetString(2),
                    zoneName = r.IsDBNull(3) ? null : r.GetString(3), active = r.GetBoolean(4),
                    lastSeenAt = r.IsDBNull(5) ? (DateTime?)null : r.GetDateTime(5)
                });
                return Results.Ok(rows);
            }
            catch (Exception ex) { return Failure(logs, ex, "List irrigation devices"); }
        });

        api.MapGet("/alerts", async Task<IResult> (IConfiguration cfg, ILoggerFactory logs, CancellationToken ct) =>
        {
            try
            {
                await using var conn = await OpenAsync(cfg, ct);
                const string sql = """
                    SELECT a.id, z.code, a.message, a.status, a.severity, a.created_at
                    FROM irrigation.alerts a LEFT JOIN irrigation.zones z ON z.id=a.zone_id
                    ORDER BY (a.status='RESOLVED'), a.created_at DESC LIMIT 200
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<object>();
                while (await r.ReadAsync(ct)) rows.Add(new {
                    id = r.GetGuid(0), zoneCode = r.IsDBNull(1) ? null : r.GetString(1),
                    message = r.GetString(2), status = r.GetString(3), severity = r.GetString(4),
                    createdAt = r.GetDateTime(5)
                });
                return Results.Ok(rows);
            }
            catch (Exception ex) { return Failure(logs, ex, "List irrigation alerts"); }
        });

        // Dynamic operations readout. No fabricated tank values or sensor signals.
        api.MapGet("/overview",async Task<IResult> (IConfiguration cfg,
            ILoggerFactory logs,CancellationToken ct)=>
        {
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                const string sql="""
                    SELECT z.code,z.name,COALESCE(c.mode,'AUTO'),COALESCE(c.soil_threshold_pct,30),
                           COALESCE(c.minimum_tank_pct,20),sr.source,sr.received_at,sr.soil_moisture_pct,
                           sr.temperature_c,sr.humidity_pct,t.name,tr.level_pct,tr.received_at,
                           pump.reported_state,
                           (SELECT count(*) FROM irrigation.irrigation_schedules sc WHERE sc.zone_id=z.id AND sc.enabled=true),
                           (SELECT count(*) FROM irrigation.devices d WHERE d.zone_id=z.id AND d.device_type='CAMERA' AND d.active=true),
                           ls.light_status,ls.received_at,ls.source,sr.rain_status,sr.recorded_at,
                           tr.source,tr.recorded_at,pump.last_reported_at,
                           (SELECT count(*) FROM irrigation.devices d WHERE d.zone_id=z.id AND d.active),
                           EXISTS (SELECT 1 FROM irrigation.actuators a WHERE a.zone_id=z.id AND a.active
                               AND a.actuator_type IN ('IRRIGATION_PUMP','IRRIGATION_VALVE')),
                           t.capacity_liters, tr.estimated_liters
                    FROM irrigation.zones z
                    LEFT JOIN irrigation.zone_control_settings c ON c.zone_id=z.id
                    LEFT JOIN LATERAL (SELECT source,received_at,soil_moisture_pct,temperature_c,humidity_pct,rain_status,recorded_at
                       FROM irrigation.sensor_readings s WHERE s.zone_id=z.id ORDER BY received_at DESC,id DESC LIMIT 1) sr ON true
                    LEFT JOIN LATERAL (SELECT id,reported_state,last_reported_at FROM irrigation.actuators a
                       WHERE a.zone_id=z.id AND a.active AND a.actuator_type='IRRIGATION_PUMP'
                       ORDER BY a.created_at,a.id LIMIT 1) pump ON true
                    LEFT JOIN LATERAL (SELECT id,name,capacity_liters FROM irrigation.water_tanks wt WHERE wt.zone_id=z.id AND wt.active=true ORDER BY wt.created_at LIMIT 1) t ON true
                    LEFT JOIN LATERAL (SELECT level_pct,received_at,source,recorded_at,estimated_liters FROM irrigation.tank_readings r WHERE r.tank_id=t.id ORDER BY received_at DESC,id DESC LIMIT 1) tr ON true
                    LEFT JOIN LATERAL (
                        SELECT light_status,received_at,source FROM irrigation.sensor_readings l
                        WHERE l.zone_id=z.id AND NULLIF(trim(l.light_status),'') IS NOT NULL
                        ORDER BY received_at DESC,id DESC LIMIT 1
                    ) ls ON true
                    WHERE z.active=true ORDER BY z.name
                    """;
                await using var cmd=new NpgsqlCommand(sql,conn);
                await using var r=await cmd.ExecuteReaderAsync(ct);
                var rows=new List<object>();
                while(await r.ReadAsync(ct))rows.Add(new{
                    code=r.GetString(0),name=r.GetString(1),mode=r.GetString(2),
                    soilThresholdPct=r.GetDecimal(3),minimumTankPct=r.GetDecimal(4),
                    sensorSource=r.IsDBNull(5)?null:r.GetString(5),sensorAt=r.IsDBNull(6)?(DateTime?)null:r.GetDateTime(6),
                    soilMoisturePct=r.IsDBNull(7)?(decimal?)null:r.GetDecimal(7),
                    temperatureC=r.IsDBNull(8)?(decimal?)null:r.GetDecimal(8),
                    humidityPct=r.IsDBNull(9)?(decimal?)null:r.GetDecimal(9),
                    tankName=r.IsDBNull(10)?null:r.GetString(10),tankLevelPct=r.IsDBNull(11)?(decimal?)null:r.GetDecimal(11),
                    tankAt=r.IsDBNull(12)?(DateTime?)null:r.GetDateTime(12),
                    pumpReportedState=r.IsDBNull(13)?null:r.GetString(13),
                    scheduleCount=r.GetInt64(14),cameraCount=r.GetInt64(15),
                    lightStatus=r.IsDBNull(16)?null:r.GetString(16),
                    lightAt=r.IsDBNull(17)?(DateTime?)null:r.GetDateTime(17),
                    lightSource=r.IsDBNull(18)?null:r.GetString(18),
                    rainStatus=r.IsDBNull(19)?null:r.GetString(19),
                    sensorRecordedAt=r.IsDBNull(20)?(DateTime?)null:r.GetDateTime(20),
                    tankSource=r.IsDBNull(21)?null:r.GetString(21),
                    tankRecordedAt=r.IsDBNull(22)?(DateTime?)null:r.GetDateTime(22),
                    pumpReportedAt=r.IsDBNull(23)?(DateTime?)null:r.GetDateTime(23),
                    deviceCount=r.GetInt64(24),canSchedule=r.GetBoolean(25),
                    tankCapacityLiters=r.IsDBNull(26)?(decimal?)null:r.GetDecimal(26),
                    tankEstimatedLiters=r.IsDBNull(27)?(decimal?)null:r.GetDecimal(27)
                });
                return Results.Ok(rows);
            }
            catch(Exception ex){return Failure(logs,ex,"Irrigation overview");}
        });

        // Preview automatic rule against fresh, real sensor telemetry; NEVER actuate a pump.
        api.MapGet("/auto-evaluation/{zoneCode}",async Task<IResult>(string zoneCode,
            IConfiguration cfg,ILoggerFactory logs,CancellationToken ct)=>
        {
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                const string sql="""
                    SELECT COALESCE(c.soil_threshold_pct,30),COALESCE(c.minimum_tank_pct,20),
                           s.soil_moisture_pct,s.source,s.received_at,tr.level_pct,tr.received_at
                    FROM irrigation.zones z
                    LEFT JOIN irrigation.zone_control_settings c ON c.zone_id=z.id
                    LEFT JOIN LATERAL(SELECT soil_moisture_pct,source,received_at FROM irrigation.sensor_readings sr
                        WHERE sr.zone_id=z.id ORDER BY received_at DESC LIMIT 1) s ON true
                    LEFT JOIN LATERAL(SELECT id FROM irrigation.water_tanks wt WHERE wt.zone_id=z.id AND wt.active=true
                        ORDER BY created_at LIMIT 1) t ON true
                    LEFT JOIN LATERAL(SELECT level_pct,received_at FROM irrigation.tank_readings x
                        WHERE x.tank_id=t.id ORDER BY received_at DESC LIMIT 1) tr ON true
                    WHERE z.code=@zoneCode AND z.active=true
                    """;
                await using var cmd=new NpgsqlCommand(sql,conn);
                cmd.Parameters.AddWithValue("zoneCode",zoneCode);
                await using var r=await cmd.ExecuteReaderAsync(ct);
                if(!await r.ReadAsync(ct))return Results.NotFound();
                decimal soilLimit=r.GetDecimal(0),tankLimit=r.GetDecimal(1);
                decimal? moisture=r.IsDBNull(2)?null:r.GetDecimal(2);
                string? source=r.IsDBNull(3)?null:r.GetString(3);
                DateTime? sensorAt=r.IsDBNull(4)?null:r.GetDateTime(4);
                decimal? level=r.IsDBNull(5)?null:r.GetDecimal(5);
                DateTime? tankAt=r.IsDBNull(6)?null:r.GetDateTime(6);
                bool realAndFresh=source=="ESP32" && sensorAt is not null && sensorAt> DateTime.UtcNow.AddMinutes(-10);
                bool tankFresh=level is not null && tankAt is not null && tankAt> DateTime.UtcNow.AddMinutes(-10);
                bool eligible=realAndFresh && tankFresh && level>=tankLimit && moisture<soilLimit;
                string reason=!realAndFresh?"Blocked: live ESP32 soil reading is missing or stale.":
                    !tankFresh?"Blocked: live ultrasonic tank reading is missing or stale.":
                    level<tankLimit?"Blocked: water tank level is below the safety threshold.":
                    moisture>=soilLimit?"No irrigation needed: soil moisture is above the threshold.":
                    "Conditions met for irrigation; physical control is not connected.";
                return Results.Ok(new{zoneCode,eligibleForIrrigation=eligible,reason,simulationOnly=true,
                    soilMoisturePct=moisture,soilThresholdPct=soilLimit,tankLevelPct=level,minimumTankPct=tankLimit});
            }
            catch(Exception ex){return Failure(logs,ex,"Evaluate automatic irrigation safety");}
        });

        api.MapPut("/mode/{zoneCode}",async Task<IResult>(string zoneCode,ModeInput input,HttpContext http,
            IAntiforgery csrf,IConfiguration cfg,ILoggerFactory logs,CancellationToken ct)=>
        {
            // Operators can change mode independently. Only Admin can submit thresholds.
            var settings = input.SoilThresholdPct.HasValue || input.MinimumTankPct.HasValue;
            if(settings && !http.User.IsInRole("Admin"))return Results.Forbid();
            if(!await ValidCsrf(http,csrf))return BadCsrf();
            if((input.Mode is null && !settings) || input.Mode is not (null or "AUTO" or "MANUAL" or "SCHEDULED") ||
                input.SoilThresholdPct is <0 or >100 || input.MinimumTankPct is <0 or >100)
                return Results.BadRequest(new{message="Invalid irrigation mode or thresholds."});
            var actor=UserId(http);if(actor is null)return Results.Unauthorized();
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                const string sql="""
                    INSERT INTO irrigation.zone_control_settings(zone_id,mode,soil_threshold_pct,minimum_tank_pct,updated_by)
                    SELECT z.id,COALESCE(@mode,'AUTO'),COALESCE(@soil,30),COALESCE(@tank,20),@user
                    FROM irrigation.zones z WHERE z.code=@code AND z.active=true
                    ON CONFLICT(zone_id) DO UPDATE SET mode=COALESCE(@mode,zone_control_settings.mode),
                    soil_threshold_pct=COALESCE(@soil,zone_control_settings.soil_threshold_pct),
                    minimum_tank_pct=COALESCE(@tank,zone_control_settings.minimum_tank_pct),
                    updated_by=EXCLUDED.updated_by,updated_at=now()
                    RETURNING mode
                    """;
                await using var cmd=new NpgsqlCommand(sql,conn);
                cmd.Parameters.AddWithValue("code",zoneCode);
                cmd.Parameters.Add("mode",NpgsqlDbType.Varchar).Value=(object?)input.Mode ?? DBNull.Value;
                cmd.Parameters.Add("soil",NpgsqlDbType.Numeric).Value=(object?)input.SoilThresholdPct ?? DBNull.Value;
                cmd.Parameters.Add("tank",NpgsqlDbType.Numeric).Value=(object?)input.MinimumTankPct ?? DBNull.Value;
                cmd.Parameters.AddWithValue("user",actor);
                var mode=await cmd.ExecuteScalarAsync(ct);
                return mode is null?Results.NotFound():Results.Ok(new{zoneCode,mode,configurationOnly=true});
            }
            catch(Exception ex){return Failure(logs,ex,"Set irrigation mode");}
        });

        api.MapGet("/schedules",async Task<IResult>(IConfiguration cfg,
            ILoggerFactory logs,CancellationToken ct)=>
        {
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                const string sql="""
                    SELECT s.id,z.code,s.label,to_char(s.local_time,'HH24:MI'),s.days_of_week,s.duration_minutes,s.enabled
                    FROM irrigation.irrigation_schedules s JOIN irrigation.zones z ON s.zone_id=z.id
                    ORDER BY z.name,s.local_time LIMIT 200
                    """;
                await using var cmd=new NpgsqlCommand(sql,conn);
                await using var r=await cmd.ExecuteReaderAsync(ct);
                var rows=new List<object>();
                while(await r.ReadAsync(ct))rows.Add(new{
                    id=r.GetGuid(0),zoneCode=r.GetString(1),label=r.GetString(2),localTime=r.GetString(3),
                    days=r.GetFieldValue<short[]>(4),durationMinutes=r.GetInt32(5),enabled=r.GetBoolean(6)
                });
                return Results.Ok(rows);
            }
            catch(Exception ex){return Failure(logs,ex,"List irrigation schedules");}
        });

        management.MapPost("/schedules",async Task<IResult>(ScheduleInput input,HttpContext http,
            IAntiforgery csrf,IConfiguration cfg,ILoggerFactory logs,CancellationToken ct)=>
        {
            if(!await ValidCsrf(http,csrf))return BadCsrf();
            if(string.IsNullOrWhiteSpace(input.ZoneCode)||input.ZoneCode.Length>60||
                string.IsNullOrWhiteSpace(input.Label)||input.Label.Length>150||input.DurationMinutes is <1 or >120||
                input.Days is null||input.Days.Length==0||input.Days.Length>7||input.Days.Any(d=>d<1||d>7)||
                !TimeOnly.TryParseExact(input.LocalTime,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                return Results.BadRequest(new{message="Enter valid zone, time, weekdays and 1–120 minute duration."});
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                const string sql="""
                    INSERT INTO irrigation.irrigation_schedules(zone_id,actuator_id,label,local_time,days_of_week,duration_minutes)
                    SELECT z.id,a.id,@label,@time,@days,@duration
                    FROM irrigation.zones z
                    JOIN LATERAL (SELECT id FROM irrigation.actuators a WHERE a.zone_id=z.id AND a.active=true
                       AND a.actuator_type IN ('IRRIGATION_PUMP','IRRIGATION_VALVE') ORDER BY a.created_at LIMIT 1) a ON true
                    WHERE z.code=@zoneCode AND z.active=true RETURNING id
                    """;
                await using var cmd=new NpgsqlCommand(sql,conn);
                cmd.Parameters.AddWithValue("zoneCode",input.ZoneCode.Trim());
                cmd.Parameters.AddWithValue("label",input.Label.Trim());
                cmd.Parameters.Add("time",NpgsqlDbType.Time).Value=time;
                cmd.Parameters.Add("days",NpgsqlDbType.Array|NpgsqlDbType.Smallint).Value=input.Days.Distinct().Order().Select(n=>(short)n).ToArray();
                cmd.Parameters.AddWithValue("duration",input.DurationMinutes);
                var id=await cmd.ExecuteScalarAsync(ct);
                return id is null?Results.BadRequest(new{message="Zone has no active irrigation actuator."}):
                    Results.Created($"/api/irrigation/workflow/schedules/{id}",new{id,configurationOnly=true});
            }
            catch(Exception ex){return Failure(logs,ex,"Create schedule");}
        });

        management.MapDelete("/schedules/{id:guid}",async Task<IResult>(Guid id,HttpContext http,
            IAntiforgery csrf,IConfiguration cfg,ILoggerFactory logs,CancellationToken ct)=>
        {
            if(!await ValidCsrf(http,csrf))return BadCsrf();
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                // Disable rather than deleting schedule history.
                await using var cmd=new NpgsqlCommand("UPDATE irrigation.irrigation_schedules SET enabled=false WHERE id=@id",conn);
                cmd.Parameters.AddWithValue("id",id);
                return await cmd.ExecuteNonQueryAsync(ct)==0?Results.NotFound():Results.Ok(new{id,enabled=false});
            }
            catch(Exception ex){return Failure(logs,ex,"Disable irrigation schedule");}
        });

        api.MapPost("/manual-preview",async Task<IResult>(ManualPreviewInput input,HttpContext http,
            IAntiforgery csrf,IConfiguration cfg,ILoggerFactory logs,CancellationToken ct)=>
        {
            if(!await ValidCsrf(http,csrf))return BadCsrf();
            if(string.IsNullOrWhiteSpace(input.ZoneCode)||input.Action is not ("ON" or "OFF"))
                return Results.BadRequest(new{message="Select a valid action and zone."});
            string? user=UserId(http);if(user is null)return Results.Unauthorized();
            try
            {
                await using var conn=await OpenAsync(cfg,ct);
                const string sql="""
                    SELECT z.id,COALESCE(c.mode,'AUTO'),COALESCE(c.minimum_tank_pct,20),
                    (SELECT r.level_pct FROM irrigation.water_tanks t JOIN LATERAL
                        (SELECT level_pct,received_at FROM irrigation.tank_readings tr WHERE tr.tank_id=t.id
                         ORDER BY received_at DESC LIMIT 1) r ON true WHERE t.zone_id=z.id AND t.active=true
                         AND r.received_at > now() - interval '10 minutes' LIMIT 1)
                    FROM irrigation.zones z LEFT JOIN irrigation.zone_control_settings c ON c.zone_id=z.id
                    WHERE z.code=@code AND z.active=true
                    """;
                Guid zoneId;string mode;decimal min;decimal? level;
                await using(var cmd=new NpgsqlCommand(sql,conn))
                {
                    cmd.Parameters.AddWithValue("code",input.ZoneCode.Trim());
                    await using var r=await cmd.ExecuteReaderAsync(ct);
                    if(!await r.ReadAsync(ct))return Results.NotFound();
                    zoneId=r.GetGuid(0);mode=r.GetString(1);min=r.GetDecimal(2);level=r.IsDBNull(3)?null:r.GetDecimal(3);
                }
                string verdict=mode!="MANUAL"?"Blocked: select MANUAL mode first.":
                    input.Action=="ON"&&(level is null||level<min)?
                        "Blocked: fresh, sufficient tank telemetry is required before a live start.":
                        "Preview recorded. No command was sent to any device.";
                await using(var cmd=new NpgsqlCommand("INSERT INTO irrigation.manual_previews(zone_id,action,requested_by,safety_message) VALUES(@id,@action,@user,@message)",conn))
                {
                    cmd.Parameters.AddWithValue("id",zoneId);
                    cmd.Parameters.AddWithValue("action",input.Action);
                    cmd.Parameters.AddWithValue("user",user);
                    cmd.Parameters.AddWithValue("message",verdict);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                return Results.Ok(new{action=input.Action,mode,tankLevelPct=level,message=verdict,simulationOnly=true});
            }
            catch(Exception ex){return Failure(logs,ex,"Manual control preview");}
        });

        return app;
    }

    private static string? UserId(HttpContext http)=>http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static async Task<bool> ValidCsrf(HttpContext http,IAntiforgery protection)
    {
        try{await protection.ValidateRequestAsync(http);return true;}
        catch(AntiforgeryValidationException){return false;}
    }
    private static IResult BadCsrf()=>Results.BadRequest(new{message="Missing or expired CSRF token."});
    private static async Task<NpgsqlConnection> OpenAsync(IConfiguration cfg,CancellationToken ct)
    {
        string cs=cfg.GetConnectionString("IrrigationDatabase")??cfg.GetConnectionString("CampusDatabase")??
            throw new InvalidOperationException("Neon connection string is not configured.");
        var conn=new NpgsqlConnection(cs);
        try{await conn.OpenAsync(ct);return conn;}catch{await conn.DisposeAsync();throw;}
    }
    private static IResult Failure(ILoggerFactory logs,Exception ex,string action)
    {
        logs.CreateLogger("IrrigationWorkflow").LogError(ex,"{Action} failed",action);
        return Results.Problem("Irrigation workflow is temporarily unavailable.",statusCode:503);
    }
}
