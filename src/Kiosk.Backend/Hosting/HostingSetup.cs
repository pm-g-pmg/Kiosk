using System.Security.Cryptography.X509Certificates;
using Azure.Identity;
using Kiosk.Backend.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Hosting;

/// <summary>Reports how the Data Protection key ring is protected (shown on the dashboard).</summary>
public sealed record KeyRingStatus(string Storage, string Protection, bool IsProtected);

/// <summary>
/// Hosting choices, all driven by configuration so the same build runs on a café Windows PC,
/// a Linux server, Docker, or a cloud service.
/// </summary>
public static class HostingSetup
{
    /// <summary>Database:Provider = Sqlite (default) | Postgres | SqlServer; ConnectionStrings:Kiosk.</summary>
    public static IServiceCollection AddKioskDatabase(this IServiceCollection services)
    {
        // Read configuration when the context is built (not now), so later configuration sources apply.
        services.AddDbContext<KioskDb>((sp, o) =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var provider = (cfg["Database:Provider"] ?? "Sqlite").Trim().ToLowerInvariant();
            var cs = cfg.GetConnectionString("Kiosk");
            switch (provider)
            {
                case "sqlite":
                    o.UseSqlite(cs ?? "Data Source=kiosk.db");
                    break;
                case "postgres" or "postgresql" or "npgsql":
                    o.UseNpgsql(cs ?? throw new InvalidOperationException("ConnectionStrings:Kiosk is required for Postgres."));
                    break;
                case "sqlserver" or "mssql" or "azuresql":
                    o.UseSqlServer(cs ?? throw new InvalidOperationException("ConnectionStrings:Kiosk is required for SQL Server."),
                        x => x.EnableRetryOnFailure());
                    break;
                default:
                    throw new InvalidOperationException($"Unknown Database:Provider '{provider}'. Use Sqlite, Postgres or SqlServer.");
            }
        });
        return services;
    }

    /// <summary>
    /// The Data Protection key ring encrypts the Techloq profile passwords in the database.
    ///
    /// Storage (DataProtection:KeyStore): "Database" (default; works in stateless cloud containers)
    /// or "FileSystem" (DataProtection:KeyDirectory).
    ///
    /// Protection of the key ring, first match wins:
    ///   DataProtection:AzureKeyVaultKeyId   - Azure Key Vault key URI (managed identity / DefaultAzureCredential)
    ///   DataProtection:CertificateBase64    - PFX as base64 (env var / secret store friendly)
    ///   DataProtection:CertificatePath      - PFX file (+ CertificatePassword)
    ///   Windows + DataProtection:UseDpapi   - DPAPI machine scope (default on Windows)
    /// Without one of these the keys sit unencrypted next to the data they protect; the dashboard warns.
    /// </summary>
    public static KeyRingStatus AddKioskDataProtection(this IServiceCollection services, IConfiguration config)
    {
        var dp = services.AddDataProtection().SetApplicationName("Kiosk.Backend");

        string storage;
        if (string.Equals(config["DataProtection:KeyStore"], "FileSystem", StringComparison.OrdinalIgnoreCase))
        {
            var dir = config["DataProtection:KeyDirectory"];
            if (string.IsNullOrWhiteSpace(dir)) dir = "keys";
            dp.PersistKeysToFileSystem(new DirectoryInfo(dir));
            storage = $"file system ({dir})";
        }
        else
        {
            dp.PersistKeysToDbContext<KioskDb>();
            storage = "database";
        }

        string protection;
        var kv = config["DataProtection:AzureKeyVaultKeyId"];
        var certB64 = config["DataProtection:CertificateBase64"];
        var certPath = config["DataProtection:CertificatePath"];
        var certPw = config["DataProtection:CertificatePassword"];
        if (!string.IsNullOrWhiteSpace(kv))
        {
            dp.ProtectKeysWithAzureKeyVault(new Uri(kv), new DefaultAzureCredential());
            protection = "Azure Key Vault";
        }
        else if (!string.IsNullOrWhiteSpace(certB64))
        {
            dp.ProtectKeysWithCertificate(new X509Certificate2(Convert.FromBase64String(certB64), certPw, X509KeyStorageFlags.EphemeralKeySet));
            protection = "certificate";
        }
        else if (!string.IsNullOrWhiteSpace(certPath))
        {
            dp.ProtectKeysWithCertificate(new X509Certificate2(certPath, certPw));
            protection = "certificate";
        }
        else if (OperatingSystem.IsWindows() && config.GetValue("DataProtection:UseDpapi", true))
        {
            dp.ProtectKeysWithDpapi(protectToLocalMachine: true);
            protection = "Windows DPAPI";
        }
        else
        {
            protection = "none";
        }

        var status = new KeyRingStatus(storage, protection, protection != "none");
        services.AddSingleton(status);
        return status;
    }
}
