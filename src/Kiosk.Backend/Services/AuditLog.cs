using Kiosk.Backend.Data;

namespace Kiosk.Backend.Services;

public sealed class AuditLog(KioskDb db, TimeProvider clock, IHttpContextAccessor http)
{
    /// <summary>Adds an audit row to the current unit of work (saved with the caller's SaveChanges).</summary>
    public void Add(string actor, string action, string? details = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            At = clock.GetUtcNow(),
            Actor = Trunc(actor, 100),
            Action = Trunc(action, 100),
            Details = details is null ? null : Trunc(details, 2000),
            RemoteIp = http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
        });
    }

    public async Task WriteAsync(string actor, string action, string? details = null)
    {
        Add(actor, action, details);
        await db.SaveChangesAsync();
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];
}
