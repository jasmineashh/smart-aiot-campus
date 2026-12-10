using System.ComponentModel.DataAnnotations;
using Campus.Api.Models;

namespace Campus.Api.Dtos;

// What the AI sends after checking a face
public class RecognitionRequestDto
{
    [Range(1, int.MaxValue)]
    public int CameraId { get; set; }

    public int? PersonId { get; set; }            // required when Result = Recognized

    [Range(0.0, 1.0)]
    public float Confidence { get; set; }

    public RecognitionResult Result { get; set; }  // Recognized, Unknown or Spoof

    public DateTime? Timestamp { get; set; }       // when the frame was captured (optional)
}

// What the API answers to the AI
public class RecognitionResponseDto
{
    public int? AttendanceLogId { get; set; }
    public RecognitionResult Result { get; set; }
    public bool Allowed { get; set; }
    public bool Duplicate { get; set; }
    public int? PersonId { get; set; }
    public string? PersonName { get; set; }
    public string? Alert { get; set; }
}

// One attendance record for the dashboard
public class AttendanceLogDto
{
    public int Id { get; set; }
    public DateTime Timestamp { get; set; }
    public int? PersonId { get; set; }
    public string? PersonName { get; set; }
    public PersonType? PersonType { get; set; }
    public int CameraId { get; set; }
    public string CameraName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public float Confidence { get; set; }
    public RecognitionResult Result { get; set; }
}

// "My attendance" page: one signed-in user's own records
public class MyAttendanceDto
{
    public bool Linked { get; set; }               // false = no biometric profile for this login
    public string? FullName { get; set; }
    public string? UniversityId { get; set; }
    public string? Department { get; set; }
    public PersonType? PersonType { get; set; }
    public int Days { get; set; }
    public int StudyDays { get; set; }             // Sunday–Thursday in the period
    public int DaysPresent { get; set; }
    public double AttendanceRate { get; set; }     // % of study days present
    public int Entries { get; set; }
    public int Denied { get; set; }
    public DateTime? LastSeen { get; set; }
    public List<MyAttendanceDayDto> Calendar { get; set; } = new();
    public List<MyAttendanceEventDto> Recent { get; set; } = new();
}

public class MyAttendanceDayDto
{
    public DateOnly Date { get; set; }
    public bool Weekend { get; set; }
    public bool Present { get; set; }
    public DateTime? FirstIn { get; set; }
    public DateTime? LastSeen { get; set; }
    public int Entries { get; set; }
    public int Denied { get; set; }
}

public class MyAttendanceEventDto
{
    public DateTime Timestamp { get; set; }
    public string CameraName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public RecognitionResult Result { get; set; }
}

// Admin "Reports" tab
public class AttendanceReportDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public int StudyDays { get; set; }
    public int Events { get; set; }
    public int Entries { get; set; }
    public int Refused { get; set; }
    public int Unknown { get; set; }
    public int Spoof { get; set; }
    public int UniquePeople { get; set; }
    public int[] ByHour { get; set; } = new int[24];
    public List<ReportDayDto> ByDay { get; set; } = new();
    public List<ReportCameraDto> ByCamera { get; set; } = new();
    public List<ReportDepartmentDto> ByDepartment { get; set; } = new();
}

public class ReportDayDto
{
    public DateOnly Date { get; set; }
    public bool Weekend { get; set; }
    public int PeoplePresent { get; set; }
    public int Refused { get; set; }
}

public class ReportCameraDto
{
    public int CameraId { get; set; }
    public string CameraName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public int Entries { get; set; }
    public int Refused { get; set; }
    public int Unknown { get; set; }
    public int Spoof { get; set; }
}

public class ReportDepartmentDto
{
    public string Department { get; set; } = string.Empty;
    public int People { get; set; }
    public double AttendanceRate { get; set; }   // average % of study days present
}
