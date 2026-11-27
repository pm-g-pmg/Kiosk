using System.Security.Claims;
using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages;

[EnableRateLimiting("login")]
public class LoginModel(KioskDb db, PasswordService passwords, AuditLog audit, TimeProvider clock, TotpSecretProtector totp) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty] public string? Code { get; set; }
    public string? ErrorMessage { get; set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        var now = clock.GetUtcNow();
        var name = (Username ?? "").Trim().ToLowerInvariant();
        var admin = await db.AdminUsers.SingleOrDefaultAsync(a => a.Username == name);
        if (admin is null)
        {
            passwords.Verify(passwords.DummyHash, Password ?? "");
            await audit.WriteAsync("unknown", "admin.login_failed", $"unknown admin '{(name.Length > 64 ? name[..64] : name)}'");
            ErrorMessage = "Incorrect username or password.";
            return Page();
        }
        if (admin.LockedOutUntil > now)
        {
            ErrorMessage = "Too many failed attempts. Try again later.";
            return Page();
        }
        if (!passwords.Verify(admin.PasswordHash, Password ?? ""))
        {
            if (++admin.FailedLoginCount >= 5) { admin.LockedOutUntil = now.AddMinutes(15); admin.FailedLoginCount = 0; }
            audit.Add($"admin:{admin.Username}", "admin.login_failed", "bad password");
            await db.SaveChangesAsync();
            ErrorMessage = "Incorrect username or password.";
            return Page();
        }
        if (admin.TotpSecretEncrypted is not null)
        {
            if (!Totp.Verify(totp.Unprotect(admin.TotpSecretEncrypted), Code, now, admin.TotpLastStep, out var step))
            {
                if (++admin.FailedLoginCount >= 5) { admin.LockedOutUntil = now.AddMinutes(15); admin.FailedLoginCount = 0; }
                audit.Add($"admin:{admin.Username}", "admin.login_failed", "bad or missing authenticator code");
                await db.SaveChangesAsync();
                ErrorMessage = "Enter the current 6-digit code from your authenticator app.";
                return Page();
            }
            admin.TotpLastStep = step;
        }
        admin.FailedLoginCount = 0;
        admin.LockedOutUntil = null;
        audit.Add($"admin:{admin.Username}", "admin.login", admin.TotpSecretEncrypted is null ? "without 2FA" : "with 2FA");
        await db.SaveChangesAsync();

        await SignInAdminAsync(HttpContext, admin);
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl! : "/");
    }

    public static Task SignInAdminAsync(HttpContext http, AdminUser admin)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, admin.Username),
                new Claim("admin_id", admin.Id.ToString()),
                new Claim(Kiosk.Backend.Hosting.AdminClaims.Mfa, admin.TotpSecretEncrypted is null ? "0" : "1"),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(new ClaimsPrincipal(identity));
    }
}
