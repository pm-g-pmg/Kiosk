namespace Kiosk.Agent.Core;

/// <summary>
/// Agent configuration (appsettings.json next to the service, admin-only ACL).
/// Contains NO secrets: the machine key and cached default credential live in the protected secret store.
/// </summary>
public sealed class AgentOptions
{
    public const string Section = "Agent";

    /// <summary>Backend base URL, e.g. https://kiosk.example.com/ (must be https in production).</summary>
    public string BackendUrl { get; set; } = "";

    /// <summary>
    /// "Techloq" (default): switch the Techloq profile on sign-in / revert.
    /// "Off": pilot mode — the kiosk works fully (sign-in, time limits, idle, cleanup, audit) but no
    /// filter profile is switched. The admin console flags every PC running like this.
    /// </summary>
    public string FilterMode { get; set; } = "Techloq";

    public bool FilteringOff => string.Equals(FilterMode, "Off", StringComparison.OrdinalIgnoreCase);

    /// <summary>The reverse-engineered Techloq switch endpoint.</summary>
    public string TechloqLoginUrl { get; set; } = "https://filter.techloq.com/api/session/login";
    /// <summary>Optional Techloq logout endpoint (not yet captured). If set, it's called before reverting.</summary>
    public string? TechloqLogoutUrl { get; set; }
    /// <summary>Optional: if set, a 200 response body must match this regex to count as success.</summary>
    public string? TechloqSuccessBodyRegex { get; set; }
    public int TechloqTimeoutSeconds { get; set; } = 15;

    /// <summary>The kiosk UI must heartbeat at least this often, or the session is ended (UI killed/crashed).</summary>
    public int UiHeartbeatTimeoutSeconds { get; set; } = 20;
    /// <summary>How often the agent checks in with the backend during a session (force sign-out, disable, expiry).</summary>
    public int SessionHeartbeatSeconds { get; set; } = 30;
    /// <summary>If the backend is unreachable for this long during a session, revert (fail safe on network loss).
    /// Overridden by the operator's setting from the server once the agent has contacted it.</summary>
    public int BackendGraceSeconds { get; set; } = 120;
    /// <summary>How often the agent refreshes its default profile / config from the backend.</summary>
    public int ConfigRefreshSeconds { get; set; } = 300;
    /// <summary>While signed out, re-apply the default profile this often (0 = never). Guards against drift.</summary>
    public int ReassertDefaultMinutes { get; set; } = 30;
    /// <summary>Retry interval while the default profile could not be confirmed.</summary>
    public int RevertRetrySeconds { get; set; } = 15;
    /// <summary>UI shows the "are you still there?" warning this many seconds before the idle timeout.
    /// Overridden by the operator's setting from the server.</summary>
    public int IdleWarningSeconds { get; set; } = 60;
    /// <summary>Message after sign-out stays on the lock screen this long.</summary>
    public int EndMessageSeconds { get; set; } = 60;

    /// <summary>Full path of the kiosk UI exe; the service (re)launches it into the console session. Empty = don't launch.</summary>
    public string? ClientExecutable { get; set; }
}
