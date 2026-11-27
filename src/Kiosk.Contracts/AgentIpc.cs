namespace Kiosk.Contracts;

// ---------------------------------------------------------------------------
// Kiosk UI  <->  local agent service, over a local named pipe.
// Newline-delimited JSON, one request -> one response per line.
// Nothing in this protocol ever carries a Techloq credential.
// ---------------------------------------------------------------------------

public static class AgentPipe
{
    public const string PipeName = "KioskAgent";
}

public enum AgentRequestType { Status, SignIn, SignOut, Heartbeat }

public sealed record AgentRequest(
    AgentRequestType Type,
    string? Username = null,
    string? Password = null,
    int? IdleSeconds = null);

public enum KioskState
{
    /// <summary>Default (most restrictive) profile applied, sign-in screen shown.</summary>
    Locked,
    /// <summary>A patron sign-in / profile switch is in progress.</summary>
    SigningIn,
    /// <summary>Patron signed in, their assigned profile is active.</summary>
    Active,
    /// <summary>Reverting to the default profile.</summary>
    Reverting,
    /// <summary>Could not confirm the default profile is applied; machine stays locked and retries.</summary>
    Faulted,
}

public sealed record AgentResponse(
    bool Ok,
    KioskState State,
    string? Message = null,
    string? DisplayName = null,
    DateTimeOffset? ExpiresAt = null,
    int? IdleTimeoutSeconds = null,
    /// <summary>Seconds of idle time after which the UI should show the "still there?" warning.</summary>
    int? IdleWarningSeconds = null,
    /// <summary>Start of the current session, or of the most recent one once it has ended. The UI uses it
    /// to close everything the patron started and wipe their files when the session ends.</summary>
    DateTimeOffset? SessionStartedAt = null);
