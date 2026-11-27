using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Kiosk.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kiosk.Backend.Tests;

public class BackendFactory : WebApplicationFactory<Program>
{
    /// <summary>Extra configuration for derived factories.</summary>
    protected virtual Dictionary<string, string?> Extra => new() { ["Admin:Require2FA"] = "false" };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiosk-tests-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_dir);
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Kiosk"] = $"Data Source={Path.Combine(_dir, "test.db")}",
            ["DataProtection:KeyDirectory"] = Path.Combine(_dir, "keys"),
            ["Admin:InitialUsername"] = "admin",
            ["Admin:InitialPassword"] = "correct-horse-battery",
            ["Database:Provider"] = Environment.GetEnvironmentVariable("KIOSK_TEST_DB_PROVIDER") ?? "Sqlite",
        }).AddInMemoryCollection(Extra));
        var pg = Environment.GetEnvironmentVariable("KIOSK_TEST_PG");
        if (pg is not null)
        {
            // Run the whole suite against PostgreSQL: one fresh database per factory.
            var db = "kiosk_test_" + Guid.NewGuid().ToString("N")[..12];
            builder.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "Postgres",
                ["ConnectionStrings:Kiosk"] = $"{pg};Database={db}",
            }));
        }
    }

    public record Fixture(HttpClient Machine, int MachineId, int StrictId, int AdultId);

    /// <summary>Creates strict + adult profiles, one machine (default strict), and patron bob (adult).</summary>
    public async Task<Fixture> SeedAsync(string machineName = "PC-1", string? patron = "bob")
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KioskDb>();
        var prot = scope.ServiceProvider.GetRequiredService<ProfileSecretProtector>();
        var pw = scope.ServiceProvider.GetRequiredService<PasswordService>();
        var now = DateTimeOffset.UtcNow;

        var strict = db.Profiles.FirstOrDefault(p => p.Label == "Strict");
        if (strict is null)
        {
            strict = new TechloqProfile { Label = "Strict", TechloqUserName = "strict-user", EncryptedPassword = prot.Protect("strict-pass"), RestrictionLevel = 10, CreatedAt = now, UpdatedAt = now };
            db.Profiles.Add(strict);
        }
        var adult = db.Profiles.FirstOrDefault(p => p.Label == "Adult");
        if (adult is null)
        {
            adult = new TechloqProfile { Label = "Adult", TechloqUserName = "adult-user", EncryptedPassword = prot.Protect("adult-pass"), RestrictionLevel = 1, CreatedAt = now, UpdatedAt = now };
            db.Profiles.Add(adult);
        }
        await db.SaveChangesAsync();

        var secret = MachineKeys.NewSecret();
        var m = new Machine { Name = machineName, DefaultProfileId = strict.Id, ApiKeyHash = MachineKeys.Hash(secret), CreatedAt = now };
        db.Machines.Add(m);
        if (patron is not null && !db.Patrons.Any(p => p.Username == patron))
            db.Patrons.Add(new Patron { DisplayName = "Bob B", Username = patron, PasswordHash = pw.Hash("bobpass"), TechloqProfileId = adult.Id, CreatedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync();

        var client = CreateClient();
        client.DefaultRequestHeaders.Add(MachineAuth.HeaderName, MachineKeys.Format(m.Id, secret));
        return new Fixture(client, m.Id, strict.Id, adult.Id);
    }

    public async Task WithDbAsync(Func<KioskDb, Task> action)
    {
        using var scope = Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<KioskDb>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(_dir, true); } catch { }
    }
}
