using System.Diagnostics;
using Kiosk.Client;

namespace Kiosk.Windows.Tests;

public class CleanupTests
{
    private static string NewDir(string root, string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;

    private static void Junction(string link, string target)
    {
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "junction not created");
    }

    [Fact]
    public void Empties_folder_but_never_escapes_the_profile()
    {
        var root = Path.Combine(Path.GetTempPath(), "kiosk-clean-" + Guid.NewGuid().ToString("N"));
        var profile = NewDir(root, "profile");
        var outside = NewDir(root, "outside");
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "keep me");
        try
        {
            var downloads = NewDir(profile, "Downloads");
            File.WriteAllText(Path.Combine(downloads, "a.pdf"), "x");
            var sub = NewDir(downloads, "folder");
            File.WriteAllText(Path.Combine(sub, "b.txt"), "x");
            var ro = Path.Combine(downloads, "readonly.txt");
            File.WriteAllText(ro, "x");
            File.SetAttributes(ro, FileAttributes.ReadOnly);
            Junction(Path.Combine(downloads, "link-out"), outside);         // junction inside the folder
            Junction(Path.Combine(profile, "LinkedFolder"), outside);       // configured folder IS a junction

            Assert.Equal(4, SessionCleanup.EmptyFolder(downloads, profile));
            Assert.Empty(Directory.EnumerateFileSystemEntries(downloads));
            Assert.True(Directory.Exists(downloads), "the folder itself is kept");

            Assert.Equal(0, SessionCleanup.EmptyFolder(Path.Combine(profile, "LinkedFolder"), profile));
            Assert.Equal(0, SessionCleanup.EmptyFolder(outside, profile));          // outside the profile
            Assert.Equal(0, SessionCleanup.EmptyFolder(profile, profile));          // the profile root itself
            Assert.Equal(0, SessionCleanup.EmptyFolder(profile + "\\..\\outside", profile)); // traversal
            Assert.Equal(0, SessionCleanup.EmptyFolder(Path.Combine(profile, "Missing"), profile));

            Assert.Equal("keep me", File.ReadAllText(Path.Combine(outside, "precious.txt")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void Expands_environment_variables()
    {
        var root = Path.Combine(Path.GetTempPath(), "kiosk-env-" + Guid.NewGuid().ToString("N"));
        var dl = NewDir(root, "Downloads");
        File.WriteAllText(Path.Combine(dl, "f"), "x");
        Environment.SetEnvironmentVariable("KIOSK_TEST_PROFILE", root);
        try
        {
            Assert.Equal(1, SessionCleanup.EmptyFolder(@"%KIOSK_TEST_PROFILE%\Downloads", root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Cleanup_only_runs_as_the_configured_cafe_account()
    {
        Assert.False(SessionCleanup.IsAllowedFor(new ClientConfig { KioskUser = "" }, "Cafe"));
        Assert.False(SessionCleanup.IsAllowedFor(new ClientConfig { KioskUser = "Cafe" }, "Alice"));
        Assert.False(SessionCleanup.IsAllowedFor(new ClientConfig { KioskUser = "Cafe", CleanupOnSignOut = false }, "Cafe"));
        Assert.True(SessionCleanup.IsAllowedFor(new ClientConfig { KioskUser = " cafe " }, "Cafe"));
    }

    [Fact]
    public void Closes_only_processes_started_during_the_session()
    {
        var before = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        Thread.Sleep(3500);
        var since = DateTime.Now;
        Thread.Sleep(200);
        var during = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            // Keep everything except ping, so the test can't disturb anything else on the machine.
            var keep = Process.GetProcesses().Select(p => p.ProcessName).Where(n => !n.Equals("PING", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            SessionCleanup.CloseSessionProcesses(keep, since);
            Assert.True(during.WaitForExit(5000), "process started during the session must be closed");
            Assert.False(before.HasExited, "process running before the session must be left alone");
        }
        finally
        {
            try { before.Kill(); } catch { }
            try { during.Kill(); } catch { }
        }
    }

    [Fact]
    public void Default_client_json_parses_with_comments()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "client.json");
        Assert.True(File.Exists(path));
        var json = File.ReadAllText(path);
        var cfg = System.Text.Json.JsonSerializer.Deserialize<ClientConfig>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip })!;
        Assert.True(cfg.CleanupOnSignOut);
        Assert.Contains(@"%USERPROFILE%\Downloads", cfg.CleanupFolders);
        Assert.Contains("explorer", cfg.KeepRunning); // built-in default retained
    }
}
