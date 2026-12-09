using Microsoft.AspNetCore.Mvc;

namespace HealthCare_Portal.Helpers;

public static class TestReportFiles
{
    public const int MaxBytes = 5 * 1024 * 1024;
    private static string PrivateRoot => Path.Combine(Directory.GetCurrentDirectory(), "App_Data", "TestReports");

    public static async Task<string> SavePdfAsync(IFormFile file, CancellationToken ct)
    {
        if (file.Length is < 8 or > MaxBytes || !Path.GetExtension(file.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a PDF no larger than 5 MB.");
        using var stream = file.OpenReadStream();
        var signature = new byte[5];
        await stream.ReadExactlyAsync(signature, ct);
        if (!signature.AsSpan().SequenceEqual("%PDF-"u8)) throw new InvalidDataException("The attachment is not a PDF.");
        var name = Guid.NewGuid().ToString("N") + ".pdf";
        Directory.CreateDirectory(PrivateRoot);
        var path = Path.Combine(PrivateRoot, name);
        try
        {
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await output.WriteAsync(signature, ct);
            await stream.CopyToAsync(output, ct);
        }
        catch { File.Delete(path); throw; }
        return name;
    }

    public static void Discard(string name) => File.Delete(Path.Combine(PrivateRoot, name));

    public static IActionResult Download(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return new NotFoundResult();
        var legacy = reference.StartsWith("/reports/", StringComparison.OrdinalIgnoreCase);
        var name = legacy ? reference[9..] : reference;
        if (name.Length > 200 || !System.Text.RegularExpressions.Regex.IsMatch(name, @"\A[a-zA-Z0-9_-][a-zA-Z0-9_. -]*\.pdf\z",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return new NotFoundResult();
        var path = Path.Combine(legacy ? Path.Combine(Directory.GetCurrentDirectory(),"wwwroot","reports") : PrivateRoot, name);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return new NotFoundResult();
        return new PhysicalFileResult(path,"application/pdf") { FileDownloadName = "test-report.pdf" };
    }
}
