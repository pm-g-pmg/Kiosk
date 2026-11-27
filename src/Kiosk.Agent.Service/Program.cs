using System.Reflection;
using Kiosk.Agent.Core;
using Kiosk.Agent.Service;
using Kiosk.Contracts;
using Microsoft.Extensions.Options;

// ---- Demo mode: try the kiosk on any Windows PC, no server, no filter -----------------------------
//   KioskAgent.exe --demo                   then start KioskClient.exe; sign in with demo / demo
if (args.Contains("--demo"))
{
    await DemoHost.RunAsync(args);
    return 0;
}

// ---- Admin command-line tools (run from an elevated prompt) -------------------------------------
//   KioskAgent.exe --set-machine-key        read the machine key from stdin and store it (DPAPI, admin-only ACL)
//   KioskAgent.exe --probe-techloq          interactive: send one switch request and print the full response
//                                           (use to capture the not-yet-characterised failure/logout behaviour)
if (args.Length > 0 && args[0].StartsWith("--", StringComparison.Ordinal))
{
    return await AdminCommands.RunAsync(args);
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Services.AddWindowsService(o => o.ServiceName = "KioskAgent");

var agentOptions = builder.Configuration.GetSection(AgentOptions.Section).Get<AgentOptions>() ?? new AgentOptions();
if (!Uri.TryCreate(agentOptions.BackendUrl, UriKind.Absolute, out var backendUri))
    throw new InvalidOperationException("Agent:BackendUrl must be set to the backend's absolute URL.");
if (backendUri.Scheme != Uri.UriSchemeHttps && !backendUri.IsLoopback)
    throw new InvalidOperationException("Agent:BackendUrl must use https:// (credentials travel over this link).");

builder.Services.AddSingleton(agentOptions);
builder.Services.AddSingleton(Options.Create(agentOptions));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ISecretStore>(_ => new DpapiSecretStore());
if (agentOptions.FilteringOff)
    builder.Services.AddSingleton<ITechloqSwitcher, NoFilterSwitcher>();
else
    builder.Services.AddHttpClient<ITechloqSwitcher, TechloqSwitcher>()
        .ConfigurePrimaryHttpMessageHandler(TechloqSwitcher.CreateHandler);
builder.Services.AddHttpClient<IBackendClient, BackendClient>(c =>
{
    c.BaseAddress = new Uri(backendUri.ToString().TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton(sp => new SessionManager(
    sp.GetRequiredService<IBackendClient>(),
    sp.GetRequiredService<ITechloqSwitcher>(),
    sp.GetRequiredService<ISecretStore>(),
    sp.GetRequiredService<TimeProvider>(),
    agentOptions,
    sp.GetRequiredService<ILogger<SessionManager>>(),
    Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "dev"));
builder.Services.AddHostedService<AgentWorker>();
builder.Services.AddSingleton(new PipeServerOptions());
builder.Services.AddHostedService<PipeServer>();
builder.Services.AddHostedService<ClientLauncher>();

await builder.Build().RunAsync();
return 0;
