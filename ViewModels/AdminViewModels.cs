using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace HealthCare_Portal.ViewModels;

public sealed class AdminModuleViewModel
{
    public string Module { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Search { get; set; }
    public string? Status { get; set; }
    public int? DoctorId { get; set; }
    public int? DepartmentId { get; set; }
    public DateTime? Date { get; set; }
    public IReadOnlyList<Dictionary<string, object?>> Rows { get; set; } = [];
    public IReadOnlyList<string> Columns { get; set; } = [];
    public List<SelectListItem> Doctors { get; set; } = [];
    public List<SelectListItem> Departments { get; set; } = [];
    public Dictionary<string, IReadOnlyList<Dictionary<string, object?>>> Related { get; set; } = [];
    public bool Details { get; set; }
    public bool CanCreate => Module is "Departments" or "Specializations" or "Schedules" or "Notifications";
    public bool CanEdit => Module is "Patients" or "Departments" or "Specializations" or "Schedules";
    public bool CanDelete => Module is "Departments" or "Specializations";
    public string? Error { get; set; }

    public static string Display(object? value) => value switch
    {
        null => "—",
        DateTime date => date.TimeOfDay == TimeSpan.Zero ? date.ToString("dd MMM yyyy") : date.ToString("dd MMM yyyy HH:mm"),
        TimeSpan time => time.ToString(@"hh\:mm"),
        bool active => active ? "Yes" : "No",
        decimal amount => amount.ToString("N2"),
        _ => Convert.ToString(value) ?? ""
    };
}

// Only these fields can be changed by the administrative forms. Clinical history is excluded.
public sealed class AdminRecordForm : IValidatableObject
{
    [BindNever, ValidateNever] public string Module { get; set; } = "";
    public int Id { get; set; }
    [StringLength(100)] public string? Name { get; set; }
    [StringLength(500)] public string? Description { get; set; }
    [StringLength(100)] public string? FirstName { get; set; }
    [StringLength(100)] public string? LastName { get; set; }
    [EmailAddress, StringLength(150)] public string? Email { get; set; }
    [Phone, StringLength(20)] public string? Phone { get; set; }
    public string? Gender { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string? BloodGroup { get; set; }
    [StringLength(500)] public string? Address { get; set; }
    public int DepartmentId { get; set; }
    public int DoctorId { get; set; }
    public int DayOfWeek { get; set; } = 1;
    public TimeSpan StartTime { get; set; } = TimeSpan.FromHours(9);
    public TimeSpan EndTime { get; set; } = TimeSpan.FromHours(17);
    public TimeSpan? BreakStartTime { get; set; }
    public TimeSpan? BreakEndTime { get; set; }
    public int SlotDurationMinutes { get; set; } = 30;
    public bool IsActive { get; set; } = true;
    public int UserId { get; set; }
    [StringLength(200)] public string? Title { get; set; }
    [StringLength(1000)] public string? Message { get; set; }
    public string NotificationType { get; set; } = "System";
    [BindNever] public List<SelectListItem> Departments { get; set; } = [];
    [BindNever] public List<SelectListItem> Doctors { get; set; } = [];
    [BindNever] public List<SelectListItem> Users { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Module is "Departments" or "Specializations" && string.IsNullOrWhiteSpace(Name))
            yield return new("Name is required.", [nameof(Name)]);
        if (Module == "Specializations" && DepartmentId <= 0)
            yield return new("Select a department.", [nameof(DepartmentId)]);
        if (Module == "Patients")
        {
            if (string.IsNullOrWhiteSpace(FirstName)) yield return new("First name is required.", [nameof(FirstName)]);
            if (string.IsNullOrWhiteSpace(Phone)) yield return new("Phone is required.", [nameof(Phone)]);
            if (Gender is not ("Male" or "Female" or "Other")) yield return new("Select a valid gender.", [nameof(Gender)]);
            if (DateOfBirth is null || DateOfBirth > DateTime.Today || DateOfBirth < new DateTime(1900, 1, 1))
                yield return new("Enter a valid date of birth.", [nameof(DateOfBirth)]);
            if (BloodGroup is not (null or "" or "A+" or "A-" or "B+" or "B-" or "AB+" or "AB-" or "O+" or "O-"))
                yield return new("Select a valid blood group.", [nameof(BloodGroup)]);
        }
        if (Module == "Schedules")
        {
            if (DoctorId <= 0 || DayOfWeek is < 1 or > 7) yield return new("Select a doctor and working day.");
            if (StartTime < TimeSpan.Zero || EndTime >= TimeSpan.FromDays(1) || EndTime <= StartTime || StartTime.Seconds != 0 || EndTime.Seconds != 0)
                yield return new("Working times must be within one day and end after they start.");
            if (SlotDurationMinutes is < 1 or > 480 || (EndTime - StartTime).TotalMinutes < SlotDurationMinutes
                || SlotDurationMinutes > 0 && (EndTime - StartTime).TotalMinutes % SlotDurationMinutes != 0)
                yield return new("Working hours must contain a whole number of slots (1–480 minutes each).");
            if (BreakStartTime.HasValue != BreakEndTime.HasValue || BreakStartTime.HasValue &&
                (BreakEndTime <= BreakStartTime || BreakStartTime < StartTime || BreakEndTime > EndTime
                || SlotDurationMinutes > 0 && ((BreakStartTime.Value - StartTime).TotalMinutes % SlotDurationMinutes != 0
                || (BreakEndTime!.Value - StartTime).TotalMinutes % SlotDurationMinutes != 0)))
                yield return new("Break times must be inside working hours and aligned to slot boundaries.");
        }
        if (Module == "Notifications")
        {
            if (UserId <= 0 || string.IsNullOrWhiteSpace(Title) || string.IsNullOrWhiteSpace(Message))
                yield return new("Recipient, title and message are required.");
            if (NotificationType is not ("Appointment" or "Prescription" or "Medical Test" or "Payment" or "System" or "Reminder"))
                yield return new("Select a valid notification type.");
        }
    }
}

public sealed class AdminDashboardViewModel
{
    public Dictionary<string, object?> Totals { get; set; } = [];
    public IReadOnlyList<Dictionary<string, object?>> Months { get; set; } = [];
    public IReadOnlyList<Dictionary<string, object?>> Departments { get; set; } = [];
    public IReadOnlyList<Dictionary<string, object?>> Statuses { get; set; } = [];
    public IReadOnlyList<Dictionary<string, object?>> Doctors { get; set; } = [];
    public string? Error { get; set; }
}
