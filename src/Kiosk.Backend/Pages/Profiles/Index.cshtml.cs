using Kiosk.Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Pages.Profiles;

public class IndexModel(KioskDb db) : AdminPageModel
{
    public record Row(TechloqProfile Profile, int PatronCount, int MachineCount);
    public List<Row> Rows { get; set; } = [];

    public async Task OnGetAsync()
    {
        Rows = await db.Profiles.OrderByDescending(p => p.RestrictionLevel).ThenBy(p => p.Label)
            .Select(p => new Row(p,
                db.Patrons.Count(x => x.TechloqProfileId == p.Id),
                db.Machines.Count(m => m.DefaultProfileId == p.Id)))
            .ToListAsync();
    }
}
