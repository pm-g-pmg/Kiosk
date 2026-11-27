namespace Kiosk.Contracts;

// ---------------------------------------------------------------------------
// Machine-to-backend API (called ONLY by the privileged agent service, which
// authenticates with its machine key). The kiosk UI never talks to the backend.
// ---------------------------------------------------------------------------

public static class MachineAuth
{
    /// <summary>Header carrying "&lt;machineId&gt;.&lt;secret&gt;".</summary>
    public const string HeaderName = "X-Kiosk-Machine-Key";
}

/// <summary>Techloq profile credential, released only to an authenticated machine agent.</summary>
public sealed record TechloqCredential(int ProfileId, string Label, string UserName, string Password);

public sealed record MachineBootRequest(string AgentVersion)
{
    /// <summary>"Techloq" or "Off" (pilot mode, no filter switching). Shown in the admin console.</summary>
    public string? FilterMode { get; init; }
}

public sealed record MachineBootResponse(
    string MachineName,
    TechloqCredential DefaultProfile,
    int IdleTimeoutSeconds,
    int ClosedStaleSessions)
{
    /// <summary>Operator settings pushed to the agent (null from older backends = keep local value).</summary>
    public int? IdleWarningSeconds { get; init; }
    public int? NetworkLossGraceSeconds { get; init; }
}

public sealed record StartSessionRequest(string Username, string Password);

public sealed record StartSessionResponse(
    long SessionId,
    string DisplayName,
    TechloqCredential Profile,
    DateTimeOffset ExpiresAt,
    int IdleTimeoutSeconds)
{
    public int? IdleWarningSeconds { get; init; }
    public int? NetworkLossGraceSeconds { get; init; }
}

public sealed record SwitchResultRequest(bool Success, string? Error);

public sealed record SessionHeartbeatResponse(bool Continue, string? Reason, DateTimeOffset ExpiresAt);

public sealed record EndSessionRequest(string Reason, string? Error);

public sealed record ApiError(string Code, string Message);

public static class ApiErrorCodes
{
    public const string InvalidCredentials = "invalid_credentials";
    public const string LockedOut = "locked_out";
    public const string PatronDisabled = "patron_disabled";
    public const string NoProfileAssigned = "no_profile_assigned";
    public const string MachineDisabled = "machine_disabled";
    public const string SessionActive = "session_active";
    public const string NotFound = "not_found";
}
