using System.ComponentModel.DataAnnotations;
using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Profiles;

public class EditModel(KioskDb db, ProfileSecretProtector secrets) : AdminPageModel
{
    public class InputModel
    {
        [Required, MaxLength(100)] public string Label { get; set; } = "";
        [Required, MaxLength(200), Display(Name = "Techloq username")] public string TechloqUserName { get; set; } = "";
        [MaxLength(500)] public string? Password { get; set; }
        public int RestrictionLevel { get; set; }
        [MaxLength(500)] public string? Notes { get; set; }
    }

    [BindProperty] public InputModel Input { get; set; } = new();
    public bool IsNew => RouteData.Values["id"] is null;

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        if (id is null) return Page();
        var p = await db.Profiles.FindAsync(id);
        if (p is null) return NotFound();
        Input = new InputModel { Label = p.Label, TechloqUserName = p.TechloqUserName, RestrictionLevel = p.RestrictionLevel, Notes = p.Notes };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        if (id is null && string.IsNullOrEmpty(Input.Password))
            ModelState.AddModelError("Input.Password", "A password is required for a new profile.");
        if (!ModelState.IsValid) return Page();

        var now = DateTimeOffset.UtcNow;
        TechloqProfile p;
        if (id is null)
        {
            p = new TechloqProfile { CreatedAt = now };
            db.Profiles.Add(p);
        }
        else
        {
            p = await db.Profiles.FindAsync(id) ?? throw new BadHttpRequestException("not found", 404);
        }
        p.Label = Input.Label.Trim();
        p.TechloqUserName = Input.TechloqUserName.Trim();
        p.RestrictionLevel = Input.RestrictionLevel;
        p.Notes = Input.Notes;
        p.UpdatedAt = now;
        var pwChanged = !string.IsNullOrEmpty(Input.Password);
        if (pwChanged) p.EncryptedPassword = secrets.Protect(Input.Password!);
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, id is null ? "profile.create" : "profile.update",
            $"profile {p.Id} '{p.Label}' (techloq user {p.TechloqUserName})" + (pwChanged ? "; password set" : ""));
        Flash($"Saved profile '{p.Label}'.");
        return RedirectToPage("Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var p = await db.Profiles.FindAsync(id);
        if (p is null) return NotFound();
        if (await db.Patrons.AnyAsync(x => x.TechloqProfileId == id) || await db.Machines.AnyAsync(m => m.DefaultProfileId == id))
        {
            Error("This profile is still assigned to patrons or PCs. Reassign them first.");
            return RedirectToPage(new { id });
        }
        db.Profiles.Remove(p);
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "profile.delete", $"profile {id} '{p.Label}'");
        Flash($"Deleted profile '{p.Label}'.");
        return RedirectToPage("Index");
    }
}
