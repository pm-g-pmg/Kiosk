using Kiosk.Agent.Core;
using Kiosk.Contracts;

namespace Kiosk.Agent.Core.Tests;

public sealed class FakeSwitcher : ITechloqSwitcher
{
    public List<string> Applied { get; } = [];
    public string? Current { get; private set; }
    public Func<TechloqCredential, SwitchOutcome> Behaviour { get; set; } = _ => SwitchOutcome.Ok;

    public Task<SwitchOutcome> LoginAsync(TechloqCredential c, CancellationToken ct)
    {
        var r = Behaviour(c);
        Applied.Add(c.UserName + (r.Success ? "" : " (failed)"));
        if (r.Success) Current = c.UserName;
        else Current = "unknown";
        return Task.FromResult(r);
    }

    public Task<SwitchOutcome> LogoutAsync(CancellationToken ct) => Task.FromResult(SwitchOutcome.Ok);
}

public sealed class FakeBackend(Microsoft.Extensions.Time.Testing.FakeTimeProvider clock) : IBackendClient
{
    public static readonly TechloqCredential Default = new(1, "Strict", "strict-user", "strict-pass");
    public static readonly TechloqCredential Adult = new(2, "Adult", "adult-user", "adult-pass");

    public bool Down { get; set; }
    public Exception? StartError { get; set; }
    public SessionHeartbeatResponse? NextHeartbeat { get; set; }
    public int SessionMinutes { get; set; } = 60;
    public int? NetworkLossGraceSeconds { get; set; }
    public List<(long Id, string Reason)> Ended { get; } = [];
    public List<(long Id, bool Success)> SwitchResults { get; } = [];
    private long _nextId = 100;
    private DateTimeOffset _expiry;

    private void Check() { if (Down) throw new BackendUnavailableException("down"); }

    public Task<MachineBootResponse> BootAsync(string v, CancellationToken ct)
    { Check(); return Task.FromResult(new MachineBootResponse("PC-1", Default, 600, 0) { NetworkLossGraceSeconds = NetworkLossGraceSeconds }); }

    public Task<MachineBootResponse> GetConfigAsync(CancellationToken ct)
    { Check(); return Task.FromResult(new MachineBootResponse("PC-1", Default, 600, 0)); }

    public Task<StartSessionResponse> StartSessionAsync(string u, string p, CancellationToken ct)
    {
        Check();
        if (StartError is not null) throw StartError;
        _expiry = clock.GetUtcNow().AddMinutes(SessionMinutes);
        return Task.FromResult(new StartSessionResponse(_nextId++, "Bob", Adult, _expiry, 600));
    }

    public Task ReportSwitchResultAsync(long id, bool ok, string? err, CancellationToken ct)
    { Check(); SwitchResults.Add((id, ok)); return Task.CompletedTask; }

    public Task<SessionHeartbeatResponse> SessionHeartbeatAsync(long id, CancellationToken ct)
    {
        Check();
        return Task.FromResult(NextHeartbeat ?? new SessionHeartbeatResponse(clock.GetUtcNow() < _expiry, null, _expiry));
    }

    public Task EndSessionAsync(long id, string reason, string? err, CancellationToken ct)
    { Check(); Ended.Add((id, reason)); return Task.CompletedTask; }
}

public sealed class MemorySecrets : ISecretStore
{
    public Dictionary<string, string> Values { get; } = new() { [SecretNames.MachineKey] = "1.secret" };
    public string? Get(string name) => Values.GetValueOrDefault(name);
    public void Set(string name, string? value) { if (value is null) Values.Remove(name); else Values[name] = value; }
}
