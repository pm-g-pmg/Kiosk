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
    public List<LauncherEntry> Launchers { get; set; } = [];

    public static ClientConfig Load()
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "client.json");
            if (File.Exists(path))
                return JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        }
        catch { /* fall back to defaults */ }
        return new ClientConfig();
    }
}
