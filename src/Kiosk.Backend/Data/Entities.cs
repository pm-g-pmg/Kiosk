using System.ComponentModel.DataAnnotations;

namespace Kiosk.Backend.Data;

public enum PatronStatus { Active = 0, Disabled = 1 }

public class Patron
{
    public int Id { get; set; }
    [Required, MaxLength(100)] public string DisplayName { get; set; } = "";
    /// <summary>Café username, stored lower-cased (unique).</summary>
    [Required, MaxLength(64)] public string Username { get; set; } = "";
    [Required] public string PasswordHash { get; set; } = "";
    /// <summary>Assigned centrally by an operator. Patrons can never choose this.</summary>
    public int? TechloqProfileId { get; set; }
    public TechloqProfile? TechloqProfile { get; set; }
    public PatronStatus Status { get; set; } = PatronStatus.Active;
    /// <summary>Overrides the global session time limit; null = use default.</summary>
    public int? MaxSessionMinutes { get; set; }
    [MaxLength(500)] public string? Notes { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTimeOffset? LockedOutUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastSignInAt { get; set; }
}

public class TechloqProfile
{
    public int Id { get; set; }
    [Required, MaxLength(100)] public string Label { get; set; } = "";
    [Required, MaxLength(200)] public string TechloqUserName { get; set; } = "";
    /// <summary>Encrypted with ASP.NET Core Data Protection; never stored or displayed in plaintext.</summary>
    [Required] public string EncryptedPassword { get; set; } = "";
    /// <summary>Higher = more restrictive. Informational, used for ordering and warnings.</summary>
    public int RestrictionLevel { get; set; }
    [MaxLength(500)] public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class Machine
{
    public int Id { get; set; }
    [Required, MaxLength(100)] public string Name { get; set; } = "";
    [MaxLength(200)] public string? Location { get; set; }
    /// <summary>The restrictive profile applied whenever nobody is signed in.</summary>
    public int DefaultProfileId { get; set; }
    public TechloqProfile? DefaultProfile { get; set; }
    /// <summary>SHA-256 of the machine secret (high-entropy, so a fast hash is appropriate).</summary>
    [Required] public string ApiKeyHash { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? LastSeenAt { get; set; }
    [MaxLength(50)] public string? AgentVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum SwitchResult { Pending = 0, Succeeded = 1, Failed = 2 }

public class SessionLog
{
    public long Id { get; set; }
    /// <summary>Null once the patron is deleted; the username snapshot keeps the audit trail intact.</summary>
    public int? PatronId { get; set; }
    public Patron? Patron { get; set; }
    [MaxLength(64)] public string PatronUsername { get; set; } = "";
    public int MachineId { get; set; }
    public Machine? Machine { get; set; }
    public int ProfileId { get; set; }
    /// <summary>Snapshot of the profile label at sign-in time (profiles can be renamed later).</summary>
    [MaxLength(100)] public string ProfileLabel { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    [MaxLength(50)] public string? EndReason { get; set; }
    public SwitchResult SwitchResult { get; set; }
    [MaxLength(1000)] public string? Error { get; set; }
    /// <summary>Set by an operator ("force sign-out"); the agent picks it up on its next heartbeat.</summary>
    public bool EndRequested { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
}

public class AuditEvent
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>"admin:alice", "machine:3", "patron:bob", "system".</summary>
    [MaxLength(100)] public string Actor { get; set; } = "";
    [MaxLength(100)] public string Action { get; set; } = "";
    [MaxLength(2000)] public string? Details { get; set; }
    [MaxLength(64)] public string? RemoteIp { get; set; }
}

public class AdminUser
{
    public int Id { get; set; }
    [Required, MaxLength(64)] public string Username { get; set; } = "";
    [Required] public string PasswordHash { get; set; } = "";
    public int FailedLoginCount { get; set; }
    public DateTimeOffset? LockedOutUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
