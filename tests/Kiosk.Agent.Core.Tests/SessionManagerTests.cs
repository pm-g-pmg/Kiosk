using Kiosk.Agent.Core;
using Kiosk.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Kiosk.Agent.Core.Tests;

public class SessionManagerTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeSwitcher _techloq = new();
    private readonly MemorySecrets _secrets = new();
    private readonly FakeBackend _backend;
    private readonly AgentOptions _opt = new() { IdleWarningSeconds = 60 };
    private readonly SessionManager _sm;
    private static readonly CancellationToken Ct = CancellationToken.None;

    public SessionManagerTests()
    {
        _backend = new FakeBackend(_clock);
        _sm = new SessionManager(_backend, _techloq, _secrets, _clock, _opt, NullLogger<SessionManager>.Instance);
    }

    private Task<AgentResponse> SignIn() => _sm.HandleAsync(new AgentRequest(AgentRequestType.SignIn, "bob", "pw"), Ct);
    private Task<AgentResponse> Heartbeat(int idle = 0) => _sm.HandleAsync(new AgentRequest(AgentRequestType.Heartbeat, IdleSeconds: idle), Ct);

    /// <summary>Advance time in small steps, keeping the UI heartbeat alive, ticking each step.</summary>
    private async Task Run(TimeSpan span, int idle = 0, bool uiAlive = true)
    {
        var step = TimeSpan.FromSeconds(2);
        for (var t = TimeSpan.Zero; t < span; t += step)
        {
            _clock.Advance(step);
            if (uiAlive) await Heartbeat(idle == 0 ? 0 : idle + (int)t.TotalSeconds);
            await _sm.TickAsync(Ct);
        }
    }

    [Fact]
    public async Task Start_applies_default_profile_and_locks()
    {
        await _sm.InitializeAsync(Ct);
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.NotNull(_secrets.Get(SecretNames.DefaultProfile)); // cached for offline revert
    }

    [Fact]
    public async Task Start_offline_uses_cached_default()
    {
        await _sm.InitializeAsync(Ct);
        var sm2 = new SessionManager(_backend, _techloq, _secrets, _clock, _opt, NullLogger<SessionManager>.Instance);
        _backend.Down = true;
        _techloq.Applied.Clear();
        await sm2.InitializeAsync(Ct);
        Assert.Equal(KioskState.Locked, sm2.State);
        Assert.Equal(["strict-user"], _techloq.Applied);
    }

    [Fact]
    public async Task Start_offline_without_cache_is_faulted_and_refuses_sign_in()
    {
        _backend.Down = true;
        await _sm.InitializeAsync(Ct);
        Assert.Equal(KioskState.Faulted, _sm.State);
        _backend.Down = false;
        var r = await SignIn();
        Assert.False(r.Ok);
        Assert.Empty(_techloq.Applied);
    }

    [Fact]
    public async Task Faulted_recovers_when_backend_returns()
    {
        _backend.Down = true;
        await _sm.InitializeAsync(Ct);
        _backend.Down = false;
        await Run(TimeSpan.FromSeconds(_opt.RevertRetrySeconds + 4), uiAlive: false);
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
    }

    [Fact]
    public async Task Sign_in_switches_to_assigned_profile()
    {
        await _sm.InitializeAsync(Ct);
        var r = await SignIn();
        Assert.True(r.Ok);
        Assert.Equal(KioskState.Active, r.State);
        Assert.Equal("Bob", r.DisplayName);
        Assert.Equal("adult-user", _techloq.Current);
        Assert.Contains(_backend.SwitchResults, x => x.Success);
    }

    [Fact]
    public async Task Response_never_contains_profile_credentials()
    {
        await _sm.InitializeAsync(Ct);
        var r = await SignIn();
        var json = System.Text.Json.JsonSerializer.Serialize(r);
        Assert.DoesNotContain("adult-pass", json);
        Assert.DoesNotContain("adult-user", json);
    }

    [Fact]
    public async Task Rejected_sign_in_stays_locked_on_default()
    {
        await _sm.InitializeAsync(Ct);
        _backend.StartError = new BackendRejectedException(401, ApiErrorCodes.InvalidCredentials, "Incorrect username or password.");
        var r = await SignIn();
        Assert.False(r.Ok);
        Assert.Equal(KioskState.Locked, r.State);
        Assert.Equal("Incorrect username or password.", r.Message);
        Assert.Equal("strict-user", _techloq.Current);
    }

    [Fact]
    public async Task Failed_switch_reverts_to_default_and_ends_session()
    {
        await _sm.InitializeAsync(Ct);
        _techloq.Behaviour = c => c.UserName == "adult-user" ? SwitchOutcome.Fail("HTTP 401") : SwitchOutcome.Ok;
        var r = await SignIn();
        Assert.False(r.Ok);
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.Contains(_backend.Ended, e => e.Reason == "switch_failed");
        Assert.Contains(_backend.SwitchResults, x => !x.Success);
    }

    [Fact]
    public async Task Sign_out_reverts()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        var r = await _sm.HandleAsync(new AgentRequest(AgentRequestType.SignOut), Ct);
        Assert.Equal(KioskState.Locked, r.State);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.Contains(_backend.Ended, e => e.Reason == "sign_out");
    }

    [Fact]
    public async Task Time_limit_reverts()
    {
        _backend.SessionMinutes = 1;
        await _sm.InitializeAsync(Ct);
        await SignIn();
        await Run(TimeSpan.FromSeconds(70));
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.Contains(_backend.Ended, e => e.Reason == "time_limit");
        Assert.Equal("Your session time is up.", (await Heartbeat()).Message);
    }

    [Fact]
    public async Task Idle_timeout_reverts()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        await Run(TimeSpan.FromSeconds(30), idle: 590); // UI reports growing idle time
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Contains(_backend.Ended, e => e.Reason == "idle");
    }

    [Fact]
    public async Task Activity_keeps_session_alive()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        await Run(TimeSpan.FromMinutes(15));
        Assert.Equal(KioskState.Active, _sm.State);
        Assert.Equal("adult-user", _techloq.Current);
    }

    [Fact]
    public async Task Ui_killed_reverts()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        await Run(TimeSpan.FromSeconds(_opt.UiHeartbeatTimeoutSeconds + 6), uiAlive: false);
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.Contains(_backend.Ended, e => e.Reason == "client_lost");
    }

    [Fact]
    public async Task Operator_force_sign_out_reverts()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        _backend.NextHeartbeat = new SessionHeartbeatResponse(false, "You were signed out by the front desk.", _clock.GetUtcNow().AddHours(1));
        await Run(TimeSpan.FromSeconds(_opt.SessionHeartbeatSeconds + 4));
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.Equal("You were signed out by the front desk.", (await Heartbeat()).Message);
    }

    [Fact]
    public async Task Network_loss_beyond_grace_reverts_and_end_is_reported_later()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        _backend.Down = true;
        await Run(TimeSpan.FromSeconds(_opt.BackendGraceSeconds + 40));
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.Empty(_backend.Ended);
        _backend.Down = false;
        await Run(TimeSpan.FromSeconds(4));
        Assert.Contains(_backend.Ended, e => e.Reason == "network_lost");
    }

    [Fact]
    public async Task Revert_failure_holds_machine_faulted_and_retries()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        _techloq.Behaviour = _ => SwitchOutcome.Fail("timeout");
        await _sm.HandleAsync(new AgentRequest(AgentRequestType.SignOut), Ct);
        Assert.Equal(KioskState.Faulted, _sm.State);
        Assert.False((await SignIn()).Ok);
        _techloq.Behaviour = _ => SwitchOutcome.Ok;
        await Run(TimeSpan.FromSeconds(_opt.RevertRetrySeconds + 4));
        Assert.Equal(KioskState.Locked, _sm.State);
        Assert.Equal("strict-user", _techloq.Current);
    }

    [Fact]
    public async Task Shutdown_reverts_active_session()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        await _sm.ShutdownAsync(Ct);
        Assert.Equal("strict-user", _techloq.Current);
        Assert.Contains(_backend.Ended, e => e.Reason == "agent_shutdown");
    }

    [Fact]
    public async Task Second_sign_in_while_active_is_refused()
    {
        await _sm.InitializeAsync(Ct);
        await SignIn();
        var r = await SignIn();
        Assert.False(r.Ok);
        Assert.Equal("adult-user", _techloq.Current);
    }
}

public class ServerSettingsTests
{
    [Fact]
    public async Task Server_grace_setting_overrides_local_config()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero));
        var backend = new FakeBackend(clock) { NetworkLossGraceSeconds = 0 };
        var techloq = new FakeSwitcher();
        var opt = new AgentOptions { BackendGraceSeconds = 600 };
        var sm = new SessionManager(backend, techloq, new MemorySecrets(), clock, opt, NullLogger<SessionManager>.Instance);
        await sm.InitializeAsync(default);
        await sm.HandleAsync(new AgentRequest(AgentRequestType.SignIn, "bob", "pw"), default);
        backend.Down = true;
        for (var i = 0; i < 20; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            await sm.HandleAsync(new AgentRequest(AgentRequestType.Heartbeat, IdleSeconds: 0), default);
            await sm.TickAsync(default);
        }
        // Local config says 10 minutes, but the operator set 0: reverted at the first failed check-in (~30 s).
        Assert.Equal(KioskState.Locked, sm.State);
        Assert.Equal("strict-user", techloq.Current);
    }

    [Fact]
    public async Task Ui_gets_session_start_time_during_and_after_session()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero));
        var sm = new SessionManager(new FakeBackend(clock), new FakeSwitcher(), new MemorySecrets(), clock, new AgentOptions(), NullLogger<SessionManager>.Instance);
        await sm.InitializeAsync(default);
        Assert.Null((await sm.HandleAsync(new AgentRequest(AgentRequestType.Status), default)).SessionStartedAt);
        var r = await sm.HandleAsync(new AgentRequest(AgentRequestType.SignIn, "bob", "pw"), default);
        Assert.Equal(clock.GetUtcNow(), r.SessionStartedAt);
        var after = await sm.HandleAsync(new AgentRequest(AgentRequestType.SignOut), default);
        Assert.Equal(KioskState.Locked, after.State);
        Assert.Equal(r.SessionStartedAt, after.SessionStartedAt); // the UI cleans up this session
    }
}

public class DemoModeTests
{
    [Fact]
    public async Task Demo_agent_runs_a_full_session_without_server_or_filter()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero));
        var sm = new SessionManager(new DemoBackend(clock), new NoFilterSwitcher(NullLogger<NoFilterSwitcher>.Instance),
            new MemorySecretStore(), clock, new AgentOptions { FilterMode = "Off" }, NullLogger<SessionManager>.Instance);
        await sm.InitializeAsync(default);
        Assert.Equal(KioskState.Locked, sm.State);

        var bad = await sm.HandleAsync(new AgentRequest(AgentRequestType.SignIn, "demo", "nope"), default);
        Assert.Equal("Incorrect username or password.", bad.Message);

        var ok = await sm.HandleAsync(new AgentRequest(AgentRequestType.SignIn, "short", "short"), default);
        Assert.Equal(KioskState.Active, ok.State);
        for (var i = 0; i < 40; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            await sm.HandleAsync(new AgentRequest(AgentRequestType.Heartbeat, IdleSeconds: 0), default);
            await sm.TickAsync(default);
        }
        var after = await sm.HandleAsync(new AgentRequest(AgentRequestType.Status), default);
        Assert.Equal(KioskState.Locked, after.State);          // 1-minute demo session timed out
        Assert.Equal("Your session time is up.", after.Message);
    }

    [Fact]
    public void Filter_mode_off_is_recognised() =>
        Assert.True(new AgentOptions { FilterMode = "off" }.FilteringOff);
}
