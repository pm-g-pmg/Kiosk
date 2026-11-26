using System.Threading.RateLimiting;
using Kiosk.Backend.Api;
using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography.X509Certificates;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

builder.Services.Configure<KioskOptions>(builder.Configuration.GetSection(KioskOptions.Section));
builder.Services.AddDbContext<KioskDb>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Kiosk") ?? "Data Source=kiosk.db"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<PasswordService>();
builder.Services.AddSingleton<ProfileSecretProtector>();
builder.Services.AddScoped<AuditLog>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddHostedService<StaleSessionSweeper>();

// ---- Encryption at rest for Techloq profile passwords ---------------------------------------
// The Data Protection key ring encrypts the profile passwords stored in the DB. The key ring
// itself must be protected: DPAPI (Windows) or a certificate. Never ship with it unprotected.
var dp = builder.Services.AddDataProtection().SetApplicationName("Kiosk.Backend");
var keyDir = builder.Configuration["DataProtection:KeyDirectory"];
if (!string.IsNullOrWhiteSpace(keyDir)) dp.PersistKeysToFileSystem(new DirectoryInfo(keyDir));
var certPath = builder.Configuration["DataProtection:CertificatePath"];
var keyRingProtected = true;
if (!string.IsNullOrWhiteSpace(certPath))
{
    var cert = new X509Certificate2(certPath, builder.Configuration["DataProtection:CertificatePassword"]);
    dp.ProtectKeysWithCertificate(cert);
}
else if (OperatingSystem.IsWindows() && builder.Configuration.GetValue("DataProtection:UseDpapi", true))
{
    dp.ProtectKeysWithDpapi(protectToLocalMachine: true);
}
else
{
    keyRingProtected = false;
}

// ---- Admin console auth ---------------------------------------------------------------------
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Login";
        o.LogoutPath = "/Logout";
        o.Cookie.Name = "kiosk_admin";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/");
    o.Conventions.AllowAnonymousToPage("/Login");
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    // Per-client-IP budget for machine API and admin login brute-force protection.
    o.AddPolicy("machine", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

var app = builder.Build();

if (!keyRingProtected && !app.Environment.IsDevelopment())
    app.Logger.LogWarning("The Data Protection key ring is NOT encrypted at rest. Set DataProtection:CertificatePath " +
                          "(or run on Windows with DPAPI) so Techloq profile passwords are properly protected.");

using (var scope = app.Services.CreateScope())
{
    await Seed.InitializeAsync(scope.ServiceProvider, app.Configuration, app.Logger);
}

if (app.Configuration.GetValue<bool>("UseForwardedHeaders")) app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.UseHttpsRedirection();
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-hashes' 'sha256-aqNNdDLnnrDOnTNdkJpYlAxKVJtLt9CtFLklmInuUAE='; script-src 'self'; frame-ancestors 'none'";
    await next();
});
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok("ok")).AllowAnonymous();
app.MapMachineApi();
app.MapRazorPages();

app.Run();

public partial class Program;
