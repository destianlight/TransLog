using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Security;

// The folder is Areas/Driver, but the namespace is DriverArea so it does not clash with the Driver class.
namespace TransLog.Web.Areas.DriverArea.Pages;

/// <summary>
/// Part 9h: the driver's own login page (/driver/login), the first page of the installed driver app. A bare page with
/// nothing but the login (cell number and password), always dark. It uses the same check as the normal login, so the
/// normal login page keeps working for everybody and a driver who uses it still lands on the driver pages.
/// </summary>
[AllowAnonymous]
public class LoginModel(LoginService logins) : PageModel
{
    // One message for every failure, so nobody can find out which cell numbers exist.
    private const string Failed = "Login failed. Check your cell number and your password.";

    [BindProperty, Required(ErrorMessage = "Enter your cell number."), StringLength(256)]
    public string Login { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "Enter your password."), DataType(DataType.Password)]
    public string Password { get; set; } = "";

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }

    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true ? LocalRedirect("/go") : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        // A driver's phone stays logged in (14 days), so there is no "keep me logged in" box here.
        switch (await logins.SignInAsync(Login, Password, rememberMe: true))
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
        return LocalRedirect("/go");
    }
}
