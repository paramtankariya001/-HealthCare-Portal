using HealthCare_Portal.Models;
using System.Data;
using HealthCare_Portal.Data;
using HealthCare_Portal.ViewModels;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;

namespace HealthCare_Portal.Repositories;

// Admin-only queries use existing tables and procedures; no schema changes are required.
public sealed class AdminRepository(DbConnectionFactory factory)
{
    private sealed record ModuleQuery(string Title, string Sql, string? DateColumn = null, bool DoctorFilter = false, bool DepartmentFilter = false);
    private static readonly Dictionary<string, ModuleQuery> Modules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Patients"] = new("Patient management", "SELECT PatientId RecordId,PatientCode,FirstName,LastName,Gender,DateOfBirth,BloodGroup,Phone,Email,Address,CASE WHEN IsActive=1 THEN 'Active' ELSE 'Inactive' END Status FROM dbo.Patients"),
        ["Departments"] = new("Departments", "SELECT DepartmentId RecordId,DepartmentName,Description,CASE WHEN IsActive=1 THEN 'Active' ELSE 'Inactive' END Status FROM dbo.Departments"),
        ["Specializations"] = new("Specializations", "SELECT s.SpecializationId RecordId,s.SpecializationName,s.DepartmentId,d.DepartmentName,s.Description,CASE WHEN s.IsActive=1 THEN 'Active' ELSE 'Inactive' END Status FROM dbo.Specializations s JOIN dbo.Departments d ON d.DepartmentId=s.DepartmentId", DepartmentFilter: true),
        ["Schedules"] = new("Doctor schedules", "SELECT s.ScheduleId RecordId,s.DoctorId,CONCAT(d.FirstName,' ',d.LastName) Doctor,s.DayOfWeek,s.StartTime,s.EndTime,s.BreakStartTime,s.BreakEndTime,s.SlotDurationMinutes,CASE WHEN s.IsActive=1 THEN 'Active' ELSE 'Inactive' END Status FROM dbo.DoctorSchedules s JOIN dbo.Doctors d ON d.DoctorId=s.DoctorId", DoctorFilter: true),
        ["Appointments"] = new("Appointment management", "SELECT a.AppointmentId RecordId,a.AppointmentCode,p.PatientCode,CONCAT(p.FirstName,' ',p.LastName) Patient,a.DoctorId,CONCAT(d.FirstName,' ',d.LastName) Doctor,a.DepartmentId,dep.DepartmentName,a.AppointmentDate,a.StartTime,a.EndTime,a.AppointmentStatus Status,a.ReasonForVisit,a.BookingSource,a.ConsultationFee FROM dbo.Appointments a JOIN dbo.Patients p ON p.PatientId=a.PatientId JOIN dbo.Doctors d ON d.DoctorId=a.DoctorId JOIN dbo.Departments dep ON dep.DepartmentId=a.DepartmentId", "AppointmentDate", true, true),
        ["MedicalRecords"] = new("Medical records", "SELECT m.MedicalRecordId RecordId,p.PatientCode,CONCAT(p.FirstName,' ',p.LastName) Patient,m.DoctorId,CONCAT(d.FirstName,' ',d.LastName) Doctor,m.RecordDate,m.RecordType,m.RecordTitle,m.Description FROM dbo.MedicalRecords m JOIN dbo.Patients p ON p.PatientId=m.PatientId JOIN dbo.Doctors d ON d.DoctorId=m.DoctorId", "RecordDate", true),
        ["Prescriptions"] = new("Prescriptions", "SELECT m.PrescriptionId RecordId,m.PrescriptionCode,p.PatientCode,CONCAT(p.FirstName,' ',p.LastName) Patient,m.DoctorId,CONCAT(d.FirstName,' ',d.LastName) Doctor,m.PrescriptionDate,m.Diagnosis,m.Instructions,m.FollowUpDate FROM dbo.Prescriptions m JOIN dbo.Patients p ON p.PatientId=m.PatientId JOIN dbo.Doctors d ON d.DoctorId=m.DoctorId", "PrescriptionDate", true),
        ["MedicalTests"] = new("Medical tests", "SELECT m.MedicalTestId RecordId,m.TestCode,p.PatientCode,CONCAT(p.FirstName,' ',p.LastName) Patient,m.DoctorId,CONCAT(d.FirstName,' ',d.LastName) Doctor,m.TestDate,m.TestName,m.Priority,m.TestStatus Status,m.Instructions FROM dbo.MedicalTests m JOIN dbo.Patients p ON p.PatientId=m.PatientId JOIN dbo.Doctors d ON d.DoctorId=m.DoctorId", "TestDate", true),
        ["Billing"] = new("Billing", BillQuery, "BillDate"),
        ["Invoices"] = new("Invoices", BillQuery, "BillDate"),
        ["Payments"] = new("Payments", "SELECT pay.PaymentId RecordId,pay.TransactionCode,b.InvoiceNumber,p.PatientCode,CONCAT(p.FirstName,' ',p.LastName) Patient,pay.PaymentDate,pay.Amount,pay.PaymentMethod,pay.PaymentStatus Status,pay.ReferenceNumber,pay.Notes FROM dbo.Payments pay JOIN dbo.Bills b ON b.BillId=pay.BillId JOIN dbo.Patients p ON p.PatientId=pay.PatientId", "PaymentDate"),
        ["Notifications"] = new("Notifications", "SELECT n.NotificationId RecordId,n.UserId,u.Username Recipient,n.Title,n.Message,n.NotificationType,n.IsRead,n.CreatedAt,CASE WHEN n.IsRead=1 THEN 'Read' ELSE 'Unread' END Status FROM dbo.Notifications n JOIN dbo.Users u ON u.UserId=n.UserId", "CreatedAt"),
        ["AuditLogs"] = new("Audit logs", "SELECT a.AuditLogId RecordId,u.Username,a.RoleName,a.Action,a.ModuleName,a.Description,a.RecordId RelatedRecord,a.CreatedAt FROM dbo.AuditLogs a LEFT JOIN dbo.Users u ON u.UserId=a.UserId", "CreatedAt"),
        ["Profile"] = new("Admin profile", "SELECT u.UserId RecordId,u.Username,u.Email,r.RoleName,u.LastLoginAt FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId WHERE u.UserId=@CurrentUserId")
    };
    private const string BillQuery = "SELECT b.BillId RecordId,b.InvoiceNumber,p.PatientCode,CONCAT(p.FirstName,' ',p.LastName) Patient,b.BillDate,b.Subtotal,b.Discount,b.Tax,b.GrandTotal,ISNULL(paid.Amount,0) PaidAmount,b.GrandTotal-ISNULL(paid.Amount,0) Outstanding,b.PaymentStatus Status FROM dbo.Bills b JOIN dbo.Patients p ON p.PatientId=b.PatientId OUTER APPLY (SELECT SUM(Amount) Amount FROM dbo.Payments WHERE BillId=b.BillId AND PaymentStatus='Successful') paid";
    public static string? CanonicalModule(string module) => Modules.Keys.FirstOrDefault(k => k.Equals(module, StringComparison.OrdinalIgnoreCase));

    private static async Task<List<Dictionary<string, object?>>> ReadAsync(SqlConnection connection, string sql, SqlTransaction? transaction = null, params (string Name, object? Value)[] parameters)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    private static async Task<int> ExecuteAsync(SqlConnection connection, SqlTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync();
    }

    public async Task<AdminModuleViewModel> GetModuleAsync(string module, int currentUserId, string? search = null, string? status = null, int? doctorId = null, int? departmentId = null, DateTime? date = null, long? id = null)
    {
        var definition = Modules[module];
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync();
        // Column names and SQL fragments come only from the fixed definitions above.
        await using var schemaCommand = new SqlCommand($"SELECT TOP (0) * FROM ({definition.Sql}) records", connection);
        schemaCommand.Parameters.AddWithValue("@CurrentUserId", currentUserId);
        List<string> columns;
        await using (var reader = await schemaCommand.ExecuteReaderAsync()) columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var searchable = columns.Where(c => c != "RecordId").Select(c => $"CONVERT(nvarchar(max),[{c}])");
        var sql = $"SELECT * FROM ({definition.Sql}) records WHERE (@Id IS NULL OR RecordId=@Id) AND (@Search IS NULL OR CHARINDEX(@Search,CONCAT_WS(' ',{string.Join(',', searchable)}))>0)";
        if (columns.Contains("Status")) sql += " AND (@Status IS NULL OR Status=@Status)";
        if (definition.DoctorFilter) sql += " AND (@DoctorId IS NULL OR DoctorId=@DoctorId)";
        if (definition.DepartmentFilter) sql += " AND (@DepartmentId IS NULL OR DepartmentId=@DepartmentId)";
        if (definition.DateColumn is not null) sql += $" AND (@Date IS NULL OR CONVERT(date,[{definition.DateColumn}])=@Date)";
        sql += " ORDER BY RecordId DESC";
        var rows = await ReadAsync(connection, sql, null, ("@CurrentUserId", currentUserId), ("@Id", id), ("@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim()), ("@Status", string.IsNullOrWhiteSpace(status) ? null : status), ("@DoctorId", doctorId), ("@DepartmentId", departmentId), ("@Date", date?.Date));
        var model = new AdminModuleViewModel { Module = module, Title = definition.Title, Rows = rows, Columns = columns, Search = search, Status = status, DoctorId = doctorId, DepartmentId = departmentId, Date = date, Details = id.HasValue };
        if (definition.DoctorFilter) model.Doctors = await OptionsAsync(connection, "SELECT DoctorId Id,CONCAT(DoctorCode,' — ',FirstName,' ',LastName) Name FROM dbo.Doctors ORDER BY FirstName");
        if (definition.DepartmentFilter) model.Departments = await OptionsAsync(connection, "SELECT DepartmentId Id,DepartmentName Name FROM dbo.Departments ORDER BY DepartmentName");
        if (id.HasValue && rows.Count > 0)
        {
            if (module is "Billing" or "Invoices")
            {
                model.Related["Bill items"] = await ReadAsync(connection, "SELECT ServiceName,Description,Quantity,UnitPrice,TotalPrice FROM dbo.BillItems WHERE BillId=@Id", null, ("@Id", id));
                model.Related["Payments"] = await ReadAsync(connection, "SELECT TransactionCode,PaymentDate,Amount,PaymentMethod,PaymentStatus FROM dbo.Payments WHERE BillId=@Id", null, ("@Id", id));
            }
            if (module == "Patients") model.Related["Appointment history"] = await ReadAsync(connection, "SELECT AppointmentCode,AppointmentDate,StartTime,EndTime,AppointmentStatus FROM dbo.Appointments WHERE PatientId=@Id ORDER BY AppointmentDate DESC", null, ("@Id", id));
            if (module == "Prescriptions") model.Related["Medicines"] = await ReadAsync(connection, "SELECT MedicineName,Dosage,Frequency,Duration,Instructions FROM dbo.PrescriptionItems WHERE PrescriptionId=@Id", null, ("@Id", id));
            if (module == "MedicalTests") model.Related["Test report"] = await ReadAsync(connection, "SELECT ReportTitle,ResultSummary,ReportedBy,ReportDate FROM dbo.MedicalTestReports WHERE MedicalTestId=@Id", null, ("@Id", id));
        }
        return model;
    }

    private static async Task<List<SelectListItem>> OptionsAsync(SqlConnection connection, string sql) =>
        (await ReadAsync(connection, sql)).Select(r => new SelectListItem(Convert.ToString(r["Name"]), Convert.ToString(r["Id"]))).ToList();

    public async Task PopulateFormAsync(AdminRecordForm model)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync();
        if (model.Module == "Specializations") model.Departments = await OptionsAsync(connection, "SELECT DepartmentId Id,DepartmentName Name FROM dbo.Departments WHERE IsActive=1 ORDER BY DepartmentName");
        if (model.Module == "Schedules") model.Doctors = await OptionsAsync(connection, "SELECT DoctorId Id,CONCAT(DoctorCode,' — ',FirstName,' ',LastName) Name FROM dbo.Doctors WHERE IsActive=1 ORDER BY FirstName");
        if (model.Module == "Notifications") model.Users = await OptionsAsync(connection, "SELECT UserId Id,CONCAT(Username,' — ',Email) Name FROM dbo.Users WHERE IsActive=1 ORDER BY Username");
    }

    public async Task<AdminRecordForm?> GetFormAsync(string module, int id, int currentUserId)
    {
        var row = (await GetModuleAsync(module, currentUserId, id: id)).Rows.FirstOrDefault();
        if (row is null) return null;
        var form = new AdminRecordForm { Module = module, Id = id, IsActive = row.GetValueOrDefault("Status")?.ToString() == "Active" };
        string? S(string key) => row.GetValueOrDefault(key)?.ToString();
        int I(string key) => Convert.ToInt32(row.GetValueOrDefault(key) ?? 0);
        form.Name = S(module == "Departments" ? "DepartmentName" : "SpecializationName");
        form.Description = S("Description"); form.DepartmentId = I("DepartmentId");
        form.FirstName = S("FirstName"); form.LastName = S("LastName"); form.Email = S("Email"); form.Phone = S("Phone"); form.Gender = S("Gender");
        form.DateOfBirth = row.GetValueOrDefault("DateOfBirth") as DateTime?; form.BloodGroup = S("BloodGroup"); form.Address = S("Address");
        if (module == "Schedules")
        {
            form.DoctorId = I("DoctorId"); form.DayOfWeek = I("DayOfWeek"); form.StartTime = (TimeSpan)row["StartTime"]!; form.EndTime = (TimeSpan)row["EndTime"]!;
            form.BreakStartTime = row["BreakStartTime"] as TimeSpan?; form.BreakEndTime = row["BreakEndTime"] as TimeSpan?; form.SlotDurationMinutes = I("SlotDurationMinutes");
        }
        await PopulateFormAsync(form);
        return form;
    }

    public async Task SaveAsync(AdminRecordForm form)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        var parameters = new (string, object?)[] { ("@Id", form.Id), ("@Name", form.Name?.Trim()), ("@Description", form.Description?.Trim()), ("@Active", form.IsActive), ("@DepartmentId", form.DepartmentId) };
        if (form.Module is "Departments" or "Specializations")
        {
            var department = form.Module == "Departments";
            var table = department ? "Departments" : "Specializations";
            var key = department ? "DepartmentId" : "SpecializationId";
            var name = department ? "DepartmentName" : "SpecializationName";
            if ((await ReadAsync(connection, $"SELECT {key} FROM dbo.{table} WITH(UPDLOCK,HOLDLOCK) WHERE {name}=@Name AND {key}<>@Id" + (department ? "" : " AND DepartmentId=@DepartmentId"), transaction, parameters)).Count > 0)
                throw new InvalidOperationException("An entry with this name already exists.");
            if (!department)
            {
                if ((await ReadAsync(connection, "SELECT DepartmentId FROM dbo.Departments WHERE DepartmentId=@DepartmentId AND IsActive=1", transaction, parameters)).Count == 0)
                    throw new InvalidOperationException("Select an active department.");
                if (form.Id > 0 && (await ReadAsync(connection, "SELECT s.SpecializationId FROM dbo.Specializations s WHERE s.SpecializationId=@Id AND s.DepartmentId<>@DepartmentId AND EXISTS(SELECT 1 FROM dbo.Doctors d WHERE d.SpecializationId=s.SpecializationId)", transaction, parameters)).Count > 0)
                    throw new InvalidOperationException("A specialization assigned to doctors cannot be moved to another department.");
            }
            var sql = form.Id == 0
                ? $"INSERT dbo.{table}({name},Description,IsActive{(department ? "" : ",DepartmentId")}) VALUES(@Name,@Description,@Active{(department ? "" : ",@DepartmentId")})"
                : $"UPDATE dbo.{table} SET {name}=@Name,Description=@Description,IsActive=@Active{(department ? "" : ",DepartmentId=@DepartmentId")} WHERE {key}=@Id";
            if (await ExecuteAsync(connection, transaction, sql, parameters) == 0) throw new InvalidOperationException("Record not found.");
        }
        else if (form.Module == "Patients")
        {
            var patientParameters = new (string, object?)[] { ("@Id", form.Id), ("@First", form.FirstName?.Trim()), ("@Last", form.LastName?.Trim()), ("@Gender", form.Gender), ("@DOB", form.DateOfBirth?.Date), ("@Blood", string.IsNullOrWhiteSpace(form.BloodGroup) ? null : form.BloodGroup), ("@Phone", form.Phone?.Trim()), ("@Email", form.Email?.Trim()), ("@Address", form.Address?.Trim()) };
            if ((await ReadAsync(connection, "SELECT PatientId FROM dbo.Patients WHERE PatientId=@Id", transaction, patientParameters)).Count == 0) throw new InvalidOperationException("Patient not found.");
            if ((await ReadAsync(connection, "SELECT p.PatientId FROM dbo.Patients p WHERE p.PatientId<>@Id AND @Email IS NOT NULL AND p.Email=@Email UNION ALL SELECT u.UserId FROM dbo.Users u WHERE u.Email=@Email AND NOT EXISTS(SELECT 1 FROM dbo.Patients p WHERE p.PatientId=@Id AND p.UserId=u.UserId)", transaction, patientParameters)).Count > 0)
                throw new InvalidOperationException("This email is already in use.");
            // Preserve patient identity, account status, clinical fields and all history.
            await ExecuteAsync(connection, transaction, "UPDATE dbo.Patients SET FirstName=@First,LastName=@Last,Gender=@Gender,DateOfBirth=@DOB,BloodGroup=@Blood,Phone=@Phone,Email=@Email,Address=@Address,UpdatedAt=SYSDATETIME() WHERE PatientId=@Id; UPDATE u SET Email=@Email,UpdatedAt=SYSDATETIME() FROM dbo.Users u JOIN dbo.Patients p ON p.UserId=u.UserId WHERE p.PatientId=@Id AND @Email IS NOT NULL;", patientParameters);
        }
        else if (form.Module == "Schedules") await SaveScheduleAsync(connection, transaction, form);
        else throw new InvalidOperationException("This module does not support editing.");
        await transaction.CommitAsync();
    }

    public async Task<IReadOnlyList<DoctorSchedule>> GetDoctorScheduleAsync(int doctorId)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync();
        var rows = await ReadAsync(connection, """
            SELECT ScheduleId,DayOfWeek,StartTime,EndTime,BreakStartTime,BreakEndTime,SlotDurationMinutes,IsActive
            FROM dbo.DoctorSchedules WHERE DoctorId=@DoctorId ORDER BY DayOfWeek,StartTime
            """, null, ("@DoctorId", doctorId));
        return rows.Select(row => new DoctorSchedule
        {
            ScheduleId = (int)row["ScheduleId"]!,
            DoctorId = doctorId,
            DayOfWeek = (byte)row["DayOfWeek"]!,
            StartTime = (TimeSpan)row["StartTime"]!,
            EndTime = (TimeSpan)row["EndTime"]!,
            BreakStartTime = row["BreakStartTime"] as TimeSpan?,
            BreakEndTime = row["BreakEndTime"] as TimeSpan?,
            SlotDurationMinutes = (int)row["SlotDurationMinutes"]!,
            IsActive = (bool)row["IsActive"]!
        }).ToList();
    }

    public async Task SaveDoctorScheduleAsync(int doctorId, AdminRecordForm form)
    {
        form.DoctorId = doctorId;
        form.Module = "Schedules";
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        await SaveScheduleAsync(connection, transaction, form, ownScheduleOnly: true);
        await transaction.CommitAsync();
    }

    public async Task DeleteAsync(string module, int id)
    {
        var table = module switch { "Departments" => "Departments", "Specializations" => "Specializations", _ => throw new InvalidOperationException("Deletion is not supported.") };
        var key = module == "Departments" ? "DepartmentId" : "SpecializationId";
        await using var connection = factory.CreateConnection(); await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        // Existing NO ACTION foreign keys prevent deletion of referenced master data.
        if (await ExecuteAsync(connection, transaction, $"DELETE FROM dbo.{table} WHERE {key}=@Id", ("@Id", id)) == 0) throw new InvalidOperationException("Record not found.");
        await transaction.CommitAsync();
    }

    private static async Task SaveScheduleAsync(SqlConnection connection, SqlTransaction transaction, AdminRecordForm form, bool ownScheduleOnly = false)
    {
        var parameters = new (string, object?)[] { ("@Id", form.Id), ("@DoctorId", form.DoctorId), ("@Day", form.DayOfWeek), ("@Start", form.StartTime), ("@End", form.EndTime), ("@BreakStart", form.BreakStartTime), ("@BreakEnd", form.BreakEndTime), ("@Slot", form.SlotDurationMinutes), ("@Active", form.IsActive) };
        if ((await ReadAsync(connection, "SELECT DoctorId FROM dbo.Doctors WHERE DoctorId=@DoctorId AND IsActive=1", transaction, parameters)).Count == 0) throw new InvalidOperationException("Select an active doctor.");
        var old = await ReadAsync(connection, "SELECT DoctorId FROM dbo.DoctorSchedules WITH(UPDLOCK,HOLDLOCK) WHERE ScheduleId=@Id", transaction, parameters);
        if (form.Id > 0 && (old.Count == 0 || ownScheduleOnly && !Equals(old[0]["DoctorId"], form.DoctorId)))
            throw new InvalidOperationException("Schedule not found.");
        if (form.IsActive && (await ReadAsync(connection, "SELECT ScheduleId FROM dbo.DoctorSchedules WITH(UPDLOCK,HOLDLOCK) WHERE DoctorId=@DoctorId AND DayOfWeek=@Day AND ScheduleId<>@Id AND IsActive=1 AND StartTime<@End AND EndTime>@Start", transaction, parameters)).Count > 0)
            throw new InvalidOperationException("This schedule overlaps an existing working interval.");
        var sql = form.Id == 0
            ? "INSERT dbo.DoctorSchedules(DoctorId,DayOfWeek,StartTime,EndTime,BreakStartTime,BreakEndTime,SlotDurationMinutes,IsActive) VALUES(@DoctorId,@Day,@Start,@End,@BreakStart,@BreakEnd,@Slot,@Active)"
            : "UPDATE dbo.DoctorSchedules SET DoctorId=@DoctorId,DayOfWeek=@Day,StartTime=@Start,EndTime=@End,BreakStartTime=@BreakStart,BreakEndTime=@BreakEnd,SlotDurationMinutes=@Slot,IsActive=@Active WHERE ScheduleId=@Id";
        await ExecuteAsync(connection, transaction, sql, parameters);
        var oldDoctor = old.FirstOrDefault()?.GetValueOrDefault("DoctorId") ?? form.DoctorId;
        // Match the existing booking procedure's Monday=1 convention and slot/break rules.
        var orphaned = await ReadAsync(connection, """
            SELECT TOP(1) a.AppointmentId FROM dbo.Appointments a WITH(UPDLOCK,HOLDLOCK)
            WHERE a.DoctorId IN (@DoctorId,@OldDoctor) AND a.AppointmentDate>=CONVERT(date,GETDATE())
            AND a.AppointmentStatus NOT IN ('Cancelled','No Show','Completed') AND NOT EXISTS (
              SELECT 1 FROM dbo.DoctorSchedules s WHERE s.DoctorId=a.DoctorId AND s.IsActive=1
              AND s.DayOfWeek=(DATEDIFF(day,'19000101',a.AppointmentDate)%7)+1
              AND a.StartTime>=s.StartTime AND a.EndTime<=s.EndTime
              AND DATEDIFF(minute,a.StartTime,a.EndTime)=s.SlotDurationMinutes
              AND DATEDIFF(minute,s.StartTime,a.StartTime)%s.SlotDurationMinutes=0
              AND (s.BreakStartTime IS NULL OR a.StartTime>=s.BreakEndTime OR a.EndTime<=s.BreakStartTime))
            """, transaction, ("@DoctorId", form.DoctorId), ("@OldDoctor", oldDoctor));
        if (orphaned.Count > 0) throw new InvalidOperationException("This change would invalidate an existing appointment. Reschedule the appointment first.");
    }

    public static string[] NextStatuses(string status) => status switch
    {
        "Pending" => ["Confirmed", "Cancelled"],
        "Confirmed" => ["Checked-In", "Cancelled", "No Show"],
        "Checked-In" => ["In Consultation", "Cancelled"],
        "In Consultation" => ["Completed"],
        _ => []
    };

    public async Task<bool> MarkNotificationReadAsync(long id, int userId)
    {
        await using var connection = factory.CreateConnection(); await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var rows = await ReadAsync(connection, "SELECT NotificationId FROM dbo.Notifications WITH(UPDLOCK) WHERE NotificationId=@Id AND UserId=@User", transaction, ("@Id", id), ("@User", userId));
        if (rows.Count == 0) return false;
        await using var command = new SqlCommand("dbo.usp_Notification_MarkAsRead", connection, transaction) { CommandType = CommandType.StoredProcedure };
        command.Parameters.AddWithValue("@NotificationId", id); command.Parameters.AddWithValue("@UserId", userId);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return true;
    }

    public async Task UpdateAppointmentStatusAsync(long id, string status, string expectedStatus)
    {
        await using var connection = factory.CreateConnection(); await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        var rows = await ReadAsync(connection, "SELECT * FROM dbo.Appointments WITH(UPDLOCK,HOLDLOCK) WHERE AppointmentId=@Id", transaction, ("@Id", id));
        if (rows.Count == 0) throw new InvalidOperationException("Appointment not found.");
        var appointment = rows[0]; var current = appointment["AppointmentStatus"]!.ToString()!;
        if (current != expectedStatus) throw new InvalidOperationException("The appointment has changed. Refresh and try again.");
        if (!NextStatuses(current).Contains(status)) throw new InvalidOperationException("This appointment status transition is not allowed.");
        if (status is "Checked-In" or "In Consultation" or "Completed" or "No Show" && (DateTime)appointment["AppointmentDate"]! > DateTime.Today)
            throw new InvalidOperationException("A future appointment cannot be checked in, started, completed or marked as no show.");
        if (status == "Completed" && (await ReadAsync(connection, "SELECT ConsultationId FROM dbo.Consultations WHERE AppointmentId=@Id", transaction, ("@Id", id))).Count == 0)
            throw new InvalidOperationException("The doctor must record the consultation before completion.");
        if (status == "Confirmed" && (await ReadAsync(connection, "SELECT AppointmentId FROM dbo.Appointments WITH(UPDLOCK,HOLDLOCK) WHERE DoctorId=@Doctor AND AppointmentDate=@Date AND AppointmentId<>@Id AND AppointmentStatus NOT IN ('Cancelled','No Show') AND StartTime<@End AND EndTime>@Start", transaction, ("@Id", id), ("@Doctor", appointment["DoctorId"]), ("@Date", appointment["AppointmentDate"]), ("@Start", appointment["StartTime"]), ("@End", appointment["EndTime"]))).Count > 0)
            throw new InvalidOperationException("The appointment conflicts with another appointment.");
        await using var command = new SqlCommand("dbo.usp_Appointment_UpdateStatus", connection, transaction) { CommandType = CommandType.StoredProcedure };
        command.Parameters.AddWithValue("@AppointmentId", id); command.Parameters.AddWithValue("@AppointmentStatus", status);
        await command.ExecuteNonQueryAsync(); await transaction.CommitAsync();
    }

    public async Task<AdminDashboardViewModel> GetDashboardAsync()
    {
        await using var connection = factory.CreateConnection(); await connection.OpenAsync();
        // Read the dashboard in one consistent transaction so cards and charts agree.
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        var model = new AdminDashboardViewModel();
        model.Totals = (await ReadAsync(connection, """
            SELECT (SELECT COUNT(*) FROM dbo.Doctors) Doctors,(SELECT COUNT(*) FROM dbo.Patients) Patients,
            (SELECT COUNT(*) FROM dbo.Receptionists) Receptionists,(SELECT COUNT(*) FROM dbo.Appointments) Appointments,
            (SELECT COUNT(*) FROM dbo.Appointments WHERE AppointmentDate=CONVERT(date,GETDATE())) TodayAppointments,
            (SELECT COUNT(*) FROM dbo.Appointments WHERE AppointmentStatus='Pending') PendingAppointments,
            (SELECT COUNT(*) FROM dbo.Appointments WHERE AppointmentStatus='Completed') CompletedAppointments,
            (SELECT COUNT(*) FROM dbo.Bills) Bills,(SELECT COUNT(*) FROM dbo.Payments WHERE PaymentStatus='Successful') Payments,
            (SELECT ISNULL(SUM(Amount),0) FROM dbo.Payments WHERE PaymentStatus='Successful') Revenue
            """, transaction))[0];
        model.Months = await ReadAsync(connection, """
            WITH months AS (SELECT DATEADD(month, DATEDIFF(month,0,GETDATE())-11,0) MonthStart
              UNION ALL SELECT DATEADD(month,1,MonthStart) FROM months WHERE MonthStart<DATEADD(month,DATEDIFF(month,0,GETDATE()),0))
            SELECT CONVERT(char(7),MonthStart,126) Month,
              (SELECT COUNT(*) FROM dbo.Appointments WHERE AppointmentDate>=MonthStart AND AppointmentDate<DATEADD(month,1,MonthStart)) Appointments,
              (SELECT ISNULL(SUM(Amount),0) FROM dbo.Payments WHERE PaymentStatus='Successful' AND PaymentDate>=MonthStart AND PaymentDate<DATEADD(month,1,MonthStart)) Revenue
            FROM months ORDER BY MonthStart
            """, transaction);
        model.Departments = await ReadAsync(connection, "SELECT dep.DepartmentName,COUNT(DISTINCT a.PatientId) Patients FROM dbo.Departments dep LEFT JOIN dbo.Appointments a ON a.DepartmentId=dep.DepartmentId GROUP BY dep.DepartmentName ORDER BY Patients DESC", transaction);
        model.Statuses = await ReadAsync(connection, "SELECT AppointmentStatus Status,COUNT(*) Total FROM dbo.Appointments WHERE AppointmentDate=CONVERT(date,GETDATE()) GROUP BY AppointmentStatus", transaction);
        model.Doctors = await ReadAsync(connection, "SELECT d.DoctorId,CONCAT('Dr. ',d.FirstName,' ',d.LastName) Doctor,COUNT(a.AppointmentId) Appointments,COUNT(CASE WHEN a.AppointmentStatus='Completed' THEN 1 END) Completed,COUNT(DISTINCT a.PatientId) Patients FROM dbo.Doctors d LEFT JOIN dbo.Appointments a ON a.DoctorId=d.DoctorId GROUP BY d.DoctorId,d.FirstName,d.LastName ORDER BY Appointments DESC", transaction);
        await transaction.CommitAsync();
        return model;
    }
}
