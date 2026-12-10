using HealthCare_Portal.Data;
using HealthCare_Portal.ViewModels;
using Microsoft.Data.SqlClient;

namespace HealthCare_Portal.Repositories;

public sealed class AccountSettingsRepository(DbConnectionFactory factory)
{
    public async Task<AccountProfile?> ReadAsync(int id, CancellationToken ct)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT u.Username,r.RoleName,u.Email,
                COALESCE(TRIM(CONCAT(COALESCE(d.FirstName,p.FirstName,f.FirstName),' ',COALESCE(d.LastName,p.LastName,f.LastName))),'') DisplayName,
                COALESCE(d.Phone,p.Phone,f.Phone) Phone,p.Address,p.FirstName,p.LastName,p.DateOfBirth,p.Gender,p.BloodGroup,d.ExperienceYears,s.SpecializationName,d.Qualification,
                COALESCE(d.DoctorCode,p.PatientCode,f.EmployeeCode) Code
            FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId
            LEFT JOIN dbo.Doctors d ON d.UserId=u.UserId AND r.RoleName='Doctor'
            LEFT JOIN dbo.Specializations s ON s.SpecializationId=d.SpecializationId
            LEFT JOIN dbo.Patients p ON p.UserId=u.UserId AND r.RoleName='Patient'
            LEFT JOIN dbo.Receptionists f ON f.UserId=u.UserId AND r.RoleName='Receptionist'
            WHERE u.UserId=@id AND u.IsActive=1 AND r.IsActive=1
            """;
        command.Parameters.AddWithValue("@id",id);
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        string? Field(string key) => row[key] as string;
        return new((string)row["Username"],(string)row["RoleName"],(string)row["DisplayName"],
            Field("SpecializationName"),Field("Qualification"),Field("Code"),row["DateOfBirth"] as DateTime?,Field("Gender"),Field("BloodGroup"),row["ExperienceYears"] as int?,new ProfileContact
            { Email=(string)row["Email"], Phone=Field("Phone"), Address=Field("Address"), FirstName=Field("FirstName"), LastName=Field("LastName") });
    }

    public async Task<bool> UpdateContactAsync(int id, string role, ProfileContact form, CancellationToken ct)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@id",id);
        command.Parameters.AddWithValue("@email",form.Email.Trim());
        command.Parameters.AddWithValue("@role",role);
        command.CommandText = """
            UPDATE u SET Email=@email,UpdatedAt=SYSDATETIME() FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId
            WHERE u.UserId=@id AND u.IsActive=1 AND r.IsActive=1 AND r.RoleName=@role
              AND NOT EXISTS(SELECT 1 FROM dbo.Users WHERE UserId<>@id AND (Username=@email OR Email=@email))
            """;
        if (await command.ExecuteNonQueryAsync(ct) != 1) return false;
        if (role != "Admin")
        {
            command.CommandText = role switch
            {
                "Patient" => "UPDATE dbo.Patients SET FirstName=@firstName,LastName=@lastName,Phone=@phone,Email=@email,Address=@address,UpdatedAt=SYSDATETIME() WHERE UserId=@id AND IsActive=1",
                "Doctor" => "UPDATE dbo.Doctors SET Phone=@phone,Email=@email,UpdatedAt=SYSDATETIME() WHERE UserId=@id AND IsActive=1",
                "Receptionist" => "UPDATE dbo.Receptionists SET Phone=@phone,Email=@email WHERE UserId=@id AND IsActive=1",
                _ => throw new InvalidOperationException("Unsupported profile.")
            };
            command.Parameters.AddWithValue("@phone",form.Phone!.Trim());
            command.Parameters.AddWithValue("@address",(object?)form.Address?.Trim() ?? DBNull.Value);
            command.Parameters.AddWithValue("@firstName", (object?)form.FirstName?.Trim() ?? DBNull.Value);
            command.Parameters.AddWithValue("@lastName", string.IsNullOrWhiteSpace(form.LastName) ? DBNull.Value : form.LastName.Trim());
            if (await command.ExecuteNonQueryAsync(ct) != 1) return false;
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<bool> ReplacePasswordAsync(int id, string email, string previousHash, string newHash, CancellationToken ct)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE u SET PasswordHash=@new,UpdatedAt=SYSDATETIME() FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId
            WHERE u.UserId=@id AND u.IsActive=1 AND r.IsActive=1 AND u.Email=@email AND PasswordHash COLLATE Latin1_General_100_BIN2=@old
            """;
        command.Parameters.AddWithValue("@id",id);
        command.Parameters.AddWithValue("@email",email);
        command.Parameters.AddWithValue("@old",previousHash);
        command.Parameters.AddWithValue("@new",newHash);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }
}
