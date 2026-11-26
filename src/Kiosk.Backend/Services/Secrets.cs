using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace Kiosk.Backend.Services;

/// <summary>Encrypts Techloq profile passwords at rest (ASP.NET Core Data Protection).</summary>
public sealed class ProfileSecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Kiosk.TechloqProfilePassword.v1");

    public string Protect(string plaintext) => _protector.Protect(plaintext);
    public string Unprotect(string ciphertext) => _protector.Unprotect(ciphertext);
}

/// <summary>PBKDF2 password hashing for patrons and admins (ASP.NET Core Identity's hasher).</summary>
public sealed class PasswordService
{
    private readonly PasswordHasher<object> _hasher = new();
    private static readonly object Subject = new();

    public string Hash(string password) => _hasher.HashPassword(Subject, password);

    public bool Verify(string hash, string password) =>
        _hasher.VerifyHashedPassword(Subject, hash, password) != PasswordVerificationResult.Failed;

    /// <summary>A precomputed hash used to keep timing uniform when the username doesn't exist.</summary>
    public string DummyHash { get; } = new PasswordHasher<object>().HashPassword(Subject, Guid.NewGuid().ToString());
}

/// <summary>Machine API keys: "&lt;machineId&gt;.&lt;256-bit random secret&gt;". Only the SHA-256 is stored.</summary>
public static class MachineKeys
{
    public static string NewSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public static string Format(int machineId, string secret) => $"{machineId}.{secret}";

    public static bool TryParse(string? header, out int machineId, out string secret)
    {
        machineId = 0; secret = "";
        if (string.IsNullOrWhiteSpace(header)) return false;
        var dot = header.IndexOf('.');
        if (dot <= 0 || dot == header.Length - 1) return false;
        if (!int.TryParse(header.AsSpan(0, dot), out machineId)) return false;
        secret = header[(dot + 1)..];
        return true;
    }

    public static bool Matches(string storedHash, string secret) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(storedHash), Encoding.ASCII.GetBytes(Hash(secret)));
}
