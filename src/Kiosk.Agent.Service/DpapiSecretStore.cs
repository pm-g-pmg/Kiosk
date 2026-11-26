using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Kiosk.Agent.Core;

namespace Kiosk.Agent.Service;

/// <summary>
/// Secrets in %ProgramData%\CafeKiosk\secrets, one file each, encrypted with DPAPI (LocalMachine scope).
/// The directory ACL allows ONLY SYSTEM and Administrators — that is the real barrier against the
/// patron (LocalMachine DPAPI alone can be decrypted by any local process that can read the file).
/// DPAPI additionally protects the files if the disk is copied off the machine.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CafeKiosk.Agent.Secrets.v1");
    private readonly string _dir;
    private readonly object _lock = new();

    public DpapiSecretStore(string? dir = null)
    {
        _dir = dir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CafeKiosk", "secrets");
        EnsureProtectedDirectory(_dir);
    }

    public string? Get(string name)
    {
        lock (_lock)
        {
            var path = PathFor(name);
            if (!File.Exists(path)) return null;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(plain);
        }
    }

    public void Set(string name, string? value)
    {
        lock (_lock)
        {
            var path = PathFor(name);
            if (value is null) { if (File.Exists(path)) File.Delete(path); return; }
            var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.LocalMachine);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, cipher);
            File.Move(tmp, path, overwrite: true);
        }
    }

    private string PathFor(string name)
    {
        if (name.Any(c => !char.IsLetterOrDigit(c) && c != '-')) throw new ArgumentException("bad secret name", nameof(name));
        return Path.Combine(_dir, name + ".bin");
    }

    public static void EnsureProtectedDirectory(string dir)
    {
        var info = Directory.CreateDirectory(dir);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false); // drop inherited (e.g. Users: read)
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        info.SetAccessControl(sec);
    }
}
