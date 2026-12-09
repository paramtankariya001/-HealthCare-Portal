using HealthCare_Portal.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using HealthCare_Portal.Repositories.Interfaces;
using Microsoft.Data.SqlClient;

namespace HealthCare_Portal.Filters;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class RoleAuthorizationFilter(params string[] allowedRoles) : Attribute, IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var session = context.HttpContext.RequestServices.GetRequiredService<SessionHelper>();
        var role = session.GetRoleName();
        var valid = session.IsAuthenticated();
        if (valid)
        {
            // Admin activation/deactivation and role changes must affect existing sessions too.
            try
            {
                var users = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
                var user = await users.GetByEmailAsync(session.GetUsername()!, context.HttpContext.RequestAborted);
                valid = user is { IsActive: true } && user.UserId == session.GetUserId()
                    && user.RoleId == session.GetRoleId() && string.Equals(user.RoleName, role, StringComparison.OrdinalIgnoreCase)
                    && session.MatchesCredential(user.PasswordHash) && user.PatientId == session.GetPatientId() && user.DoctorId == session.GetDoctorId()
                    && user.ReceptionistId == session.GetReceptionistId();
            }
            catch (SqlException exception)
            {
                context.HttpContext.RequestServices.GetRequiredService<ILogger<RoleAuthorizationFilter>>()
                    .LogError(exception, "Unable to validate the active user session.");
                valid = false;
            }
        }
        if (!valid)
        {
            session.ClearSession();
            context.Result = new RedirectToActionResult("Login", "Account", new { returnUrl = context.HttpContext.Request.Path });
        }
        else if (!allowedRoles.Contains(role, StringComparer.OrdinalIgnoreCase))
            context.Result = new RedirectToActionResult("AccessDenied", "Account", null);
    }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class AuthorizeRoleAttribute(params string[] roles) : Attribute, IAsyncAuthorizationFilter
{
    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        return new RoleAuthorizationFilter(roles).OnAuthorizationAsync(context);
    }
}
