using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Pages;

[AllowAnonymous]
public class LogoutModel(SignInManager<AppUser> signIn) : PageModel
{
    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync()
    {
        // Part 9h: a driver lands on the driver login (inside the installed app), not on the public home page.
        var wasDriver = User.IsInRole(Roles.Driver);
        await signIn.SignOutAsync();
        return wasDriver ? LocalRedirect("/driver/login") : RedirectToPage("/Index");
    }
}
