using System.ComponentModel.DataAnnotations;

namespace HealthCare_Portal.ViewModels;

public class NewPasswordForm
{
    [Required, MinLength(8), DataType(DataType.Password)] public string NewPassword { get; set; } = "";
    [Required, Compare(nameof(NewPassword)), DataType(DataType.Password)] public string ConfirmPassword { get; set; } = "";
}

public sealed class ChangePasswordForm : NewPasswordForm
{
    [Required, DataType(DataType.Password)] public string CurrentPassword { get; set; } = "";
}

public sealed class ProfileContact
{
    [Required, StringLength(150), EmailAddress] public string Email { get; set; } = "";
    [Phone, StringLength(20)] public string? Phone { get; set; }
    [StringLength(500)] public string? Address { get; set; }
}

public sealed record AccountProfile(string Username, string Role, string Name, string? Specialization,
    string? Qualification, string? Code, ProfileContact Contact);
