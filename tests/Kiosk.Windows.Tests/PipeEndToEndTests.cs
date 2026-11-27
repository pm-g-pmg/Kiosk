using Kiosk.Agent.Core;
using Kiosk.Agent.Service;
using Kiosk.Client;
using Kiosk.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kiosk.Windows.Tests;

/// <summary>The real kiosk-client pipe connection talking to the real agent pipe server (demo backend).</summary>
public class PipeEndToEndTests
{
    [Fact]
    public async Task Client_signs_in_and_out_over_the_named_pipe()
    {
        var opt = new AgentOptions { FilterMode = "Off" };
        var sm = new SessionManager(new DemoBackend(TimeProvider.System), new NoFilterSwitcher(NullLogger<NoFilterSwitcher>.Instance),
            new MemorySecretStore(), TimeProvider.System, opt, NullLogger<SessionManager>.Instance);
        await sm.InitializeAsync(default);
        var server = new PipeServer(sm, new PipeServerOptions { AllowCurrentUser = true }, NullLogger<PipeServer>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await server.StartAsync(cts.Token);
        try
        {
            using var client = new AgentConnection();
            var t = TimeSpan.FromSeconds(10);

            var status = await client.SendAsync(new AgentRequest(AgentRequestType.Status), t);
            Assert.NotNull(status);
            Assert.Equal(KioskState.Locked, status!.State);

            var bad = await client.SendAsync(new AgentRequest(AgentRequestType.SignIn, "demo", "wrong"), t);
            Assert.False(bad!.Ok);
            Assert.Equal("Incorrect username or password.", bad.Message);

            var ok = await client.SendAsync(new AgentRequest(AgentRequestType.SignIn, "demo", "demo"), t);
            Assert.True(ok!.Ok, ok.Message);
            Assert.Equal(KioskState.Active, ok.State);
            Assert.Equal("Demo patron", ok.DisplayName);
            Assert.NotNull(ok.SessionStartedAt);

            var hb = await client.SendAsync(new AgentRequest(AgentRequestType.Heartbeat, IdleSeconds: 3), t);
            Assert.Equal(KioskState.Active, hb!.State);

            var off = await client.SendAsync(new AgentRequest(AgentRequestType.SignOut), t);
            Assert.Equal(KioskState.Locked, off!.State);
            Assert.Equal(ok.SessionStartedAt, off.SessionStartedAt);

            // A second, independent connection works too (the UI reconnects after restarts).
            using var client2 = new AgentConnection();
            Assert.Equal(KioskState.Locked, (await client2.SendAsync(new AgentRequest(AgentRequestType.Status), t))!.State);
        }
        finally
        {
            cts.Cancel();
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Garbage_on_the_pipe_is_rejected_without_breaking_the_server()
    {
        var sm = new SessionManager(new DemoBackend(TimeProvider.System), new NoFilterSwitcher(NullLogger<NoFilterSwitcher>.Instance),
            new MemorySecretStore(), TimeProvider.System, new AgentOptions(), NullLogger<SessionManager>.Instance);
        await sm.InitializeAsync(default);
        var server = new PipeServer(sm, new PipeServerOptions { AllowCurrentUser = true }, NullLogger<PipeServer>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await server.StartAsync(cts.Token);
        try
        {
            using (var raw = new System.IO.Pipes.NamedPipeClientStream(".", AgentPipe.PipeName, System.IO.Pipes.PipeDirection.InOut))
            {
                await raw.ConnectAsync(5000);
                var w = new StreamWriter(raw) { AutoFlush = true };
                var r = new StreamReader(raw);
                await w.WriteLineAsync("{not json");
                Assert.Contains("Bad request", await r.ReadLineAsync());
                await w.WriteLineAsync(new string('x', 10_000)); // over the line limit: server drops the connection
                Assert.Null(await r.ReadLineAsync());
            }
            using var client = new AgentConnection();
            Assert.NotNull(await client.SendAsync(new AgentRequest(AgentRequestType.Status), TimeSpan.FromSeconds(10)));
        }
        finally
        {
            cts.Cancel();
            await server.StopAsync(CancellationToken.None);
        }
    }
}
