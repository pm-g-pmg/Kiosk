using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Kiosk.Backend.Tests;

public static class ConsoleHelpers
{
    public static async Task<string> Token(HttpClient c, string path)
    {
        var html = await c.GetStringAsync(path);
        return Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
    }

    public static async Task<HttpResponseMessage> PostForm(HttpClient c, string path, Dictionary<string, string> form, string? tokenFrom = null)
    {
        form["__RequestVerificationToken"] = await Token(c, tokenFrom ?? path);
        return await c.PostAsync(path, new FormUrlEncodedContent(form));
    }

    public static async Task<(HttpClient Client, HttpResponseMessage Response)> Login(WebApplicationFactory<Program> f, string? code = null)
    {
        var c = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var form = new Dictionary<string, string> { ["Username"] = "admin", ["Password"] = "correct-horse-battery" };
        if (code is not null) form["Code"] = code;
        var r = await PostForm(c, "/Login", form);
        return (c, r);
    }
}
