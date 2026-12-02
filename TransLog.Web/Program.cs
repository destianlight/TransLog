using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using TransLog.Web;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using TransLog.Web.Security;
using TransLog.Web.Storage;

// South Africa only: one fixed culture for the whole app (see AppCulture.cs).
CultureInfo.DefaultThreadCurrentCulture = AppCulture.ZA;
CultureInfo.DefaultThreadCurrentUICulture = AppCulture.ZA;

// A crash during startup is written to logs\startup-error.txt next to the app (the stdout log can stay empty on IIS).
AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteStartupError(e.ExceptionObject);

var builder = WebApplication.CreateBuilder(args);

// ---- Database: the connection string lives only on the server (appsettings.Production.json) ----
builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    var cs = sp.GetRequiredService<IConfiguration>().GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(cs))
        throw new InvalidOperationException("ConnectionStrings:Default is not set. Put it in appsettings.Production.json on the server.");
    options.UseSqlServer(cs, sql => sql.UseCompatibilityLevel(150)); // SQL Server 2019 behaviour
});

// ---- Login ----
builder.Services
    .AddIdentity<AppUser, AppRole>(o =>
    {
        // Simple passwords: at least 6 characters, no other rules.
        o.Password.RequiredLength = 6;
        o.Password.RequiredUniqueChars = 1;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;

        // 5 wrong tries locks the account for 5 minutes.
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
        o.Lockout.AllowedForNewUsers = true;

        // Drivers may have no email, so Identity's own email check is off; AppUserValidator checks that
        // emails and cell numbers are unique (Part 3c).
        o.User.RequireUniqueEmail = false;
        o.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders()
    .AddUserValidator<AppUserValidator>()
    .AddClaimsPrincipalFactory<AppClaimsFactory>();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "translog.auth";
    o.LoginPath = "/login";
    o.LogoutPath = "/logout";
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.SlidingExpiration = true;
    // Part 9h: not logged in on a /driver page goes to the driver login, everything else to the normal login.
    o.Events.OnRedirectToLogin = ctx =>
    {
        if (ctx.Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        var target = ctx.Request.Path.StartsWithSegments("/driver", StringComparison.OrdinalIgnoreCase)
            ? "/driver/login"
            : ctx.Options.LoginPath.Value;
        var back = Uri.EscapeDataString(ctx.Request.PathBase + ctx.Request.Path + ctx.Request.QueryString);
        ctx.Response.Redirect($"{target}?{ctx.Options.ReturnUrlParameter}={back}");
        return Task.CompletedTask;
    };
    // Logged in but not allowed (e.g. an Owner opening /sysadmin): answer "not found".
    o.Events.OnRedirectToAccessDenied = ctx =>
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    };
});

// The login cookie is checked against the database every minute (setting Login:RecheckSeconds, default 60).
// A deactivated user or company, a changed password, or a login on another device logs this one out
// within that time: each login gets a new security stamp (Login.cshtml.cs), so one account = one device.
builder.Services.AddOptions<SecurityStampValidatorOptions>()
    .Configure<IConfiguration>((o, config) =>
        o.ValidationInterval = TimeSpan.FromSeconds(Math.Max(0, config.GetValue("Login:RecheckSeconds", 60))));

// ---- Keys that lock the login cookie ----
// Saved as files in App_Data/keys (setting DataProtection:KeysPath), so logins survive app restarts and
// deploys ("Keep me logged in"). Without this the keys live only in memory and every app pool recycle
// on Plesk logs everybody out. Deploy never deletes App_Data; IIS never serves it. Never commit the keys.
builder.Services.AddDataProtection().SetApplicationName("TransLog");
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IConfiguration, IWebHostEnvironment, ILoggerFactory>((o, config, env, logs) =>
    {
        var path = config["DataProtection:KeysPath"];
        var folder = string.IsNullOrWhiteSpace(path) ? Path.Combine(env.ContentRootPath, "App_Data", "keys") : path;
        o.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(folder), logs);
    });

// ---- Who may open what: everything needs a login unless a page says [AllowAnonymous] ----
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Policies.SysAdmin, p => p.RequireRole(Roles.SysAdmin))
    .AddPolicy(Policies.CompanyMember, p => p.RequireRole(Roles.Company).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.CompanyOwner, p => p.RequireRole(Roles.Owner).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.CompanyAdmin, p => p.RequireRole(Roles.Owner, Roles.Admin).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.CompanyCapture, p => p.RequireRole(Roles.Owner, Roles.Admin, Roles.Capturer).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.DriverMember, p => p.RequireRole(Roles.Driver).RequireClaim(AppClaims.CompanyId));

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeAreaFolder("SysAdmin", "/", Policies.SysAdmin);
    o.Conventions.AuthorizeAreaFolder("Company", "/", Policies.CompanyMember);
    o.Conventions.AuthorizeAreaFolder("Driver", "/", Policies.DriverMember);
    o.Conventions.AllowAnonymousToAreaPage("Driver", "/Login"); // Part 9h: the driver login is open to everybody
    // Only the Owner manages users and settings (both rules apply).
    // Part 7a: Admins manage users too (never Owners) and see the Activity log; Settings stays Owner only.
    o.Conventions.AuthorizeAreaFolder("Company", "/Users", Policies.CompanyAdmin);
    o.Conventions.AuthorizeAreaPage("Company", "/Settings", Policies.CompanyOwner);
    o.Conventions.AuthorizeAreaPage("Company", "/Activity", Policies.CompanyAdmin);
    o.Conventions.AuthorizeAreaPage("Company", "/PhotoChecks", Policies.CompanyAdmin);
    // The Owner and Admins manage drivers and vehicles.
    o.Conventions.AuthorizeAreaFolder("Company", "/Drivers", Policies.CompanyAdmin);
    o.Conventions.AuthorizeAreaFolder("Company", "/Vehicles", Policies.CompanyAdmin);
    o.Conventions.AuthorizeAreaFolder("Company", "/Links", Policies.CompanyAdmin);
    // Office capture (Part 4b): the Owner, Admins and Capturers add photos; every office role sees the Captures list.
    o.Conventions.AuthorizeAreaPage("Company", "/Capture", Policies.CompanyCapture);
    // Part 9a: every office role reads notes; Owner, Admin and Capturer add them; Owner and Admin set up the categories.
    o.Conventions.AuthorizeAreaPage("Company", "/Notes/New", Policies.CompanyCapture);
    o.Conventions.AuthorizeAreaPage("Company", "/Notes/Setup", Policies.CompanyAdmin);
});
builder.Services.AddRouting(o => o.LowercaseUrls = true);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuditLogger>();
builder.Services.AddScoped<CurrentCompany>();
builder.Services.AddScoped<TransLog.Web.Areas.CompanyArea.LinkService>();
builder.Services.AddScoped<AreaBadges>();
builder.Services.AddScoped<LoginService>(); // Part 9h: shared by /login and /driver/login
// Part 4a: uploaded photos on disk (outside wwwroot) and saving captures.
builder.Services.AddSingleton<IFileStore, LocalFileStore>();
builder.Services.AddScoped<CaptureService>();
// Part 4c: driver profile photos.
builder.Services.AddScoped<TransLog.Web.Fleet.DriverPhotos>();
// Part 5a1: AI prompts and capture types, managed by SysAdmins.
builder.Services.AddScoped<TransLog.Web.Ai.PromptService>();
// Part 5a2a: AI providers (keys encrypted with the data protection keys above), prices and platform settings.
builder.Services.AddSingleton<TransLog.Web.Ai.AiKeys>();
builder.Services.AddScoped<TransLog.Web.Ai.AiProviders>();
builder.Services.AddHttpClient("ai", c => c.Timeout = TimeSpan.FromSeconds(20));
// Part 5a2b1: reading slips. One call can take 20 s or more (the upload is processed first), so a longer timeout.
builder.Services.AddHttpClient(TransLog.Web.Ai.VisionClientFactory.HttpName, c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddSingleton<TransLog.Web.Ai.IVisionClientFactory, TransLog.Web.Ai.VisionClientFactory>();
builder.Services.AddScoped<TransLog.Web.Ai.SlipReader>();
// Part 5a2b2: the background worker that reads waiting slips (Capture rows with Status Processing are the queue).
builder.Services.AddSingleton<TransLog.Web.Ai.AiQueue>();
builder.Services.AddScoped<TransLog.Web.Ai.CaptureReader>();
builder.Services.AddHostedService<TransLog.Web.Ai.AiWorker>();
// Part 5b: live slip updates (SignalR) on My slips and the Captures list.
builder.Services.AddSignalR();
builder.Services.AddSingleton<CaptureLive>();
// Part 5b2: remove, restore and correct values.
builder.Services.AddScoped<CaptureActions>();
builder.Services.AddScoped<CaptureReview>(); // Part 6a
// SysAdmin System info page (server, .NET, SQL Server, speed tests, location).
builder.Services.AddScoped<TransLog.Web.Admin.SystemInfo>();
builder.Services.AddHttpClient(TransLog.Web.Admin.SystemInfo.HttpName, c =>
{
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("TransLog/1.0");
});
// Part 5c1: checks (duplicates, slip date, registration, required fields) stored as CaptureFlag rows.
builder.Services.AddScoped<CaptureChecks>();
builder.Services.AddScoped<PhotoChecks>(); // Part 7a
builder.Services.AddScoped<CategorySuggestions>(); // Part 7a
builder.Services.AddScoped<TransLog.Web.Reporting.FuelReports>(); // Part 8a
builder.Services.AddScoped<TransLog.Web.Reporting.SpendReports>(); // Part 8b
builder.Services.AddScoped<TransLog.Web.Reporting.DashboardReports>(); // Part 8b3
// Part 9a: notes (text, photos, location) and the company's note categories with their photo plans.
builder.Services.AddScoped<TransLog.Web.Notes.NoteService>();
builder.Services.AddScoped<TransLog.Web.Notes.NoteSetup>();
builder.Services.AddScoped<TransLog.Web.Notes.NoteChecker>(); // Part 9b
builder.Services.AddScoped<TransLog.Web.Notes.NotePhotoReader>();
// Part 5d1: USD/ZAR from Frankfurter, else the ECB daily file (Platform settings "Get rate" and the daily update).
builder.Services.AddHttpClient(TransLog.Web.Ai.HttpRateFetcher.HttpName, c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<TransLog.Web.Ai.IRateFetcher, TransLog.Web.Ai.HttpRateFetcher>();
builder.Services.AddScoped<TransLog.Web.Ai.ExchangeRates>();
// Part 5d2: Check provider (the AI reads the provider's official pricing page; a SysAdmin applies the result).
builder.Services.AddScoped<TransLog.Web.Ai.PriceCheck>();
// Part 9g: addresses for slip photos, notes and location steps. Order asked: saved within 50 m, Geo, Nominatim, Geoapify.
builder.Services.Configure<TransLog.Web.Places.AddressOptions>(builder.Configuration.GetSection(TransLog.Web.Places.AddressOptions.Section));
builder.Services.AddHttpClient(TransLog.Web.Places.AddressOptions.HttpName, c =>
{
    c.Timeout = Timeout.InfiniteTimeSpan; // the limit for each call is Address:TimeoutSeconds, applied in AddressText.CallAsync
    c.DefaultRequestHeaders.UserAgent.ParseAdd("TransLog/1.0 (+https://trans-log.duckdns.org)");
});
builder.Services.AddSingleton<TransLog.Web.Places.IAddressLookup, TransLog.Web.Places.GeoAddressLookup>();
builder.Services.AddSingleton<TransLog.Web.Places.IAddressLookup, TransLog.Web.Places.NominatimLookup>();
builder.Services.AddSingleton<TransLog.Web.Places.IAddressLookup, TransLog.Web.Places.GeoapifyLookup>();
builder.Services.AddSingleton<TransLog.Web.Places.GeoapifyNearbyLookup>(); // Geoapify Places, for comparing with Geo on SysAdmin > Addresses
builder.Services.AddSingleton<TransLog.Web.Places.GeoNearbyLookup>(); // Geo /nearby: fuel stations, toll plazas, tyre shops, repairers, truck stops (SysAdmin > Addresses)
builder.Services.AddSingleton<TransLog.Web.Places.AddressQueue>(); // Part 9g fix 1: slips and notes wake the address worker
builder.Services.AddSingleton<TransLog.Web.Places.AddressSkipper>();
builder.Services.AddScoped<TransLog.Web.Places.AddressResolver>();
builder.Services.AddScoped<TransLog.Web.Places.AddressFiller>();
builder.Services.AddHostedService<TransLog.Web.Places.AddressWorker>();

builder.Services.Configure<RequestLocalizationOptions>(o =>
{
    o.DefaultRequestCulture = new RequestCulture(AppCulture.ZA);
    o.SupportedCultures = [AppCulture.ZA];
    o.SupportedUICultures = [AppCulture.ZA];
    o.RequestCultureProviders.Clear(); // the visitor's browser language cannot change it
});

var app = builder.Build();

// Migrations, roles and the first system admin.
try
{
    await DbInitializer.RunAsync(app.Services, app.Configuration, app.Logger);
}
catch (Exception ex)
{
    WriteStartupError(ex);
    throw;
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseRequestLocalization();
app.UseHttpsRedirection();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets().AllowAnonymous();
app.MapRazorPages().WithStaticAssets();
app.MapPwa(); // Part 9h: /driver.webmanifest and /app-version
app.MapPhotoFiles();
app.MapHub<CaptureHub>(CaptureHub.Path);

app.Run();

static void WriteStartupError(object error)
{
    try
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "startup-error.txt"),
            $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
    }
    catch
    {
        // Nowhere left to write it.
    }
}

// Lets the test project start the app.
public partial class Program { }
