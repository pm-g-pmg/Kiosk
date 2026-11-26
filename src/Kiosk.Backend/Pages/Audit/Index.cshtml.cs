using Kiosk.Backend.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Audit;

public class IndexModel(KioskDb db) : AdminPageModel
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public List<AuditEvent> Rows { get; set; } = [];

    public async Task OnGetAsync()
    {
        var q = db.AuditEvents.AsQueryable();
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var t = Q.Trim();
            q = q.Where(e => e.Actor.Contains(t) || e.Action.Contains(t) || (e.Details != null && e.Details.Contains(t)));
        }
        Rows = await q.OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(500).ToListAsync();
    }
}
