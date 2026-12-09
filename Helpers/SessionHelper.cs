using Microsoft.AspNetCore.Http;

namespace HealthCare_Portal.Helpers;
public sealed class SessionHelper(IHttpContextAccessor accessor)
{
    private ISession Session => accessor.HttpContext?.Session ?? throw new InvalidOperationException("HTTP session is unavailable.");
    public void SetUserSession(int userId, int roleId, string roleName, string username, int? patientId = null, int? doctorId = null, int? receptionistId = null)
    {
        Session.Clear();
        Session.SetInt32("UserId", userId); Session.SetInt32("RoleId", roleId); Session.SetString("RoleName", roleName); Session.SetString("Username", username);
        SetNullable("PatientId", patientId); SetNullable("DoctorId", doctorId); SetNullable("ReceptionistId", receptionistId);
    }
    public void SetCredentialStamp(string hash) => Session.SetString("CredentialStamp", PasswordHelper.Stamp(hash));
    public bool MatchesCredential(string hash) => Session.GetString("CredentialStamp") == PasswordHelper.Stamp(hash);
    public string GetDisplayName() => Session.GetString("DisplayName") ?? GetUsername() ?? "";
    public void SetDisplayName(string name) => Session.SetString("DisplayName", name);
    public int? GetUserId() => Session.GetInt32("UserId"); public int? GetRoleId() => Session.GetInt32("RoleId");
    public string? GetRoleName() => Session.GetString("RoleName"); public string? GetUsername() => Session.GetString("Username");
    public int? GetPatientId() => Session.GetInt32("PatientId"); public int? GetDoctorId() => Session.GetInt32("DoctorId"); public int? GetReceptionistId() => Session.GetInt32("ReceptionistId");
    public bool IsAuthenticated() => GetUserId() is > 0 && GetRoleId() is > 0
        && !string.IsNullOrWhiteSpace(GetUsername()) && (GetRoleName()?.ToLowerInvariant() switch
        {
            "admin" => true,
            "doctor" => GetDoctorId() is > 0,
            "patient" => GetPatientId() is > 0,
            "receptionist" => GetReceptionistId() is > 0,
            _ => false
        });
    public void ClearSession(bool deleteCookie = true)
    {
        Session.Clear();
        if (!deleteCookie) return;
        var context = accessor.HttpContext!;
        var options = context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<SessionOptions>>().Value;
        context.Response.Cookies.Delete(options.Cookie.Name!, options.Cookie.Build(context));
    }
    private void SetNullable(string key, int? value) { if (value.HasValue) Session.SetInt32(key, value.Value); else Session.Remove(key); }
}
