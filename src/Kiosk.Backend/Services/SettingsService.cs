using Kiosk.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kiosk.Backend.Services;

public sealed class SettingsService(KioskDb db, IOptions<KioskOptions> defaults)
{
    /// <summary>Returns the settings row, creating it from appsettings defaults on first use.</summary>
    public async Task<KioskSettings> GetAsync()
    {
        var s = await db.Settings.SingleOrDefaultAsync(x => x.Id == 1);
        if (s is not null) return s;
        var d = defaults.Value;
        s = new KioskSettings
        {
            Id = 1,
            DefaultSessionMinutes = d.DefaultSessionMinutes,
            IdleTimeoutSeconds = d.IdleTimeoutSeconds,
            IdleWarningSeconds = d.IdleWarningSeconds,
            MaxFailedSignIns = d.MaxFailedSignIns,
            LockoutMinutes = d.LockoutMinutes,
            NetworkLossGraceSeconds = d.NetworkLossGraceSeconds,
            StaleSessionMinutes = d.StaleSessionMinutes,
            AllowConcurrentSessions = d.AllowConcurrentSessions,
            UpdatedAt = DateTimeOffset.UtcNow,
            UpdatedBy = "defaults",
        };
        db.Settings.Add(s);
        await db.SaveChangesAsync();
        return s;
    }
}
