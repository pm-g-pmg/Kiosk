using System.ComponentModel.DataAnnotations;
using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Machines;

public class EditModel(KioskDb db) : AdminPageModel
{
    public class InputModel
    {
        [Required, MaxLength(100)] public string Name { get; set; } = "";
        [MaxLength(200)] public string? Location { get; set; }
        [Required, Display(Name = "Default profile")] public int? DefaultProfileId { get; set; }
        public bool Enabled { get; set; } = true;
    }

    [BindProperty] public InputModel Input { get; set; } = new();
    public List<SelectListItem> ProfileOptions { get; set; } = [];
    public bool IsNew => RouteData.Values["id"] is null;
    public string? NewKey { get; set; }

    private async Task LoadOptionsAsync() =>
        ProfileOptions = await db.Profiles.OrderByDescending(p => p.RestrictionLevel).ThenBy(p => p.Label)
            .Select(p => new SelectListItem($"{p.Label} (level {p.RestrictionLevel})", p.Id.ToString())).ToListAsync();

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        await LoadOptionsAsync();
        NewKey = TempData["NewKey"] as string;
        if (id is null)
        {
            if (ProfileOptions.Count == 0) { Error("Create a Techloq profile first."); return RedirectToPage("/Profiles/Edit"); }
            return Page();
        }
        var m = await db.Machines.FindAsync(id);
        if (m is null) return NotFound();
        Input = new InputModel { Name = m.Name, Location = m.Location, DefaultProfileId = m.DefaultProfileId, Enabled = m.Enabled };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        if (Input.DefaultProfileId is int pid && !await db.Profiles.AnyAsync(p => p.Id == pid))
            ModelState.AddModelError("Input.DefaultProfileId", "Unknown profile.");
        if (!ModelState.IsValid) { await LoadOptionsAsync(); return Page(); }

        Machine m;
        string? secret = null;
        if (id is null)
        {
            secret = MachineKeys.NewSecret();
            m = new Machine { CreatedAt = DateTimeOffset.UtcNow, ApiKeyHash = MachineKeys.Hash(secret) };
            db.Machines.Add(m);
        }
        else
        {
            m = await db.Machines.FindAsync(id) ?? throw new BadHttpRequestException("not found", 404);
        }
        m.Name = Input.Name.Trim();
        m.Location = Input.Location;
        m.DefaultProfileId = Input.DefaultProfileId!.Value;
        m.Enabled = Input.Enabled;
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, id is null ? "machine.create" : "machine.update",
            $"machine {m.Id} '{m.Name}': default profile {m.DefaultProfileId}, enabled={m.Enabled}");

        if (secret is not null)
        {
            TempData["NewKey"] = MachineKeys.Format(m.Id, secret);
            return RedirectToPage(new { id = m.Id });
        }
        Flash($"Saved PC '{m.Name}'.");
        return RedirectToPage("Index");
    }

    public async Task<IActionResult> OnPostRotateKeyAsync(int id)
    {
        var m = await db.Machines.FindAsync(id);
        if (m is null) return NotFound();
        var secret = MachineKeys.NewSecret();
        m.ApiKeyHash = MachineKeys.Hash(secret);
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "machine.rotate_key", $"machine {m.Id} '{m.Name}'");
        TempData["NewKey"] = MachineKeys.Format(m.Id, secret);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var m = await db.Machines.FindAsync(id);
        if (m is null) return NotFound();
        if (await db.Sessions.AnyAsync(s => s.MachineId == id))
        {
            Error("This PC has session history; disable it instead of deleting.");
            return RedirectToPage(new { id });
        }
        db.Machines.Remove(m);
        await db.SaveChangesAsync();
        await Audit.WriteAsync(Actor, "machine.delete", $"machine {id} '{m.Name}'");
        Flash($"Deleted PC '{m.Name}'.");
        return RedirectToPage("Index");
    }
}
