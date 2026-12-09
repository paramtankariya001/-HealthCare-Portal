using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using HealthCare_Portal.Repositories;
using System.ComponentModel.DataAnnotations;
using HealthCare_Portal.Filters;
using HealthCare_Portal.Helpers;
using HealthCare_Portal.Models;
using HealthCare_Portal.Services.Interfaces;
using HealthCare_Portal.ViewModels;

namespace HealthCare_Portal.Controllers;

[AuthorizeRole("Doctor")]
public class DoctorController(
    SessionHelper session,
    IDoctorService doctors,
    IAppointmentService appointments,
    IPatientService patients,
    IMedicalService medical,
    INotificationService notifications,
    AdminRepository schedules) : Controller
{
    public async Task<IActionResult> Dashboard(CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var docResult = await doctors.GetByIdAsync(doctorId.Value, cancellationToken);
        var apptsResult = await appointments.GetByDoctorAsync(doctorId.Value, cancellationToken);
        var statsResult = await doctors.GetDashboardStatsAsync(doctorId.Value, cancellationToken);

        var tests = await medical.GetMedicalTestsByDoctorAsync(doctorId.Value, cancellationToken);
        ViewData["LatestTest"] = tests.Data?.MaxBy(t => t.UpdatedAt ?? t.RequestedAt);
        ViewData["Doctor"] = docResult.Data;
        ViewData["Appointments"] = apptsResult.Data ?? Array.Empty<Appointment>();
        ViewData["Stats"] = statsResult.Data ?? new Dictionary<string, int>();

        return View();
    }

    public async Task<IActionResult> Profile(CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var docResult = await doctors.GetByIdAsync(doctorId.Value, cancellationToken);
        return docResult.Success ? View(docResult.Data) : NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> Schedule(DateTime? date, CancellationToken cancellationToken)
    {
        if (session.GetDoctorId() is not int doctorId) return RedirectToAction("AccessDenied", "Account");
        var selectedDate = date?.Date ?? DateTime.Today;
        var slots = await appointments.GetAvailableSlotsAsync(doctorId, selectedDate, cancellationToken);
        var booked = await appointments.GetByDoctorAsync(doctorId, cancellationToken);
        if (!slots.Success || !booked.Success) return StatusCode(503);
        ViewData["Date"] = selectedDate;
        ViewData["Slots"] = slots.Data;
        ViewData["Booked"] = booked.Data!.Where(a => a.AppointmentDate.Date == selectedDate &&
            a.AppointmentStatus is not ("Cancelled" or "No Show")).OrderBy(a => a.StartTime).ToList();
        try { return View(await schedules.GetDoctorScheduleAsync(doctorId)); }
        catch (SqlException) { return StatusCode(503); }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSchedule([Bind("Id,DayOfWeek,StartTime,EndTime,BreakStartTime,BreakEndTime,SlotDurationMinutes,IsActive")] AdminRecordForm form)
    {
        if (session.GetDoctorId() is not int doctorId) return RedirectToAction("AccessDenied", "Account");
        form.DoctorId = doctorId;
        form.Module = "Schedules";
        var errors = form.Validate(new ValidationContext(form)).Select(error => error.ErrorMessage).ToList();
        if (!ModelState.IsValid || form.Id < 0 || errors.Count > 0)
        {
            TempData["ErrorMessage"] = errors.Count > 0 ? string.Join(" ", errors) : "Enter valid schedule values.";
            return RedirectToAction(nameof(Schedule));
        }

        try
        {
            await schedules.SaveDoctorScheduleAsync(doctorId, form);
            TempData["SuccessMessage"] = "Schedule saved.";
        }
        catch (InvalidOperationException ex) { TempData["ErrorMessage"] = ex.Message; }
        catch (SqlException) { TempData["ErrorMessage"] = "The schedule could not be saved. Please try again."; }
        return RedirectToAction(nameof(Schedule));
    }

    public async Task<IActionResult> Appointments(string? period, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var appts = (await appointments.GetByDoctorAsync(doctorId.Value, cancellationToken)).Data ?? Array.Empty<Appointment>();
        appts = period switch
        {
            "today" => appts.Where(a => a.AppointmentDate.Date == DateTime.Today).ToList(),
            "upcoming" => appts.Where(a => a.AppointmentDate.Date.Add(a.EndTime) > DateTime.Now &&
                a.AppointmentStatus is not ("Cancelled" or "Completed" or "No Show"))
                .OrderBy(a => a.AppointmentDate).ThenBy(a => a.StartTime).ToList(),
            _ => appts
        };
        ViewData["Appointments"] = appts;
        return View(appts);
    }

    public async Task<IActionResult> AppointmentDetails(long id, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var result = await appointments.GetByIdAsync(id, cancellationToken);
        if (!result.Success || result.Data == null || result.Data.DoctorId != doctorId.Value)
            return NotFound();

        var consultationResult = await medical.GetConsultationByAppointmentAsync(id, doctorId.Value, cancellationToken);
        ViewData["Consultation"] = consultationResult.Data;

        return View(result.Data);
    }

    [HttpGet]
    public async Task<IActionResult> Consultation(long? appointmentId, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var model = new ConsultationViewModel();
        if (appointmentId.HasValue)
        {
            var apptResult = await appointments.GetByIdAsync(appointmentId.Value, cancellationToken);
            if (!apptResult.Success || apptResult.Data == null || apptResult.Data.DoctorId != doctorId.Value)
                return NotFound();

            var appt = apptResult.Data;
            model.AppointmentId = appt.AppointmentId;

            // Check if consultation already exists
            var existing = await medical.GetConsultationByAppointmentAsync(appt.AppointmentId, doctorId.Value, cancellationToken);
            if (existing.Success && existing.Data != null)
            {
                var c = existing.Data;
                model.Symptoms = c.Symptoms;
                model.BloodPressure = c.BloodPressure;
                model.Temperature = c.Temperature;
                model.Weight = c.Weight;
                model.Pulse = c.PulseRate;
                model.Diagnosis = c.Diagnosis;
                model.Notes = c.DoctorNotes;
                model.FollowUpDate = c.FollowUpDate;
                ViewData["IsExisting"] = true;
            }

            ViewData["Appointment"] = appt;

            // Load past consultations for this patient
            var history = await medical.GetConsultationsByPatientAsync(appt.PatientId, doctorId.Value, cancellationToken);
            ViewData["PastConsultations"] = history.Data ?? Array.Empty<Consultation>();
        }

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Consultation(ConsultationViewModel model, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var appointment = await appointments.GetByIdAsync(model.AppointmentId, cancellationToken);
        if (!appointment.Success || appointment.Data?.DoctorId != doctorId.Value) return NotFound();

        if (!ModelState.IsValid)
        {
            ViewData["Appointment"] = appointment.Data;
            return View(model);
        }

        var result = await medical.SaveConsultationAsync(doctorId.Value, model, cancellationToken);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.Message;
            var apptResult = await appointments.GetByIdAsync(model.AppointmentId, cancellationToken);
            ViewData["Appointment"] = apptResult.Data;
            return View(model);
        }

        TempData["SuccessMessage"] = "Consultation notes saved successfully!";
        return RedirectToAction(nameof(AppointmentDetails), new { id = model.AppointmentId });
    }

    [HttpGet]
    public async Task<IActionResult> CreatePrescription(long? appointmentId, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var model = new PrescriptionViewModel();
        if (appointmentId.HasValue)
        {
            var apptResult = await appointments.GetByIdAsync(appointmentId.Value, cancellationToken);
            if (!apptResult.Success || apptResult.Data == null || apptResult.Data.DoctorId != doctorId.Value)
                return NotFound();

            model.AppointmentId = appointmentId.Value;
            ViewData["Appointment"] = apptResult.Data;

            // Auto-populate diagnosis from consultation if recorded
            var consultation = await medical.GetConsultationByAppointmentAsync(appointmentId.Value, doctorId.Value, cancellationToken);
            if (consultation.Success && consultation.Data != null)
            {
                model.Diagnosis = consultation.Data.Diagnosis;
                model.FollowUpDate = consultation.Data.FollowUpDate;
            }
        }

        if (model.PrescriptionItems.Count == 0)
        {
            model.PrescriptionItems.Add(new PrescriptionItemViewModel());
        }

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePrescription(PrescriptionViewModel model, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var appointment = await appointments.GetByIdAsync(model.AppointmentId, cancellationToken);
        if (!appointment.Success || appointment.Data?.DoctorId != doctorId.Value) return NotFound();

        if (!ModelState.IsValid)
        {
            ViewData["Appointment"] = appointment.Data;
            return View(model);
        }

        var result = await medical.CreatePrescriptionAsync(doctorId.Value, model, cancellationToken);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.Message;
            var apptResult = await appointments.GetByIdAsync(model.AppointmentId, cancellationToken);
            ViewData["Appointment"] = apptResult.Data;
            return View(model);
        }

        TempData["SuccessMessage"] = "Prescription created and saved successfully!";
        return RedirectToAction(nameof(PrescriptionHistory));
    }

    public IActionResult Prescription() => RedirectToAction(nameof(CreatePrescription));

    public async Task<IActionResult> PrescriptionHistory(int? patientId, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        IReadOnlyList<Prescription> list;
        if (patientId.HasValue)
        {
            var res = await medical.GetPrescriptionsByPatientAsync(patientId.Value, doctorId.Value, cancellationToken);
            list = res.Data ?? Array.Empty<Prescription>();
        }
        else
        {
            var res = await medical.GetPrescriptionsByDoctorAsync(doctorId.Value, cancellationToken);
            list = res.Data ?? Array.Empty<Prescription>();
        }

        ViewData["Prescriptions"] = list;
        return View(list);
    }

    [HttpGet]
    public async Task<IActionResult> MedicalTests(long? appointmentId, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        if (appointmentId.HasValue)
        {
            var apptResult = await appointments.GetByIdAsync(appointmentId.Value, cancellationToken);
            if (apptResult.Success && apptResult.Data != null && apptResult.Data.DoctorId == doctorId.Value)
            {
                ViewData["Appointment"] = apptResult.Data;
            }
        }

        var testsResult = await medical.GetMedicalTestsByDoctorAsync(doctorId.Value, cancellationToken);
        var tests = testsResult.Data ?? Array.Empty<MedicalTest>();
        if (!testsResult.Success) return StatusCode(503);
        var doctor = (await doctors.GetByIdAsync(doctorId.Value, cancellationToken)).Data;
        ViewData["OrderingDoctor"] = doctor == null ? null : $"Dr. {doctor.FirstName} {doctor.LastName}";
        ViewData["MedicalTests"] = tests;

        return View(tests);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestMedicalTest(Guid requestId, long appointmentId, string testName, string priority, string? instructions, DateTime testDate, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var result = await medical.RequestMedicalTestAsync(doctorId.Value, requestId, appointmentId, testName, priority, instructions, testDate, cancellationToken);
        if (!result.Success)
            TempData["ErrorMessage"] = result.Message;
        else
            TempData["SuccessMessage"] = "Medical test request submitted successfully!";

        return RedirectToAction(nameof(MedicalTests), new { appointmentId });
    }

    public async Task<IActionResult> TestDetails(long id, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var result = await medical.GetMedicalTestByIdAsync(id, doctorId.Value, cancellationToken);
        if (!result.Success || result.Data == null)
            return NotFound();

        ViewData["CanManage"] = result.Data.DoctorId == doctorId.Value;
        return View(result.Data);
    }

    public async Task<IActionResult> DownloadTestReport(long id, CancellationToken cancellationToken)
    {
        if (session.GetDoctorId() is not int doctorId) return NotFound();
        var result = await medical.GetMedicalTestByIdAsync(id, doctorId, cancellationToken);
        return result.Success ? TestReportFiles.Download(result.Data?.Report?.ReportFilePath) : NotFound();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateTestStatus(long id, string status,
        [FromServices] HealthCare_Portal.Repositories.Interfaces.IMedicalRepository repository, CancellationToken ct)
    {
        if (session.GetDoctorId() is not int doctorId) return NotFound();
        var test = await medical.GetMedicalTestByIdAsync(id, doctorId, ct);
        if (test.Data?.DoctorId != doctorId) return NotFound();
        try
        {
            if (!await repository.UpdateMedicalTestStatusAsync(id, doctorId, status ?? "", ct))
                TempData["ErrorMessage"] = "The test no longer allows that status change.";
            else TempData["SuccessMessage"] = "Test status updated.";
        }
        catch (SqlException) { TempData["ErrorMessage"] = "Could not update the test."; }
        return RedirectToAction(nameof(TestDetails), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(TestReportFiles.MaxBytes + 65536)]
    public async Task<IActionResult> SaveTestResult(long id, long? version, string summary, IFormFile? attachment,
        [FromServices] HealthCare_Portal.Repositories.Interfaces.IMedicalRepository repository, CancellationToken ct)
    {
        if (session.GetDoctorId() is not int doctorId) return NotFound();
        var test = await medical.GetMedicalTestByIdAsync(id, doctorId, ct);
        if (test.Data?.DoctorId != doctorId) return NotFound();
        if (!ModelState.IsValid || version is null || version != (test.Data.UpdatedAt?.Ticks ?? 0) ||
            test.Data.TestStatus is not ("Processing" or "Completed" or "Report Available") ||
            string.IsNullOrWhiteSpace(summary) || summary.Length > 4000 ||
            (attachment != null && test.Data.Report?.ReportFilePath != null))
        {
            TempData["ErrorMessage"] = "Result not saved. Check the current status, result notes and attachment.";
            return RedirectToAction(nameof(TestDetails), new { id });
        }
        string? fileName = null;
        try
        {
            if (attachment != null) fileName = await TestReportFiles.SavePdfAsync(attachment, ct);
            if (await repository.SaveTestResultAsync(id, doctorId, version.Value, summary.Trim(), fileName, ct))
            {
                fileName = null;
                TempData["SuccessMessage"] = "Result saved.";
            }
            else TempData["ErrorMessage"] = "The record changed. Review it before saving again.";
        }
        catch (InvalidDataException ex) { TempData["ErrorMessage"] = ex.Message; }
        catch (IOException) { TempData["ErrorMessage"] = "Could not store the attachment."; }
        catch (SqlException) { TempData["ErrorMessage"] = "Could not save the result."; }
        finally { if (fileName != null) TestReportFiles.Discard(fileName); }
        return RedirectToAction(nameof(TestDetails), new { id });
    }

    public async Task<IActionResult> PatientDetails(int id, DateTime? from, DateTime? to, CancellationToken cancellationToken)
    {
        var doctorId = session.GetDoctorId();
        if (!doctorId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var consultations = await medical.GetConsultationsByPatientAsync(id, doctorId.Value, cancellationToken);
        if (!consultations.Success) return NotFound();
        var patientResult = await patients.GetByIdAsync(id, cancellationToken);
        if (!patientResult.Success || patientResult.Data == null)
            return NotFound();

        var prescriptions = await medical.GetPrescriptionsByPatientAsync(id, doctorId.Value, cancellationToken);
        var tests = await medical.GetMedicalTestsByPatientAsync(id, doctorId.Value, cancellationToken);

        ViewData["Patient"] = patientResult.Data;
        ViewData["From"] = from?.ToString("yyyy-MM-dd");
        ViewData["To"] = to?.ToString("yyyy-MM-dd");
        bool InRange(DateTime date) => (!from.HasValue || date.Date >= from.Value.Date) &&
            (!to.HasValue || date.Date <= to.Value.Date);
        ViewData["Consultations"] = consultations.Data!.Where(c => InRange(c.ConsultationDate))
            .OrderByDescending(c => c.ConsultationDate).ToList();
        if (!prescriptions.Success || !tests.Success) return StatusCode(503);
        ViewData["Prescriptions"] = prescriptions.Data!.Where(p => InRange(p.PrescriptionDate))
            .OrderByDescending(p => p.PrescriptionDate).ToList();
        ViewData["MedicalTests"] = tests.Data!.Where(t => InRange(t.TestDate))
            .OrderByDescending(t => t.TestDate).ToList();

        return View(patientResult.Data);
    }

    public async Task<IActionResult> MedicalHistory(string? search, CancellationToken cancellationToken)
    {
        if (session.GetDoctorId() is not int doctorId) return RedirectToAction("AccessDenied", "Account");
        var result = await appointments.GetByDoctorAsync(doctorId, cancellationToken);
        if (!result.Success) return StatusCode(503);
        ViewData["Search"] = search;
        return View(result.Data!.Where(a => a.AppointmentStatus is not ("Cancelled" or "No Show"))
            .GroupBy(a => a.PatientId).Select(group => group.OrderByDescending(a => a.AppointmentDate).First())
            .Where(a => string.IsNullOrWhiteSpace(search) ||
                a.PatientName?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true ||
                a.PatientCode?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true)
            .OrderByDescending(a => a.AppointmentDate).ToList());
    }

    public async Task<IActionResult> ConsultationDetails(long id, CancellationToken cancellationToken)
    {
        if (session.GetDoctorId() is not int doctorId) return RedirectToAction("AccessDenied", "Account");
        var appointment = await appointments.GetByIdAsync(id, cancellationToken);
        if (!appointment.Success || appointment.Data is null) return NotFound();
        var history = await medical.GetConsultationsByPatientAsync(appointment.Data.PatientId, doctorId, cancellationToken);
        var consultation = history.Data?.FirstOrDefault(c => c.AppointmentId == id);
        if (consultation is null) return NotFound();
        ViewData["Appointment"] = appointment.Data;
        return View(consultation);
    }

    public async Task<IActionResult> PrescriptionDetails(long id, CancellationToken cancellationToken)
    {
        if (session.GetDoctorId() is not int doctorId) return RedirectToAction("AccessDenied", "Account");
        var result = await medical.GetPrescriptionByIdAsync(id, doctorId, cancellationToken);
        return result.Data is null ? NotFound() : View(result.Data);
    }
    public async Task<IActionResult> Notifications(CancellationToken cancellationToken)
    {
        var userId = session.GetUserId();
        if (!userId.HasValue) return RedirectToAction("AccessDenied", "Account");

        var result = await notifications.GetUserNotificationsAsync(userId.Value, cancellationToken: cancellationToken);
        return View(result.Data ?? Array.Empty<Notification>());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkNotificationRead(long id, CancellationToken cancellationToken)
    {
        var userId = session.GetUserId();
        if (userId.HasValue)
            await notifications.MarkAsReadAsync(id, userId.Value, cancellationToken);

        return RedirectToAction(nameof(Notifications));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllNotificationsRead(CancellationToken cancellationToken)
    {
        var userId = session.GetUserId();
        if (userId.HasValue)
            await notifications.MarkAllAsReadAsync(userId.Value, cancellationToken);

        return RedirectToAction(nameof(Notifications));
    }
}
