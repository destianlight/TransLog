using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TransLog.Tests;

/// <summary>
/// Part 9h: the driver app. The driver has his own bare login page (/driver/login), drivers get the dark theme, the
/// manifest and the version check, and the normal login keeps working for everybody.
/// </summary>
public class Part9hTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private static async Task<string> HtmlAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();

    /// <summary>A company with one driver (cell as typed, password "driver1"); returns the Owner, logged in.</summary>
    private async Task<Browser> CompanyWithDriverAsync(string company, string cell, string surname)
    {
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@" + surname.ToLowerInvariant() + ".test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Thabo", surname, cell);
        return owner;
    }

    [Fact]
    public async Task The_driver_login_is_a_bare_dark_page_open_to_everybody()
    {
        var page = await app.NewBrowser().GetAsync("/driver/login");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await HtmlAsync(page);

        Assert.Contains("Cell number", html);
        Assert.Contains("Password", html);
        Assert.Contains("data-bs-theme=\"dark\"", html);
        Assert.Contains("id=\"tlSplash\"", html);                   // the logo cover
        Assert.Contains("/resources/driver-splash", html);
        Assert.Contains("rel=\"manifest\" href=\"/driver.webmanifest\"", html);
        Assert.Contains("/resources/page-driver-login", html);
        Assert.Contains("/resources/page-driver-app", html);

        // Nothing about TransLog and no menu: just the login.
        Assert.DoesNotContain("How it works", html);
        Assert.DoesNotContain("WhatsApp", html);
        Assert.DoesNotContain("Privacy (POPIA)", html);
        Assert.DoesNotContain("mainNav", html);
        Assert.DoesNotContain("Keep me logged in", html);
    }

    [Fact]
    public async Task A_driver_logs_in_on_the_driver_page_and_wrong_details_are_refused()
    {
        await CompanyWithDriverAsync("Nine H One", "0829910001", "Ninehone");

        var phone = app.NewBrowser();
        var wrong = await phone.PostFormAsync("/driver/login", new() { ["Login"] = "0829910001", ["Password"] = "nope-nope" });
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Contains("Login failed. Check your cell number and your password.", await HtmlAsync(wrong));

        var empty = await phone.PostFormAsync("/driver/login", new() { ["Login"] = "", ["Password"] = "" });
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Contains("Enter your cell number.", await HtmlAsync(empty));

        var ok = await phone.PostFormAsync("/driver/login", new() { ["Login"] = "082 991 0001", ["Password"] = "driver1" });
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.Equal("/go", ok.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("/driver")).StatusCode);

        // Opening the driver login while logged in goes straight on.
        var again = await phone.GetAsync("/driver/login");
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Equal("/go", again.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_normal_login_still_works_for_a_driver_and_the_driver_login_works_for_the_office()
    {
        await CompanyWithDriverAsync("Nine H Two", "0829910002", "Ninehtwo");

        var driver = app.NewBrowser();
        var viaNormal = await driver.LoginAsync("0829910002", "driver1");
        Assert.Equal(HttpStatusCode.Redirect, viaNormal.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await driver.GetAsync("/driver")).StatusCode);

        // The Owner can use the driver page too and lands in the company area (/go decides).
        var office = app.NewBrowser();
        var viaDriver = await office.PostFormAsync("/driver/login", new() { ["Login"] = "owner@ninehtwo.test", ["Password"] = "owner1" });
        Assert.Equal(HttpStatusCode.Redirect, viaDriver.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await office.GetAsync("/go")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await office.GetAsync("/company")).StatusCode);
    }

    [Fact]
    public async Task Not_logged_in_on_a_driver_page_goes_to_the_driver_login_and_back()
    {
        await CompanyWithDriverAsync("Nine H Three", "0829910003", "Ninehthree");

        var anon = app.NewBrowser();
        var driverPage = await anon.GetAsync("/driver/slips");
        Assert.Equal(HttpStatusCode.Redirect, driverPage.StatusCode);
        var where = driverPage.Headers.Location?.OriginalString ?? "";
        Assert.Contains("/driver/login", where);
        Assert.Contains("ReturnUrl=%2Fdriver%2Fslips", where, StringComparison.OrdinalIgnoreCase);

        // Every other page still goes to the normal login.
        var office = await anon.GetAsync("/company");
        Assert.Equal(HttpStatusCode.Redirect, office.StatusCode);
        var officeWhere = office.Headers.Location?.OriginalString ?? "";
        Assert.Contains("/login", officeWhere);
        Assert.DoesNotContain("/driver/login", officeWhere);

        // After the login the driver is taken back to the page he wanted.
        var back = await anon.PostFormAsync("/driver/login?ReturnUrl=%2Fdriver%2Fslips", new() { ["Login"] = "0829910003", ["Password"] = "driver1" });
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal("/driver/slips", back.Headers.Location?.OriginalString);

        // A web address that leaves the site is not followed.
        var other = app.NewBrowser();
        var away = await other.PostFormAsync("/driver/login?ReturnUrl=https%3A%2F%2Fexample.com%2F", new() { ["Login"] = "0829910003", ["Password"] = "driver1" });
        Assert.Equal("/go", away.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Logging_out_a_driver_goes_to_the_driver_login_and_the_office_to_the_home_page()
    {
        var owner = await CompanyWithDriverAsync("Nine H Four", "0829910004", "Ninehfour");

        var phone = await _s.LoginAsync("0829910004", "driver1");
        var driverOut = await Scenario.PostToAsync(phone, "/driver", "/logout", new());
        Assert.Equal(HttpStatusCode.Redirect, driverOut.StatusCode);
        Assert.Equal("/driver/login", driverOut.Headers.Location?.OriginalString);

        var officeOut = await Scenario.PostToAsync(owner, "/company", "/logout", new());
        Assert.Equal(HttpStatusCode.Redirect, officeOut.StatusCode);
        Assert.DoesNotContain("/driver/login", officeOut.Headers.Location?.OriginalString ?? "");
    }

    [Fact]
    public async Task Driver_pages_are_dark_and_carry_the_app_while_the_rest_follows_the_phone()
    {
        var owner = await CompanyWithDriverAsync("Nine H Five", "0829910005", "Ninehfive");
        var phone = await _s.LoginAsync("0829910005", "driver1");

        var home = await HtmlAsync(await phone.GetAsync("/driver"));
        Assert.Contains("setAttribute('data-bs-theme', 'dark')", home);
        Assert.DoesNotContain("prefers-color-scheme", home);
        Assert.Contains("rel=\"manifest\" href=\"/driver.webmanifest\"", home);
        Assert.Contains("name=\"tl-version\"", home);
        Assert.Contains("/resources/page-driver-app", home);
        Assert.Contains("id=\"tlInstall\" hidden", home);           // the Install box, shown only when the phone offers it
        // Fix 1: a display utility such as d-flex on the same element beats the hidden attribute (it is !important).
        var installTag = Regex.Match(home, "<div[^>]*id=\"tlInstall\"[^>]*>").Value;
        Assert.NotEmpty(installTag);
        Assert.DoesNotContain("d-flex", installTag);
        Assert.DoesNotContain("d-grid", installTag);

        // A driver's other pages (My account is outside /driver) are dark too.
        var account = await HtmlAsync(await phone.GetAsync("/account"));
        Assert.Contains("setAttribute('data-bs-theme', 'dark')", account);

        // The office and the public pages: as before.
        var company = await HtmlAsync(await owner.GetAsync("/company"));
        Assert.Contains("prefers-color-scheme", company);
        Assert.DoesNotContain("rel=\"manifest\"", company);
        Assert.DoesNotContain("page-driver-app", company);
        var landing = await HtmlAsync(await app.NewBrowser().GetAsync("/"));
        Assert.Contains("prefers-color-scheme", landing);
        Assert.DoesNotContain("rel=\"manifest\"", landing);
    }

    [Fact]
    public async Task The_manifest_and_the_version_are_served_without_a_login()
    {
        var anon = app.NewBrowser();

        var manifest = await anon.GetAsync("/driver.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-cache", manifest.Headers.CacheControl?.ToString() ?? "");
        using var doc = JsonDocument.Parse(await manifest.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal("/driver/", root.GetProperty("start_url").GetString());
        Assert.Equal("/", root.GetProperty("scope").GetString());
        Assert.Equal("standalone", root.GetProperty("display").GetString());
        Assert.Equal("#0B1F3A", root.GetProperty("background_color").GetString());
        Assert.Equal("#0B1F3A", root.GetProperty("theme_color").GetString());
        var icons = root.GetProperty("icons").EnumerateArray().ToList();
        Assert.Contains(icons, i => i.GetProperty("sizes").GetString() == "192x192");
        Assert.Contains(icons, i => i.GetProperty("sizes").GetString() == "512x512" && i.GetProperty("purpose").GetString() == "any");
        Assert.Contains(icons, i => i.GetProperty("purpose").GetString() == "maskable");

        // The version a page carries is the version the site answers with, so a page made before a deploy can tell.
        var version = await anon.GetAsync("/app-version");
        Assert.Equal(HttpStatusCode.OK, version.StatusCode);
        Assert.Contains("no-store", version.Headers.CacheControl?.ToString() ?? "");
        var current = (await version.Content.ReadAsStringAsync()).Trim();
        Assert.NotEmpty(current);
        var login = await HtmlAsync(await anon.GetAsync("/driver/login"));
        var meta = Regex.Match(login, "name=\"tl-version\" content=\"([^\"]+)\"");
        Assert.True(meta.Success);
        Assert.Equal(current, meta.Groups[1].Value);
    }
}
