using Kiosk.Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages;

public class IndexModel(KioskDb db, Kiosk.Backend.Hosting.KeyRingStatus keyRing, IConfiguration config) : AdminPageModel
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
        var unfiltered = await db.Machines.Where(m => m.FilterMode == "Off" || m.FilterMode == "off").Select(m => m.Name).ToListAsync();
        if (unfiltered.Count > 0)
            Warnings.Add($"Filtering is OFF (pilot mode) on: {string.Join(", ", unfiltered)}. Patrons there are not filtered.");
        if (!keyRing.IsProtected)
            Warnings.Add("The encryption key for Techloq passwords is not itself protected. Configure a key-ring certificate, " +
                          "Azure Key Vault or Windows DPAPI (see docs/DEPLOYMENT.md).");
        if (!config.GetValue("Admin:Require2FA", true) && await db.AdminUsers.AnyAsync(a => a.TotpSecretEncrypted == null))
            Warnings.Add("Some operators sign in without two-factor authentication (Admins page).");
        if (!string.IsNullOrEmpty(config["Admin:InitialPassword"]))
            Warnings.Add("Remove Admin:InitialPassword / ADMIN_PASSWORD from the server configuration now that an operator exists.");
        if (!await db.Profiles.AnyAsync()) Warnings.Add("No Techloq profiles yet. Add the most-restrictive profile first, then register PCs.");
    }
}
