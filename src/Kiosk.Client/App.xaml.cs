using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Kiosk.Contracts;

namespace Kiosk.Client;

/// <summary>
/// Drives the UI from the agent's state. The agent service is the source of truth: the UI only
/// shows the desktop when the agent reports Active. If the agent is unreachable, the UI stays locked.
/// </summary>
public partial class App : Application
{
    private Mutex? _single;
    private readonly AgentConnection _agent = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private LockWindow _lock = null!;
    private SessionBar _bar = null!;
    private KeyboardBlocker? _keys;
    private bool _tickBusy;
    private DateTimeOffset? _cleanedUpFor;
    private bool _startupCleanupDone;
    public ClientConfig Config { get; } = ClientConfig.Load();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\CafeKiosk.Client", out var created);
        if (!created) { Shutdown(); return; }

        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            ClientLog.Write("Unhandled UI error: " + ex.Exception);
            ShowLocked("Something went wrong. Please wait…");
        };
        ClientLog.Write($"Kiosk client started as '{Environment.UserName}'.");
        if (!SessionCleanup.IsAllowedFor(Config, Environment.UserName))
            ClientLog.Write("Sign-out cleanup is DISABLED here (not running as the configured KioskUser).");

        try { _keys = new KeyboardBlocker { Enabled = true }; } catch { /* hook unavailable; policies still apply */ }
        _lock = new LockWindow(this);
        _bar = new SessionBar(this);
        _lock.Show();
        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();
        _ = TickAsync();
    }

    private async Task TickAsync()
    {
        if (_tickBusy) return;
        _tickBusy = true;
        try
        {
            var resp = await _agent.SendAsync(
                new AgentRequest(AgentRequestType.Heartbeat, IdleSeconds: NativeMethods.IdleSeconds()), TimeSpan.FromSeconds(3));
            Apply(resp);
        }
        finally { _tickBusy = false; }
    }

    public async Task<AgentResponse?> SignInAsync(string user, string password)
    {
        var resp = await _agent.SendAsync(new AgentRequest(AgentRequestType.SignIn, user, password), TimeSpan.FromSeconds(45));
        Apply(resp);
        return resp;
    }

    public async Task SignOutAsync()
    {
        Apply(await _agent.SendAsync(new AgentRequest(AgentRequestType.SignOut), TimeSpan.FromSeconds(45)));
    }

    private void Apply(AgentResponse? resp)
    {
        if (resp is null)
        {
            ShowLocked("Connecting to the kiosk service…", busy: true);
            return;
        }
        if (resp.State != KioskState.Active) CleanupIfNeeded(resp);
        switch (resp.State)
        {
            case KioskState.Active:
                if (_keys is not null) _keys.Enabled = false;
                _lock.Hide();
                _bar.Update(resp);
                if (!_bar.IsVisible) _bar.Show();
                break;
            case KioskState.SigningIn:
                ShowLocked("Signing in…", busy: true);
                break;
            case KioskState.Reverting:
                ShowLocked(resp.Message ?? "Please wait…", busy: true);
                break;
            default: // Locked, Faulted
                ShowLocked(resp.Message, busy: resp.State == KioskState.Faulted, faulted: resp.State == KioskState.Faulted);
                break;
        }
    }

    /// <summary>Once per ended session (and once at start-up, for leftovers after a crash or reboot).</summary>
    private void CleanupIfNeeded(AgentResponse resp)
    {
        if (resp.State is KioskState.SigningIn) return;
        if (resp.SessionStartedAt is { } started && started != _cleanedUpFor)
        {
            _cleanedUpFor = started;
            _startupCleanupDone = true;
            CloseLaunchedApps();
            SessionCleanup.Run(Config, started);
            try { Clipboard.Clear(); } catch { }
        }
        else if (!_startupCleanupDone)
        {
            _startupCleanupDone = true;
            SessionCleanup.Run(Config, null); // leftovers after a reboot: files only
        }
    }

    private void ShowLocked(string? message, bool busy = false, bool faulted = false)
    {
        if (_keys is not null) _keys.Enabled = true;
        if (_bar.IsVisible) _bar.Hide();
        _lock.SetStatus(message, busy, faulted);
        if (!_lock.IsVisible) { _lock.Show(); }
        _lock.BringToFront();
    }

    // ---- launched apps ------------------------------------------------------------------------
    private readonly List<Process> _launched = [];

    public void Launch(LauncherEntry entry)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(entry.Path, entry.Arguments ?? "")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(entry.Path) ?? "",
            });
            if (p is not null) _launched.Add(p);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't start {entry.Label}: {ex.Message}", Config.CafeName);
        }
    }

    /// <summary>Close apps started from the session bar (SessionCleanup handles everything else).</summary>
    private void CloseLaunchedApps()
    {
        foreach (var p in _launched)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            p.Dispose();
        }
        _launched.Clear();
    }
}
