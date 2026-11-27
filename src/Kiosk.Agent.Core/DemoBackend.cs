using Kiosk.Contracts;

namespace Kiosk.Agent.Core;

/// <summary>
/// In-memory stand-in for the backend, used by "KioskAgent.exe --demo" so the kiosk can be tried on any
/// Windows PC without a server. Accounts: demo / demo (5-minute sessions) and short / short (1 minute,
/// to see the time-up warning and sign-out quickly).
/// </summary>
public sealed class DemoBackend(TimeProvider clock, int idleTimeoutSeconds = 120) : IBackendClient
{
    private static readonly TechloqCredential Default = new(1, "Demo default", "demo-default", "unused");
    private static readonly TechloqCredential Patron = new(2, "Demo patron profile", "demo-patron", "unused");
    private readonly Dictionary<long, DateTimeOffset> _sessions = [];
    private readonly Dictionary<string, int> _failures = new(StringComparer.OrdinalIgnoreCase);
    private long _next = 1;

    private MachineBootResponse Config() =>
        new("Demo PC", Default, idleTimeoutSeconds, 0) { IdleWarningSeconds = 30, NetworkLossGraceSeconds = 120 };

    public Task<MachineBootResponse> BootAsync(string agentVersion, CancellationToken ct) => Task.FromResult(Config());
    public Task<MachineBootResponse> GetConfigAsync(CancellationToken ct) => Task.FromResult(Config());

    public Task<StartSessionResponse> StartSessionAsync(string username, string password, CancellationToken ct)
    {
        var minutes = (username.ToLowerInvariant(), password) switch
        {
            ("demo", "demo") => 5,
            ("short", "short") => 1,
            _ => 0,
        };
        if (minutes == 0)
        {
            var n = _failures[username] = _failures.GetValueOrDefault(username) + 1;
            if (n >= 5) throw new BackendRejectedException(423, ApiErrorCodes.LockedOut, "Too many failed attempts. Try again in 5 minute(s).");
            throw new BackendRejectedException(401, ApiErrorCodes.InvalidCredentials, "Incorrect username or password.");
        }
        _failures.Remove(username);
        var id = _next++;
        var expires = clock.GetUtcNow().AddMinutes(minutes);
        _sessions[id] = expires;
        return Task.FromResult(new StartSessionResponse(id, username == "short" ? "Short demo" : "Demo patron", Patron, expires, idleTimeoutSeconds)
        {
            IdleWarningSeconds = 30,
            NetworkLossGraceSeconds = 120,
        });
    }

    public Task ReportSwitchResultAsync(long sessionId, bool success, string? error, CancellationToken ct) => Task.CompletedTask;

    public Task<SessionHeartbeatResponse> SessionHeartbeatAsync(long sessionId, CancellationToken ct)
    {
        var exp = _sessions.GetValueOrDefault(sessionId);
        return Task.FromResult(new SessionHeartbeatResponse(clock.GetUtcNow() < exp, "Your session time is up.", exp));
    }

    public Task EndSessionAsync(long sessionId, string reason, string? error, CancellationToken ct)
    {
        _sessions.Remove(sessionId);
        return Task.CompletedTask;
    }
}

/// <summary>Non-persistent secret store for demo mode.</summary>
public sealed class MemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _v = new() { [SecretNames.MachineKey] = "demo.demo" };
    public string? Get(string name) { lock (_v) return _v.GetValueOrDefault(name); }
    public void Set(string name, string? value) { lock (_v) { if (value is null) _v.Remove(name); else _v[name] = value; } }
}
