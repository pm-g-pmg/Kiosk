using Kiosk.Agent.Core;

namespace Kiosk.Agent.Service;

/// <summary>
/// "KioskAgent.exe --demo": runs the agent as a normal console program with an in-memory backend and
/// filtering off, so the kiosk UI can be tried on any Windows PC. Nothing is installed or stored.
/// Then start KioskClient.exe and sign in with demo / demo (5 min) or short / short (1 min).
/// Close the window (or Ctrl+C) to stop; the kiosk UI then shows "Connecting…" and stays locked.
/// </summary>
internal static class DemoHost
{
    public static async Task RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args.Where(a => a != "--demo").ToArray(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });

        var opt = new AgentOptions
        {
            BackendUrl = "https://demo.invalid/",
            FilterMode = "Off",
            ClientExecutable = null,
            ReassertDefaultMinutes = 0,
        };
        builder.Services.AddSingleton(opt);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ISecretStore, MemorySecretStore>();
        builder.Services.AddSingleton<IBackendClient>(sp => new DemoBackend(sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<ITechloqSwitcher, NoFilterSwitcher>();
        builder.Services.AddSingleton(sp => new SessionManager(
            sp.GetRequiredService<IBackendClient>(), sp.GetRequiredService<ITechloqSwitcher>(),
            sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<TimeProvider>(), opt,
            sp.GetRequiredService<ILogger<SessionManager>>(), "demo"));
        builder.Services.AddSingleton(new PipeServerOptions { AllowCurrentUser = true });
        builder.Services.AddHostedService<AgentWorker>();
        builder.Services.AddHostedService<PipeServer>();

        Console.WriteLine("Café Kiosk — DEMO MODE (no server, filtering off). Start KioskClient.exe and sign in with demo / demo.");
        Console.WriteLine("Press Ctrl+C to stop.");
        await builder.Build().RunAsync();
    }
}
