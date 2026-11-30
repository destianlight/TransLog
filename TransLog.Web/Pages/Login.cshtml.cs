using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Security;

namespace TransLog.Web.Pages;

[AllowAnonymous]
public class LoginModel(LoginService logins) : PageModel
{
    // One message for every failure, so nobody can find out which emails or cell numbers exist.
    private const string Failed = "Login failed. Check your email or cell number and your password.";

    /// <summary>An email or a cell number (Part 3c).</summary>
    [BindProperty, Required(ErrorMessage = "Enter your email or cell number."), StringLength(256)]
    public string Login { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "Enter your password."), DataType(DataType.Password)]
    public string Password { get; set; } = "";

    [BindProperty]
    public bool RememberMe { get; set; } = true;

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }

    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true ? RedirectToPage("/Go") : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        // Part 9h: the check and the sign-in live in LoginService (the driver login page uses it too).
        switch (await logins.SignInAsync(Login, Password, RememberMe))
        {
            case LoginOutcome.LockedOut:
                Error = "Too many attempts. Try again in 5 minutes.";
                return Page();
            case LoginOutcome.Failed:
                Error = Failed;
                return Page();
        }

        if (!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
            return LocalRedirect(ReturnUrl);
        return RedirectToPage("/Go");
    }
}
