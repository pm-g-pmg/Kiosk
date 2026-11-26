using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Kiosk.Backend.Tests;

public class AdminConsoleTests : IClassFixture<BackendFactory>
{
    private readonly BackendFactory _f;
    public AdminConsoleTests(BackendFactory f) => _f = f;

    private HttpClient NoRedirect() => _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Theory]
    [InlineData("/")]
    [InlineData("/Patrons")]
    [InlineData("/Profiles")]
    [InlineData("/Machines")]
    [InlineData("/Sessions")]
    [InlineData("/Audit")]
    [InlineData("/Admins")]
    public async Task Console_requires_login(string path)
    {
        var r = await NoRedirect().GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.StartsWith("/Login", r.Headers.Location!.PathAndQuery);
    }

    private static async Task<string> Token(HttpClient c, string path)
    {
        var html = await c.GetStringAsync(path);
        return Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
    }

    private async Task<HttpClient> LoggedIn()
    {
        var c = _f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var token = await Token(c, "/Login");
        var r = await c.PostAsync("/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = "admin", ["Password"] = "correct-horse-battery", ["__RequestVerificationToken"] = token,
        }));
        r.EnsureSuccessStatusCode();
        return c;
    }

    [Fact]
    public async Task Admin_can_create_profile_patron_and_machine()
    {
        var c = await LoggedIn();

        var r = await c.PostAsync("/Profiles/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Label"] = "UI Strict", ["Input.TechloqUserName"] = "ui-strict", ["Input.Password"] = "ui-secret-pw",
            ["Input.RestrictionLevel"] = "99", ["__RequestVerificationToken"] = await Token(c, "/Profiles/Edit"),
        }));
        r.EnsureSuccessStatusCode();
        var list = await c.GetStringAsync("/Profiles");
        Assert.Contains("UI Strict", list);
        Assert.DoesNotContain("ui-secret-pw", list);
        var row = Regex.Match(list, "<td>UI Strict</td>.*?/Profiles/Edit/(\\d+)", RegexOptions.Singleline);
        Assert.True(row.Success);
        var editPage = await c.GetStringAsync("/Profiles/Edit/" + row.Groups[1].Value);
        Assert.Contains("ui-strict", editPage);
        Assert.DoesNotContain("ui-secret-pw", editPage);

        var machinePage = await c.GetStringAsync("/Machines/Edit");
        var profileId = Regex.Match(machinePage, "<option value=\"(\\d+)\">UI Strict").Groups[1].Value;
        r = await c.PostAsync("/Machines/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Name"] = "UI-PC", ["Input.DefaultProfileId"] = profileId, ["Input.Enabled"] = "true",
            ["__RequestVerificationToken"] = await Token(c, "/Machines/Edit"),
        }));
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Machine key", html);
        Assert.Matches("<div class=\"secret\">\\d+\\.[A-Za-z0-9_-]{40,}</div>", html);

        r = await c.PostAsync("/Patrons/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.DisplayName"] = "Carol", ["Input.Username"] = "Carol", ["Input.Password"] = "carolpw",
            ["Input.ProfileId"] = profileId, ["Input.Status"] = "Active",
            ["__RequestVerificationToken"] = await Token(c, "/Patrons/Edit"),
        }));
        r.EnsureSuccessStatusCode();
        Assert.Contains("carol", await c.GetStringAsync("/Patrons"));
        Assert.Contains("patron.create", await c.GetStringAsync("/Audit"));
    }

    [Fact]
    public async Task Posts_without_antiforgery_token_are_rejected()
    {
        var c = await LoggedIn();
        var r = await c.PostAsync("/Patrons/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.DisplayName"] = "Mallory", ["Input.Username"] = "mallory", ["Input.Password"] = "mallorypw",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }
}
