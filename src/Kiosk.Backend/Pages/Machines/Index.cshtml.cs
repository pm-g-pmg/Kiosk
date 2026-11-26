using Kiosk.Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Machines;

public class IndexModel(KioskDb db) : AdminPageModel
{
    public List<Machine> Machines { get; set; } = [];
    public int MaxLevel { get; set; }

    public async Task OnGetAsync()
    {
        Machines = await db.Machines.Include(m => m.DefaultProfile).OrderBy(m => m.Name).ToListAsync();
        MaxLevel = await db.Profiles.MaxAsync(p => (int?)p.RestrictionLevel) ?? 0;
    }
}
