namespace Kiosk.Backend.Services;

/// <summary>
/// Initial values for <see cref="Data.KioskSettings"/>, used only when the settings row is first
/// created. After that, operators change them on the console's Settings page.
/// </summary>
public class KioskOptions
{
    public const string Section = "Kiosk";

    public int DefaultSessionMinutes { get; set; } = 60;
    public int IdleTimeoutSeconds { get; set; } = 600;
    public int IdleWarningSeconds { get; set; } = 60;
    public int MaxFailedSignIns { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 5;
    public int NetworkLossGraceSeconds { get; set; } = 120;
    public int StaleSessionMinutes { get; set; } = 5;
    public bool AllowConcurrentSessions { get; set; }
}
