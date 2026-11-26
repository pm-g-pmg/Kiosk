using Kiosk.Backend.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Sessions;

public class IndexModel(KioskDb db) : AdminPageModel
{
    [BindProperty(SupportsGet = true, Name = "patron")] public string? PatronFilter { get; set; }
    [BindProperty(SupportsGet = true)] public int? MachineId { get; set; }
    [BindProperty(SupportsGet = true)] public bool OpenOnly { get; set; }
    public List<SessionLog> Rows { get; set; } = [];
    public List<Machine> MachineList { get; set; } = [];

    public async Task OnGetAsync()
    {
        MachineList = await db.Machines.OrderBy(m => m.Name).ToListAsync();
        var q = db.Sessions.Include(s => s.Machine).AsQueryable();
        if (!string.IsNullOrWhiteSpace(PatronFilter)) q = q.Where(s => s.PatronUsername.Contains(PatronFilter.Trim().ToLower()));
        if (MachineId is int mid) q = q.Where(s => s.MachineId == mid);
        if (OpenOnly) q = q.Where(s => s.EndedAt == null);
        Rows = await q.OrderByDescending(s => s.StartedAt).Take(300).ToListAsync();
    }

    /// <summary>Operator "force sign-out": the PC's agent sees this on its next heartbeat (≤ ~30 s) and reverts.</summary>
    public async Task<IActionResult> OnPostForceEndAsync(long id)
    {
        var s = await db.Sessions.FindAsync(id);
        if (s is null) return NotFound();
        if (s.EndedAt is null)
        {
            s.EndRequested = true;
            await db.SaveChangesAsync();
            await Audit.WriteAsync(Actor, "session.force_end", $"session {s.Id} ({s.PatronUsername})");
            Flash($"{s.PatronUsername} will be signed out within ~30 seconds.");
        }
        var referer = Request.Headers.Referer.ToString();
        return Uri.TryCreate(referer, UriKind.Absolute, out var u) && u.Host == Request.Host.Host
            ? LocalRedirect(u.PathAndQuery) : RedirectToPage();
    }
}
