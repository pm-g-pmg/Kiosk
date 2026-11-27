using Kiosk.Contracts;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent.Core;

/// <summary>FilterMode "Off" (pilot / demo): the kiosk runs normally but no filter profile is switched.</summary>
public sealed class NoFilterSwitcher(ILogger<NoFilterSwitcher> log) : ITechloqSwitcher
{
    public Task<SwitchOutcome> LoginAsync(TechloqCredential credential, CancellationToken ct)
    {
        log.LogWarning("Filtering is OFF (Agent:FilterMode=Off): not switching to profile '{Label}'", credential.Label);
        return Task.FromResult(SwitchOutcome.Ok);
    }

    public Task<SwitchOutcome> LogoutAsync(CancellationToken ct) => Task.FromResult(SwitchOutcome.Ok);
}
