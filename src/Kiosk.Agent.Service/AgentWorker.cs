using Kiosk.Agent.Core;

namespace Kiosk.Agent.Service;

/// <summary>Drives the session manager: revert on start, enforce every 2 s, revert on stop.</summary>
public sealed class AgentWorker(SessionManager sessions, ILogger<AgentWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Fail safe on boot / after a crash: never resume a previous patron's profile.
        // Runs here (not in StartAsync) so a slow backend/Techloq can't exceed the SCM start timeout;
        // until it completes the state is Reverting, so the UI stays locked and sign-ins are refused.
        log.LogInformation("Kiosk agent starting; reverting to default profile");
        try { await sessions.InitializeAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) { log.LogError(ex, "Initial revert failed; will retry"); }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try { await sessions.TickAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Tick failed"); }
        }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        log.LogInformation("Kiosk agent stopping; reverting to default profile");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await sessions.ShutdownAsync(cts.Token);
        }
        catch (Exception ex) { log.LogError(ex, "Revert on shutdown failed"); }
        await base.StopAsync(ct);
    }
}
