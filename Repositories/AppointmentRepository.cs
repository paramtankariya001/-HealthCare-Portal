using HealthCare_Portal.Data;
using HealthCare_Portal.Models;
using HealthCare_Portal.Repositories.Interfaces;

namespace HealthCare_Portal.Repositories;

public sealed class AppointmentRepository(DbHelper db, DbConnectionFactory factory) : IAppointmentRepository
{
    public async Task<Appointment?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var r = await db.ExecuteStoredProcedureAsync("dbo.usp_Appointment_GetById", new[] {
            DbHelper.Parameter("@AppointmentId", id)
        }, ct);
        return r.Count == 0 ? null : Map(r[0]);
    }

    public async Task<IReadOnlyList<Appointment>> GetByPatientAsync(int id, CancellationToken ct = default) =>
        (await db.ExecuteStoredProcedureAsync("dbo.usp_Appointment_GetByPatient", new[] {
            DbHelper.Parameter("@PatientId", id)
        }, ct)).Select(Map).ToList();

    public async Task<IReadOnlyList<Appointment>> GetByDoctorAsync(int id, DateTime? from = null, DateTime? to = null, CancellationToken ct = default) =>
        (await db.ExecuteStoredProcedureAsync("dbo.usp_Appointment_GetByDoctor", new[] {
            DbHelper.Parameter("@DoctorId", id),
            DbHelper.Parameter("@FromDate", from?.Date),
            DbHelper.Parameter("@ToDate", to?.Date)
        }, ct)).Select(Map).ToList();

    public async Task<long> BookAsync(string code, int patientId, int doctorId, int departmentId, DateTime date, TimeSpan start, TimeSpan end, string? reason, CancellationToken ct = default)
    {
        var x = await db.ExecuteScalarAsync("dbo.usp_Appointment_Book", new[] {
            DbHelper.Parameter("@AppointmentCode", code),
            DbHelper.Parameter("@PatientId", patientId),
            DbHelper.Parameter("@DoctorId", doctorId),
            DbHelper.Parameter("@DepartmentId", departmentId),
            DbHelper.Parameter("@AppointmentDate", date.Date),
            DbHelper.Parameter("@StartTime", start),
            DbHelper.Parameter("@EndTime", end),
            DbHelper.Parameter("@ReasonForVisit", reason),
            DbHelper.Parameter("@BookingSource", "Patient"),
            DbHelper.Parameter("@ReceptionistId", null)
        }, ct);
        return Convert.ToInt64(x);
    }

    public async Task<bool> CheckSlotAvailabilityAsync(int doctorId, DateTime date, TimeSpan start, TimeSpan end, CancellationToken ct = default)
    {
        var x = await db.ExecuteScalarAsync("dbo.usp_Appointment_CheckSlotAvailability", new[] {
            DbHelper.Parameter("@DoctorId", doctorId),
            DbHelper.Parameter("@AppointmentDate", date.Date),
            DbHelper.Parameter("@StartTime", start),
            DbHelper.Parameter("@EndTime", end)
        }, ct);
        return Convert.ToBoolean(x);
    }

    public async Task<IReadOnlyList<AppointmentSlot>> GetAvailableSlotsAsync(int doctorId, DateTime date, CancellationToken ct = default)
    {
        await using var connection = factory.CreateConnection();
        await using var command = connection.CreateCommand();
        // Use dated arithmetic so a slot cannot wrap around midnight or overrun working hours.
        command.CommandText = """
            WITH WorkingHours AS (
                SELECT CAST(s.StartTime AS datetime2) Starts, CAST(s.EndTime AS datetime2) Ends,
                    CAST(s.BreakStartTime AS datetime2) BreakStarts, CAST(s.BreakEndTime AS datetime2) BreakEnds,
                    s.SlotDurationMinutes Minutes
                FROM dbo.DoctorSchedules s JOIN dbo.Doctors d ON d.DoctorId=s.DoctorId AND d.IsActive=1
                WHERE s.DoctorId=@DoctorId AND s.IsActive=1
                    AND s.DayOfWeek=((DATEDIFF(day,'19000101',@AppointmentDate)%7+7)%7)+1
            ), Slots AS (
                SELECT Starts, DATEADD(minute,Minutes,Starts) Finishes, Ends, BreakStarts, BreakEnds, Minutes
                FROM WorkingHours WHERE DATEADD(minute,Minutes,Starts)<=Ends
                UNION ALL
                SELECT Finishes, DATEADD(minute,Minutes,Finishes), Ends, BreakStarts, BreakEnds, Minutes
                FROM Slots WHERE DATEADD(minute,Minutes,Finishes)<=Ends
            )
            SELECT DISTINCT CAST(Starts AS time) SlotStart, CAST(Finishes AS time) SlotEnd
            FROM Slots s
            WHERE (s.BreakStarts IS NULL OR s.Finishes<=s.BreakStarts OR s.Starts>=s.BreakEnds)
              AND NOT EXISTS (
                SELECT 1 FROM dbo.Appointments a
                WHERE a.DoctorId=@DoctorId AND a.AppointmentDate=@AppointmentDate
                  AND a.AppointmentStatus NOT IN ('Cancelled','No Show')
                  AND a.StartTime<CAST(s.Finishes AS time) AND a.EndTime>CAST(s.Starts AS time))
            ORDER BY SlotStart, SlotEnd OPTION (MAXRECURSION 1440)
            """;
        command.Parameters.AddRange(new[] { DbHelper.Parameter("@DoctorId", doctorId),
            DbHelper.Parameter("@AppointmentDate", date.Date) });
        await connection.OpenAsync(ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var slots = new List<AppointmentSlot>();
        while (await reader.ReadAsync(ct))
            slots.Add(new AppointmentSlot { SlotStart = reader.GetTimeSpan(0), SlotEnd = reader.GetTimeSpan(1) });
        return slots;
    }

    public async Task<bool> CancelAsync(long appointmentId, CancellationToken ct = default)
    {
        await db.ExecuteNonQueryAsync("dbo.usp_Appointment_Cancel", new[] {
            DbHelper.Parameter("@AppointmentId", appointmentId)
        }, ct);
        return true;
    }

    public async Task<long> RescheduleAsync(long appointmentId, DateTime newDate, TimeSpan newStart, TimeSpan newEnd, CancellationToken ct = default)
    {
        var x = await db.ExecuteScalarAsync("dbo.usp_Appointment_Reschedule", new[] {
            DbHelper.Parameter("@AppointmentId", appointmentId),
            DbHelper.Parameter("@AppointmentDate", newDate.Date),
            DbHelper.Parameter("@StartTime", newStart),
            DbHelper.Parameter("@EndTime", newEnd)
        }, ct);
        return Convert.ToInt64(x);
    }

    public async Task<bool> UpdateStatusAsync(long appointmentId, string status, CancellationToken ct = default)
    {
        await db.ExecuteNonQueryAsync("dbo.usp_Appointment_UpdateStatus", new[] {
            DbHelper.Parameter("@AppointmentId", appointmentId),
            DbHelper.Parameter("@AppointmentStatus", status)
        }, ct);
        return true;
    }

    private static Appointment Map(Dictionary<string, object?> r)
    {
        var appt = new Appointment
        {
            AppointmentId = Convert.ToInt64(r["AppointmentId"]),
            AppointmentCode = Convert.ToString(r["AppointmentCode"]) ?? "",
            PatientId = Convert.ToInt32(r["PatientId"]),
            DoctorId = Convert.ToInt32(r["DoctorId"]),
            DepartmentId = Convert.ToInt32(r["DepartmentId"]),
            AppointmentDate = Convert.ToDateTime(r["AppointmentDate"]),
            StartTime = (TimeSpan)r["StartTime"]!,
            EndTime = (TimeSpan)r["EndTime"]!,
            ReasonForVisit = r.GetValueOrDefault("ReasonForVisit")?.ToString(),
            AppointmentStatus = Convert.ToString(r["AppointmentStatus"]) ?? "",
            BookingSource = Convert.ToString(r["BookingSource"]) ?? "",
            ConsultationFee = Convert.ToDecimal(r["ConsultationFee"])
        };

        if (r.TryGetValue("DoctorFirstName", out var docFirst) && docFirst != null && docFirst != DBNull.Value)
        {
            var docLast = r.GetValueOrDefault("DoctorLastName")?.ToString();
            appt.DoctorName = $"Dr. {docFirst} {docLast}".Trim();
        }

        if (r.TryGetValue("DoctorCode", out var docCode))
            appt.DoctorCode = docCode?.ToString();

        if (r.TryGetValue("DepartmentName", out var deptName))
            appt.DepartmentName = deptName?.ToString();

        if (r.TryGetValue("SpecializationName", out var specName))
            appt.SpecializationName = specName?.ToString();

        if (r.TryGetValue("PatientFirstName", out var pFirst) && pFirst != null && pFirst != DBNull.Value)
        {
            var pLast = r.GetValueOrDefault("PatientLastName")?.ToString();
            appt.PatientName = $"{pFirst} {pLast}".Trim();
        }

        if (r.TryGetValue("PatientCode", out var pCode))
            appt.PatientCode = pCode?.ToString();

        if (r.TryGetValue("PatientPhone", out var pPhone))
            appt.PatientPhone = pPhone?.ToString();

        if (r.TryGetValue("CreatedAt", out var createdAt) && createdAt != null && createdAt != DBNull.Value)
            appt.CreatedAt = Convert.ToDateTime(createdAt);

        return appt;
    }
}
