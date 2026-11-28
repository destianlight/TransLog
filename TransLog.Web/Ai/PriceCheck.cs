using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Ai;

public enum PriceCheckOutcome
{
    /// <summary>Prices for the provider's model were read from a page on its official domain.</summary>
    Found = 0,

    /// <summary>No usable prices (page failed, moved, no prices, model missing, not the official domain).</summary>
    NoPrices = 1,

    /// <summary>No API key, no official domain, or a kind of provider that is not built yet: no call was made.</summary>
    CannotCheck = 2,
}

/// <summary>How a found value compares with the price row in use. Big (over 50%) and Empty are shown in red.</summary>
public enum PriceDiff
{
    Same = 0,
    Changed = 1,
    Big = 2,
    Empty = 3,
}

/// <summary>One model's prices as the page prints them (US dollars per 1M tokens).</summary>
public sealed record PriceFound(
    string Model,
    bool? ReadsImages,
    decimal? Input,
    decimal? Cached,
    decimal? Output,
    decimal? OffInput,
    decimal? OffCached,
    decimal? OffOutput,
    string? PeakHours,
    string? PeakDays,
    string? Notes);

/// <summary>What the page says about the model in use.</summary>
public sealed record ModelNotice(bool? StillAvailable, string? RenamedTo, string? RetireDate, string? Notice);

/// <summary>The json answer of one read: the page it names, the models and the notice.</summary>
public sealed record PricePage(string? SourceUrl, string? TimezonePrinted, List<PriceFound> Models, ModelNotice? InUse);

/// <summary>One AI call of a check (Read or Find), with time, tokens, cost, the pages the tool used and the raw answer.</summary>
public sealed record PriceCheckStep(
    string Name,
    string? Url,
    WebTool Tool,
    TimeSpan Duration,
    AiTokens Tokens,
    decimal? Usd,
    IReadOnlyList<string> Pages,
    string? Json,
    string? Error);

/// <summary>One line of the "now / found" table.</summary>
public sealed record PriceRow(string Label, string Now, string Found, PriceDiff Diff);

public sealed class PriceCheckResult
{
    public required AiProvider Provider { get; init; }

    public PriceCheckOutcome Outcome { get; set; } = PriceCheckOutcome.NoPrices;

    public string Message { get; set; } = "";

    /// <summary>The page the prices were read from (always on the official domain when found).</summary>
    public string? SourceUrl { get; set; }

    public PriceFound? Found { get; set; }

    public ModelNotice? InUse { get; set; }

    public List<string> OtherModels { get; } = [];

    public List<string> Warnings { get; } = [];

    public List<PriceCheckStep> Steps { get; } = [];

    /// <summary>The price row in use now (null when the model has none).</summary>
    public AiPrice? Now { get; set; }

    public int? PromptVersion { get; set; }

    public decimal UsdToZar { get; set; }

    public decimal Usd => Steps.Sum(s => s.Usd ?? 0);

    public decimal Zar => Math.Round(Usd * UsdToZar, 4);

    public List<PriceRow> Rows => PriceCheck.Compare(Now, Found);

    public bool SameAsNow => Found is not null && Rows.All(r => r.Diff == PriceDiff.Same);

    public bool CanApply => Outcome == PriceCheckOutcome.Found && !SameAsNow;
}

/// <summary>
/// Part 5d2: AI providers › Check provider. The AI reads the provider's pricing page with URL reading only (no search),
/// so the prices always come from a page on the official domain. Only when that page has no prices does a search call
/// look for the current pricing page; TransLog keeps only an address on the official domain and reads that page the
/// same read-only way. Nothing is stored: a SysAdmin applies the result as a new price row (see the Check page).
/// Tested from the phone on 28 Nov 2026 (tests A and D, see the 5d notes).
/// </summary>
public sealed class PriceCheck(AppDbContext db, AiKeys keys, IVisionClientFactory factory, AuditLogger audit)
{
    public const int ReadMaxTokens = 3000;
    public const int FindMaxTokens = 400;

    /// <summary>A change bigger than this (50%) is shown in red.</summary>
    public const decimal BigChange = 0.5m;

    /// <summary>Runs a check; null when the provider does not exist. Writes the audit entry AiPriceChecked.</summary>
    public async Task<PriceCheckResult?> RunAsync(int providerId, CancellationToken ct = default)
    {
        var provider = await db.AiProviders.AsNoTracking().FirstOrDefaultAsync(p => p.Id == providerId, ct);
        if (provider is null)
            return null;

        var now = DateTime.UtcNow;
        var result = new PriceCheckResult
        {
            Provider = provider,
            Now = await AiPricing.FindAsync(db, provider.Id, provider.Model, now),
            UsdToZar = await PlatformSettings.UsdToZarAsync(db),
        };

        var domain = provider.OfficialDomain;
        var apiKey = keys.KeyFor(provider);
        var client = apiKey is null ? null : factory.Create(provider, apiKey);
        if (string.IsNullOrWhiteSpace(domain))
            return Stop(result, "Set the provider's official domain first (edit page), for example deepseek.com.");
        if (apiKey is null)
            return Stop(result, "No API key set: the check is an AI call.");
        if (client is null)
            return Stop(result, "This kind of provider cannot be checked yet.");

        var entry = await db.CaptureTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Key == PromptRules.PriceCheckKey && t.Scope == PromptScope.Global && t.IsActive, ct);
        var template = entry?.Prompt ?? PromptSeeds.All().Single(s => s.Key == PromptRules.PriceCheckKey).Prompt;
        result.PromptVersion = entry?.CurrentVersion;

        var first = OnDomain(provider.PricingUrl, domain) ? provider.PricingUrl! : "https://" + domain;
        var problems = new List<string>();
        var ok = await ReadAsync(result, client, template, first, domain, problems, ct);
        if (!ok)
        {
            var found = await FindAsync(result, client, domain, provider.Model, ct);
            if (found is null)
                problems.Add("The search found no pricing page.");
            else if (!OnDomain(found, domain))
                problems.Add($"The search named {found}, which is not on {domain}: not used.");
            else if (SameUrl(found, first))
                problems.Add("The search named the same page.");
            else
                ok = await ReadAsync(result, client, template, found, domain, problems, ct);
        }

        if (ok)
        {
            result.Outcome = PriceCheckOutcome.Found;
            result.Message = result.SameAsNow
                ? $"Prices found on {result.SourceUrl}: the same as now. Nothing to apply."
                : $"Prices found on {result.SourceUrl}. Compare them below, then Apply to add them as a new price row.";
        }
        else
        {
            result.Outcome = PriceCheckOutcome.NoPrices;
            result.Message = "No prices found – check the pricing page URL on the provider's edit page. " + string.Join(" ", problems);
        }

        audit.Add("AiPriceChecked", $"{provider.Key} {provider.Model}: "
            + (ok ? (result.SameAsNow ? "same as now" : "new prices found") + " on " + result.SourceUrl : "no prices found")
            + $", cost {AiPricing.Usd(Math.Round(result.Usd, 6))}");
        await db.SaveChangesAsync(ct);
        return result;
    }

    private static PriceCheckResult Stop(PriceCheckResult result, string message)
    {
        result.Outcome = PriceCheckOutcome.CannotCheck;
        result.Message = message;
        return result;
    }

    /// <summary>Reads one page (URL reading only). True when it gave prices for the model from the official domain.</summary>
    private async Task<bool> ReadAsync(PriceCheckResult result, IVisionClient client, string template, string url, string domain,
        List<string> problems, CancellationToken ct)
    {
        var model = result.Provider.Model;
        var web = await client.AskWebAsync(Fill(template, url, domain, model), WebTool.ReadUrl, ReadMaxTokens, ct);
        AddStep(result, "Read", url, WebTool.ReadUrl, web);
        if (!web.Answer.Ok)
        {
            problems.Add($"Reading {url}: {web.Answer.Error ?? "no answer"}.");
            return false;
        }

        var page = ReadPage(web.Answer.Json!);
        if (page is null)
        {
            problems.Add($"Reading {url}: the answer was not understood.");
            return false;
        }
        if (page.SourceUrl is string named && !OnDomain(named, domain))
        {
            problems.Add($"The answer names {named}, which is not on {domain}: not used.");
            return false;
        }

        var found = page.Models.FirstOrDefault(m => string.Equals(m.Model, model, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            problems.Add(page.Models.Count == 0
                ? $"{url} has no prices."
                : $"{url} lists {string.Join(", ", page.Models.Select(m => m.Model))}, but not {model}.");
            return false;
        }
        if (found.Input is not > 0m || found.Output is not > 0m || found.Cached is not >= 0m)
        {
            problems.Add($"{url}: the prices for {model} are incomplete (input, cached input and output are needed).");
            return false;
        }

        result.SourceUrl = url;
        result.Found = found;
        result.InUse = page.InUse;
        result.OtherModels.Clear();
        result.OtherModels.AddRange(page.Models.Where(m => m != found).Select(m => m.Model + (m.ReadsImages == true ? " (reads images)" : "")));
        result.Warnings.Clear();
        result.Warnings.AddRange(Warnings(model, found, page.InUse));
        return true;
    }

    /// <summary>Searches for the current pricing page (web search only); the address it names, or null.</summary>
    private async Task<string?> FindAsync(PriceCheckResult result, IVisionClient client, string domain, string model, CancellationToken ct)
    {
        var prompt = $"Find the current official API pricing page of the AI provider whose official domain is {domain}: "
            + $"the page that lists the prices per 1 million tokens for its models, including {model}. "
            + $"Use only pages on {domain} or its subdomains. Answer with ONE json object only, no other text, in this shape: "
            + "{\"pricing_url\":\"https://...\"}";
        var web = await client.AskWebAsync(prompt, WebTool.Search, FindMaxTokens, ct);
        AddStep(result, "Find the pricing page", null, WebTool.Search, web);
        return web.Answer.Ok ? ReadFoundUrl(web.Answer.Json!) : null;
    }

    private static void AddStep(PriceCheckResult result, string name, string? url, WebTool tool, WebAnswer web)
    {
        var a = web.Answer;
        decimal? usd = result.Now is AiPrice price ? AiPricing.Cost(price, a.Tokens, DateTime.UtcNow, result.UsdToZar).Usd : null;
        result.Steps.Add(new PriceCheckStep(name, url, tool, a.Duration, a.Tokens, usd, web.Pages, a.Json, a.Ok ? null : a.Error));
    }

    /// <summary>The prompt with {url}, {domain} and {model} filled in; the page address is added when {url} is missing.</summary>
    public static string Fill(string template, string url, string domain, string model)
    {
        var text = template.Replace("{domain}", domain).Replace("{model}", model);
        return text.Contains("{url}", StringComparison.Ordinal) ? text.Replace("{url}", url) : "Read this page: " + url + "\n\n" + text;
    }

    /// <summary>True for an https address whose host is the domain or one of its subdomains (api-docs.deepseek.com).</summary>
    public static bool OnDomain(string? url, string? domain)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(domain))
            return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;
        var host = uri.Host.ToLowerInvariant();
        var d = domain.Trim().ToLowerInvariant();
        return host == d || host.EndsWith("." + d, StringComparison.Ordinal);
    }

    private static bool SameUrl(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the price check answer; null when it is not the expected shape.</summary>
    public static PricePage? ReadPage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var models = new List<PriceFound>();
            if (root.TryGetProperty("models", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in list.EnumerateArray())
                {
                    if (m.ValueKind != JsonValueKind.Object || Text(m, "model") is not string name)
                        continue;
                    models.Add(new PriceFound(name, Bool(m, "reads_images"),
                        Num(m, "input_cache_miss"), Num(m, "input_cache_hit"), Num(m, "output"),
                        Num(m, "offpeak_input_cache_miss"), Num(m, "offpeak_input_cache_hit"), Num(m, "offpeak_output"),
                        Text(m, "peak_hours_utc"), Text(m, "peak_days"), Text(m, "notes")));
                }
            }
            ModelNotice? inUse = null;
            if (root.TryGetProperty("model_in_use", out var u) && u.ValueKind == JsonValueKind.Object)
                inUse = new ModelNotice(Bool(u, "still_available"), Text(u, "renamed_to"), Text(u, "retire_date"), Text(u, "notice"));
            return new PricePage(Text(root, "source_url"), Text(root, "timezone_printed"), models, inUse);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The search answer {"pricing_url":"https://…"}.</summary>
    public static string? ReadFoundUrl(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? Text(doc.RootElement, "pricing_url") : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Warnings about the model in use: not reading images, retired or renamed. TransLog never switches the model.</summary>
    public static List<string> Warnings(string model, PriceFound found, ModelNotice? inUse)
    {
        var list = new List<string>();
        if (found.ReadsImages == false)
            list.Add($"The page says {model} does not read images: slips could not be read with it.");
        if (inUse?.StillAvailable == false)
            list.Add($"The page says {model} is no longer available" + (inUse.RetireDate is string d ? $" (from {d})" : "") + ".");
        else if (inUse?.RetireDate is string retire)
            list.Add($"The page says {model} will be retired on {retire}.");
        if (inUse?.RenamedTo is string renamed && !string.Equals(renamed, model, StringComparison.OrdinalIgnoreCase))
            list.Add($"The page says {model} is renamed or replaced by {renamed}.");
        if (list.Count > 0)
            list.Add("TransLog keeps using " + model + ". Change the model on the provider's edit page when needed.");
        return list;
    }

    /// <summary>The "now / found" lines. Off-peak lines count as the same when neither side has off-peak prices.</summary>
    public static List<PriceRow> Compare(AiPrice? now, PriceFound? found)
    {
        var rows = new List<PriceRow>
        {
            Number("Input (cache miss)", now?.InputPerM, found?.Input),
            Number("Cached input (cache hit)", now?.CachedInputPerM, found?.Cached),
            Number("Output", now?.OutputPerM, found?.Output),
            Number("Off-peak input", now?.OffPeakInputPerM, found?.OffInput),
            Number("Off-peak cached input", now?.OffPeakCachedPerM, found?.OffCached),
            Number("Off-peak output", now?.OffPeakOutputPerM, found?.OffOutput),
            Words("Peak hours (UTC)", now?.PeakHoursUtc, found?.PeakHours),
            Words("Peak days", now?.PeakDays, found?.PeakDays),
        };
        return rows;
    }

    public static PriceDiff Diff(decimal? now, decimal? found)
    {
        if (found is null)
            return now is null ? PriceDiff.Same : PriceDiff.Empty;
        if (now is null)
            return PriceDiff.Changed;
        if (found == now)
            return PriceDiff.Same;
        return now > 0 && Math.Abs(found.Value - now.Value) / now.Value > BigChange ? PriceDiff.Big : PriceDiff.Changed;
    }

    private static PriceRow Number(string label, decimal? now, decimal? found) =>
        new(label, Show(now), Show(found), Diff(now, found));

    private static PriceRow Words(string label, string? now, string? found)
    {
        string? Tidy(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Replace(" ", "");
        var n = Tidy(now);
        var f = Tidy(found);
        var diff = f is null ? (n is null ? PriceDiff.Same : PriceDiff.Empty)
            : string.Equals(n, f, StringComparison.OrdinalIgnoreCase) ? PriceDiff.Same : PriceDiff.Changed;
        return new(label, n ?? "–", f ?? "–", diff);
    }

    private static string Show(decimal? n) => n is null ? "–" : AiPricing.Usd(n);

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim() : null;

    private static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        } : null;

    /// <summary>A price as a json number or a string ("0.30", "$0.30"); null when missing or not a number.</summary>
    private static decimal? Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
            return d;
        if (v.ValueKind == JsonValueKind.String)
            return AiPricing.ParseNumber(v.GetString()?.Replace("$", "").Trim());
        return null;
    }
}
