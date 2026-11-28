using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web;
using TransLog.Web.Ai;
using TransLog.Web.Data;

namespace TransLog.Tests;

/// <summary>Fake rate services (Part 5d1): answers by address; an address without an answer is "not reachable".</summary>
public sealed class FakeRateFetcher : IRateFetcher
{
    private readonly ConcurrentDictionary<string, RateFetch> _answers = new();

    public List<string> Calls { get; } = new();

    public void Set(string url, string? body, string? error = null) => _answers[url] = new RateFetch(body, error);

    public void Clear()
    {
        _answers.Clear();
        lock (Calls)
            Calls.Clear();
    }

    public Task<RateFetch> GetAsync(string url, CancellationToken ct = default)
    {
        lock (Calls)
            Calls.Add(url);
        return Task.FromResult(_answers.TryGetValue(url, out var a) ? a : new RateFetch(null, "not reachable"));
    }

    public static string Today => DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Frankfurter(decimal zar, string? date = null) =>
        "{\"amount\":1.0,\"base\":\"USD\",\"date\":\"" + (date ?? Today) + "\",\"rates\":{\"ZAR\":" + zar.ToString(CultureInfo.InvariantCulture) + "}}";

    public static string Ecb(decimal usd, decimal zar, string? date = null) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<gesmes:Envelope xmlns:gesmes=\"http://www.gesmes.org/xml/2002-08-01\" xmlns=\"http://www.ecb.int/vocabulary/2002-08-01/eurofxref\">"
        + "<gesmes:subject>Reference rates</gesmes:subject><Cube><Cube time=\"" + (date ?? Today) + "\">"
        + "<Cube currency=\"USD\" rate=\"" + usd.ToString(CultureInfo.InvariantCulture) + "\"/><Cube currency=\"JPY\" rate=\"165.12\"/>"
        + "<Cube currency=\"ZAR\" rate=\"" + zar.ToString(CultureInfo.InvariantCulture) + "\"/></Cube></Cube></gesmes:Envelope>";
}

/// <summary>Part 5d1: Get rate on Platform settings and the daily rate update.</summary>
public class Part5d1Tests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private async Task<T> InDbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = app.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private async Task SetRateAsync(decimal rate, DateTime updatedAt)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.PlatformSettings.SingleAsync(s => s.Key == PlatformSettings.UsdToZarKey);
        row.Value = AiPricing.Show(rate);
        row.UpdatedAt = updatedAt;
        var daily = await db.PlatformSettings.FirstOrDefaultAsync(s => s.Key == PlatformSettings.DailyRateKey);
        if (daily is not null)
            db.PlatformSettings.Remove(daily); // missing = on
        await db.SaveChangesAsync();
    }

    private async Task<string> DailyAsync()
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ExchangeRates>().DailyAsync();
    }

    private static Dictionary<string, string> Form(string rate, bool daily = true) => new()
    {
        ["Provider"] = "deepseek", ["UsdToZar"] = rate, ["AutoRotate"] = "false", ["DailyRate"] = daily ? "true" : "false",
    };

    [Fact]
    public async Task Get_rate_fills_the_box_from_Frankfurter_and_only_Save_keeps_it()
    {
        app.Rates.Clear();
        app.Rates.Set(ExchangeRates.FrankfurterUrl, FakeRateFetcher.Frankfurter(17.3359m));
        await SetRateAsync(16.5m, DateTime.UtcNow);
        var admin = await _s.AdminAsync();

        var page = await admin.Client.GetStringAsync("/sysadmin/settings");
        Assert.Contains("data-get-rate", page);
        Assert.Contains("Update the rate every day", page);

        var r = await Scenario.PostToAsync(admin, "/sysadmin/settings", "/sysadmin/settings?handler=Rate", Form("16.5"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("value=\"17.3359\"", html);
        Assert.Contains("17.3359 from Frankfurter (ECB rate of " + FakeRateFetcher.Today + ")", html);
        // Fix 1: Save must post to the page itself, not to ?handler=Rate (that only fetched the rate again).
        Assert.Contains("action=\"/sysadmin/settings\"", html);
        Assert.Single(app.Rates.Calls); // the ECB file is not needed
        Assert.Equal(16.5m, await InDbAsync(db => PlatformSettings.UsdToZarAsync(db))); // nothing saved yet

        r = await admin.PostFormAsync("/sysadmin/settings", Form("17.3359"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(17.3359m, await InDbAsync(db => PlatformSettings.UsdToZarAsync(db)));
        Assert.True(await InDbAsync(db => db.AuditLogs.IgnoreQueryFilters()
            .AnyAsync(a => a.Action == "PlatformSettingChanged" && a.Details!.Contains("Ai.UsdToZar") && a.Details.Contains("17.3359"))));
    }

    [Fact]
    public async Task Get_rate_uses_the_ECB_file_when_Frankfurter_fails_and_says_why_when_both_fail()
    {
        app.Rates.Clear();
        app.Rates.Set(ExchangeRates.FrankfurterUrl, null, "HTTP 503");
        app.Rates.Set(ExchangeRates.EcbUrl, FakeRateFetcher.Ecb(1.0957m, 18.9949m));
        var admin = await _s.AdminAsync();

        var r = await Scenario.PostToAsync(admin, "/sysadmin/settings", "/sysadmin/settings?handler=Rate", Form("16.5"));
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("value=\"17.3359\"", html);
        Assert.Contains("from the ECB daily file", html);

        // Both answer, but with a rate that is too old: refused with the reasons, the box keeps the typed value.
        app.Rates.Set(ExchangeRates.FrankfurterUrl, FakeRateFetcher.Frankfurter(17.1m, "2026-05-14"));
        app.Rates.Set(ExchangeRates.EcbUrl, "<html>not xml");
        r = await Scenario.PostToAsync(admin, "/sysadmin/settings", "/sysadmin/settings?handler=Rate", Form("16.75"));
        html = await r.Content.ReadAsStringAsync();
        Assert.Contains("No rate found", html);
        Assert.Contains("more than 7 days ago", html);
        Assert.Contains("Type it by hand", html);
        Assert.Contains("value=\"16.75\"", html);
    }

    [Fact]
    public async Task The_daily_update_saves_once_a_day_and_never_a_rate_far_off()
    {
        app.Rates.Clear();
        app.Rates.Set(ExchangeRates.FrankfurterUrl, FakeRateFetcher.Frankfurter(17.3359m));

        // Changed recently: nothing is fetched.
        await SetRateAsync(16.5m, DateTime.UtcNow.AddHours(-2));
        Assert.Equal("recent", await DailyAsync());
        Assert.Empty(app.Rates.Calls);

        // A day old: saved, audited as the daily update.
        await SetRateAsync(16.5m, DateTime.UtcNow.AddDays(-1));
        Assert.Equal("saved", await DailyAsync());
        Assert.Equal(17.3359m, await InDbAsync(db => PlatformSettings.UsdToZarAsync(db)));
        Assert.True(await InDbAsync(db => db.AuditLogs.IgnoreQueryFilters()
            .AnyAsync(a => a.Action == "PlatformSettingChanged" && a.Details!.Contains("daily update by TransLog") && a.UserId == null)));

        // More than 20% away: not saved, the audit log says so.
        await SetRateAsync(12m, DateTime.UtcNow.AddDays(-2));
        Assert.Equal("too far off", await DailyAsync());
        Assert.Equal(12m, await InDbAsync(db => PlatformSettings.UsdToZarAsync(db)));
        Assert.True(await InDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "ExchangeRateNotSaved")));

        // Switched off on Platform settings: nothing happens.
        var admin = await _s.AdminAsync();
        var r = await admin.PostFormAsync("/sysadmin/settings", Form("12", daily: false));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.False(await InDbAsync(db => PlatformSettings.DailyRateAsync(db)));
        app.Rates.Clear();
        Assert.Equal("off", await DailyAsync());
        Assert.Empty(app.Rates.Calls);
    }
}

/// <summary>Part 5d1: reading the two rate services and the rate checks, without the app.</summary>
public class ExchangeRateRuleTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    [Fact]
    public void Frankfurter_answers_are_read()
    {
        var (rate, date) = ExchangeRates.ReadFrankfurter("{\"amount\":1.0,\"base\":\"USD\",\"date\":\"2026-11-27\",\"rates\":{\"ZAR\":17.3359}}");
        Assert.Equal(17.3359m, rate);
        Assert.Equal(new DateOnly(2026, 11, 27), date);
        var bad = ExchangeRates.ReadFrankfurter("not json");
        Assert.Null(bad.Rate);
        Assert.Null(bad.Date);
        Assert.Null(ExchangeRates.ReadFrankfurter("{\"date\":\"2026-11-27\",\"rates\":{\"EUR\":0.91}}").Rate);
    }

    [Fact]
    public void The_ECB_file_gives_rand_per_dollar_from_the_two_euro_rates()
    {
        var (rate, date) = ExchangeRates.ReadEcb(FakeRateFetcher.Ecb(1.0957m, 18.9949m, "2026-11-27"));
        Assert.Equal(17.3359m, rate);
        Assert.Equal(new DateOnly(2026, 11, 27), date);
        var bad = ExchangeRates.ReadEcb("<html>");
        Assert.Null(bad.Rate);
        Assert.Null(bad.Date);
        Assert.Null(ExchangeRates.ReadEcb(FakeRateFetcher.Ecb(0m, 18.9949m)).Rate);
    }

    [Fact]
    public void Only_believable_recent_rates_pass()
    {
        Assert.Null(ExchangeRates.Check(17.3359m, new DateOnly(2026, 11, 27), Today));
        Assert.Null(ExchangeRates.Check(17.3359m, new DateOnly(2026, 11, 21), Today)); // 7 days
        Assert.Contains("more than 7 days ago", ExchangeRates.Check(16.4069m, new DateOnly(2026, 5, 14), Today));
        Assert.Contains("not a believable rate", ExchangeRates.Check(1.0957m, Today, Today));
        Assert.Contains("in the future", ExchangeRates.Check(17m, new DateOnly(2026, 12, 5), Today));
        Assert.Contains("no date", ExchangeRates.Check(17m, null, Today));
        Assert.Contains("no USD/ZAR rate", ExchangeRates.Check(null, Today, Today));
    }
}
