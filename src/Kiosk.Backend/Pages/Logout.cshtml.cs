using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Kiosk.Backend.Pages;

public class LogoutModel : AdminPageModel
{
    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync()
    {
        await Audit.WriteAsync(Actor, "admin.logout");
        await HttpContext.SignOutAsync();
        return RedirectToPage("/Login");
    }
}
