using System.Net;
using System.Text.RegularExpressions;
using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using static Kiosk.Backend.Tests.ConsoleHelpers;

namespace Kiosk.Backend.Tests;

public sealed class RequireMfaFactory : BackendFactory
{
    protected override Dictionary<string, string?> Extra => new() { ["Admin:Require2FA"] = "true" };
}

public class TwoFactorTests : IClassFixture<RequireMfaFactory>
{
    private readonly RequireMfaFactory _f;
    public TwoFactorTests(RequireMfaFactory f) => _f = f;

    private static byte[] FromBase32(string s)
    {
        const string a = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>(); int buf = 0, bits = 0;
        foreach (var ch in s.Replace(" ", "")) { buf = (buf << 5) | a.IndexOf(ch); bits += 5; if (bits >= 8) { bytes.Add((byte)(buf >> (bits - 8))); bits -= 8; } }
        return bytes.ToArray();
    }

    [Fact]
    public async Task Operator_must_enroll_then_needs_code_to_sign_in()
    {
        // 1. Password-only sign-in is forced to the 2FA setup page.
        var (c, _) = await Login(_f);
        var noRedirect = _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var page = await c.GetStringAsync("/Patrons");
        Assert.Contains("requires two-factor sign-in", page);
        Assert.Contains("data:image/png;base64,", page);

        // 2. Enroll with a code computed from the displayed key.
        var key = Regex.Match(page, "<code>([A-Z2-7 ]+)</code>").Groups[1].Value;
        var secret = FromBase32(key);
        var bad = await PostForm(c, "/Admins/TwoFactor", new() { ["Code"] = "000000" });
        Assert.Contains("didn&#x27;t match", await bad.Content.ReadAsStringAsync());
        var step = Totp.StepAt(DateTimeOffset.UtcNow);
        var ok = await PostForm(c, "/Admins/TwoFactor", new() { ["Code"] = Totp.Code(secret, step - 1) });
        Assert.Contains("Two-factor sign-in is on", await ok.Content.ReadAsStringAsync());
        Assert.Contains("Patrons", await c.GetStringAsync("/Patrons"));

        // 3. New sign-in: password alone fails; password + fresh code works.
        var (c2, r2) = await Login(_f);
        Assert.Contains("6-digit code", await r2.Content.ReadAsStringAsync());
        var (c3, r3) = await Login(_f, Totp.Code(secret, step));
        Assert.DoesNotContain("6-digit code", await r3.Content.ReadAsStringAsync());
        Assert.DoesNotContain("requires two-factor", await c3.GetStringAsync("/Patrons"));

        // 4. The same code can't be replayed.
        var (_, r4) = await Login(_f, Totp.Code(secret, step));
        Assert.Contains("6-digit code", await r4.Content.ReadAsStringAsync());
    }
}
