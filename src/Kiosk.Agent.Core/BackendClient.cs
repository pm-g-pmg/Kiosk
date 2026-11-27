using System.Net.Http.Json;
using System.Text.Json;
using Kiosk.Contracts;

namespace Kiosk.Agent.Core;

/// <summary>HTTP client for the backend's machine API. The HttpClient must have BaseAddress set.</summary>
public sealed class BackendClient(HttpClient http, ISecretStore secrets, AgentOptions? options = null) : IBackendClient
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<MachineBootResponse> BootAsync(string agentVersion, CancellationToken ct) =>
        SendAsync<MachineBootResponse>(HttpMethod.Post, "api/machine/boot", new MachineBootRequest(agentVersion) { FilterMode = options?.FilterMode ?? "Techloq" }, ct);

    public Task<MachineBootResponse> GetConfigAsync(CancellationToken ct) =>
        SendAsync<MachineBootResponse>(HttpMethod.Get, "api/machine/config", null, ct);

    public Task<StartSessionResponse> StartSessionAsync(string username, string password, CancellationToken ct) =>
        SendAsync<StartSessionResponse>(HttpMethod.Post, "api/machine/sessions", new StartSessionRequest(username, password), ct);

    public Task ReportSwitchResultAsync(long sessionId, bool success, string? error, CancellationToken ct) =>
        SendAsync<object>(HttpMethod.Post, $"api/machine/sessions/{sessionId}/switch-result", new SwitchResultRequest(success, error), ct);

    public Task<SessionHeartbeatResponse> SessionHeartbeatAsync(long sessionId, CancellationToken ct) =>
        SendAsync<SessionHeartbeatResponse>(HttpMethod.Post, $"api/machine/sessions/{sessionId}/heartbeat", new { }, ct);

    public Task EndSessionAsync(long sessionId, string reason, string? error, CancellationToken ct) =>
        SendAsync<object>(HttpMethod.Post, $"api/machine/sessions/{sessionId}/end", new EndSessionRequest(reason, error), ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var key = secrets.Get(SecretNames.MachineKey)
            ?? throw new BackendUnavailableException("This PC has no machine key configured (run install-agent.ps1).");
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Add(MachineAuth.HeaderName, key);
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);

        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new BackendUnavailableException("Can't reach the café server.", ex);
        }

        using (resp)
        {
            if (resp.IsSuccessStatusCode)
            {
                if (typeof(T) == typeof(object) || resp.StatusCode == System.Net.HttpStatusCode.NoContent) return default!;
                return await resp.Content.ReadFromJsonAsync<T>(Json, ct)
                    ?? throw new BackendUnavailableException("Empty response from server.");
            }

            ApiError? err = null;
            try { err = await resp.Content.ReadFromJsonAsync<ApiError>(Json, ct); } catch { /* not JSON */ }
            var status = (int)resp.StatusCode;
            if (status is >= 400 and < 500 && status != 429 && err is not null)
                throw new BackendRejectedException(status, err.Code, err.Message);
            throw new BackendUnavailableException($"Server error (HTTP {status}).");
        }
    }
}
