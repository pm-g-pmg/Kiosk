namespace Kiosk.Backend.Services;

public class KioskOptions
{
    public const string Section = "Kiosk";

    /// <summary>Session time limit when the patron has no override.</summary>
    public int DefaultSessionMinutes { get; set; } = 60;
    /// <summary>Signed-in machine reverts after this much patron inactivity.</summary>
    public int IdleTimeoutSeconds { get; set; } = 600;
    /// <summary>Failed patron sign-ins before a temporary lockout.</summary>
    public int MaxFailedSignIns { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 5;
    /// <summary>An open session whose agent hasn't heartbeated for this long is closed as "stale".</summary>
    public int StaleSessionMinutes { get; set; } = 5;
}
