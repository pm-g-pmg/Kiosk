using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Principal;
using Kiosk.Agent.Core;

namespace Kiosk.Agent.Service;

internal static class AdminCommands
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Console.Error.WriteLine("Run this from an elevated (Administrator) prompt.");
            return 2;
        }
        switch (args[0])
        {
            case "--set-machine-key":
            {
                Console.Error.Write("Paste the machine key from the admin console and press Enter: ");
                var key = ReadSecretLine().Trim();
                if (!key.Contains('.') || key.Length < 20) { Console.Error.WriteLine("That doesn't look like a machine key."); return 1; }
                new DpapiSecretStore().Set(SecretNames.MachineKey, key);
                Console.Error.WriteLine("Machine key stored (DPAPI, SYSTEM/Administrators-only).");
                return 0;
            }
            case "--probe-techloq":
                return await ProbeTechloqAsync(args.Length > 1 ? args[1] : null);
            default:
                Console.Error.WriteLine("Commands: --set-machine-key | --probe-techloq [url]");
                return 1;
        }
    }

    /// <summary>
    /// Sends ONE request to the Techloq endpoint and prints status, headers and body — for capturing
    /// the failure response (use a deliberately wrong password) and confirming success behaviour.
    /// </summary>
    private static async Task<int> ProbeTechloqAsync(string? url)
    {
        url ??= "https://filter.techloq.com/api/session/login";
        Console.Error.Write("Techloq profile userName: ");
        var user = Console.ReadLine() ?? "";
        Console.Error.Write("Techloq profile password: ");
        var pass = ReadSecretLine();
        using var http = new HttpClient(TechloqSwitcher.CreateHandler());
        var sw = Stopwatch.StartNew();
        try
        {
            using var resp = await http.PostAsJsonAsync(url, new Dictionary<string, string> { ["userName"] = user, ["password"] = pass });
            Console.WriteLine($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}  ({sw.ElapsedMilliseconds} ms)");
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
                Console.WriteLine($"{h.Key}: {string.Join(", ", h.Value)}");
            Console.WriteLine();
            Console.WriteLine(await resp.Content.ReadAsStringAsync());
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Request failed after {sw.ElapsedMilliseconds} ms: {ex}");
            return 1;
        }
    }

    private static string ReadSecretLine()
    {
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var chars = new List<char>();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
            chars.Add(k.KeyChar);
        }
        Console.Error.WriteLine();
        return new string(chars.ToArray());
    }
}
