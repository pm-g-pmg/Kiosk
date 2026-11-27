using System.Threading.RateLimiting;
using Kiosk.Backend.Api;
using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Kiosk.Backend.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

builder.Services.Configure<KioskOptions>(builder.Configuration.GetSection(KioskOptions.Section));
builder.Services.AddKioskDatabase();
// Run as a Windows service or systemd unit when launched by one (no-op otherwise).
builder.Host.UseWindowsService(o => o.ServiceName = "KioskBackend");
builder.Host.UseSystemd();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<PasswordService>();
builder.Services.AddSingleton<ProfileSecretProtector>();
builder.Services.AddScoped<AuditLog>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddHostedService<StaleSessionSweeper>();

// ---- Encryption at rest for Techloq profile passwords (see Hosting/HostingSetup.cs) ----------
var keyRing = builder.Services.AddKioskDataProtection(builder.Configuration);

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
builder.Services.AddScoped<MfaEnforcementFilter>();
builder.Services.AddSingleton<TotpSecretProtector>();
builder.Services.AddRazorPages(o =>
{
    o.Conventions.ConfigureFilter(new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(MfaEnforcementFilter)));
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
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Behind a cloud load balancer / reverse proxy whose address isn't known in advance.
    // Only enable UseForwardedHeaders when the app is reachable ONLY through that proxy.
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

if (!keyRing.IsProtected && !app.Environment.IsDevelopment())
    app.Logger.LogWarning("The Data Protection key ring is NOT encrypted at rest. Configure DataProtection:AzureKeyVaultKeyId, " +
                          "CertificateBase64 or CertificatePath (or run on Windows with DPAPI). See docs/DEPLOYMENT.md.");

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
    h["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-hashes' 'sha256-aqNNdDLnnrDOnTNdkJpYlAxKVJtLt9CtFLklmInuUAE='; script-src 'self'; frame-ancestors 'none'";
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
