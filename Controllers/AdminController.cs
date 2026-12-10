using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using HealthCare_Portal.Filters;
using HealthCare_Portal.Helpers;
using HealthCare_Portal.Models;
using HealthCare_Portal.Services.Interfaces;
using HealthCare_Portal.ViewModels;
using HealthCare_Portal.Repositories;
using Microsoft.Data.SqlClient;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HealthCare_Portal.Controllers;

[AuthorizeRole("Admin")]
public class AdminController(
    SessionHelper session,
    IDoctorService doctorService,
    IReceptionistService receptionistService,
    IReportService reports,
    INotificationService notifications,
    AdminRepository admin,
    ILogger<AdminController> logger) : Controller
{
    public IActionResult Index() => RedirectToAction(nameof(Dashboard));

    public async Task<IActionResult> Dashboard() => View(await admin.GetDashboardAsync());
    public IActionResult Profile() => RedirectToAction("Profile", "Account");
    public Task<IActionResult> Patients(string page = "Index", long? id = null, string? search = null, string? status = null) => ModulePage("Patients", page, id, search, status);

    [HttpGet]
    public async Task<IActionResult> Doctors(string page = "Index", string? search = null, int? departmentId = null, string? status = null, int? id = null)
    {
        if (page.Equals("Create", StringComparison.OrdinalIgnoreCase))
            return await CreateDoctor();

        if (page.Equals("Edit", StringComparison.OrdinalIgnoreCase) && id.HasValue)
            return await EditDoctor(id.Value);

        if (page.Equals("Details", StringComparison.OrdinalIgnoreCase) && id.HasValue)
            return await DoctorDetails(id.Value);

        var doctorsResult = await doctorService.GetAdminDoctorsAsync(search, departmentId, status);
        if (!doctorsResult.Success) TempData["ErrorMessage"] = doctorsResult.Message;
        var departments = await doctorService.GetDepartmentsAsync();

        var viewModel = new DoctorListViewModel
        {
            Doctors = doctorsResult.Data ?? Array.Empty<Doctor>(),
            Search = search,
            DepartmentId = departmentId,
            Status = status ?? "All",
            DepartmentList = departments.Select(d => new SelectListItem
            {
                Value = d.DepartmentId.ToString(),
                Text = d.DepartmentName,
                Selected = departmentId == d.DepartmentId
            }).ToList()
        };

        return View("Doctors/Index", viewModel);
    }

    [HttpGet("Admin/Doctors/Create")]
    public async Task<IActionResult> CreateDoctor()
    {
        var model = new DoctorFormViewModel();
        await PopulateDropdownsAsync(model);
        return View("Doctors/Create", model);
    }

    [HttpPost("Admin/Doctors/Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateDoctor(DoctorFormViewModel model, CancellationToken ct = default)
    {
        await ValidateDoctorAsync(model);
        if (!ModelState.IsValid)
        {
            await PopulateDropdownsAsync(model);
            return View("Doctors/Create", model);
        }

        var result = await doctorService.CreateDoctorAsync(model, ct);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            await PopulateDropdownsAsync(model);
            return View("Doctors/Create", model);
        }

        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Doctors));
    }

    [HttpGet("Admin/Doctors/Edit/{id:int}")]
    public async Task<IActionResult> EditDoctor(int id, CancellationToken ct = default)
    {
        var result = await doctorService.GetByIdAsync(id, ct);
        if (!result.Success || result.Data is null)
        {
            TempData["ErrorMessage"] = "Doctor not found.";
            return RedirectToAction(nameof(Doctors));
        }

        var doctor = result.Data;
        var model = new DoctorFormViewModel
        {
            DoctorId = doctor.DoctorId,
            DoctorCode = doctor.DoctorCode,
            FirstName = doctor.FirstName,
            LastName = doctor.LastName,
            Gender = doctor.Gender,
            DateOfBirth = doctor.DateOfBirth,
            Phone = doctor.Phone,
            Email = doctor.Email,
            Qualification = doctor.Qualification ?? "",
            DepartmentId = doctor.DepartmentId ?? 0,
            SpecializationId = doctor.SpecializationId,
            ExperienceYears = doctor.ExperienceYears,
            ConsultationFee = doctor.ConsultationFee,
            AboutDoctor = doctor.AboutDoctor,
            IsActive = doctor.IsActive
        };

        await PopulateDropdownsAsync(model, doctor.DepartmentId);
        return View("Doctors/Edit", model);
    }

    [HttpPost("Admin/Doctors/Edit/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditDoctor(int id, DoctorFormViewModel model, CancellationToken ct = default)
    {
        model.DoctorId = id;
        await ValidateDoctorAsync(model);
        if (!ModelState.IsValid)
        {
            await PopulateDropdownsAsync(model, model.DepartmentId);
            return View("Doctors/Edit", model);
        }

        var result = await doctorService.UpdateDoctorAsync(model, ct);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            await PopulateDropdownsAsync(model, model.DepartmentId);
            return View("Doctors/Edit", model);
        }

        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Doctors));
    }

    [HttpGet("Admin/Doctors/Details/{id:int}")]
    public async Task<IActionResult> DoctorDetails(int id, CancellationToken ct = default)
    {
        var result = await doctorService.GetByIdAsync(id, ct);
        if (!result.Success || result.Data is null)
        {
            TempData["ErrorMessage"] = "Doctor not found.";
            return RedirectToAction(nameof(Doctors));
        }

        return View("Doctors/Details", result.Data);
    }

    [HttpPost("Admin/Doctors/Deactivate/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateDoctor(int id, CancellationToken ct = default)
    {
        var result = await doctorService.DeactivateDoctorAsync(id, ct);
        if (result.Success)
            TempData["SuccessMessage"] = result.Message;
        else
            TempData["ErrorMessage"] = result.Message;

        return RedirectToAction(nameof(Doctors));
    }

    [HttpPost("Admin/Doctors/Activate/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ActivateDoctor(int id, CancellationToken ct = default)
    {
        var result = await doctorService.ActivateDoctorAsync(id, ct);
        if (result.Success)
            TempData["SuccessMessage"] = result.Message;
        else
            TempData["ErrorMessage"] = result.Message;

        return RedirectToAction(nameof(Doctors));
    }

    [HttpGet("Admin/Doctors/GetSpecializations")]
    public async Task<IActionResult> GetSpecializations(int? departmentId, CancellationToken ct = default)
    {
        var specializations = await doctorService.GetSpecializationsAsync(departmentId, ct);
        var items = specializations.Select(s => new { value = s.SpecializationId, text = s.SpecializationName });
        return Json(items);
    }

    private async Task PopulateDropdownsAsync(DoctorFormViewModel model, int? departmentId = null)
    {
        var departments = await doctorService.GetDepartmentsAsync();
        model.DepartmentList = departments.Select(d => new SelectListItem
        {
            Value = d.DepartmentId.ToString(),
            Text = d.DepartmentName,
            Selected = model.DepartmentId == d.DepartmentId
        }).ToList();

        var selectedDeptId = departmentId ?? (model.DepartmentId > 0 ? model.DepartmentId : (int?)null);
        var specializations = await doctorService.GetSpecializationsAsync(selectedDeptId);
        model.SpecializationList = specializations.Select(s => new SelectListItem
        {
            Value = s.SpecializationId.ToString(),
            Text = s.SpecializationName,
            Selected = model.SpecializationId == s.SpecializationId
        }).ToList();
    }

    [HttpGet]
    public async Task<IActionResult> Receptionists(string page = "Index", string? search = null, string? status = null, int? id = null, CancellationToken ct = default)
    {
        if (page.Equals("Create", StringComparison.OrdinalIgnoreCase))
            return await CreateReceptionist();
        if (page.Equals("Edit", StringComparison.OrdinalIgnoreCase) && id.HasValue) return await EditReceptionist(id.Value, ct);
        if (page.Equals("Details", StringComparison.OrdinalIgnoreCase) && id.HasValue) return await ReceptionistDetails(id.Value, ct);
        if (!page.Equals("Index", StringComparison.OrdinalIgnoreCase)) return NotFound();
        var result = await receptionistService.GetAllAsync(ct);
        if (!result.Success)
            TempData["ErrorMessage"] = result.Message;
        ViewData["Search"] = search;
        ViewData["Status"] = status;
        var records = result.Data ?? Array.Empty<Receptionist>();
        records = records.Where(r => (string.IsNullOrWhiteSpace(search) || $"{r.FirstName} {r.LastName} {r.EmployeeCode} {r.Email} {r.Username}".Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrWhiteSpace(status) || status == "All" || status == (r.IsActive ? "Active" : "Inactive"))).ToArray();
        return View("Receptionists/Index", records);
    }

    [HttpGet("Admin/Receptionists/Create")]
    public Task<IActionResult> CreateReceptionist() => Task.FromResult<IActionResult>(View("Receptionists/Create", new ReceptionistFormViewModel()));

    [HttpPost("Admin/Receptionists/Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateReceptionist(ReceptionistFormViewModel model, CancellationToken ct = default)
    {
        ValidateReceptionist(model);
        if (!ModelState.IsValid)
            return View("Receptionists/Create", model);

        var result = await receptionistService.CreateReceptionistAsync(model, ct);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            return View("Receptionists/Create", model);
        }

        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Receptionists));
    }

    [HttpGet("Admin/Receptionists/Edit/{id:int}")]
    public async Task<IActionResult> EditReceptionist(int id, CancellationToken ct = default)
    {
        var result = await receptionistService.GetByIdAsync(id, ct);
        if (!result.Success || result.Data is null)
        {
            TempData["ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Receptionists));
        }
        return View("Receptionists/Edit", ToReceptionistForm(result.Data));
    }

    [HttpPost("Admin/Receptionists/Edit/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditReceptionist(int id, ReceptionistFormViewModel model, CancellationToken ct = default)
    {
        model.ReceptionistId = id;
        ValidateReceptionist(model);
        if (!ModelState.IsValid)
            return View("Receptionists/Edit", model);
        var result = await receptionistService.UpdateReceptionistAsync(model, ct);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            return View("Receptionists/Edit", model);
        }
        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Receptionists));
    }

    [HttpGet("Admin/Receptionists/Details/{id:int}")]
    public async Task<IActionResult> ReceptionistDetails(int id, CancellationToken ct = default)
    {
        var result = await receptionistService.GetByIdAsync(id, ct);
        if (!result.Success || result.Data is null)
        {
            TempData["ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Receptionists));
        }
        return View("Receptionists/Details", result.Data);
    }

    [HttpPost("Admin/Receptionists/Deactivate/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateReceptionist(int id, CancellationToken ct = default)
    {
        var result = await receptionistService.DeactivateReceptionistAsync(id, ct);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Receptionists));
    }

    [HttpPost("Admin/Receptionists/Activate/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ActivateReceptionist(int id, CancellationToken ct = default)
    {
        var result = await receptionistService.ActivateReceptionistAsync(id, ct);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Receptionists));
    }

    private static ReceptionistFormViewModel ToReceptionistForm(Receptionist receptionist) => new()
    {
        ReceptionistId = receptionist.ReceptionistId,
        EmployeeCode = receptionist.EmployeeCode,
        FirstName = receptionist.FirstName,
        LastName = receptionist.LastName,
        Gender = receptionist.Gender,
        Phone = receptionist.Phone,
        Email = receptionist.Email,
        Username = receptionist.Username,
        JoiningDate = receptionist.JoiningDate,
        IsActive = receptionist.IsActive
    };
    public Task<IActionResult> Departments(string page = "Index", long? id = null, string? search = null, string? status = null) => ModulePage("Departments", page, id, search, status);
    public Task<IActionResult> Specializations(string page = "Index", long? id = null, string? search = null, string? status = null, int? departmentId = null) => ModulePage("Specializations", page, id, search, status, departmentId: departmentId);
    public Task<IActionResult> Schedules(string page = "Index", long? id = null, string? search = null, string? status = null, int? doctorId = null) => ModulePage("Schedules", page, id, search, status, doctorId);
    public Task<IActionResult> Appointments(string page = "Index", long? id = null, string? search = null, string? status = null, int? doctorId = null, int? departmentId = null, DateTime? date = null) => ModulePage("Appointments", page, id, search, status, doctorId, departmentId, date);
    public Task<IActionResult> MedicalRecords(string page = "Index", long? id = null, string? search = null, int? doctorId = null, DateTime? date = null) => ModulePage("MedicalRecords", page, id, search, doctorId: doctorId, date: date);
    public Task<IActionResult> Prescriptions(string page = "Index", long? id = null, string? search = null, int? doctorId = null, DateTime? date = null) => ModulePage("Prescriptions", page, id, search, doctorId: doctorId, date: date);
    public Task<IActionResult> MedicalTests(string page = "Index", long? id = null, string? search = null, string? status = null, int? doctorId = null, DateTime? date = null) => ModulePage("MedicalTests", page, id, search, status, doctorId, date: date);
    public Task<IActionResult> Billing(string page = "Index", long? id = null, string? search = null, string? status = null, DateTime? date = null) => ModulePage("Billing", page, id, search, status, date: date);

    public Task<IActionResult> Payments(string page = "Index", long? id = null, string? search = null, string? status = null, DateTime? date = null) => ModulePage("Payments", page, id, search, status, date: date);

    public Task<IActionResult> Invoices(string page = "Index", long? id = null, string? search = null, string? status = null, DateTime? date = null) => ModulePage("Invoices", page, id, search, status, date: date);

    [HttpGet]
    public async Task<IActionResult> Reports(string page = "Appointments", DateTime? fromDate = null, DateTime? toDate = null, CancellationToken ct = default)
    {
        var report = new[] { "Appointments", "Doctors", "Patients", "Revenue", "Billing" }.FirstOrDefault(p => p.Equals(page, StringComparison.OrdinalIgnoreCase));
        if (report is null) return NotFound();
        page = report;
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
        {
            TempData["ErrorMessage"] = "The report start date cannot be after the end date.";
            return RedirectToAction(nameof(Reports), new { page });
        }

        ViewData["CurrentReport"] = page;
        ViewData["FromDate"] = fromDate;
        ViewData["ToDate"] = toDate;

        if (page.Equals("Appointments", StringComparison.OrdinalIgnoreCase))
        {
            var res = await reports.GetAppointmentSummaryAsync(fromDate, toDate, ct);
            if (!res.Success) TempData["ErrorMessage"] = res.Message;
            ViewData["ReportData"] = res.Data ?? Array.Empty<Dictionary<string, object?>>();
        }
        else if (page.Equals("Doctors", StringComparison.OrdinalIgnoreCase))
        {
            var res = await reports.GetDoctorPerformanceAsync(fromDate, toDate, ct);
            if (!res.Success) TempData["ErrorMessage"] = res.Message;
            ViewData["ReportData"] = res.Data ?? Array.Empty<Dictionary<string, object?>>();
        }
        else if (page.Equals("Patients", StringComparison.OrdinalIgnoreCase))
        {
            var res = await reports.GetPatientSummaryAsync(fromDate, toDate, ct);
            if (!res.Success) TempData["ErrorMessage"] = res.Message;
            ViewData["PatientData"] = res.Data;
        }
        else if (page.Equals("Revenue", StringComparison.OrdinalIgnoreCase))
        {
            var res = await reports.GetRevenueSummaryAsync(fromDate, toDate, ct);
            if (!res.Success) TempData["ErrorMessage"] = res.Message;
            ViewData["ReportData"] = res.Data ?? Array.Empty<Dictionary<string, object?>>();
        }
        else if (page.Equals("Billing", StringComparison.OrdinalIgnoreCase))
        {
            var res = await reports.GetBillingSummaryAsync(fromDate, toDate, ct);
            if (!res.Success) TempData["ErrorMessage"] = res.Message;
            ViewData["BillingData"] = res.Data;
        }

        return View($"Reports/{page}");
    }

    public Task<IActionResult> Notifications(string page = "Index", long? id = null, string? search = null, string? status = null, DateTime? date = null) => ModulePage("Notifications", page, id, search, status, date: date);
    public Task<IActionResult> AuditLogs(string page = "Index", string? search = null, DateTime? date = null) => ModulePage("AuditLogs", page, search: search, date: date);
    public IActionResult Settings() => View("_AdminModulePage", new AdminModuleViewModel { Module = "Settings", Title = "System settings", Columns = ["Setting", "Value"], Rows = [new() { ["Setting"] = "Session idle timeout", ["Value"] = $"{HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<SessionOptions>>().Value.IdleTimeout.TotalMinutes} minutes" }, new() { ["Setting"] = "Authentication", ["Value"] = "Role-based server session" } ] });

    private async Task<IActionResult> ModulePage(string module, string page, long? id = null, string? search = null, string? status = null, int? doctorId = null, int? departmentId = null, DateTime? date = null)
    {
        if (!ModelState.IsValid || id is <= 0 || search?.Length > 200 || status?.Length > 40) return BadRequest();
        if (page.Equals("Create", StringComparison.OrdinalIgnoreCase)) return await CreateRecord(module);
        if (page.Equals("Edit", StringComparison.OrdinalIgnoreCase) && id is > 0 and <= int.MaxValue) return await EditRecord(module, (int)id.Value);
        var details = page.Equals("Details", StringComparison.OrdinalIgnoreCase);
        if (details && !id.HasValue) return NotFound();
        if (!details && !page.Equals("Index", StringComparison.OrdinalIgnoreCase) && !(module == "Appointments" && page.Equals("Calendar", StringComparison.OrdinalIgnoreCase)) && !(module == "MedicalTests" && page.Equals("Reports", StringComparison.OrdinalIgnoreCase))) return NotFound();
        var model = await admin.GetModuleAsync(module, session.GetUserId()!.Value, search, status, doctorId, departmentId, date, details ? id : null);
        if (details && model.Rows.Count == 0) return NotFound();
        return View("_AdminModulePage", model);
    }

    [HttpGet("Admin/{module}/Create")]
    public async Task<IActionResult> CreateRecord(string module)
    {
        module = AdminRepository.CanonicalModule(module) ?? "";
        if (module is not ("Departments" or "Specializations" or "Schedules" or "Notifications")) return NotFound();
        var model = new AdminRecordForm { Module = module };
        await admin.PopulateFormAsync(model);
        return View("_AdminRecordForm", model);
    }

    [HttpGet("Admin/{module}/Edit/{id:int}")]
    public async Task<IActionResult> EditRecord(string module, int id)
    {
        module = AdminRepository.CanonicalModule(module) ?? "";
        if (id <= 0 || module is not ("Patients" or "Departments" or "Specializations" or "Schedules")) return NotFound();
        var model = await admin.GetFormAsync(module, id, session.GetUserId()!.Value);
        return model is null ? NotFound() : View("_AdminRecordForm", model);
    }

    [HttpPost("Admin/{module}/Create")]
    [HttpPost("Admin/{module}/Edit/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRecord([FromRoute] string module, [FromRoute] int? id, AdminRecordForm model)
    {
        module = AdminRepository.CanonicalModule(module) ?? "";
        if (module is not ("Patients" or "Departments" or "Specializations" or "Schedules" or "Notifications") || module == "Patients" && !id.HasValue || module == "Notifications" && id.HasValue || id is <= 0) return NotFound();
        model.Module = module; model.Id = id ?? 0;
        foreach (var error in model.Validate(new ValidationContext(model))) ModelState.AddModelError(error.MemberNames.FirstOrDefault() ?? "", error.ErrorMessage!);
        if (ModelState.IsValid)
        {
            try
            {
                if (module == "Notifications")
                {
                    await admin.PopulateFormAsync(model);
                    if (!model.Users.Any(u => u.Value == model.UserId.ToString())) throw new InvalidOperationException("Select an active recipient.");
                    var result = await notifications.SendNotificationAsync(model.UserId, model.Title!.Trim(), model.Message!.Trim(), model.NotificationType);
                    if (!result.Success) throw new InvalidOperationException("Unable to send the notification. Please try again.");
                }
                else await admin.SaveAsync(model);
                TempData["SuccessMessage"] = module == "Notifications" ? "Notification sent." : "Record saved successfully.";
                return RedirectToAction(module);
            }
            catch (InvalidOperationException ex) { ModelState.AddModelError("", ex.Message); }
            catch (SqlException ex) { logger.LogError(ex, "Admin save failed for {Module}.", module); ModelState.AddModelError("", SqlMessage(ex)); }
        }
        await admin.PopulateFormAsync(model);
        return View("_AdminRecordForm", model);
    }

    [HttpGet("Admin/{module}/Details/{id:long}")]
    public Task<IActionResult> RecordDetails(string module, long id)
    {
        var canonical = AdminRepository.CanonicalModule(module);
        return canonical is null ? Task.FromResult<IActionResult>(NotFound()) : ModulePage(canonical, "Details", id);
    }

    [HttpPost("Admin/{module}/Delete/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteRecord(string module, int id)
    {
        module = AdminRepository.CanonicalModule(module) ?? "";
        if (id <= 0 || module is not ("Departments" or "Specializations")) return NotFound();
        try { await admin.DeleteAsync(module, id); TempData["SuccessMessage"] = "Record deleted."; }
        catch (InvalidOperationException ex) { TempData["ErrorMessage"] = ex.Message; }
        catch (SqlException ex) { logger.LogError(ex, "Admin delete failed."); TempData["ErrorMessage"] = SqlMessage(ex); }
        return RedirectToAction(module);
    }

    [HttpPost("Admin/Appointments/Status/{id:long}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AppointmentStatus(long id, string status, string expectedStatus)
    {
        if (id <= 0 || !ModelState.IsValid || string.IsNullOrWhiteSpace(status) || string.IsNullOrWhiteSpace(expectedStatus)) return BadRequest();
        try { await admin.UpdateAppointmentStatusAsync(id, status, expectedStatus); TempData["SuccessMessage"] = "Appointment status updated."; }
        catch (InvalidOperationException ex) { TempData["ErrorMessage"] = ex.Message; }
        catch (SqlException ex) { logger.LogError(ex, "Admin status update failed."); TempData["ErrorMessage"] = SqlMessage(ex); }
        return RedirectToAction(nameof(Appointments), new { page = "Details", id });
    }

    [HttpPost("Admin/Notifications/Read/{id:long}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReadNotification(long id)
    {
        if (id <= 0) return BadRequest();
        var success = await admin.MarkNotificationReadAsync(id, session.GetUserId()!.Value);
        TempData[success ? "SuccessMessage" : "ErrorMessage"] = success ? "Notification marked as read." : "Unable to mark this notification as read.";
        return RedirectToAction(nameof(Notifications));
    }

    private async Task ValidateDoctorAsync(DoctorFormViewModel model)
    {
        if (model.Gender is not ("Male" or "Female" or "Other")) ModelState.AddModelError(nameof(model.Gender), "Select a valid gender.");
        if (model.DateOfBirth > DateTime.Today) ModelState.AddModelError(nameof(model.DateOfBirth), "Date of birth cannot be in the future.");
        if (model.DoctorCode?.Length > 30) ModelState.AddModelError(nameof(model.DoctorCode), "Doctor code cannot exceed 30 characters.");
        var specializations = await doctorService.GetSpecializationsAsync(model.DepartmentId);
        var departments = await doctorService.GetDepartmentsAsync();
        if (!departments.Any(d => d.DepartmentId == model.DepartmentId && d.IsActive) || !specializations.Any(s => s.SpecializationId == model.SpecializationId && s.IsActive)) ModelState.AddModelError(nameof(model.SpecializationId), "Select an active specialization belonging to this department.");
    }

    private void ValidateReceptionist(ReceptionistFormViewModel model)
    {
        if (model.Gender is not ("Male" or "Female" or "Other")) ModelState.AddModelError(nameof(model.Gender), "Select a valid gender.");
        if (model.JoiningDate < new DateTime(1900, 1, 1)) ModelState.AddModelError(nameof(model.JoiningDate), "Enter a valid joining date.");
    }

    private static string SqlMessage(SqlException ex) => ex.Number switch
    {
        2601 or 2627 => "A record with these details already exists.",
        547 => "This record is referenced by other data or contains invalid references. Referenced records cannot be deleted.",
        _ => "Unable to access the database. Please try again later."
    };

    public override void OnActionExecuted(ActionExecutedContext context)
    {
        if (context.Exception is SqlException exception)
        {
            logger.LogError(exception, "Admin database operation failed.");
            context.ExceptionHandled = true;
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Result = View("_AdminModulePage", new AdminModuleViewModel { Title = "Admin workspace", Error = SqlMessage(exception) });
        }
        base.OnActionExecuted(context);
    }
}
