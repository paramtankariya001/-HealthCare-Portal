using HealthCare_Portal.Data;
using HealthCare_Portal.Helpers;
using HealthCare_Portal.Repositories;
using HealthCare_Portal.Repositories.Interfaces;
using HealthCare_Portal.Services;
using HealthCare_Portal.Services.Interfaces;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddSingleton<DbConnectionFactory>();
builder.Services.AddScoped<DbHelper>();
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.IdleTimeout = TimeSpan.FromMinutes(30);
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<SessionHelper>();
builder.Services.AddScoped<AccountSettingsRepository>();
builder.Services.AddSingleton<PasswordRecovery>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("credential-attempts", context =>
    {
        var userId = context.Session.GetInt32("UserId");
        var source = context.Connection.RemoteIpAddress?.ToString() ?? "local";
        var key = context.Request.Path.Value?.EndsWith("/ChangePassword", StringComparison.OrdinalIgnoreCase) == true && userId.HasValue
            ? $"change:{userId}" : $"recovery:{source}";
        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(key, _ =>
            new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            { PermitLimit = 8, Window = TimeSpan.FromMinutes(10), QueueLimit = 0 });
    });
});
builder.Services.AddScoped<AdminRepository>();

builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IPatientRepository, PatientRepository>();
builder.Services.AddScoped<IDoctorRepository, DoctorRepository>();
builder.Services.AddScoped<IAppointmentRepository, AppointmentRepository>();
builder.Services.AddScoped<IBillingRepository, BillingRepository>();
builder.Services.AddScoped<IMedicalRepository, MedicalRepository>();
builder.Services.AddScoped<IReceptionistRepository, ReceptionistRepository>();
builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<IReportRepository, ReportRepository>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IPatientService, PatientService>();
builder.Services.AddScoped<IDoctorService, DoctorService>();
builder.Services.AddScoped<IAppointmentService, AppointmentService>();
builder.Services.AddScoped<IBillingService, BillingService>();
builder.Services.AddScoped<IMedicalService, MedicalService>();
builder.Services.AddScoped<IReceptionistService, ReceptionistService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IReportService, ReportService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
// Legacy report URLs must never bypass the authenticated download actions.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        var reports = Path.Combine(app.Environment.WebRootPath, "reports") + Path.DirectorySeparatorChar;
        if (context.File.PhysicalPath?.StartsWith(reports, StringComparison.OrdinalIgnoreCase) == true)
        {
            context.Context.Response.StatusCode = 404;
            context.Context.Response.ContentLength = 0;
            context.Context.Response.Headers.CacheControl = "no-store";
            context.Context.Response.Body = Stream.Null;
        }
    }
});

app.UseRouting();

app.UseSession();
app.UseRateLimiter();
// Dynamic pages can contain session-specific information in the shared navbar.
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store, no-cache, max-age=0, must-revalidate";
    context.Response.Headers.Pragma = "no-cache";
    context.Response.Headers.Expires = "0";
    await next();
});
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
