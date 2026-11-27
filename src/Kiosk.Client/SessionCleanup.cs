using System.Diagnostics;
using System.IO;

namespace Kiosk.Client;

/// <summary>
/// Privacy between patrons on the shared Windows account: after a session ends, close every program
/// the patron started and empty their folders (downloads, documents, browser profiles…).
///
/// SAFETY: nothing is closed or deleted unless the program runs as the café account named in
/// client.json ("KioskUser", written by install-agent.ps1). Running the kiosk on anyone else's
/// account (e.g. trying demo mode on your own PC) never wipes their files.
/// </summary>
public static class SessionCleanup
{
    public static bool IsAllowedFor(ClientConfig cfg, string currentUser) =>
        cfg.CleanupOnSignOut && !string.IsNullOrWhiteSpace(cfg.KioskUser) &&
        string.Equals(cfg.KioskUser.Trim(), currentUser, StringComparison.OrdinalIgnoreCase);

    /// <param name="sessionStartedAt">Processes started after this are closed; null = files only.</param>
    public static void Run(ClientConfig cfg, DateTimeOffset? sessionStartedAt)
    {
        if (!IsAllowedFor(cfg, Environment.UserName))
        {
            ClientLog.Write($"Cleanup skipped: running as '{Environment.UserName}', KioskUser is '{cfg.KioskUser}'.");
            return;
        }
        if (sessionStartedAt is { } since)
        {
            var closed = CloseSessionProcesses(cfg.KeepRunning, since.LocalDateTime);
            ClientLog.Write($"Cleanup: closed {closed} process(es) started since {since:u}.");
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var deleted = cfg.CleanupFolders.Sum(f => EmptyFolder(f, profile));
        ClientLog.Write($"Cleanup: deleted {deleted} item(s).");
    }

    /// <summary>Kills processes in this Windows session started after <paramref name="since"/>, except the keep-list.</summary>
    public static int CloseSessionProcesses(IEnumerable<string> keepRunning, DateTime since)
    {
        using var me = Process.GetCurrentProcess();
        var keep = new HashSet<string>(keepRunning, StringComparer.OrdinalIgnoreCase) { me.ProcessName };
        var closed = 0;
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
                        if (p.StartTime < since.AddSeconds(-2)) continue; // was running before the patron signed in
                        p.Kill(entireProcessTree: true);
                        closed++;
                    }
                    catch { /* another user's / protected process, or already gone */ }
                }
            }
            Thread.Sleep(500);
        }
        return closed;
    }

    /// <summary>
    /// Deletes the CONTENTS of the folder (environment variables expanded). Only acts on folders strictly
    /// inside <paramref name="profileRoot"/>, and never follows junctions or symlinks out of it.
    /// Returns the number of top-level items removed.
    /// </summary>
    public static int EmptyFolder(string configured, string profileRoot)
    {
        var removed = 0;
        try
        {
            var path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured)).TrimEnd('\\', '/');
            var root = Path.GetFullPath(profileRoot).TrimEnd('\\', '/');
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path))
                return 0;
            // The folder itself must not be a link pointing elsewhere.
            if (new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint)) return 0;

            var dir = new DirectoryInfo(path);
            foreach (var f in dir.EnumerateFiles())
                try { f.Attributes = FileAttributes.Normal; f.Delete(); removed++; } catch { /* in use */ }
            foreach (var d in dir.EnumerateDirectories())
            {
                try
                {
                    if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) d.Delete(); // removes the link only
                    else DeleteTree(d);
                    removed++;
                }
                catch { /* in use */ }
            }
        }
        catch { }
        return removed;
    }

    private static void DeleteTree(DirectoryInfo d)
    {
        foreach (var f in d.EnumerateFiles())
            try { f.Attributes = FileAttributes.Normal; f.Delete(); } catch { }
        foreach (var sub in d.EnumerateDirectories())
        {
            if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) { try { sub.Delete(); } catch { } }
            else DeleteTree(sub);
        }
        d.Delete(recursive: false);
    }
}

/// <summary>Small diagnostic log: %LOCALAPPDATA%\CafeKiosk\client.log (capped at 1 MB).</summary>
public static class ClientLog
{
    private static readonly object Lock = new();
    private static readonly string PathName = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CafeKiosk", "client.log");

    public static void Write(string message)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
                if (File.Exists(PathName) && new FileInfo(PathName).Length > 1_000_000)
                    File.Move(PathName, PathName + ".old", overwrite: true);
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
