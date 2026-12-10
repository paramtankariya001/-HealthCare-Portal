using Microsoft.AspNetCore.Mvc;
using HealthCare_Portal.Helpers;
using HealthCare_Portal.Services.Interfaces;
using HealthCare_Portal.ViewModels;
using HealthCare_Portal.Filters;
using HealthCare_Portal.Repositories;
using HealthCare_Portal.Repositories.Interfaces;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;

namespace HealthCare_Portal.Controllers;

public sealed class AccountController(IUserService userService, SessionHelper session,
    IUserRepository users, AccountSettingsRepository settings) : Controller
{
    public IActionResult Login() => View();
    
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null, CancellationToken cancellationToken = default)
    {
        session.ClearSession(deleteCookie: false);
        if (!ModelState.IsValid) return View(model);
        var result = await userService.LoginAsync(model.Username, model.Password, cancellationToken);
        if (!result.Success || result.Data is null)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            return View(model);
        }

        var user = result.Data;
        session.SetUserSession(user.UserId, user.RoleId, user.RoleName ?? "", user.Username, user.PatientId, user.DoctorId, user.ReceptionistId);
        session.SetCredentialStamp(user.PasswordHash);
        var profile = await settings.ReadAsync(user.UserId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(profile?.Name))
            session.SetDisplayName(profile.Name);
        var destination = user.RoleName?.ToLowerInvariant() switch
        {
            "admin" => "Admin",
            "doctor" => "Doctor",
            "receptionist" => "Receptionist",
            "patient" => "Patient",
            _ => ""
        };
        if (string.IsNullOrEmpty(destination))
        {
            session.ClearSession();
            ModelState.AddModelError(string.Empty, "Your account role is not configured.");
            return View(model);
        }

        return RedirectToAction("Dashboard", destination);
    }

    public IActionResult Register() => View();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterPatientViewModel model, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model.Username) && !string.IsNullOrWhiteSpace(model.Email))
        {
            model.Username = model.Email.Split('@')[0];
            ModelState.Remove(nameof(model.Username));
        }
        if (!ModelState.IsValid) return View(model);
        var result = await userService.RegisterPatientAsync(model, cancellationToken);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            return View(model);
        }
        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Login));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Logout()
    {
        session.ClearSession();
        return RedirectToAction(nameof(Login));
    }

    public IActionResult ForgotPassword() => View();

    [HttpGet, AuthorizeRole("Admin", "Doctor", "Patient", "Receptionist")]
    public async Task<IActionResult> Profile(CancellationToken ct)
    {
        var profile = await settings.ReadAsync(session.GetUserId()!.Value, ct);
        return profile is null ? NotFound() : View(profile);
    }

    [HttpGet, AuthorizeRole("Admin", "Doctor", "Patient", "Receptionist")]
    public async Task<IActionResult> EditProfile(CancellationToken ct)
    {
        var profile = await settings.ReadAsync(session.GetUserId()!.Value, ct);
        return profile is null ? NotFound() : View(profile.Contact);
    }

    [HttpPost, ValidateAntiForgeryToken, AuthorizeRole("Admin", "Doctor", "Patient", "Receptionist")]
    public async Task<IActionResult> EditProfile(ProfileContact form, CancellationToken ct)
    {
        var role = session.GetRoleName()!;
        if (role != "Admin" && string.IsNullOrWhiteSpace(form.Phone))
            ModelState.AddModelError(nameof(form.Phone), "Phone is required.");
        if (role == "Patient" && string.IsNullOrWhiteSpace(form.FirstName))
            ModelState.AddModelError(nameof(form.FirstName), "First name is required.");
        if (!ModelState.IsValid) return View(form);
        try
        {
            if (await settings.UpdateContactAsync(session.GetUserId()!.Value, role, form, ct))
            {
                if (role == "Patient")
                    session.SetDisplayName($"{form.FirstName!.Trim()} {form.LastName?.Trim()}".Trim());
                TempData["SuccessMessage"] = "Profile updated.";
                return RedirectToAction(nameof(Profile));
            }
            ModelState.AddModelError(string.Empty, "The profile could not be updated. The email may already be in use.");
        }
        catch (SqlException ex) when (ex.Number is 1205 or 2601 or 2627)
        {
            ModelState.AddModelError(string.Empty, "The profile could not be updated. Check the email or try again.");
        }
        return View(form);
    }

    [HttpGet, AuthorizeRole("Admin", "Doctor", "Patient", "Receptionist")]
    public IActionResult ChangePassword() => View();

    [HttpPost, ValidateAntiForgeryToken, AuthorizeRole("Admin", "Doctor", "Patient", "Receptionist")]
    [EnableRateLimiting("credential-attempts")]
    public async Task<IActionResult> ChangePassword(ChangePasswordForm form, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(form);
        var user = await users.GetByEmailAsync(session.GetUsername()!, ct);
        if (user is null || user.UserId != session.GetUserId() || !session.MatchesCredential(user.PasswordHash))
        {
            session.ClearSession();
            return RedirectToAction(nameof(Login));
        }
        if (!PasswordHelper.Verify(form.CurrentPassword, user.PasswordHash))
            ModelState.AddModelError(nameof(form.CurrentPassword), "Current password is incorrect.");
        else if (form.CurrentPassword == form.NewPassword)
            ModelState.AddModelError(nameof(form.NewPassword), "Choose a password different from your current password.");
        else if (await settings.ReplacePasswordAsync(user.UserId, user.Email, user.PasswordHash, PasswordHelper.Hash(form.NewPassword), ct))
        {
            session.ClearSession();
            TempData["SuccessMessage"] = "Password changed. Sign in with your new password.";
            return RedirectToAction(nameof(Login));
        }
        else
            ModelState.AddModelError(string.Empty, "The account changed. Please sign in again and retry.");
        return View(form);
    }
    public IActionResult AccessDenied() => View();
}
