using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Security;

namespace TransLog.Web.Data;

/// <summary>
/// Runs at startup: applies database migrations, makes sure the roles exist,
/// seeds the built-in AI prompts (Part 5a1), and creates the first system admin from server settings (SysAdmin:Email, SysAdmin:Password)
/// when there is none yet. After that the settings are ignored.
/// Fast start: one query asks for pending migrations. When there are none and the stored
/// <see cref="StartupVersionKey"/> equals <see cref="StartupVersion"/>, the roles, seeds, upgrades and the driver
/// login move are skipped (they already ran). Migrations are never skipped. Raise <see cref="StartupVersion"/>
/// whenever a seed, an upgrade or a startup data fix is added or changed, so the next start runs them once.
/// </summary>
public static class DbInitializer
{
    /// <summary>Raise by one when a seed, upgrade or startup data fix changes.</summary>
    public const int StartupVersion = 1;

    public const string StartupVersionKey = "Startup.Version";

    public static async Task RunAsync(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        var total = Stopwatch.StartNew();
        var step = Stopwatch.StartNew();
        void Took(string what)
        {
            logger.LogInformation("Startup: {Step} took {Ms} ms.", what, step.ElapsedMilliseconds);
            step.Restart();
        }

        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;

        var db = sp.GetRequiredService<AppDbContext>();
        var pending = (await db.Database.GetPendingMigrationsAsync()).Any();
        Took("checking migrations");
        if (pending)
        {
            await db.Database.MigrateAsync();
            Took("applying migrations");
        }

        var version = StartupVersion.ToString(CultureInfo.InvariantCulture);
        var done = !pending
            && await db.PlatformSettings.AsNoTracking().AnyAsync(s => s.Key == StartupVersionKey && s.Value == version);
        Took("reading startup version");

        var userManager = sp.GetRequiredService<UserManager<AppUser>>();

        if (!done)
        {
            await FirstRunStepsAsync(sp, db, userManager, logger, Took);
            var marker = await db.PlatformSettings.FirstOrDefaultAsync(s => s.Key == StartupVersionKey);
            if (marker is null)
            {
                marker = new PlatformSetting { Key = StartupVersionKey };
                db.PlatformSettings.Add(marker);
            }
            marker.Value = version;
            marker.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            Took("saving startup version");
        }

        // Part 5c2: newer check rules → read slips are checked again once by the worker (no AI calls). One query when nothing changed.
        var again = await TransLog.Web.Captures.CaptureChecks.CheckAgainWhenRulesChangedAsync(db);
        if (again > 0)
            logger.LogInformation("{Count} slips will be checked again with the new rules.", again);
        Took("rules version");

        await EnsureFirstAdminAsync(userManager, config, logger);
        Took("system admin check");
        logger.LogInformation("Startup: database ready in {Ms} ms ({Mode}).", total.ElapsedMilliseconds, done ? "fast start" : "full start");
    }

    /// <summary>Roles, built-in seeds, one-time upgrades and the driver login move. Skipped once the startup version is stored.</summary>
    private static async Task FirstRunStepsAsync(IServiceProvider sp, AppDbContext db, UserManager<AppUser> userManager,
        ILogger logger, Action<string> took)
    {
        var roleManager = sp.GetRequiredService<RoleManager<AppRole>>();
        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new AppRole(role));
        }

        // Part 5a1: the built-in AI prompts and capture types, only when missing (edits are never overwritten).
        var seeded = await TransLog.Web.Ai.PromptSeeds.SeedAsync(db);
        if (seeded > 0)
            logger.LogInformation("{Count} built-in AI prompt entries added.", seeded);

        // Part 7a, once: categories and "fuel bought counts as fuel" for the built-in fuel and receipt entries.
        var upgraded = await TransLog.Web.Ai.PromptSeeds.UpgradePart7aAsync(db);
        if (upgraded > 0)
            logger.LogInformation("{Count} built-in types got their Part 7a categories.", upgraded);

        // Part 5a2a: the DeepSeek provider (no key), its price row and the platform settings, only when missing.
        var aiSeeded = await TransLog.Web.Ai.AiSeeds.SeedAsync(db);
        if (aiSeeded > 0)
            logger.LogInformation("{Count} AI provider, price and setting rows added.", aiSeeded);

        took("roles and seeds");

        // Part 3c: driver logins made before the Driver role existed were Capturers; move them over.
        var driverLogins = await db.Drivers.IgnoreQueryFilters()
            .Where(d => d.UserId != null)
            .Select(d => d.UserId!.Value)
            .ToListAsync();
        foreach (var userId in driverLogins)
        {
            var login = await userManager.FindByIdAsync(userId.ToString(CultureInfo.InvariantCulture));
            if (login is null || await userManager.IsInRoleAsync(login, Roles.Driver))
                continue;
            await userManager.RemoveFromRolesAsync(login, await userManager.GetRolesAsync(login));
            await userManager.AddToRoleAsync(login, Roles.Driver);
            logger.LogInformation("Driver login {UserId} moved to the Driver role.", userId);
        }

        took("driver logins");
    }

    private static async Task EnsureFirstAdminAsync(UserManager<AppUser> userManager, IConfiguration config, ILogger logger)
    {
        if ((await userManager.GetUsersInRoleAsync(Roles.SysAdmin)).Count > 0)
            return;

        var email = config["SysAdmin:Email"]?.Trim();
        var password = config["SysAdmin:Password"];
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
        {
            logger.LogWarning("No system admin exists. Set SysAdmin:Email and SysAdmin:Password in the server settings and restart.");
            return;
        }

        var admin = new AppUser
        {
            FullName = config["SysAdmin:FullName"] ?? "TransLog admin",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        // SysAdmin:Cell is optional here; the admin can add it later on their user page.
        Logins.Apply(admin, email, config["SysAdmin:Cell"]);

        var result = await userManager.CreateAsync(admin, password);
        if (!result.Succeeded)
            throw new InvalidOperationException("Could not create the first system admin: "
                + string.Join("; ", result.Errors.Select(e => e.Description)));

        await userManager.AddToRoleAsync(admin, Roles.SysAdmin);
        logger.LogInformation("First system admin {Email} created.", email);
    }
}
