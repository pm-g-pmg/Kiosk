using System.ComponentModel.DataAnnotations;
using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Patrons;

public class EditModel(KioskDb db, PasswordService passwords, SettingsService settings) : AdminPageModel
{
    public class InputModel
    {
        [Required, MaxLength(100), Display(Name = "Display name")] public string DisplayName { get; set; } = "";
        [Required, MaxLength(64), RegularExpression(@"^[A-Za-z0-9._-]+$", ErrorMessage = "Username may contain letters, digits, '.', '-', '_' only.")]
        public string Username { get; set; } = "";
        [MaxLength(200)] public string? Password { get; set; }
        public int? ProfileId { get; set; }
        public PatronStatus Status { get; set; } = PatronStatus.Active;
        [Range(1, 1440)] public int? MaxSessionMinutes { get; set; }
        [MaxLength(500)] public string? Notes { get; set; }
    }

    [BindProperty] public InputModel Input { get; set; } = new();
    public List<SelectListItem> ProfileOptions { get; set; } = [];
    public bool IsNew => RouteData.Values["id"] is null;
    public bool LockedOut { get; set; }
    public int DefaultMinutes { get; set; }

    private async Task LoadOptionsAsync()
    {
        DefaultMinutes = (await settings.GetAsync()).DefaultSessionMinutes;
        ProfileOptions = await db.Profiles.OrderByDescending(p => p.RestrictionLevel).ThenBy(p => p.Label)
            .Select(p => new SelectListItem($"{p.Label} (level {p.RestrictionLevel})", p.Id.ToString())).ToListAsync();
    }

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        await LoadOptionsAsync();
        if (id is null) return Page();
        var p = await db.Patrons.FindAsync(id);
        if (p is null) return NotFound();
        LockedOut = p.LockedOutUntil > DateTimeOffset.UtcNow;
        Input = new InputModel
        {
            DisplayName = p.DisplayName, Username = p.Username, ProfileId = p.TechloqProfileId,
            Status = p.Status, MaxSessionMinutes = p.MaxSessionMinutes, Notes = p.Notes,
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        var username = (Input.Username ?? "").Trim().ToLowerInvariant();
        if (id is null && string.IsNullOrEmpty(Input.Password))
            ModelState.AddModelError("Input.Password", "A password is required.");
        if (!string.IsNullOrEmpty(Input.Password) && Input.Password.Length < 6)
            ModelState.AddModelError("Input.Password", "Password must be at least 6 characters.");
        if (await db.Patrons.AnyAsync(p => p.Username == username && p.Id != (id ?? 0)))
            ModelState.AddModelError("Input.Username", "That username is taken.");
        if (Input.ProfileId is int pid && !await db.Profiles.AnyAsync(p => p.Id == pid))
            ModelState.AddModelError("Input.ProfileId", "Unknown profile.");
        if (!ModelState.IsValid) { await LoadOptionsAsync(); return Page(); }

        var now = DateTimeOffset.UtcNow;
        Patron p;
        string? before = null;
        if (id is null)
        {
            p = new Patron { CreatedAt = now };
            db.Patrons.Add(p);
        }
        else
        {
            p = await db.Patrons.Include(x => x.TechloqProfile).SingleOrDefaultAsync(x => x.Id == id)
                ?? throw new BadHttpRequestException("not found", 404);
            before = $"profile={p.TechloqProfile?.Label ?? "none"}, status={p.Status}";
        }
        p.DisplayName = Input.DisplayName.Trim();
        p.Username = username;
        p.TechloqProfileId = Input.ProfileId;
        p.Status = Input.Status;
        p.MaxSessionMinutes = Input.MaxSessionMinutes;
        p.Notes = Input.Notes;
        p.UpdatedAt = now;
        var pw = !string.IsNullOrEmpty(Input.Password);
        if (pw) p.PasswordHash = passwords.Hash(Input.Password!);
        await db.SaveChangesAsync();

        var label = Input.ProfileId is int x ? (await db.Profiles.FindAsync(x))?.Label : "none";
        await Audit.WriteAsync(Actor, id is null ? "patron.create" : "patron.update",
            $"patron {p.Id} '{p.Username}': profile={label}, status={p.Status}" + (before is null ? "" : $" (was {before})") + (pw ? "; password set" : ""));
        Flash($"Saved patron '{p.DisplayName}'.");
        return RedirectToPage("Index");
    }

    public async Task<IActionResult> OnPostUnlockAsync(int id)
    {
        var p = await db.Patrons.FindAsync(id);
        if (p is null) return NotFound();
        p.LockedOutUntil = null;
        p.FailedLoginCount = 0;
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "patron.unlock", $"patron {p.Id} '{p.Username}'");
        Flash("Lockout cleared.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var p = await db.Patrons.FindAsync(id);
        if (p is null) return NotFound();
        // End any live session; the agent sees the patron is gone on its next heartbeat and reverts.
        foreach (var s in await db.Sessions.Where(s => s.PatronId == id && s.EndedAt == null).ToListAsync())
            s.EndRequested = true;
        await db.SaveChangesAsync();
        db.Patrons.Remove(p);
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "patron.delete", $"patron {id} '{p.Username}'");
        Flash($"Deleted patron '{p.DisplayName}'.");
        return RedirectToPage("Index");
    }
}
