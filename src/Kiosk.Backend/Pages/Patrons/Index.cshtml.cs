using Kiosk.Backend.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Patrons;

public class IndexModel(KioskDb db) : AdminPageModel
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    public List<Patron> Patrons { get; set; } = [];

    public async Task OnGetAsync()
    {
        var query = db.Patrons.Include(p => p.TechloqProfile).AsQueryable();
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var q = Q.Trim().ToLower();
            query = query.Where(p => p.Username.Contains(q) || p.DisplayName.ToLower().Contains(q));
        }
        if (Enum.TryParse<PatronStatus>(Status, out var st)) query = query.Where(p => p.Status == st);
        Patrons = await query.OrderBy(p => p.DisplayName).Take(500).ToListAsync();
    }
}
