using Campus.Api.Data;
using Campus.Api.Dtos;
using Campus.Api.Models;
using Campus.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Campus.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AttendanceController : ControllerBase
{
    private const int PersonCooldownMinutes = 5;
    private const int UnknownCooldownMinutes = 1;

    private static readonly TimeZoneInfo CampusTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    private readonly CampusDbContext _db;

    public AttendanceController(CampusDbContext db)
    {
        _db = db;
    }

    // POST api/attendance/recognize
    // Called by the authenticated AI camera service.
    [RequireDeviceKey]
    [HttpPost("recognize")]
    public async Task<ActionResult<RecognitionResponseDto>> Recognize(
        RecognitionRequestDto dto)
    {
        if (dto.Result == RecognitionResult.Denied)
            return BadRequest(new
            {
                message = "Result must be Recognized, Unknown or Spoof. The API decides Denied."
            });

        var camera = await _db.Cameras.FindAsync(dto.CameraId);

        if (camera is null)
            return NotFound(new
            {
                message = $"Camera {dto.CameraId} not found."
            });

        if (!camera.IsActive)
            return BadRequest(new
            {
                message = $"Camera '{camera.Name}' is not active."
            });

        var timestamp = ToUtc(dto.Timestamp) ?? DateTime.UtcNow;

        // 1. Find the recognized person.
        Person? person = null;

        if (dto.Result == RecognitionResult.Recognized)
        {
            if (dto.PersonId is null)
                return BadRequest(new
                {
                    message = "PersonId is required when Result is Recognized."
                });

            person = await _db.Persons.FindAsync(
                dto.PersonId.Value);

            if (person is null)
                return NotFound(new
                {
                    message = $"Person {dto.PersonId} not found."
                });
        }

        // 2. Ignore duplicate recognition events.
        var recent = await FindRecentLog(
            person, camera.Id, dto.Result, timestamp);

        if (recent is not null)
        {
            return Ok(new RecognitionResponseDto
            {
                AttendanceLogId = recent.Id,
                Result = recent.Result,
                Allowed = recent.Result ==
                    RecognitionResult.Recognized,
                Duplicate = true,
                PersonId = person?.Id,
                PersonName = person?.FullName
            });
        }

        // 3. Determine recognition and access result.
        var result = dto.Result;
        AlertType? alertType = null;
        string? alertMessage = null;

        if (result == RecognitionResult.Spoof)
        {
            alertType = AlertType.SpoofAttempt;
            alertMessage =
                $"Spoof attempt (photo or screen) detected at {camera.Name}.";
        }
        else if (result == RecognitionResult.Unknown)
        {
            alertType = AlertType.UnknownFace;
            alertMessage =
                $"Unknown person detected at {camera.Name}.";
        }
        else
        {
            var denied = await CheckAccess(
                person!, camera, timestamp);

            if (denied is not null)
            {
                result = RecognitionResult.Denied;
                alertType = denied.Value.Type;
                alertMessage = denied.Value.Message;
            }
        }

        // 4. Save attendance and associated alert.
        var log = new AttendanceLog
        {
            PersonId = person?.Id,
            CameraId = camera.Id,
            Timestamp = timestamp,
            Confidence = dto.Confidence,
            Result = result
        };

        _db.AttendanceLogs.Add(log);

        if (alertType is not null)
        {
            _db.Alerts.Add(new Alert
            {
                Type = alertType.Value,
                Message = alertMessage!,
                AttendanceLog = log
            });
        }

        await _db.SaveChangesAsync();

        return Ok(new RecognitionResponseDto
        {
            AttendanceLogId = log.Id,
            Result = result,
            Allowed = result ==
                RecognitionResult.Recognized,
            Duplicate = false,
            PersonId = person?.Id,
            PersonName = person?.FullName,
            Alert = alertMessage
        });
    }

    // GET api/attendance
    // Attendance history is restricted to administrators.
    [Authorize(Roles = "Admin")]
    [HttpGet]
    public async Task<ActionResult<List<AttendanceLogDto>>> GetLogs(
        [FromQuery] DateOnly? date,
        [FromQuery] int? cameraId,
        [FromQuery] int? personId,
        [FromQuery] RecognitionResult? result)
    {
        var query = _db.AttendanceLogs
            .AsNoTracking()
            .AsQueryable();

        if (date is not null)
        {
            var startUtc = TimeZoneInfo.ConvertTimeToUtc(
                date.Value.ToDateTime(TimeOnly.MinValue),
                CampusTimeZone);

            var endUtc = TimeZoneInfo.ConvertTimeToUtc(
                date.Value.AddDays(1).ToDateTime(TimeOnly.MinValue),
                CampusTimeZone);

            query = query.Where(a =>
                a.Timestamp >= startUtc &&
                a.Timestamp < endUtc);
        }

        if (cameraId is not null)
            query = query.Where(a =>
                a.CameraId == cameraId);

        if (personId is not null)
            query = query.Where(a =>
                a.PersonId == personId);

        if (result is not null)
            query = query.Where(a =>
                a.Result == result);

        var logs = await query
            .OrderByDescending(a => a.Timestamp)
            .Take(200)
            .Select(a => new AttendanceLogDto
            {
                Id = a.Id,
                Timestamp = a.Timestamp,
                PersonId = a.PersonId,
                PersonName = a.Person != null
                    ? a.Person.FullName
                    : null,
                PersonType = a.Person != null
                    ? (PersonType?)a.Person.Type
                    : null,
                CameraId = a.CameraId,
                CameraName = a.Camera.Name,
                Location = a.Camera.Location,
                Confidence = a.Confidence,
                Result = a.Result
            })
            .ToListAsync();

        return Ok(logs);
    }

    // GET api/attendance/me?days=30
    // Any signed-in user sees ONLY their own records. The person is found
    // from the login session (UniversityId); no person id is accepted, so
    // nobody can read someone else's attendance.
    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<MyAttendanceDto>> GetMine(
        [FromQuery] int days = 30)
    {
        days = Math.Clamp(days, 1, 180);

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var universityId = await _db.Users
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => u.UniversityId)
            .SingleOrDefaultAsync();

        if (string.IsNullOrWhiteSpace(universityId))
            return Unauthorized();

        var person = await _db.Persons
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.UniversityId == universityId);

        if (person is null)
            return Ok(new MyAttendanceDto { Linked = false, Days = days });

        var todayLocal = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, CampusTimeZone));
        var firstDay = todayLocal.AddDays(-(days - 1));
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(
            firstDay.ToDateTime(TimeOnly.MinValue), CampusTimeZone);

        var logs = await _db.AttendanceLogs
            .AsNoTracking()
            .Where(a => a.PersonId == person.Id && a.Timestamp >= startUtc)
            .OrderByDescending(a => a.Timestamp)
            .Select(a => new
            {
                a.Timestamp,
                a.Result,
                CameraName = a.Camera.Name,
                a.Camera.Location
            })
            .ToListAsync();

        DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(utc, DateTimeKind.Utc), CampusTimeZone));

        var byDay = logs
            .GroupBy(l => LocalDay(l.Timestamp))
            .ToDictionary(g => g.Key, g => g.ToList());

        var calendar = new List<MyAttendanceDayDto>();
        int studyDays = 0, daysPresent = 0;

        for (var d = firstDay; d <= todayLocal; d = d.AddDays(1))
        {
            // AASTMT week: Sunday–Thursday. Friday and Saturday are the weekend.
            bool weekend = d.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday;
            byDay.TryGetValue(d, out var dayLogs);
            var allowed = dayLogs?
                .Where(l => l.Result == RecognitionResult.Recognized)
                .ToList() ?? new();

            bool present = allowed.Count > 0;
            if (!weekend) studyDays++;
            if (present) daysPresent++;

            calendar.Add(new MyAttendanceDayDto
            {
                Date = d,
                Weekend = weekend,
                Present = present,
                FirstIn = present ? allowed.Min(l => l.Timestamp) : null,
                LastSeen = present ? allowed.Max(l => l.Timestamp) : null,
                Entries = allowed.Count,
                Denied = dayLogs?.Count(l => l.Result == RecognitionResult.Denied) ?? 0
            });
        }

        // Days present on study days only, so weekend visits don't push it over 100%.
        int presentOnStudyDays = calendar.Count(c => c.Present && !c.Weekend);

        return Ok(new MyAttendanceDto
        {
            Linked = true,
            FullName = person.FullName,
            UniversityId = person.UniversityId,
            Department = person.Department,
            PersonType = person.Type,
            Days = days,
            StudyDays = studyDays,
            DaysPresent = daysPresent,
            AttendanceRate = studyDays == 0
                ? 0
                : Math.Round(100.0 * presentOnStudyDays / studyDays, 1),
            Entries = logs.Count(l => l.Result == RecognitionResult.Recognized),
            Denied = logs.Count(l => l.Result == RecognitionResult.Denied),
            LastSeen = logs
                .Where(l => l.Result == RecognitionResult.Recognized)
                .Select(l => (DateTime?)l.Timestamp)
                .FirstOrDefault(),
            Calendar = calendar,
            Recent = logs.Take(50).Select(l => new MyAttendanceEventDto
            {
                Timestamp = l.Timestamp,
                CameraName = l.CameraName,
                Location = l.Location,
                Result = l.Result
            }).ToList()
        });
    }

    // GET api/attendance/report?from=2026-11-01&to=2026-11-30
    // Admin dashboard reports: totals, entries per hour, busiest
    // cameras, daily trend and attendance per department.
    [Authorize(Roles = "Admin")]
    [HttpGet("report")]
    public async Task<ActionResult<AttendanceReportDto>> Report(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to)
    {
        if (!TryRange(from, to, out var first, out var last, out var error))
            return BadRequest(new { message = error });

        var (startUtc, endUtc) = UtcBounds(first, last);

        var logs = await _db.AttendanceLogs
            .AsNoTracking()
            .Where(a => a.Timestamp >= startUtc && a.Timestamp < endUtc)
            .Select(a => new
            {
                a.Timestamp,
                a.Result,
                a.PersonId,
                a.CameraId,
                CameraName = a.Camera.Name,
                a.Camera.Location
            })
            .ToListAsync();

        var local = logs.Select(l => new
        {
            l.Result, l.PersonId, l.CameraId, l.CameraName, l.Location,
            Time = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(l.Timestamp, DateTimeKind.Utc), CampusTimeZone)
        }).ToList();

        var recognized = local.Where(l => l.Result == RecognitionResult.Recognized).ToList();

        // Entries per hour of day (allowed check-ins only).
        var byHour = new int[24];
        foreach (var l in recognized) byHour[l.Time.Hour]++;

        // Daily trend.
        var byDay = new List<ReportDayDto>();
        for (var d = first; d <= last; d = d.AddDays(1))
        {
            var day = local.Where(l => DateOnly.FromDateTime(l.Time) == d).ToList();
            byDay.Add(new ReportDayDto
            {
                Date = d,
                Weekend = d.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday,
                PeoplePresent = day
                    .Where(l => l.Result == RecognitionResult.Recognized && l.PersonId != null)
                    .Select(l => l.PersonId).Distinct().Count(),
                Refused = day.Count(l => l.Result == RecognitionResult.Denied)
            });
        }

        // Busiest cameras / locations.
        var byCamera = local
            .GroupBy(l => new { l.CameraId, l.CameraName, l.Location })
            .Select(g => new ReportCameraDto
            {
                CameraId = g.Key.CameraId,
                CameraName = g.Key.CameraName,
                Location = g.Key.Location,
                Entries = g.Count(l => l.Result == RecognitionResult.Recognized),
                Refused = g.Count(l => l.Result == RecognitionResult.Denied),
                Unknown = g.Count(l => l.Result == RecognitionResult.Unknown),
                Spoof = g.Count(l => l.Result == RecognitionResult.Spoof)
            })
            .OrderByDescending(c => c.Entries + c.Refused + c.Unknown + c.Spoof)
            .ToList();

        // Attendance per department: average share of study days
        // (Sunday–Thursday) each active student/staff member was on campus.
        var studyDays = byDay.Where(d => !d.Weekend).Select(d => d.Date).ToHashSet();

        var people = await _db.Persons
            .AsNoTracking()
            .Where(p => p.IsActive && p.Type != PersonType.Visitor)
            .Select(p => new { p.Id, p.Department })
            .ToListAsync();

        var presentDays = recognized
            .Where(l => l.PersonId != null && studyDays.Contains(DateOnly.FromDateTime(l.Time)))
            .GroupBy(l => l.PersonId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(l => DateOnly.FromDateTime(l.Time)).Distinct().Count());

        var byDepartment = people
            .GroupBy(p => string.IsNullOrWhiteSpace(p.Department) ? "No department" : p.Department!)
            .Select(g => new ReportDepartmentDto
            {
                Department = g.Key,
                People = g.Count(),
                AttendanceRate = studyDays.Count == 0
                    ? 0
                    : Math.Round(g.Average(p =>
                        100.0 * presentDays.GetValueOrDefault(p.Id) / studyDays.Count), 1)
            })
            .OrderByDescending(d => d.AttendanceRate)
            .ToList();

        return Ok(new AttendanceReportDto
        {
            From = first,
            To = last,
            StudyDays = studyDays.Count,
            Events = local.Count,
            Entries = recognized.Count,
            Refused = local.Count(l => l.Result == RecognitionResult.Denied),
            Unknown = local.Count(l => l.Result == RecognitionResult.Unknown),
            Spoof = local.Count(l => l.Result == RecognitionResult.Spoof),
            UniquePeople = recognized.Where(l => l.PersonId != null)
                .Select(l => l.PersonId).Distinct().Count(),
            ByHour = byHour,
            ByDay = byDay,
            ByCamera = byCamera,
            ByDepartment = byDepartment
        });
    }

    // GET api/attendance/export?from=2026-11-01&to=2026-11-30
    // Every event in the period as a CSV file (opens in Excel).
    [Authorize(Roles = "Admin")]
    [HttpGet("export")]
    public async Task<IActionResult> Export(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to)
    {
        if (!TryRange(from, to, out var first, out var last, out var error))
            return BadRequest(new { message = error });

        var (startUtc, endUtc) = UtcBounds(first, last);

        var rows = await _db.AttendanceLogs
            .AsNoTracking()
            .Where(a => a.Timestamp >= startUtc && a.Timestamp < endUtc)
            .OrderBy(a => a.Timestamp)
            .Select(a => new
            {
                a.Timestamp,
                PersonName = a.Person != null ? a.Person.FullName : null,
                UniversityId = a.Person != null ? a.Person.UniversityId : null,
                PersonType = a.Person != null ? (PersonType?)a.Person.Type : null,
                Department = a.Person != null ? a.Person.Department : null,
                CameraName = a.Camera.Name,
                a.Camera.Location,
                a.Result,
                a.Confidence
            })
            .ToListAsync();

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Time (Cairo),Person,University ID,Type,Department,Camera,Location,Result,Confidence");

        foreach (var r in rows)
        {
            var time = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(r.Timestamp, DateTimeKind.Utc), CampusTimeZone);

            sb.AppendLine(string.Join(",",
                Csv(time.ToString("yyyy-MM-dd HH:mm:ss")),
                Csv(r.PersonName ?? "Unknown"),
                Csv(r.UniversityId),
                Csv(r.PersonType?.ToString()),
                Csv(r.Department),
                Csv(r.CameraName),
                Csv(r.Location),
                Csv(r.Result == RecognitionResult.Recognized ? "Allowed"
                    : r.Result == RecognitionResult.Denied ? "Refused"
                    : r.Result.ToString()),
                Csv(Math.Round(r.Confidence * 100).ToString("0") + "%")));
        }

        // UTF-8 with BOM so Excel shows Arabic names correctly.
        var bytes = System.Text.Encoding.UTF8.GetPreamble()
            .Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString()))
            .ToArray();

        return File(bytes, "text/csv; charset=utf-8",
            $"attendance_{first:yyyy-MM-dd}_to_{last:yyyy-MM-dd}.csv");
    }

    private const int MaxReportDays = 92;

    private bool TryRange(DateOnly? from, DateOnly? to,
        out DateOnly first, out DateOnly last, out string? error)
    {
        var today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, CampusTimeZone));
        last = to ?? today;
        first = from ?? last.AddDays(-29);
        error = null;

        if (first > last)
            error = "'from' must be on or before 'to'.";
        else if (last.DayNumber - first.DayNumber + 1 > MaxReportDays)
            error = $"Choose at most {MaxReportDays} days.";

        return error is null;
    }

    private static (DateTime startUtc, DateTime endUtc) UtcBounds(DateOnly first, DateOnly last) => (
        TimeZoneInfo.ConvertTimeToUtc(first.ToDateTime(TimeOnly.MinValue), CampusTimeZone),
        TimeZoneInfo.ConvertTimeToUtc(last.AddDays(1).ToDateTime(TimeOnly.MinValue), CampusTimeZone));

    // Quote a CSV value, and stop Excel treating it as a formula.
    private static string Csv(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    // ---------- helpers ----------

    private async Task<AttendanceLog?> FindRecentLog(
        Person? person,
        int cameraId,
        RecognitionResult result,
        DateTime timestamp)
    {
        if (person is not null)
        {
            // Only events within ±PersonCooldownMinutes of this one count as duplicates,
            // so importing older (historical) events is not blocked by newer ones.
            var cutoff = timestamp.AddMinutes(
                -PersonCooldownMinutes);
            var upper = timestamp.AddMinutes(
                PersonCooldownMinutes);

            return await _db.AttendanceLogs
                .Where(a =>
                    a.PersonId == person.Id &&
                    a.CameraId == cameraId &&
                    a.Timestamp >= cutoff &&
                    a.Timestamp <= upper)
                .OrderByDescending(a => a.Timestamp)
                .FirstOrDefaultAsync();
        }
        else
        {
            // Only events within ±UnknownCooldownMinutes of this one count as duplicates,
            // so importing older (historical) events is not blocked by newer ones.
            var cutoff = timestamp.AddMinutes(
                -UnknownCooldownMinutes);
            var upper = timestamp.AddMinutes(
                UnknownCooldownMinutes);

            return await _db.AttendanceLogs
                .Where(a =>
                    a.PersonId == null &&
                    a.CameraId == cameraId &&
                    a.Result == result &&
                    a.Timestamp >= cutoff &&
                    a.Timestamp <= upper)
                .OrderByDescending(a => a.Timestamp)
                .FirstOrDefaultAsync();
        }
    }

    private async Task<(AlertType Type, string Message)?> CheckAccess(
        Person person,
        Camera camera,
        DateTime timestampUtc)
    {
        if (!person.IsActive)
            return (
                AlertType.AccessDenied,
                $"{person.FullName} is deactivated but was seen at {camera.Name}."
            );

        if (person.Type == PersonType.Visitor &&
            (person.VisitStart is null ||
             person.VisitEnd is null ||
             timestampUtc < person.VisitStart ||
             timestampUtc > person.VisitEnd))
        {
            return (
                AlertType.ExpiredVisitor,
                $"Visitor {person.FullName} is outside their allowed visit time at {camera.Name}."
            );
        }

        var rules = await _db.AccessRules
            .Where(r => r.CameraId == camera.Id)
            .ToListAsync();

        if (rules.Count == 0)
            return null;

        var localTime = TimeOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(
                timestampUtc, CampusTimeZone));

        var allowed = rules.Any(r =>
            r.AllowedType == person.Type &&
            localTime.IsBetween(
                r.StartTime, r.EndTime));

        if (allowed)
            return null;

        return (
            AlertType.AccessDenied,
            $"{person.FullName} ({person.Type}) is not allowed at {camera.Name} at {localTime:HH:mm}."
        );
    }

    private static DateTime? ToUtc(DateTime? value) =>
        value is null
            ? null
            : value.Value.Kind == DateTimeKind.Utc
                ? value
                : value.Value.ToUniversalTime();
}