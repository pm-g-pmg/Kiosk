using System.Net;
using System.Net.Http.Json;
using Kiosk.Backend.Data;
using Kiosk.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Tests;

public class MachineApiTests : IClassFixture<BackendFactory>
{
    private readonly BackendFactory _f;
    public MachineApiTests(BackendFactory f) => _f = f;

    private static Task<HttpResponseMessage> Start(HttpClient c, string user = "bob", string pass = "bobpass") =>
        c.PostAsJsonAsync("/api/machine/sessions", new StartSessionRequest(user, pass));

    [Fact]
    public async Task Machine_api_requires_valid_key()
    {
        var anon = _f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/machine/config")).StatusCode);

        var fx = await _f.SeedAsync("PC-auth", patron: null);
        var bad = _f.CreateClient();
        bad.DefaultRequestHeaders.Add(MachineAuth.HeaderName, $"{fx.MachineId}.not-the-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, (await bad.GetAsync("/api/machine/config")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fx.Machine.GetAsync("/api/machine/config")).StatusCode);
    }

    [Fact]
    public async Task Boot_returns_default_profile_and_closes_open_sessions()
    {
        var fx = await _f.SeedAsync("PC-boot", "boot-user");
        (await Start(fx.Machine, "boot-user", "bobpass")).EnsureSuccessStatusCode();

        var boot = await (await fx.Machine.PostAsJsonAsync("/api/machine/boot", new MachineBootRequest("1.0"))).Content
            .ReadFromJsonAsync<MachineBootResponse>();
        Assert.Equal("strict-user", boot!.DefaultProfile.UserName);
        Assert.Equal("strict-pass", boot.DefaultProfile.Password);
        Assert.Equal(1, boot.ClosedStaleSessions);
    }

    [Fact]
    public async Task Full_session_lifecycle_is_logged()
    {
        var fx = await _f.SeedAsync("PC-life", "life");
        var resp = await Start(fx.Machine, "LIFE", "bobpass"); // usernames are case-insensitive
        resp.EnsureSuccessStatusCode();
        var s = (await resp.Content.ReadFromJsonAsync<StartSessionResponse>())!;
        Assert.Equal("adult-user", s.Profile.UserName);
        Assert.Equal("adult-pass", s.Profile.Password);
        Assert.True(s.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(59));

        (await fx.Machine.PostAsJsonAsync($"/api/machine/sessions/{s.SessionId}/switch-result", new SwitchResultRequest(true, null))).EnsureSuccessStatusCode();
        var hb = await (await fx.Machine.PostAsJsonAsync($"/api/machine/sessions/{s.SessionId}/heartbeat", new { })).Content.ReadFromJsonAsync<SessionHeartbeatResponse>();
        Assert.True(hb!.Continue);
        (await fx.Machine.PostAsJsonAsync($"/api/machine/sessions/{s.SessionId}/end", new EndSessionRequest("sign_out", null))).EnsureSuccessStatusCode();

        await _f.WithDbAsync(async db =>
        {
            var log = await db.Sessions.SingleAsync(x => x.Id == s.SessionId);
            Assert.Equal(SwitchResult.Succeeded, log.SwitchResult);
            Assert.Equal("sign_out", log.EndReason);
            Assert.Equal("Adult", log.ProfileLabel);
            Assert.NotNull(log.EndedAt);
            Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "signin.ok" && a.Actor == "patron:life"));
        });
    }

    [Fact]
    public async Task Wrong_password_then_lockout()
    {
        var fx = await _f.SeedAsync("PC-lock", "locky");
        for (var i = 0; i < 5; i++)
        {
            var r = await Start(fx.Machine, "locky", "nope");
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Equal(ApiErrorCodes.InvalidCredentials, (await r.Content.ReadFromJsonAsync<ApiError>())!.Code);
        }
        var locked = await Start(fx.Machine, "locky", "bobpass");
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
    }

    [Fact]
    public async Task Unknown_user_gets_same_error_as_wrong_password()
    {
        var fx = await _f.SeedAsync("PC-unknown", patron: null);
        var r = await Start(fx.Machine, "nobody", "x");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("Incorrect username or password.", (await r.Content.ReadFromJsonAsync<ApiError>())!.Message);
    }

    [Fact]
    public async Task Disabled_patron_and_unassigned_profile_are_refused()
    {
        var fx = await _f.SeedAsync("PC-dis", "dis");
        await _f.WithDbAsync(async db =>
        {
            var p = await db.Patrons.SingleAsync(x => x.Username == "dis");
            p.Status = PatronStatus.Disabled;
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await Start(fx.Machine, "dis", "bobpass")).StatusCode);

        await _f.WithDbAsync(async db =>
        {
            var p = await db.Patrons.SingleAsync(x => x.Username == "dis");
            p.Status = PatronStatus.Active;
            p.TechloqProfileId = null;
            await db.SaveChangesAsync();
        });
        var r = await Start(fx.Machine, "dis", "bobpass");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(ApiErrorCodes.NoProfileAssigned, (await r.Content.ReadFromJsonAsync<ApiError>())!.Code);
    }

    [Fact]
    public async Task Patron_cannot_be_signed_in_on_two_pcs()
    {
        var a = await _f.SeedAsync("PC-A", "twin");
        var b = await _f.SeedAsync("PC-B", "twin");
        (await Start(a.Machine, "twin", "bobpass")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await Start(b.Machine, "twin", "bobpass")).StatusCode);
    }

    [Fact]
    public async Task Operator_actions_end_session_on_next_heartbeat()
    {
        var fx = await _f.SeedAsync("PC-force", "forced");
        var s = (await (await Start(fx.Machine, "forced", "bobpass")).Content.ReadFromJsonAsync<StartSessionResponse>())!;
        await _f.WithDbAsync(async db =>
        {
            (await db.Sessions.SingleAsync(x => x.Id == s.SessionId)).EndRequested = true;
            await db.SaveChangesAsync();
        });
        var hb = await (await fx.Machine.PostAsJsonAsync($"/api/machine/sessions/{s.SessionId}/heartbeat", new { })).Content.ReadFromJsonAsync<SessionHeartbeatResponse>();
        Assert.False(hb!.Continue);
    }

    [Fact]
    public async Task Changing_patron_profile_ends_session()
    {
        var fx = await _f.SeedAsync("PC-change", "changer");
        var s = (await (await Start(fx.Machine, "changer", "bobpass")).Content.ReadFromJsonAsync<StartSessionResponse>())!;
        await _f.WithDbAsync(async db =>
        {
            (await db.Patrons.SingleAsync(x => x.Username == "changer")).TechloqProfileId = fx.StrictId;
            await db.SaveChangesAsync();
        });
        var hb = await (await fx.Machine.PostAsJsonAsync($"/api/machine/sessions/{s.SessionId}/heartbeat", new { })).Content.ReadFromJsonAsync<SessionHeartbeatResponse>();
        Assert.False(hb!.Continue);
    }

    [Fact]
    public async Task Machine_cannot_touch_another_machines_session()
    {
        var a = await _f.SeedAsync("PC-X", "xuser");
        var b = await _f.SeedAsync("PC-Y", patron: null);
        var s = (await (await Start(a.Machine, "xuser", "bobpass")).Content.ReadFromJsonAsync<StartSessionResponse>())!;
        Assert.Equal(HttpStatusCode.NotFound, (await b.Machine.PostAsJsonAsync($"/api/machine/sessions/{s.SessionId}/heartbeat", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Machine.PostAsJsonAsync($"/api/machine/sessions/{s.SessionId}/end", new EndSessionRequest("x", null))).StatusCode);
    }

    [Fact]
    public async Task Disabled_machine_is_refused()
    {
        var fx = await _f.SeedAsync("PC-off", patron: null);
        await _f.WithDbAsync(async db =>
        {
            (await db.Machines.SingleAsync(m => m.Id == fx.MachineId)).Enabled = false;
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await fx.Machine.GetAsync("/api/machine/config")).StatusCode);
    }

    [Fact]
    public async Task Profile_passwords_and_patron_passwords_are_not_stored_in_plaintext()
    {
        await _f.SeedAsync("PC-crypt", "crypty");
        await _f.WithDbAsync(async db =>
        {
            foreach (var p in await db.Profiles.ToListAsync())
            {
                Assert.DoesNotContain("pass", p.EncryptedPassword);
                Assert.True(p.EncryptedPassword.Length > 40);
            }
            var patron = await db.Patrons.SingleAsync(x => x.Username == "crypty");
            Assert.DoesNotContain("bobpass", patron.PasswordHash);
        });
    }
}
