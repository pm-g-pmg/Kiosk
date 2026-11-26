using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kiosk.Contracts;

namespace Kiosk.Client;

/// <summary>Named-pipe client to the local agent service. Reconnects transparently.</summary>
public sealed class AgentConnection : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    /// <summary>Sends a request; returns null if the agent is unreachable (caller must stay locked).</summary>
    public async Task<AgentResponse?> SendAsync(AgentRequest req, TimeSpan timeout)
    {
        await _lock.WaitAsync();
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var cts = new CancellationTokenSource(timeout);
                    await EnsureConnectedAsync(cts.Token);
                    await _writer!.WriteLineAsync(JsonSerializer.Serialize(req, Json).AsMemory(), cts.Token);
                    var line = await _reader!.ReadLineAsync(cts.Token);
                    if (line is null) throw new IOException("agent closed the pipe");
                    return JsonSerializer.Deserialize<AgentResponse>(line, Json);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or JsonException or UnauthorizedAccessException)
                {
                    Reset();
                }
            }
            return null;
        }
        finally { _lock.Release(); }
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_pipe is { IsConnected: true }) return;
        Reset();
        _pipe = new NamedPipeClientStream(".", AgentPipe.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await _pipe.ConnectAsync(ct);
        _reader = new StreamReader(_pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        _writer = new StreamWriter(_pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
    }

    private void Reset()
    {
        try { _reader?.Dispose(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _reader = null; _writer = null; _pipe = null;
    }

    public void Dispose() => Reset();
}
