using Kiosk.Backend.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Kiosk.Backend.Pages;

public abstract class AdminPageModel : PageModel
{
    protected string Actor => $"admin:{User.Identity?.Name ?? "?"}";
    protected void Flash(string msg) => TempData["Flash"] = msg;
    protected void Error(string msg) => TempData["Error"] = msg;
    protected AuditLog Audit => HttpContext.RequestServices.GetRequiredService<AuditLog>();
}

public static class Fmt
{
    public static string When(DateTimeOffset? t) => t is null ? "—" : t.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public static string Ago(DateTimeOffset? t)
    {
        if (t is null) return "never";
        var d = DateTimeOffset.UtcNow - t.Value;
        return d.TotalSeconds < 90 ? "just now" : d.TotalMinutes < 90 ? $"{(int)d.TotalMinutes} min ago"
             : d.TotalHours < 36 ? $"{(int)d.TotalHours} h ago" : When(t);
    }
}
