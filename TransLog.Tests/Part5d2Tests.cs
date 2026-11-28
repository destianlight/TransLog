using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web;
using TransLog.Web.Ai;
using TransLog.Web.Data;

namespace TransLog.Tests;

/// <summary>Part 5d2: Check provider (the AI reads the official pricing page; a SysAdmin applies the result).</summary>
public class Part5d2Tests(FakeAiApp f) : IClassFixture<FakeAiApp>
{
    private const string Pricing = "https://api-docs.deepseek.com/quick_start/pricing";
    private const string Moved = "https://api-docs.deepseek.com/pricing-2027";

    private readonly Scenario _s = new(f.App);

    private async Task<T> InDbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = f.App.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<AiProvider> DeepSeekAsync() => InDbAsync(db => db.AiProviders.AsNoTracking().SingleAsync(p => p.Key == "deepseek"));

    private async Task<AiPrice> NowAsync()
    {
        var p = await DeepSeekAsync();
        return (await InDbAsync(db => AiPricing.FindAsync(db, p.Id, p.Model, DateTime.UtcNow)))!;
    }

    private async Task<PriceCheckResult> RunAsync()
    {
        var p = await DeepSeekAsync();
        using var scope = f.Ai.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<PriceCheck>().RunAsync(p.Id))!;
    }

    private async Task<Browser> AiAdminAsync()
    {
        var admin = f.NewAiBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await admin.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword)).StatusCode);
        return admin;
    }

    /// <summary>A price check answer as the AI gives it.</summary>
    public static string PageJson(string source, decimal input, decimal cached, decimal output,
        decimal? offInput = null, decimal? offCached = null, decimal? offOutput = null,
        string? hours = null, string? days = null, string model = "deepseek-flash", bool stillAvailable = true) =>
        JsonSerializer.Serialize(new
        {
            source_url = source,
            timezone_printed = "UTC",
            models = new object[]
            {
                new
                {
                    model, reads_images = true, input_cache_miss = input, input_cache_hit = cached, output,
                    offpeak_input_cache_miss = offInput, offpeak_input_cache_hit = offCached, offpeak_output = offOutput,
                    peak_hours_utc = hours, peak_days = days, notes = "",
                },
                new { model = "deepseek-v4-pro", reads_images = false, input_cache_miss = 1.32m, input_cache_hit = 0.044m, output = 3.96m },
            },
            model_in_use = new { model, still_available = stillAvailable, renamed_to = (string?)null, retire_date = (string?)null, notice = (string?)null },
        });

    private static string SameAs(AiPrice p, string source) => PageJson(source, p.InputPerM, p.CachedInputPerM, p.OutputPerM,
        p.OffPeakInputPerM, p.OffPeakCachedPerM, p.OffPeakOutputPerM, p.PeakHoursUtc, p.PeakDays);

    private static WebAnswer Web(string json, params string[] pages) => new(FakeVisionClient.Ok(json, 3300, 1600, 500), pages);

    [Fact]
    public async Task Only_system_admins_open_Check_provider_and_it_is_linked()
    {
        var p = await DeepSeekAsync();
        var owner = await _s.CompanyWithOwnerAsync("Price Check Co", "owner@price-check.test");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/sysadmin/providers/check/{p.Id}")).StatusCode);

        var admin = await AiAdminAsync();
        Assert.Contains($"href=\"/sysadmin/providers/check/{p.Id}\"", await (await admin.GetAsync("/sysadmin/providers")).Content.ReadAsStringAsync());
        Assert.Contains($"href=\"/sysadmin/providers/check/{p.Id}\"", await (await admin.GetAsync($"/sysadmin/providers/prices/{p.Id}")).Content.ReadAsStringAsync());
        Assert.Contains("data-check-run", await (await admin.GetAsync($"/sysadmin/providers/check/{p.Id}")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/sysadmin/providers/check/99999")).StatusCode);

        // The price check prompt is seeded as a platform task, Global and on.
        var prompts = await (await admin.GetAsync("/sysadmin/prompts")).Content.ReadAsStringAsync();
        Assert.Contains("data-prompt-key=\"price_check\"", prompts);
        var entry = await InDbAsync(db => db.CaptureTypes.AsNoTracking().SingleAsync(t => t.Key == PromptRules.PriceCheckKey));
        Assert.Equal(PromptKind.Task, entry.Kind);
        Assert.True(entry.IsActive);
        Assert.Equal(PromptScope.Global, entry.Scope);
    }

    [Fact]
    public async Task The_saved_page_is_read_with_URL_reading_only_and_the_same_prices_give_nothing_to_apply()
    {
        var now = await NowAsync();
        var saved = (await DeepSeekAsync()).PricingUrl!; // the seeded page, or the page another test applied
        Assert.True(PriceCheck.OnDomain(saved, "deepseek.com"));
        f.Fake.Reset();
        f.Fake.Web = (prompt, tool) => Web(SameAs(now, saved), saved);

        var r = await RunAsync();
        Assert.Equal(PriceCheckOutcome.Found, r.Outcome);
        Assert.True(r.SameAsNow);
        Assert.False(r.CanApply);
        Assert.Equal(saved, r.SourceUrl);
        var call = Assert.Single(f.Fake.AskedWeb);
        Assert.Equal(WebTool.ReadUrl, call.Tool);
        Assert.Contains("Read this page: " + saved, call.Prompt);
        Assert.Contains("deepseek.com", call.Prompt);
        Assert.Contains("\"deepseek-flash\"", call.Prompt);
        Assert.DoesNotContain("{url}", call.Prompt);
        Assert.Contains(r.OtherModels, m => m.StartsWith("deepseek-v4-pro", StringComparison.Ordinal));
        Assert.True(r.Usd > 0);
        Assert.True(await InDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "AiPriceChecked" && a.Details!.Contains("same as now"))));

        // On the page: the result, no Apply form.
        var p = await DeepSeekAsync();
        var admin = await AiAdminAsync();
        var page = $"/sysadmin/providers/check/{p.Id}";
        var html = await (await Scenario.PostToAsync(admin, page, page + "?handler=Run", new())).Content.ReadAsStringAsync();
        Assert.Contains("data-check-outcome=\"Found\"", html);
        Assert.Contains("Nothing to apply", html);
        Assert.DoesNotContain("data-check-apply", html);
    }

    [Fact]
    public async Task New_prices_are_shown_in_red_when_far_off_and_Apply_adds_a_price_check_row_from_today()
    {
        var now = await NowAsync();
        var p = await DeepSeekAsync();
        var newInput = now.InputPerM * 2; // more than 50% up: red
        f.Fake.Reset();
        f.Fake.Web = (prompt, tool) => Web(PageJson(Pricing, newInput, now.CachedInputPerM, now.OutputPerM,
            now.OffPeakInputPerM, now.OffPeakCachedPerM, now.OffPeakOutputPerM, now.PeakHoursUtc, now.PeakDays), Pricing);

        var admin = await AiAdminAsync();
        var page = $"/sysadmin/providers/check/{p.Id}";
        var html = await (await Scenario.PostToAsync(admin, page, page + "?handler=Run", new())).Content.ReadAsStringAsync();
        Assert.Contains("data-check-outcome=\"Found\"", html);
        Assert.Contains("data-diff=\"Big\"", html);
        Assert.Contains("data-check-apply", html);

        // Apply refuses prices that claim to come from another site.
        var fields = new Dictionary<string, string>
        {
            ["SourceUrl"] = "https://pricing-mirror.example.com/deepseek",
            ["Apply.Model"] = p.Model,
            ["Apply.Input"] = AiPricing.Show(newInput), ["Apply.Cached"] = AiPricing.Show(now.CachedInputPerM), ["Apply.Output"] = AiPricing.Show(now.OutputPerM),
            ["Apply.OffPeakInput"] = AiPricing.Show(now.OffPeakInputPerM), ["Apply.OffPeakCached"] = AiPricing.Show(now.OffPeakCachedPerM),
            ["Apply.OffPeakOutput"] = AiPricing.Show(now.OffPeakOutputPerM),
            ["Apply.PeakHours"] = now.PeakHoursUtc ?? "", ["Apply.PeakDays"] = now.PeakDays ?? "",
        };
        var before = await InDbAsync(db => db.AiPrices.CountAsync(x => x.AiProviderId == p.Id));
        var r = await Scenario.PostToAsync(admin, page, page + "?handler=Apply", fields);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("must come from a page on deepseek.com", await r.Content.ReadAsStringAsync());
        Assert.Equal(before, await InDbAsync(db => db.AiPrices.CountAsync(x => x.AiProviderId == p.Id)));

        // From the official page: a new row from today, Source PriceCheck, and the page saved as the hint.
        fields["SourceUrl"] = Moved;
        r = await Scenario.PostToAsync(admin, page, page + "?handler=Apply", fields);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal($"/sysadmin/providers/prices/{p.Id}", r.Headers.Location?.OriginalString);
        var added = await InDbAsync(db => db.AiPrices.AsNoTracking().Where(x => x.AiProviderId == p.Id).OrderByDescending(x => x.Id).FirstAsync());
        Assert.Equal(AiPriceSource.PriceCheck, added.Source);
        Assert.Equal(newInput, added.InputPerM);
        Assert.Equal(AppCulture.SastDayStartUtc(DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow))), added.EffectiveFrom);
        Assert.Equal(newInput, (await NowAsync()).InputPerM);
        Assert.Equal(Moved, (await DeepSeekAsync()).PricingUrl);
        Assert.True(await InDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "AiPriceAdded" && a.Details!.Contains("price check"))));
        Assert.Contains("Price check", await (await admin.GetAsync($"/sysadmin/providers/prices/{p.Id}")).Content.ReadAsStringAsync());

        // The same prices again: nothing to add.
        r = await Scenario.PostToAsync(admin, page, page + "?handler=Apply", fields);
        Assert.Contains("same as the ones in use", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_page_without_prices_makes_one_search_and_only_the_official_page_it_names_is_read()
    {
        var now = await NowAsync();
        var start = (await DeepSeekAsync()).PricingUrl!;

        // The saved page has no prices; the search names a page on the official domain; that page is read (URL reading only).
        f.Fake.Reset();
        f.Fake.Web = (prompt, tool) => tool == WebTool.Search
            ? Web("{\"pricing_url\":\"" + Moved + "/new\"}", "https://github.com/someone/prices", Moved + "/new")
            : prompt.Contains(Moved + "/new", StringComparison.Ordinal)
                ? Web(SameAs(now, Moved + "/new"), Moved + "/new")
                : Web("{\"source_url\":\"" + start + "\",\"models\":[]}", start);
        var r = await RunAsync();
        Assert.Equal(PriceCheckOutcome.Found, r.Outcome);
        Assert.Equal(Moved + "/new", r.SourceUrl);
        Assert.Equal(new[] { WebTool.ReadUrl, WebTool.Search, WebTool.ReadUrl }, f.Fake.AskedWeb.Select(a => a.Tool).ToArray());
        Assert.Equal(3, r.Steps.Count);

        // The search names another site: not read, no prices.
        f.Fake.Reset();
        f.Fake.Web = (prompt, tool) => tool == WebTool.Search
            ? Web("{\"pricing_url\":\"https://deepseek-prices.example.com/\"}")
            : Web("{\"source_url\":\"" + start + "\",\"models\":[]}", start);
        r = await RunAsync();
        Assert.Equal(PriceCheckOutcome.NoPrices, r.Outcome);
        Assert.Contains("No prices found", r.Message);
        Assert.Contains("not on deepseek.com", r.Message);
        Assert.Equal(2, f.Fake.AskedWeb.Count);
        Assert.Null(r.Found);

        // An answer naming another site as its source is not used either.
        f.Fake.Reset();
        f.Fake.Web = (prompt, tool) => tool == WebTool.Search
            ? Web("{\"pricing_url\":null}")
            : Web(SameAs(now, "https://deepseek-prices.example.com/"));
        r = await RunAsync();
        Assert.Equal(PriceCheckOutcome.NoPrices, r.Outcome);
        Assert.Contains("which is not on deepseek.com", r.Message);
    }

    [Fact]
    public async Task Without_a_key_no_call_is_made()
    {
        var p = await DeepSeekAsync();
        f.Fake.Reset();
        using var scope = f.App.Services.CreateScope(); // the ordinary app: DeepSeek has no key
        var r = (await scope.ServiceProvider.GetRequiredService<PriceCheck>().RunAsync(p.Id))!;
        Assert.Equal(PriceCheckOutcome.CannotCheck, r.Outcome);
        Assert.Contains("No API key", r.Message);
        Assert.Empty(f.Fake.AskedWeb);
    }
}

/// <summary>Part 5d2: the price check rules without the app.</summary>
public class PriceCheckRuleTests
{
    [Fact]
    public void Only_https_pages_on_the_official_domain_count()
    {
        Assert.True(PriceCheck.OnDomain("https://api-docs.deepseek.com/quick_start/pricing/", "deepseek.com"));
        Assert.True(PriceCheck.OnDomain("https://deepseek.com/pricing", "DeepSeek.com"));
        Assert.False(PriceCheck.OnDomain("http://api-docs.deepseek.com/pricing", "deepseek.com"));
        Assert.False(PriceCheck.OnDomain("https://notdeepseek.com/pricing", "deepseek.com"));
        Assert.False(PriceCheck.OnDomain("https://deepseek.com.evil.example/pricing", "deepseek.com"));
        Assert.False(PriceCheck.OnDomain("https://github.com/x/deepseek.com", "deepseek.com"));
        Assert.False(PriceCheck.OnDomain(null, "deepseek.com"));
        Assert.False(PriceCheck.OnDomain("https://deepseek.com/", null));
    }

    [Fact]
    public void The_prompt_is_filled_and_gets_the_address_when_url_is_missing()
    {
        Assert.Equal("Read https://a.deepseek.com/p for deepseek.com model m", PriceCheck.Fill("Read {url} for {domain} model {model}", "https://a.deepseek.com/p", "deepseek.com", "m"));
        Assert.StartsWith("Read this page: https://a.deepseek.com/p\n\nPrices of deepseek.com", PriceCheck.Fill("Prices of {domain}", "https://a.deepseek.com/p", "deepseek.com", "m"));
    }

    [Fact]
    public void The_answer_is_read_with_numbers_or_strings_and_retired_models_are_flagged()
    {
        var page = PriceCheck.ReadPage(Part5d2Tests.PageJson("https://api-docs.deepseek.com/p", 0.3m, 0.006m, 1.2m, 0.15m, 0.003m, 0.6m, "01:00-04:00,06:00-10:00", "Mon-Fri", stillAvailable: false))!;
        Assert.Equal("https://api-docs.deepseek.com/p", page.SourceUrl);
        Assert.Equal(2, page.Models.Count);
        var flash = page.Models[0];
        Assert.Equal(0.3m, flash.Input);
        Assert.Equal(0.6m, flash.OffOutput);
        Assert.Equal("Mon-Fri", flash.PeakDays);
        Assert.Contains(PriceCheck.Warnings("deepseek-flash", flash, page.InUse), w => w.Contains("no longer available"));

        var text = PriceCheck.ReadPage("{\"models\":[{\"model\":\"x\",\"input_cache_miss\":\"$0.30\",\"input_cache_hit\":\"0,006\",\"output\":null}]}")!;
        Assert.Equal(0.30m, text.Models[0].Input);
        Assert.Equal(0.006m, text.Models[0].Cached);
        Assert.Null(text.Models[0].Output);
        Assert.Null(PriceCheck.ReadPage("[1,2]"));
        Assert.Equal("https://x.deepseek.com/p", PriceCheck.ReadFoundUrl("{\"pricing_url\":\"https://x.deepseek.com/p\"}"));
        Assert.Null(PriceCheck.ReadFoundUrl("{\"pricing_url\":null}"));
    }

    [Fact]
    public void Changes_over_half_and_empty_values_are_red()
    {
        Assert.Equal(PriceDiff.Same, PriceCheck.Diff(0.3m, 0.3m));
        Assert.Equal(PriceDiff.Changed, PriceCheck.Diff(0.3m, 0.4m));
        Assert.Equal(PriceDiff.Big, PriceCheck.Diff(0.3m, 0.6m));
        Assert.Equal(PriceDiff.Big, PriceCheck.Diff(0.3m, 0.1m));
        Assert.Equal(PriceDiff.Empty, PriceCheck.Diff(0.3m, null));
        Assert.Equal(PriceDiff.Same, PriceCheck.Diff(null, null));
        Assert.Equal(PriceDiff.Changed, PriceCheck.Diff(null, 0.15m));

        var now = new AiPrice { Model = "m", InputPerM = 0.3m, CachedInputPerM = 0.006m, OutputPerM = 1.2m, PeakHoursUtc = "01:00-04:00", PeakDays = "Mon-Fri" };
        var found = new PriceFound("m", true, 0.3m, 0.006m, 1.2m, null, null, null, "01:00 - 04:00", "Mon-Fri", null);
        Assert.All(PriceCheck.Compare(now, found), r => Assert.Equal(PriceDiff.Same, r.Diff));
    }

    [Fact]
    public void A_web_call_uses_one_tool_thinking_off_and_no_json_mode_and_its_pages_are_collected()
    {
        var body = JsonDocument.Parse(DeepSeekVisionClient.WebBody("deepseek-flash", "Read this page: https://x", WebTool.ReadUrl, 3000)).RootElement;
        Assert.Equal("deepseek_read_url", body.GetProperty("tools")[0].GetProperty("type").GetString());
        Assert.Equal(1, body.GetProperty("tools").GetArrayLength());
        Assert.Equal("disabled", body.GetProperty("thinking").GetProperty("type").GetString());
        Assert.False(body.TryGetProperty("response_format", out _));
        Assert.Equal("user", body.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("deepseek_web_search",
            JsonDocument.Parse(DeepSeekVisionClient.WebBody("deepseek-flash", "x", WebTool.Search, 400)).RootElement.GetProperty("tools")[0].GetProperty("type").GetString());

        const string answer = """
            {"model":"deepseek-flash","choices":[{"finish_reason":"stop","message":{"content":"```json\n{\"pricing_url\":\"https://api-docs.deepseek.com/p\"}\n```",
             "server_tool_calls":[{"calls":[{"kind":"fetch","page":{"url":"https://api-docs.deepseek.com/p"},"sources":[{"url":"https://github.com/x"}]}]}],
             "annotations":[{"type":"url_citation","url":"https://api-docs.deepseek.com/p"}]}}],
             "usage":{"prompt_tokens":3322,"completion_tokens":512,"prompt_cache_hit_tokens":1664}}
            """;
        Assert.Equal(new[] { "https://api-docs.deepseek.com/p", "https://github.com/x" }, DeepSeekVisionClient.ReadPages(answer).ToArray());
        var chat = DeepSeekVisionClient.ReadChat(answer, TimeSpan.Zero);
        Assert.True(chat.Ok);
        Assert.Equal("https://api-docs.deepseek.com/p", PriceCheck.ReadFoundUrl(chat.Json!));
        Assert.Equal(new AiTokens(3322, 1664, 512), chat.Tokens);
    }
}
