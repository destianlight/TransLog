using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;

namespace TransLog.Web.Security;

public enum LoginOutcome
{
    Ok,
    Failed,
    LockedOut,
}

/// <summary>
/// The one place that checks a login and signs the user in (Part 9h: the normal login page and the driver login page
/// share it). One account = one device: a new security stamp makes every older login cookie invalid at its next check
/// (within a minute, see Program.cs).
/// </summary>
public class LoginService(SignInManager<AppUser> signIn, UserManager<AppUser> users, AppDbContext db)
{
    public async Task<LoginOutcome> SignInAsync(string login, string password, bool rememberMe)
    {
        var user = await Logins.FindAsync(users, login);
        if (user is null || !user.IsActive || !await CompanyIsActiveAsync(user))
            return LoginOutcome.Failed;

        var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (result.IsLockedOut)
            return LoginOutcome.LockedOut;
        if (!result.Succeeded)
            return LoginOutcome.Failed;

        // Written straight to the table so a user check can never block a login.
        // A future system admin "log in as" must NOT do this.
        await NewSecurityStampAsync(user);
        await signIn.SignInAsync(user, isPersistent: rememberMe);
        return LoginOutcome.Ok;
    }

    private async Task NewSecurityStampAsync(AppUser user)
    {
        var stamp = Guid.NewGuid().ToString("N").ToUpperInvariant();
        await db.Users.IgnoreQueryFilters()
            .Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, stamp));

        // Keep the loaded user in step, without marking it as changed.
        var entry = db.Entry(user).Property(u => u.SecurityStamp);
        entry.CurrentValue = stamp;
        entry.OriginalValue = stamp;
    }

    private async Task<bool> CompanyIsActiveAsync(AppUser user) =>
        user.CompanyId is null || await db.Companies.AnyAsync(c => c.Id == user.CompanyId && c.IsActive);
}
