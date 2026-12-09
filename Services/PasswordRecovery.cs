using System.Security.Cryptography;
using System.Text.Json;
using HealthCare_Portal.Helpers;
using HealthCare_Portal.Models;
using Microsoft.AspNetCore.DataProtection;

namespace HealthCare_Portal.Services;

// A configured delivery adapter must use a trusted public origin and put the token
// in the URL fragment, not the query string. No development or logging fallback.
public interface IPasswordResetDelivery
{
    Task SendAsync(string recipient, string token, CancellationToken ct);
}

public sealed class PasswordRecovery(IDataProtectionProvider provider)
{
    private readonly ITimeLimitedDataProtector protector = provider.CreateProtector("HealthCarePortal.PasswordReset.v1").ToTimeLimitedDataProtector();
    public sealed record Ticket(string Username, int Id, string Email, string CredentialStamp);

    public string Issue(User user) => protector.Protect(JsonSerializer.Serialize(
        new Ticket(user.Username,user.UserId,user.Email,PasswordHelper.Stamp(user.PasswordHash))), TimeSpan.FromMinutes(15));

    public Ticket? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096) return null;
        try { return JsonSerializer.Deserialize<Ticket>(protector.Unprotect(token)); }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
        catch (JsonException) { return null; }
    }
}
