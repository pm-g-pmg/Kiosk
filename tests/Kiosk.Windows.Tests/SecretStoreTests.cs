using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Kiosk.Agent.Service;

namespace Kiosk.Windows.Tests;

public class SecretStoreTests
{
    [Fact]
    public void Round_trips_and_is_encrypted_and_admin_only()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kiosk-secrets-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiSecretStore(dir);
            store.Set("machine-key", "12.super-secret-value");
            Assert.Equal("12.super-secret-value", new DpapiSecretStore(dir).Get("machine-key"));

            var raw = File.ReadAllBytes(Path.Combine(dir, "machine-key.bin"));
            Assert.DoesNotContain("super-secret", Encoding.UTF8.GetString(raw));
            Assert.DoesNotContain("super-secret", Encoding.Unicode.GetString(raw));

            var acl = new DirectoryInfo(dir).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected, "inheritance must be disabled");
            var sids = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(r => r.AccessControlType == AccessControlType.Allow)
                .Select(r => ((SecurityIdentifier)r.IdentityReference).Value).Distinct().OrderBy(x => x).ToArray();
            Assert.Equal(new[] { "S-1-5-18", "S-1-5-32-544" }, sids); // SYSTEM, Administrators — no Users

            store.Set("machine-key", null);
            Assert.Null(store.Get("machine-key"));
            Assert.Throws<ArgumentException>(() => store.Get("..\\evil"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
