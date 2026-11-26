using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Kiosk.Contracts;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent.Core;

/// <summary>
/// Switches the machine's Techloq profile via the (unofficial) session/login endpoint.
///
/// TLS: the local Techloq client presents its own certificate, whose revocation status can't be
/// checked (CRYPT_E_NO_REVOCATION_CHECK). We skip ONLY the revocation check (curl --ssl-no-revoke);
/// chain and hostname validation against the machine trust store remain fully enforced.
/// </summary>
public sealed class TechloqSwitcher(HttpClient http, AgentOptions options, ILogger<TechloqSwitcher> log) : ITechloqSwitcher
{
    public static SocketsHttpHandler CreateHandler() => new()
    {
        SslOptions = { CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck },
        // No custom RemoteCertificateValidationCallback: default validation (chain + name) applies.
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        AllowAutoRedirect = false,
    };

    public async Task<SwitchOutcome> LoginAsync(TechloqCredential credential, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(options.TechloqTimeoutSeconds));
            using var resp = await http.PostAsJsonAsync(options.TechloqLoginUrl,
                new TechloqLoginBody(credential.UserName, credential.Password), cts.Token);
            var body = await SafeReadAsync(resp, cts.Token);
            if ((int)resp.StatusCode == 200 && BodyLooksSuccessful(body))
            {
                log.LogInformation("Techloq switch to profile '{Label}' succeeded", credential.Label);
                return SwitchOutcome.Ok;
            }
            // Body is logged truncated to help characterise the (not yet captured) failure response.
            // It is the server's response, never our request, so it can't contain the password.
            var err = $"Techloq returned HTTP {(int)resp.StatusCode}: {Trunc(body, 300)}";
            log.LogWarning("Techloq switch to profile '{Label}' failed: {Error}", credential.Label, err);
            return SwitchOutcome.Fail(err);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            var err = $"Techloq request failed: {ex.GetType().Name}: {ex.Message}";
            log.LogWarning(ex, "Techloq switch to profile '{Label}' failed", credential.Label);
            return SwitchOutcome.Fail(err);
        }
    }

    public async Task<SwitchOutcome> LogoutAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.TechloqLogoutUrl)) return SwitchOutcome.Ok;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(options.TechloqTimeoutSeconds));
            using var resp = await http.PostAsync(options.TechloqLogoutUrl, content: null, cts.Token);
            if (resp.IsSuccessStatusCode) return SwitchOutcome.Ok;
            return SwitchOutcome.Fail($"Techloq logout returned HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            return SwitchOutcome.Fail($"Techloq logout failed: {ex.Message}");
        }
    }

    private bool BodyLooksSuccessful(string body) =>
        string.IsNullOrWhiteSpace(options.TechloqSuccessBodyRegex) ||
        Regex.IsMatch(body, options.TechloqSuccessBodyRegex, RegexOptions.None, TimeSpan.FromSeconds(1));

    private static async Task<string> SafeReadAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try { return await resp.Content.ReadAsStringAsync(ct); } catch { return ""; }
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    // Property names must match Techloq exactly: {"userName":"...","password":"..."}
    private sealed record TechloqLoginBody(
        [property: System.Text.Json.Serialization.JsonPropertyName("userName")] string UserName,
        [property: System.Text.Json.Serialization.JsonPropertyName("password")] string Password);
}
