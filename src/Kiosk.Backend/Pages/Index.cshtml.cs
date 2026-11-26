using Kiosk.Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages;

public class IndexModel(KioskDb db) : AdminPageModel
{
    public List<SessionLog> ActiveSessions { get; set; } = [];
    public int MachinesOnline { get; set; }
    public int MachinesTotal { get; set; }
    public int PatronCount { get; set; }
    public int FailedToday { get; set; }
    public List<string> Warnings { get; set; } = [];

    public async Task OnGetAsync()
    {
        var now = DateTimeOffset.UtcNow;
        ActiveSessions = await db.Sessions.Include(s => s.Machine).Where(s => s.EndedAt == null)
            .OrderByDescending(s => s.StartedAt).ToListAsync();
        var machines = await db.Machines.ToListAsync();
        MachinesTotal = machines.Count;
        MachinesOnline = machines.Count(m => m.LastSeenAt > now.AddMinutes(-3));
        PatronCount = await db.Patrons.CountAsync();
        var since = now.AddDays(-1);
        FailedToday = await db.AuditEvents.CountAsync(a => a.Action == "signin.failed" && a.At > since);
        var switchFails = await db.AuditEvents.CountAsync(a => a.Action == "switch.failed" && a.At > since);
        if (switchFails > 0) Warnings.Add($"{switchFails} Techloq profile switch failure(s) in the last 24 h — see the audit log.");
        if (!await db.AdminUsers.AnyAsync()) Warnings.Add("No admin users.");
        if (!await db.Profiles.AnyAsync()) Warnings.Add("No Techloq profiles yet. Add the most-restrictive profile first, then register PCs.");
    }
}
