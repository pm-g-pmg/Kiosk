using System.ComponentModel.DataAnnotations;
using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kiosk.Backend.Pages.Settings;

public class IndexModel(KioskDb db, SettingsService settings) : AdminPageModel
{
    public class InputModel
    {
        [Range(1, 1440)] public int DefaultSessionMinutes { get; set; }
        [Range(60, 86400)] public int IdleTimeoutSeconds { get; set; }
        [Range(0, 3600)] public int IdleWarningSeconds { get; set; }
        public bool AllowConcurrentSessions { get; set; }
        [Range(1, 100)] public int MaxFailedSignIns { get; set; }
        [Range(1, 1440)] public int LockoutMinutes { get; set; }
        [Range(0, 3600)] public int NetworkLossGraceSeconds { get; set; }
        [Range(1, 1440)] public int StaleSessionMinutes { get; set; }
    }

    [BindProperty] public InputModel Input { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    public async Task OnGetAsync()
    {
        var s = await settings.GetAsync();
        Input = new InputModel
        {
            DefaultSessionMinutes = s.DefaultSessionMinutes, IdleTimeoutSeconds = s.IdleTimeoutSeconds,
            IdleWarningSeconds = s.IdleWarningSeconds, AllowConcurrentSessions = s.AllowConcurrentSessions,
            MaxFailedSignIns = s.MaxFailedSignIns, LockoutMinutes = s.LockoutMinutes,
            NetworkLossGraceSeconds = s.NetworkLossGraceSeconds, StaleSessionMinutes = s.StaleSessionMinutes,
        };
        UpdatedAt = s.UpdatedAt; UpdatedBy = s.UpdatedBy;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (Input.IdleWarningSeconds >= Input.IdleTimeoutSeconds)
            ModelState.AddModelError("Input.IdleWarningSeconds", "The warning must come before the inactivity sign-out.");
        var s = await settings.GetAsync();
        if (!ModelState.IsValid) { UpdatedAt = s.UpdatedAt; UpdatedBy = s.UpdatedBy; return Page(); }

        var changes = new List<string>();
        void Set<T>(string name, T oldV, T newV, Action<T> apply)
        {
            if (EqualityComparer<T>.Default.Equals(oldV, newV)) return;
            changes.Add($"{name}: {oldV} → {newV}");
            apply(newV);
        }
        Set("DefaultSessionMinutes", s.DefaultSessionMinutes, Input.DefaultSessionMinutes, v => s.DefaultSessionMinutes = v);
        Set("IdleTimeoutSeconds", s.IdleTimeoutSeconds, Input.IdleTimeoutSeconds, v => s.IdleTimeoutSeconds = v);
        Set("IdleWarningSeconds", s.IdleWarningSeconds, Input.IdleWarningSeconds, v => s.IdleWarningSeconds = v);
        Set("AllowConcurrentSessions", s.AllowConcurrentSessions, Input.AllowConcurrentSessions, v => s.AllowConcurrentSessions = v);
        Set("MaxFailedSignIns", s.MaxFailedSignIns, Input.MaxFailedSignIns, v => s.MaxFailedSignIns = v);
        Set("LockoutMinutes", s.LockoutMinutes, Input.LockoutMinutes, v => s.LockoutMinutes = v);
        Set("NetworkLossGraceSeconds", s.NetworkLossGraceSeconds, Input.NetworkLossGraceSeconds, v => s.NetworkLossGraceSeconds = v);
        Set("StaleSessionMinutes", s.StaleSessionMinutes, Input.StaleSessionMinutes, v => s.StaleSessionMinutes = v);

        if (changes.Count == 0) { Flash("No changes."); return RedirectToPage(); }
        s.UpdatedAt = DateTimeOffset.UtcNow;
        s.UpdatedBy = User.Identity?.Name;
        Audit.Add(Actor, "settings.update", string.Join("; ", changes));
        await db.SaveChangesAsync();
        Flash("Settings saved.");
        return RedirectToPage();
    }
}
