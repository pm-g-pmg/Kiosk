using System.Net;
using System.Net.Http.Json;
using Kiosk.Contracts;
using Microsoft.EntityFrameworkCore;
using static Kiosk.Backend.Tests.ConsoleHelpers;

namespace Kiosk.Backend.Tests;

public class SettingsTests : IClassFixture<BackendFactory>
{
    private readonly BackendFactory _f;
    public SettingsTests(BackendFactory f) => _f = f;

    private async Task SaveSettings(Dictionary<string, string> overrides)
    {
        var (c, _) = await Login(_f);
        var form = new Dictionary<string, string>
        {
            ["Input.DefaultSessionMinutes"] = "60", ["Input.IdleTimeoutSeconds"] = "600", ["Input.IdleWarningSeconds"] = "60",
            ["Input.MaxFailedSignIns"] = "5", ["Input.LockoutMinutes"] = "5", ["Input.NetworkLossGraceSeconds"] = "120",
            ["Input.StaleSessionMinutes"] = "5",
        };
        foreach (var kv in overrides) form[kv.Key] = kv.Value;
        var r = await PostForm(c, "/Settings", form);
        r.EnsureSuccessStatusCode();
        Assert.Contains("Settings saved", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Settings_page_changes_apply_to_new_sessions_and_pcs_and_are_audited()
    {
        await SaveSettings(new()
        {
            ["Input.DefaultSessionMinutes"] = "15", ["Input.IdleTimeoutSeconds"] = "300", ["Input.IdleWarningSeconds"] = "30",
            ["Input.NetworkLossGraceSeconds"] = "0", ["Input.AllowConcurrentSessions"] = "true",
        });

        var a = await _f.SeedAsync("PC-S1", "settle");
        var b = await _f.SeedAsync("PC-S2", "settle");
        var cfg = await a.Machine.GetFromJsonAsync<MachineBootResponse>("/api/machine/config");
        Assert.Equal(300, cfg!.IdleTimeoutSeconds);
        Assert.Equal(30, cfg.IdleWarningSeconds);
        Assert.Equal(0, cfg.NetworkLossGraceSeconds);

        var s = await (await a.Machine.PostAsJsonAsync("/api/machine/sessions", new StartSessionRequest("settle", "bobpass")))
            .Content.ReadFromJsonAsync<StartSessionResponse>();
        Assert.InRange((s!.ExpiresAt - DateTimeOffset.UtcNow).TotalMinutes, 14, 15.1);
        Assert.Equal(300, s.IdleTimeoutSeconds);

        // Concurrent sessions now allowed
        Assert.Equal(HttpStatusCode.OK, (await b.Machine.PostAsJsonAsync("/api/machine/sessions", new StartSessionRequest("settle", "bobpass"))).StatusCode);

        await _f.WithDbAsync(async db =>
            Assert.Contains("DefaultSessionMinutes: 60 → 15", (await db.AuditEvents.FirstAsync(e => e.Action == "settings.update")).Details));

        await SaveSettings(new()); // restore defaults for other tests in this class
    }

    [Fact]
    public async Task Invalid_settings_are_rejected()
    {
        var (c, _) = await Login(_f);
        var r = await PostForm(c, "/Settings", new()
        {
            ["Input.DefaultSessionMinutes"] = "0", ["Input.IdleTimeoutSeconds"] = "120", ["Input.IdleWarningSeconds"] = "300",
            ["Input.MaxFailedSignIns"] = "5", ["Input.LockoutMinutes"] = "5", ["Input.NetworkLossGraceSeconds"] = "120",
            ["Input.StaleSessionMinutes"] = "5",
        });
        var html = await r.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Settings saved", html);
        Assert.Contains("The warning must come before the inactivity sign-out.", html);
    }
}
