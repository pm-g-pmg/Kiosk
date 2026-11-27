using System.IO;
using System.Text.Json;

namespace Kiosk.Client;

public sealed class LauncherEntry
{
    public string Label { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
}

/// <summary>Non-secret UI settings (client.json next to the exe; install dir is admin-writable only).</summary>
public sealed class ClientConfig
{
    public string CafeName { get; set; } = "Internet Café";

    /// <summary>Optional shortcut buttons on the session bar (patrons can also use the normal Start menu).</summary>
    public List<LauncherEntry> Launchers { get; set; } = [];

    /// <summary>
    /// The café's shared Windows account (set by install-agent.ps1). Sign-out cleanup ONLY runs when the
    /// kiosk is running as this account — never on anyone else's.
    /// </summary>
    public string KioskUser { get; set; } = "";

    /// <summary>On sign-out: close everything the patron started and empty the folders below.</summary>
    public bool CleanupOnSignOut { get; set; } = true;

    /// <summary>
    /// Folders whose CONTENTS are deleted after each session (environment variables expanded).
    /// Only paths inside the shared user's profile are ever touched. Put shortcuts you want to keep on
    /// C:\Users\Public\Desktop, not the café user's own Desktop.
    /// </summary>
    public List<string> CleanupFolders { get; set; } =
    [
        @"%USERPROFILE%\Downloads",
        @"%USERPROFILE%\Desktop",
        @"%USERPROFILE%\Documents",
        @"%USERPROFILE%\Pictures",
        @"%USERPROFILE%\Videos",
        @"%USERPROFILE%\Music",
        @"%TEMP%",
        @"%LOCALAPPDATA%\Google\Chrome\User Data",
        @"%LOCALAPPDATA%\Microsoft\Edge\User Data",
        @"%APPDATA%\Mozilla\Firefox\Profiles",
        @"%APPDATA%\Microsoft\Windows\Recent",
    ];

    /// <summary>
    /// Process names (without .exe) never closed at sign-out, even if started during the session.
    /// ADD THE TECHLOQ CLIENT'S USER-SESSION PROCESSES HERE if it has any.
    /// </summary>
    public List<string> KeepRunning { get; set; } =
    [
        "KioskClient", "explorer", "sihost", "ctfmon", "dwm", "fontdrvhost", "winlogon", "csrss", "svchost",
        "RuntimeBroker", "dllhost", "taskhostw", "conhost", "TextInputHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "SearchHost", "SearchApp", "SecurityHealthSystray", "smartscreen",
        "ApplicationFrameHost", "SystemSettingsBroker", "UserOOBEBroker", "LockApp", "audiodg",
    ];

    public static ClientConfig Load()
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "client.json");
            if (File.Exists(path))
                return JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip }) ?? new();
        }
        catch { /* fall back to defaults */ }
        return new ClientConfig();
    }
}
