using System.Net;
using System.Text;
using Kiosk.Agent.Core;
using Kiosk.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kiosk.Agent.Core.Tests;

public class TechloqSwitcherTests
{
    private sealed class Stub(HttpStatusCode code, string body = "") : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? RequestBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Request = r;
            RequestBody = r.Content is null ? null : await r.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly TechloqCredential Cred = new(1, "Strict", "strict-user", "p@ss\"word");

    [Fact]
    public async Task Sends_exact_techloq_request_shape()
    {
        var stub = new Stub(HttpStatusCode.OK);
        var sw = new TechloqSwitcher(new HttpClient(stub), new AgentOptions(), NullLogger<TechloqSwitcher>.Instance);
        var r = await sw.LoginAsync(Cred, CancellationToken.None);
        Assert.True(r.Success);
        Assert.Equal(HttpMethod.Post, stub.Request!.Method);
        Assert.Equal("https://filter.techloq.com/api/session/login", stub.Request.RequestUri!.ToString());
        Assert.Equal("application/json", stub.Request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("{\"userName\":\"strict-user\",\"password\":\"p@ss\\u0022word\"}", stub.RequestBody);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NoContent)] // only 200 is a known success
    public async Task Non_200_is_failure(HttpStatusCode code)
    {
        var sw = new TechloqSwitcher(new HttpClient(new Stub(code, "{\"error\":\"bad\"}")), new AgentOptions(), NullLogger<TechloqSwitcher>.Instance);
        var r = await sw.LoginAsync(Cred, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Contains(((int)code).ToString(), r.Error);
        Assert.DoesNotContain("p@ss", r.Error);
    }

    [Fact]
    public async Task Success_body_regex_is_enforced_when_configured()
    {
        var opt = new AgentOptions { TechloqSuccessBodyRegex = "\"success\"\\s*:\\s*true" };
        var bad = new TechloqSwitcher(new HttpClient(new Stub(HttpStatusCode.OK, "{\"success\":false}")), opt, NullLogger<TechloqSwitcher>.Instance);
        var good = new TechloqSwitcher(new HttpClient(new Stub(HttpStatusCode.OK, "{\"success\": true}")), opt, NullLogger<TechloqSwitcher>.Instance);
        Assert.False((await bad.LoginAsync(Cred, CancellationToken.None)).Success);
        Assert.True((await good.LoginAsync(Cred, CancellationToken.None)).Success);
    }

    [Fact]
    public void Handler_skips_only_revocation_check()
    {
        var h = TechloqSwitcher.CreateHandler();
        Assert.Equal(System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck, h.SslOptions.CertificateRevocationCheckMode);
        Assert.Null(h.SslOptions.RemoteCertificateValidationCallback); // chain + hostname validation stay on
    }
}
