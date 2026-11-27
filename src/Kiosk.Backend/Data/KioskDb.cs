using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Kiosk.Backend.Data;

public class KioskDb(DbContextOptions<KioskDb> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<Patron> Patrons => Set<Patron>();
    public DbSet<TechloqProfile> Profiles => Set<TechloqProfile>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<SessionLog> Sessions => Set<SessionLog>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<KioskSettings> Settings => Set<KioskSettings>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // SQLite can't order/compare DateTimeOffset natively; store as UTC ticks.
        b.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Patron>().HasIndex(p => p.Username).IsUnique();
        b.Entity<Patron>().HasOne(p => p.TechloqProfile).WithMany().OnDelete(DeleteBehavior.Restrict);
        b.Entity<AdminUser>().HasIndex(a => a.Username).IsUnique();
        b.Entity<Machine>().HasOne(m => m.DefaultProfile).WithMany().HasForeignKey(m => m.DefaultProfileId)
            .OnDelete(DeleteBehavior.Restrict);
        b.Entity<SessionLog>().HasOne(s => s.Patron).WithMany().OnDelete(DeleteBehavior.SetNull);
        b.Entity<SessionLog>().HasOne(s => s.Machine).WithMany().OnDelete(DeleteBehavior.Restrict);
        b.Entity<SessionLog>().HasIndex(s => new { s.MachineId, s.EndedAt });
        b.Entity<SessionLog>().HasIndex(s => s.StartedAt);
        b.Entity<AuditEvent>().HasIndex(a => a.At);
        b.Entity<KioskSettings>().Property(x => x.Id).ValueGeneratedNever();
    }
}
