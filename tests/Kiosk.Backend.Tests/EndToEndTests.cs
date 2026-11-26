using Kiosk.Agent.Core;
using Kiosk.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kiosk.Backend.Tests;

/// <summary>The real agent SessionManager + BackendClient against the real backend (Techloq faked).</summary>
public class EndToEndTests : IClassFixture<BackendFactory>
{
    private readonly BackendFactory _f;
    public EndToEndTests(BackendFactory f) => _f = f;

    private sealed class RecordingSwitcher : ITechloqSwitcher
    {
        public List<string> Applied { get; } = [];
        public Task<SwitchOutcome> LoginAsync(TechloqCredential c, CancellationToken ct) { Applied.Add($"{c.UserName}/{c.Password}"); return Task.FromResult(SwitchOutcome.Ok); }
        public Task<SwitchOutcome> LogoutAsync(CancellationToken ct) => Task.FromResult(SwitchOutcome.Ok);
    }

    private sealed class Secrets(string key) : ISecretStore
    {
        private readonly Dictionary<string, string> _v = new() { [SecretNames.MachineKey] = key };
        public string? Get(string n) => _v.GetValueOrDefault(n);
        public void Set(string n, string? v) { if (v is null) _v.Remove(n); else _v[n] = v; }
    }

    [Fact]
    public async Task Agent_signs_patron_in_and_out_through_real_backend()
    {
        var fx = await _f.SeedAsync("PC-e2e", "e2e");
        var key = fx.Machine.DefaultRequestHeaders.GetValues(MachineAuth.HeaderName).Single();
        var http = _f.CreateClient();
        var backend = new BackendClient(http, new Secrets(key));
        var techloq = new RecordingSwitcher();
        var sm = new SessionManager(backend, techloq, new Secrets(key), TimeProvider.System, new AgentOptions(), NullLogger<SessionManager>.Instance);

        await sm.InitializeAsync(default);
        Assert.Equal(KioskState.Locked, sm.State);
        Assert.Equal(["strict-user/strict-pass"], techloq.Applied);

        var bad = await sm.HandleAsync(new AgentRequest(AgentRequestType.SignIn, "e2e", "wrong"), default);
        Assert.False(bad.Ok);
        Assert.Equal("Incorrect username or password.", bad.Message);

        var ok = await sm.HandleAsync(new AgentRequest(AgentRequestType.SignIn, "e2e", "bobpass"), default);
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal(KioskState.Active, ok.State);
        Assert.Equal("adult-user/adult-pass", techloq.Applied[^1]);

        var outR = await sm.HandleAsync(new AgentRequest(AgentRequestType.SignOut), default);
        Assert.Equal(KioskState.Locked, outR.State);
        Assert.Equal("strict-user/strict-pass", techloq.Applied[^1]);

        await _f.WithDbAsync(async db =>
        {
            var s = db.Sessions.Single(x => x.PatronUsername == "e2e");
            Assert.Equal("sign_out", s.EndReason);
            Assert.Equal(Kiosk.Backend.Data.SwitchResult.Succeeded, s.SwitchResult);
            await Task.CompletedTask;
        });
    }
}
