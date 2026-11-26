using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Admins;

public class IndexModel(KioskDb db, PasswordService passwords) : AdminPageModel
{
    public List<AdminUser> Admins { get; set; } = [];
    [BindProperty] public string? NewUsername { get; set; }
    [BindProperty] public string? NewPassword { get; set; }
    [BindProperty] public string? CurrentPassword { get; set; }
    [BindProperty] public string? NewOwnPassword { get; set; }

    public async Task OnGetAsync() => Admins = await db.AdminUsers.OrderBy(a => a.Username).ToListAsync();

    public async Task<IActionResult> OnPostAddAsync()
    {
        var name = (NewUsername ?? "").Trim().ToLowerInvariant();
        if (name.Length is < 2 or > 64) ModelState.AddModelError("", "Username must be 2–64 characters.");
        if ((NewPassword ?? "").Length < 12) ModelState.AddModelError("", "Password must be at least 12 characters.");
        if (await db.AdminUsers.AnyAsync(a => a.Username == name)) ModelState.AddModelError("", "That username exists.");
        if (!ModelState.IsValid) { await OnGetAsync(); return Page(); }
        db.AdminUsers.Add(new AdminUser { Username = name, PasswordHash = passwords.Hash(NewPassword!), CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "admin.create", name);
        Flash($"Added operator '{name}'.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var a = await db.AdminUsers.FindAsync(id);
        if (a is null) return NotFound();
        if (a.Username == User.Identity?.Name) { Error("You can't remove yourself."); return RedirectToPage(); }
        db.AdminUsers.Remove(a);
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "admin.delete", a.Username);
        Flash($"Removed operator '{a.Username}'.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostChangePasswordAsync()
    {
        var me = await db.AdminUsers.SingleAsync(a => a.Username == User.Identity!.Name);
        if (!passwords.Verify(me.PasswordHash, CurrentPassword ?? "")) { Error("Current password is wrong."); return RedirectToPage(); }
        if ((NewOwnPassword ?? "").Length < 12) { Error("New password must be at least 12 characters."); return RedirectToPage(); }
        me.PasswordHash = passwords.Hash(NewOwnPassword!);
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "admin.password_changed");
        Flash("Password changed.");
        return RedirectToPage();
    }
}
