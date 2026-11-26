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
public class LoginModel(KioskDb db, PasswordService passwords, AuditLog audit, TimeProvider clock) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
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
        admin.FailedLoginCount = 0;
        admin.LockedOutUntil = null;
        audit.Add($"admin:{admin.Username}", "admin.login");
        await db.SaveChangesAsync();

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, admin.Username), new Claim("admin_id", admin.Id.ToString())],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(new ClaimsPrincipal(identity));
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl! : "/");
    }
}
