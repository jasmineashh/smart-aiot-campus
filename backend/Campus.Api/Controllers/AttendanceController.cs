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