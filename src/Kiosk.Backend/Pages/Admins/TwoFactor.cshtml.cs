using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Admins;

public class TwoFactorModel(KioskDb db, TotpSecretProtector protector, IConfiguration config, TimeProvider clock) : AdminPageModel
{
    public bool Enabled { get; set; }
    public bool Required => config.GetValue("Admin:Require2FA", true);
    public string QrDataUri { get; set; } = "";
    public string ManualKey { get; set; } = "";
    [BindProperty] public string? Code { get; set; }

    private Task<AdminUser> MeAsync() => db.AdminUsers.SingleAsync(a => a.Username == User.Identity!.Name);

    public async Task OnGetAsync() => await LoadAsync(await MeAsync());

    private async Task LoadAsync(AdminUser me)
    {
        Enabled = me.TotpSecretEncrypted is not null;
        if (Enabled) return;
        // Keep the same pending secret across reloads so a scanned code stays valid.
        if (me.TotpPendingSecretEncrypted is null)
        {
            me.TotpPendingSecretEncrypted = protector.Protect(Totp.NewSecret());
            await db.SaveChangesAsync();
        }
        var secret = protector.Unprotect(me.TotpPendingSecretEncrypted);
        var uri = Totp.OtpAuthUri("Café Kiosk", me.Username, secret);
        QrDataUri = Totp.QrPngDataUri(uri);
        ManualKey = string.Join(' ', Totp.ToBase32(secret).Chunk(4).Select(c => new string(c)));
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var me = await MeAsync();
        if (me.TotpSecretEncrypted is not null) return RedirectToPage();
        if (me.TotpPendingSecretEncrypted is null) return RedirectToPage();
        var secret = protector.Unprotect(me.TotpPendingSecretEncrypted);
        if (!Totp.Verify(secret, Code, clock.GetUtcNow(), 0, out var step))
        {
            ModelState.AddModelError("Code", "That code didn't match. Check your phone's clock and try the newest code.");
            await LoadAsync(me);
            return Page();
        }
        me.TotpSecretEncrypted = me.TotpPendingSecretEncrypted;
        me.TotpPendingSecretEncrypted = null;
        me.TotpLastStep = step;
        Audit.Add(Actor, "admin.2fa_enabled");
        await db.SaveChangesAsync();
        await LoginModel.SignInAdminAsync(HttpContext, me);
        Flash("Two-factor sign-in is on.");
        return RedirectToPage("/Index");
    }
}
