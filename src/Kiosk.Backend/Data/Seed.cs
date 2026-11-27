using Kiosk.Backend.Services;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Data;

public static class Seed
{
    public static async Task InitializeAsync(IServiceProvider sp, IConfiguration config, ILogger log)
    {
        var db = sp.GetRequiredService<KioskDb>();
        await db.Database.EnsureCreatedAsync();
        await sp.GetRequiredService<SettingsService>().GetAsync();

        if (!await db.AdminUsers.AnyAsync())
        {
            var user = config["Admin:InitialUsername"];
            var pass = config["Admin:InitialPassword"];
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(pass))
            {
                log.LogWarning("No admin users exist. Set Admin:InitialUsername and Admin:InitialPassword " +
                               "(e.g. env vars Admin__InitialUsername / Admin__InitialPassword) and restart.");
                return;
            }
            if (pass.Length < 12)
                throw new InvalidOperationException("Admin:InitialPassword must be at least 12 characters.");
            var hasher = sp.GetRequiredService<PasswordService>();
            db.AdminUsers.Add(new AdminUser
            {
                Username = user.Trim().ToLowerInvariant(),
                PasswordHash = hasher.Hash(pass),
                CreatedAt = DateTimeOffset.UtcNow,
            });
            db.AuditEvents.Add(new AuditEvent { At = DateTimeOffset.UtcNow, Actor = "system", Action = "admin.seeded", Details = user });
            await db.SaveChangesAsync();
            log.LogWarning("Created initial admin '{User}'. Remove Admin:InitialPassword from configuration now.", user);
        }
    }
}
