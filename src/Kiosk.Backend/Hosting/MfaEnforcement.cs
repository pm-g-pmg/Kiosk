using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Kiosk.Backend.Hosting;

public static class AdminClaims
{
    public const string Mfa = "kiosk_mfa";
}

/// <summary>When Admin:Require2FA is on, a signed-in operator without 2FA can only reach the 2FA setup page.</summary>
public sealed class MfaEnforcementFilter(IConfiguration config) : IAsyncPageFilter
{
    private static readonly string[] Allowed = ["/Admins/TwoFactor", "/Logout", "/Login", "/Error"];

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext ctx, PageHandlerExecutionDelegate next)
    {
        var user = ctx.HttpContext.User;
        if (config.GetValue("Admin:Require2FA", true)
            && user.Identity?.IsAuthenticated == true
            && user.FindFirst(AdminClaims.Mfa)?.Value != "1"
            && !Allowed.Contains(ctx.ActionDescriptor.ViewEnginePath, StringComparer.OrdinalIgnoreCase))
        {
            ctx.Result = new RedirectToPageResult("/Admins/TwoFactor");
            return;
        }
        await next();
    }
}
