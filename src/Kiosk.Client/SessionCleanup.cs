using System.Diagnostics;
using System.IO;

namespace Kiosk.Client;

/// <summary>
/// Privacy between patrons on the shared Windows account: after a session ends, close every program
/// the patron started and empty their folders (downloads, documents, browser profiles…).
/// </summary>
internal static class SessionCleanup
{
    /// <param name="sessionStartedAt">Processes started after this are closed; null = files only.</param>
    public static void Run(ClientConfig cfg, DateTimeOffset? sessionStartedAt)
    {
        if (!cfg.CleanupOnSignOut) return;
        if (sessionStartedAt is { } since) CloseSessionProcesses(cfg, since.LocalDateTime);
        foreach (var folder in cfg.CleanupFolders) EmptyFolder(folder);
        try { System.Windows.Clipboard.Clear(); } catch { }
    }

    private static void CloseSessionProcesses(ClientConfig cfg, DateTime since)
    {
        var me = Process.GetCurrentProcess();
        var keep = new HashSet<string>(cfg.KeepRunning, StringComparer.OrdinalIgnoreCase);
        // Two passes: browsers respawn helpers while shutting down.
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == me.Id || p.SessionId != me.SessionId || keep.Contains(p.ProcessName)) continue;
                        if (p.StartTime < since.AddSeconds(-2)) continue; // running before the patron signed in
                        p.Kill(entireProcessTree: true);
                    }
                    catch { /* other user's/protected process, or already gone */ }
                }
            }
            Thread.Sleep(500);
        }
    }

    private static void EmptyFolder(string configured)
    {
        try
        {
            var path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured)).TrimEnd('\\');
            var profile = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd('\\');
            // Safety: only strictly inside the café user's own profile.
            if (!path.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path)) return;
            var dir = new DirectoryInfo(path);
            foreach (var f in dir.EnumerateFiles())
                try { f.Attributes = FileAttributes.Normal; f.Delete(); } catch { }
            foreach (var d in dir.EnumerateDirectories())
            {
                // Don't follow junctions/symlinks out of the folder.
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) { try { d.Delete(); } catch { } continue; }
                try { d.Delete(recursive: true); } catch { }
            }
        }
        catch { }
    }
}
