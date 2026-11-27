using System.Text.Json;
using Kiosk.Contracts;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent.Core;

/// <summary>
/// The agent's session state machine. Owns the machine's Techloq profile.
///
/// Invariant: the patron's profile is applied ONLY while State == Active. Every other path
/// (sign-out, timeout, UI loss, backend refusal, network loss, service start/stop, any error)
/// goes through <see cref="RevertAsync"/>, which applies the machine's default (most restrictive)
/// profile and, if it can't confirm that, holds the machine in Faulted (locked) and keeps retrying.
/// </summary>
public sealed class SessionManager
{
    private readonly IBackendClient _backend;
    private readonly ITechloqSwitcher _techloq;
    private readonly ISecretStore _secrets;
    private readonly TimeProvider _clock;
    private readonly AgentOptions _opt;
    private readonly ILogger _log;
    private readonly string _agentVersion;

    /// <summary>Serialises all state transitions and Techloq calls.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>Guards the small fields read by Status/Heartbeat without taking the gate.</summary>
    private readonly object _sync = new();

    private KioskState _state = KioskState.Reverting;
    private ActiveSession? _session;
    private TechloqCredential? _defaultCred;
    private int _idleTimeoutSeconds = 600;
    // Operator settings: start from local config, then follow what the server sends.
    private int _idleWarningSeconds;
    private int _graceSeconds;
    private bool _booted;
    private DateTimeOffset _lastUiHeartbeat;
    private int _uiIdleSeconds;
    private DateTimeOffset _lastConfigRefresh = DateTimeOffset.MinValue;
    private DateTimeOffset _lastDefaultApplied = DateTimeOffset.MinValue;
    private DateTimeOffset _lastRevertAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset? _lastSessionStartedAt;
    private string? _lockMessage;
    private DateTimeOffset _lockMessageUntil;
    private readonly List<PendingEnd> _pendingEnds = [];

    private sealed class ActiveSession
    {
        public required long Id { get; init; }
        public required string DisplayName { get; init; }
        public required DateTimeOffset ExpiresAt { get; set; }
        public required DateTimeOffset StartedAt { get; init; }
        public DateTimeOffset LastBackendContact { get; set; }
        public DateTimeOffset LastBackendHeartbeatAttempt { get; set; }
    }

    private sealed record PendingEnd(long SessionId, string Reason, string? Error);

    public SessionManager(IBackendClient backend, ITechloqSwitcher techloq, ISecretStore secrets,
        TimeProvider clock, AgentOptions options, ILogger<SessionManager> log, string agentVersion = "dev")
    {
        _backend = backend; _techloq = techloq; _secrets = secrets; _clock = clock; _opt = options; _log = log;
        _agentVersion = agentVersion;
        _idleWarningSeconds = options.IdleWarningSeconds;
        _graceSeconds = options.BackendGraceSeconds;
    }

    public KioskState State { get { lock (_sync) return _state; } }
    public long? CurrentSessionId { get { lock (_sync) return _session?.Id; } }
    private DateTimeOffset Now => _clock.GetUtcNow();

    // ------------------------------------------------------------------------------------------
    // Lifecycle
    // ------------------------------------------------------------------------------------------

    /// <summary>Service start (incl. after reboot or crash): always revert to the default profile first.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            LoadCachedDefault();
            await TryBootAsync(ct);
            await RevertCoreAsync(ct);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Service stop / system shutdown: end any session and revert.</summary>
    public async Task ShutdownAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_session is not null) await EndSessionCoreAsync("agent_shutdown", null, "", ct);
            else await RevertCoreAsync(ct);
            await FlushPendingEndsAsync(ct);
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------------------------------
    // Requests from the kiosk UI
    // ------------------------------------------------------------------------------------------

    public async Task<AgentResponse> HandleAsync(AgentRequest req, CancellationToken ct)
    {
        switch (req.Type)
        {
            case AgentRequestType.Heartbeat:
                lock (_sync)
                {
                    _lastUiHeartbeat = Now;
                    _uiIdleSeconds = Math.Max(0, req.IdleSeconds ?? 0);
                }
                return Snapshot(true);
            case AgentRequestType.Status:
                return Snapshot(true);
            case AgentRequestType.SignIn:
                return await SignInAsync(req.Username ?? "", req.Password ?? "", ct);
            case AgentRequestType.SignOut:
                return await SignOutAsync(ct);
            default:
                return Snapshot(false, "Unknown request.");
        }
    }

    private async Task<AgentResponse> SignInAsync(string username, string password, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return Snapshot(false, "Enter your username and password.");

        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(1), ct))
            return Snapshot(false, "Please wait…");
        try
        {
            var state = State;
            if (state == KioskState.Active) return Snapshot(false, "Someone is already signed in.");
            if (state != KioskState.Locked)
                return Snapshot(false, "This PC isn't ready yet. Please wait a moment or ask the front desk.");

            SetState(KioskState.SigningIn);
            ClearLockMessage();

            StartSessionResponse start;
            try
            {
                start = await _backend.StartSessionAsync(username.Trim(), password, ct);
            }
            catch (BackendRejectedException ex)
            {
                SetState(KioskState.Locked);
                _log.LogInformation("Sign-in refused for '{User}': {Code}", username, ex.Code);
                return Snapshot(false, ex.Message);
            }
            catch (BackendUnavailableException ex)
            {
                SetState(KioskState.Locked);
                _log.LogWarning(ex, "Sign-in failed: backend unavailable");
                return Snapshot(false, "Can't reach the café server. Please try again or ask the front desk.");
            }

            var outcome = await SafeSwitchAsync(start.Profile, ct);
            if (!outcome.Success)
            {
                await TryBackendAsync(() => _backend.ReportSwitchResultAsync(start.SessionId, false, outcome.Error, ct));
                QueueEnd(start.SessionId, "switch_failed", outcome.Error);
                // The failed attempt may have left Techloq in an unknown state: re-apply the default.
                await RevertCoreAsync(ct);
                await FlushPendingEndsAsync(ct);
                return Snapshot(false, "Couldn't apply your settings to this PC. Please ask the front desk.");
            }

            lock (_sync)
            {
                _session = new ActiveSession
                {
                    Id = start.SessionId,
                    DisplayName = start.DisplayName,
                    ExpiresAt = start.ExpiresAt,
                    StartedAt = Now,
                    LastBackendContact = Now,
                    LastBackendHeartbeatAttempt = Now,
                };
                _idleTimeoutSeconds = start.IdleTimeoutSeconds;
                if (start.IdleWarningSeconds is int w) _idleWarningSeconds = w;
                if (start.NetworkLossGraceSeconds is int g) _graceSeconds = g;
                _lastUiHeartbeat = Now;
                _uiIdleSeconds = 0;
                _lastSessionStartedAt = _session.StartedAt;
                _state = KioskState.Active;
            }
            _log.LogInformation("Session {Id} started for {Name}, profile '{Label}', until {Expiry}",
                start.SessionId, start.DisplayName, start.Profile.Label, start.ExpiresAt);
            await TryBackendAsync(() => _backend.ReportSwitchResultAsync(start.SessionId, true, null, ct));
            return Snapshot(true);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Unexpected error during sign-in; reverting");
            await FailSafeAsync(ct);
            return Snapshot(false, "Something went wrong. Please try again.");
        }
        finally { _gate.Release(); }
    }

    private async Task<AgentResponse> SignOutAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_session is null) return Snapshot(true);
            await EndSessionCoreAsync("sign_out", null, "You have been signed out.", ct);
            await FlushPendingEndsAsync(ct);
            return Snapshot(true);
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------------------------------
    // Periodic enforcement (called every ~2 s by the host)
    // ------------------------------------------------------------------------------------------

    public async Task TickAsync(CancellationToken ct)
    {
        // Don't queue behind a sign-in in progress; the next tick will run.
        if (!await _gate.WaitAsync(0, ct)) return;
        try
        {
            var now = Now;
            if (_session is { } s)
            {
                string? reason = null, message = null;
                int idle;
                DateTimeOffset lastUi;
                lock (_sync) { idle = _uiIdleSeconds; lastUi = _lastUiHeartbeat; }
                var sinceUi = (now - lastUi).TotalSeconds;

                if (now >= s.ExpiresAt) { reason = "time_limit"; message = "Your session time is up."; }
                else if (sinceUi > _opt.UiHeartbeatTimeoutSeconds) { reason = "client_lost"; message = "You have been signed out."; }
                else if (idle + sinceUi >= _idleTimeoutSeconds) { reason = "idle"; message = "You were signed out due to inactivity."; }

                if (reason is null && (now - s.LastBackendHeartbeatAttempt).TotalSeconds >= _opt.SessionHeartbeatSeconds)
                {
                    s.LastBackendHeartbeatAttempt = now;
                    try
                    {
                        var hb = await _backend.SessionHeartbeatAsync(s.Id, ct);
                        s.LastBackendContact = now;
                        lock (_sync) s.ExpiresAt = hb.ExpiresAt;
                        if (!hb.Continue) { reason = "server_ended"; message = hb.Reason ?? "Your session has ended."; }
                    }
                    catch (BackendRejectedException ex)
                    {
                        // Session unknown to server, machine disabled, key revoked: fail safe.
                        reason = "server_rejected"; message = "Your session has ended.";
                        _log.LogWarning("Session heartbeat rejected: {Code} {Msg}", ex.Code, ex.Message);
                    }
                    catch (BackendUnavailableException ex)
                    {
                        _log.LogWarning("Session heartbeat failed: {Msg}", ex.Message);
                    }
                }
                if (reason is null && (now - s.LastBackendContact).TotalSeconds > _graceSeconds)
                {
                    reason = "network_lost";
                    message = "Lost connection to the café server. You have been signed out.";
                }

                if (reason is not null)
                {
                    _log.LogInformation("Ending session {Id}: {Reason}", s.Id, reason);
                    await EndSessionCoreAsync(reason, null, message, ct);
                }
            }
            else
            {
                if (!_booted) await TryBootAsync(ct);

                if ((now - _lastConfigRefresh).TotalSeconds >= _opt.ConfigRefreshSeconds)
                    await RefreshConfigAsync(ct);

                var st = State;
                if (st is KioskState.Faulted or KioskState.Reverting &&
                    (now - _lastRevertAttempt).TotalSeconds >= _opt.RevertRetrySeconds)
                {
                    await RevertCoreAsync(ct);
                }
                else if (st == KioskState.Locked && _opt.ReassertDefaultMinutes > 0 &&
                         (now - _lastDefaultApplied).TotalMinutes >= _opt.ReassertDefaultMinutes)
                {
                    await RevertCoreAsync(ct);
                }
            }

            await FlushPendingEndsAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Unexpected error in tick; failing safe");
            await FailSafeAsync(ct);
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------------------------------
    // Internals (call only while holding _gate)
    // ------------------------------------------------------------------------------------------

    private async Task EndSessionCoreAsync(string reason, string? error, string? message, CancellationToken ct)
    {
        var s = _session;
        lock (_sync) { _session = null; }
        // Revert FIRST — the backend call is best-effort and must never delay the fail-safe.
        await RevertCoreAsync(ct);
        if (s is not null) QueueEnd(s.Id, reason, error);
        if (!string.IsNullOrEmpty(message)) SetLockMessage(message);
    }

    /// <summary>Apply the default (most restrictive) profile. Locked on success, Faulted otherwise.</summary>
    private async Task RevertCoreAsync(CancellationToken ct)
    {
        SetState(KioskState.Reverting);
        _lastRevertAttempt = Now;
        var cred = _defaultCred;
        if (cred is null)
        {
            _log.LogError("No default profile known (backend unreachable and nothing cached). PC stays locked.");
            SetState(KioskState.Faulted);
            return;
        }

        var logout = await SafeLogoutAsync(ct);
        if (!logout.Success) _log.LogWarning("Techloq logout failed (continuing with default login): {Err}", logout.Error);

        var outcome = await SafeSwitchAsync(cred, ct);
        if (outcome.Success)
        {
            _lastDefaultApplied = Now;
            SetState(KioskState.Locked);
        }
        else
        {
            _log.LogError("Could not apply default profile '{Label}': {Err}. PC stays locked; retrying.", cred.Label, outcome.Error);
            SetState(KioskState.Faulted);
        }
    }

    private async Task FailSafeAsync(CancellationToken ct)
    {
        try
        {
            if (_session is not null) await EndSessionCoreAsync("agent_error", "unexpected agent error", "You have been signed out.", ct);
            else await RevertCoreAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogCritical(ex, "Fail-safe revert threw");
            lock (_sync) { _session = null; _state = KioskState.Faulted; }
        }
    }

    private async Task<SwitchOutcome> SafeSwitchAsync(TechloqCredential cred, CancellationToken ct)
    {
        try { return await _techloq.LoginAsync(cred, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return SwitchOutcome.Fail(ex.Message); }
    }

    private async Task<SwitchOutcome> SafeLogoutAsync(CancellationToken ct)
    {
        try { return await _techloq.LogoutAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return SwitchOutcome.Fail(ex.Message); }
    }

    private async Task TryBootAsync(CancellationToken ct)
    {
        try
        {
            var boot = await _backend.BootAsync(_agentVersion, ct);
            _booted = true;
            ApplyConfig(boot);
            _log.LogInformation("Registered with backend as '{Name}'; closed {N} stale session(s)", boot.MachineName, boot.ClosedStaleSessions);
        }
        catch (Exception ex) when (ex is BackendRejectedException or BackendUnavailableException)
        {
            _log.LogWarning("Backend boot failed ({Msg}); using cached default profile if available", ex.Message);
        }
    }

    private async Task RefreshConfigAsync(CancellationToken ct)
    {
        _lastConfigRefresh = Now;
        try
        {
            var previous = _defaultCred;
            ApplyConfig(await _backend.GetConfigAsync(ct));
            var changed = previous is null || previous.ProfileId != _defaultCred!.ProfileId
                          || previous.UserName != _defaultCred.UserName || previous.Password != _defaultCred.Password;
            if (changed && State == KioskState.Locked)
            {
                _log.LogInformation("Default profile changed to '{Label}'; applying", _defaultCred!.Label);
                await RevertCoreAsync(ct);
            }
        }
        catch (Exception ex) when (ex is BackendRejectedException or BackendUnavailableException)
        {
            _log.LogWarning("Config refresh failed: {Msg}", ex.Message);
        }
    }

    private void ApplyConfig(MachineBootResponse cfg)
    {
        _defaultCred = cfg.DefaultProfile;
        _idleTimeoutSeconds = cfg.IdleTimeoutSeconds;
        if (cfg.IdleWarningSeconds is int w) _idleWarningSeconds = w;
        if (cfg.NetworkLossGraceSeconds is int g) _graceSeconds = g;
        _lastConfigRefresh = Now;
        try
        {
            // Cached so the machine can still revert while the backend is down.
            _secrets.Set(SecretNames.DefaultProfile, JsonSerializer.Serialize(cfg.DefaultProfile));
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not cache default profile"); }
    }

    private void LoadCachedDefault()
    {
        try
        {
            var json = _secrets.Get(SecretNames.DefaultProfile);
            if (json is not null) _defaultCred = JsonSerializer.Deserialize<TechloqCredential>(json);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Cached default profile unreadable"); }
    }

    private void QueueEnd(long sessionId, string reason, string? error) =>
        _pendingEnds.Add(new PendingEnd(sessionId, reason, error));

    private async Task FlushPendingEndsAsync(CancellationToken ct)
    {
        while (_pendingEnds.Count > 0)
        {
            var p = _pendingEnds[0];
            try
            {
                await _backend.EndSessionAsync(p.SessionId, p.Reason, p.Error, ct);
            }
            catch (BackendRejectedException) { /* session unknown/closed: drop */ }
            catch (BackendUnavailableException) { return; } // retry on a later tick
            _pendingEnds.RemoveAt(0);
        }
    }

    private static async Task TryBackendAsync(Func<Task> call)
    {
        try { await call(); }
        catch (Exception ex) when (ex is BackendRejectedException or BackendUnavailableException) { /* best effort */ }
    }

    private void SetState(KioskState s) { lock (_sync) _state = s; }

    private void SetLockMessage(string msg)
    {
        lock (_sync) { _lockMessage = msg; _lockMessageUntil = Now.AddSeconds(_opt.EndMessageSeconds); }
    }

    private void ClearLockMessage() { lock (_sync) _lockMessage = null; }

    private AgentResponse Snapshot(bool ok, string? message = null)
    {
        lock (_sync)
        {
            var info = message;
            if (info is null && _state != KioskState.Active && _lockMessage is not null && Now < _lockMessageUntil)
                info = _lockMessage;
            if (info is null && _state == KioskState.Faulted)
                info = "This PC is temporarily unavailable. Please ask the front desk.";
            return new AgentResponse(
                ok, _state, info,
                _session?.DisplayName,
                _session?.ExpiresAt,
                _session is null ? null : _idleTimeoutSeconds,
                _session is null ? null : Math.Max(0, _idleTimeoutSeconds - _idleWarningSeconds),
                _session?.StartedAt ?? _lastSessionStartedAt);
        }
    }
}
