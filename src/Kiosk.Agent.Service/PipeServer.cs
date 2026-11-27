using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kiosk.Agent.Core;
using Kiosk.Contracts;

namespace Kiosk.Agent.Service;

/// <summary>
/// Local named pipe the kiosk UI talks to. Only interactive (console) users, SYSTEM and Administrators
/// may connect; network access is denied. The protocol never carries a Techloq credential — the worst
/// a patron can do by talking to the pipe directly is sign in with their own café credentials (getting
/// their own assigned profile), sign out, or keep their own session from idling (still bounded by the
/// server-side time limit).
/// </summary>
public sealed class PipeServerOptions
{
    /// <summary>Demo/tests only: also grant the account running the agent (it may not be "interactive").</summary>
    public bool AllowCurrentUser { get; init; }
}

public sealed class PipeServer(SessionManager sessions, PipeServerOptions options, ILogger<PipeServer> log) : BackgroundService
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
    private const int MaxLine = 4096;
    private const int MaxInstances = 4;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var handlers = new List<Task>();
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(AgentPipe.PipeName, PipeDirection.InOut, MaxInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, CreateSecurity(options.AllowCurrentUser));
                await pipe.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException) { pipe?.Dispose(); break; }
            catch (IOException ex)
            {
                pipe?.Dispose();
                // All instances busy; wait and retry.
                log.LogDebug(ex, "Pipe create/connect failed");
                await Task.Delay(500, ct).ContinueWith(_ => { });
                continue;
            }
            handlers.RemoveAll(t => t.IsCompleted);
            handlers.Add(HandleClientAsync(pipe, ct));
        }
        await Task.WhenAll(handlers).ContinueWith(_ => { });
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await ReadLineLimitedAsync(reader, ct);
                if (line is null) break;
                AgentResponse resp;
                try
                {
                    var req = JsonSerializer.Deserialize<AgentRequest>(line, Json) ?? throw new JsonException("null");
                    resp = await sessions.HandleAsync(req, ct);
                }
                catch (JsonException)
                {
                    resp = new AgentResponse(false, sessions.State, "Bad request.");
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, Json));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* client went away */ }
        catch (Exception ex) { log.LogWarning(ex, "Pipe client handler failed"); }
    }

    private static async Task<string?> ReadLineLimitedAsync(StreamReader reader, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new char[1];
        while (true)
        {
            var n = await reader.ReadAsync(buf.AsMemory(), ct);
            if (n == 0) return sb.Length > 0 ? sb.ToString() : null;
            if (buf[0] == '\n') return sb.ToString().TrimEnd('\r');
            if (sb.Length >= MaxLine) throw new IOException("line too long");
            sb.Append(buf[0]);
        }
    }

    private static PipeSecurity CreateSecurity(bool allowCurrentUser)
    {
        var sec = new PipeSecurity();
        if (allowCurrentUser)
            sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        return sec;
    }
}
