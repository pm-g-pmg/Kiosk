using Kiosk.Contracts;

namespace Kiosk.Agent.Core;

public sealed record SwitchOutcome(bool Success, string? Error)
{
    public static readonly SwitchOutcome Ok = new(true, null);
    public static SwitchOutcome Fail(string error) => new(false, error);
}

/// <summary>Performs the device-wide Techloq profile switch.</summary>
public interface ITechloqSwitcher
{
    Task<SwitchOutcome> LoginAsync(TechloqCredential credential, CancellationToken ct);
    /// <summary>Calls the logout endpoint if one is configured; returns Ok when none is.</summary>
    Task<SwitchOutcome> LogoutAsync(CancellationToken ct);
}

public interface IBackendClient
{
    Task<MachineBootResponse> BootAsync(string agentVersion, CancellationToken ct);
    Task<MachineBootResponse> GetConfigAsync(CancellationToken ct);
    Task<StartSessionResponse> StartSessionAsync(string username, string password, CancellationToken ct);
    Task ReportSwitchResultAsync(long sessionId, bool success, string? error, CancellationToken ct);
    Task<SessionHeartbeatResponse> SessionHeartbeatAsync(long sessionId, CancellationToken ct);
    Task EndSessionAsync(long sessionId, string reason, string? error, CancellationToken ct);
}

/// <summary>The backend answered, but refused (bad password, disabled, ...). Message is patron-safe.</summary>
public sealed class BackendRejectedException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>The backend could not be reached or returned an unexpected error.</summary>
public sealed class BackendUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Protected local storage for agent secrets (machine key, cached default-profile credential).
/// The Windows implementation uses DPAPI + a SYSTEM/Administrators-only ACL.
/// </summary>
public interface ISecretStore
{
    string? Get(string name);
    void Set(string name, string? value);
}

public static class SecretNames
{
    public const string MachineKey = "machine-key";
    public const string DefaultProfile = "default-profile";
}
