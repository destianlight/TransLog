using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Ai;

/// <summary>One answer from a rate service: the body, or a short reason it could not be fetched.</summary>
public sealed record RateFetch(string? Body, string? Error);

/// <summary>Fetches a rate service page (Part 5d1). Swapped for a fake in tests: no network calls in tests.</summary>
public interface IRateFetcher
{
    Task<RateFetch> GetAsync(string url, CancellationToken ct = default);
}

/// <summary>Plain HTTPS GET with the named HttpClient "rates" (15 s timeout).</summary>
public sealed class HttpRateFetcher(IHttpClientFactory http) : IRateFetcher
{
    public const string HttpName = "rates";

    public async Task<RateFetch> GetAsync(string url, CancellationToken ct = default)
    {
        try
        {
            var client = http.CreateClient(HttpName);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("TransLog/1.0");
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return new(null, $"HTTP {(int)response.StatusCode}");
            return new(await response.Content.ReadAsStringAsync(ct), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return new(null, "no answer in 15 s");
        }
        catch (HttpRequestException)
        {
            return new(null, "not reachable");
        }
    }
}

/// <summary>A rate found: rand per US dollar, the date the source gives, and which source.</summary>
public sealed record RateResult(decimal? Rate, DateOnly? Date, string? Source, string? Error)
{
    public bool Ok => Rate is not null;

    /// <summary>"17.3359 from Frankfurter (ECB rate of 2026-11-27)".</summary>
    public string Describe() => Ok
        ? $"{AiPricing.Show(Rate)} from {Source} (ECB rate of {Date:yyyy-MM-dd})"
        : Error ?? "No rate found.";
}

/// <summary>
/// Part 5d1: USD/ZAR for showing AI costs in rand. Frankfurter first, the European Central Bank's daily file second,
/// no AI (the AI tests on 28 Nov 2026 gave a six-month-old rate from web search and nothing from the ECB web page).
/// A rate is only used when it is between 5 and 100 and at most 7 days old.
/// </summary>
public sealed class ExchangeRates(IRateFetcher fetcher, AppDbContext db, AuditLogger audit, ILogger<ExchangeRates> log)
{
    public const string FrankfurterUrl = "https://api.frankfurter.dev/v1/latest?from=USD&to=ZAR";
    public const string EcbUrl = "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml";

    public const int MaxAgeDays = 7;

    /// <summary>The daily update never saves a rate that differs more than this from the current one.</summary>
    public const decimal MaxDailyChange = 0.20m;

    /// <summary>The daily update skips when the rate was changed less than this long ago.</summary>
    public static readonly TimeSpan DailyAge = TimeSpan.FromHours(20);

    private static readonly (string Name, string Url, Func<string, (decimal? Rate, DateOnly? Date)> Read)[] Sources =
        new (string, string, Func<string, (decimal? Rate, DateOnly? Date)>)[]
        {
            ("Frankfurter", FrankfurterUrl, json => ReadFrankfurter(json)),
            ("the ECB daily file", EcbUrl, xml => ReadEcb(xml)),
        };

    /// <summary>Tries each source in turn; the first believable rate wins. Never throws for a source problem.</summary>
    public async Task<RateResult> GetAsync(CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow));
        var problems = new List<string>();
        foreach (var source in Sources)
        {
            var fetched = await fetcher.GetAsync(source.Url, ct);
            if (fetched.Body is null)
            {
                problems.Add($"{source.Name}: {fetched.Error ?? "no answer"}");
                continue;
            }
            var (rate, date) = source.Read(fetched.Body);
            if (Check(rate, date, today) is string problem)
            {
                problems.Add($"{source.Name}: {problem}");
                continue;
            }
            return new(rate, date, source.Name, null);
        }
        return new(null, null, null, "No rate found (" + string.Join("; ", problems) + "). Type it by hand.");
    }

    /// <summary>
    /// Once a day from the worker: fetches the rate and saves it when the switch is on, the rate was not changed in the
    /// last 20 hours and the new rate is within 20% of the current one. Audited "by TransLog". Returns what happened.
    /// </summary>
    public async Task<string> DailyAsync(CancellationToken ct = default)
    {
        if (!await PlatformSettings.DailyRateAsync(db))
            return "off";
        var row = await db.PlatformSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == PlatformSettings.UsdToZarKey, ct);
        if (row is not null && DateTime.UtcNow - row.UpdatedAt < DailyAge)
            return "recent";

        var found = await GetAsync(ct);
        if (found.Rate is not decimal rate)
        {
            log.LogWarning("Daily exchange rate not found: {Error}", found.Error);
            return "not found";
        }

        var old = await PlatformSettings.UsdToZarAsync(db);
        if (old > 0 && Math.Abs(rate - old) / old > MaxDailyChange)
        {
            audit.Add("ExchangeRateNotSaved",
                $"Daily update: {found.Describe()} differs more than 20% from {AiPricing.Show(old)}; not saved. Check it on Platform settings.");
            await db.SaveChangesAsync(ct);
            return "too far off";
        }

        var changed = await PlatformSettings.SetAsync(db, audit, null, PlatformSettings.UsdToZarKey, AiPricing.Show(rate),
            $"daily update by TransLog, {found.Describe()}");
        if (changed)
            await db.SaveChangesAsync(ct);
        return changed ? "saved" : "same";
    }

    /// <summary>Why a rate cannot be used, or null when it is fine.</summary>
    public static string? Check(decimal? rate, DateOnly? date, DateOnly today)
    {
        if (rate is null)
            return "no USD/ZAR rate in the answer";
        if (date is null)
            return "no date in the answer";
        if (rate < 5 || rate > 100)
            return $"{AiPricing.Show(rate)} is not a believable rate";
        if (date.Value > today.AddDays(1))
            return $"the date {date:yyyy-MM-dd} is in the future";
        if (date.Value < today.AddDays(-MaxAgeDays))
            return $"the rate is from {date:yyyy-MM-dd}, more than {MaxAgeDays} days ago";
        return null;
    }

    /// <summary>Frankfurter: {"amount":1.0,"base":"USD","date":"2026-11-27","rates":{"ZAR":17.3359}}.</summary>
    public static (decimal? Rate, DateOnly? Date) ReadFrankfurter(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            decimal? rate = root.TryGetProperty("rates", out var rates) && rates.ValueKind == JsonValueKind.Object
                && rates.TryGetProperty("ZAR", out var zar) && zar.ValueKind == JsonValueKind.Number
                ? Math.Round(zar.GetDecimal(), 4) : null;
            return (rate, Day(root.TryGetProperty("date", out var d) ? d.GetString() : null));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// ECB daily file: &lt;Cube time="2026-11-27"&gt;&lt;Cube currency="USD" rate="1.0957"/&gt;…&lt;Cube currency="ZAR" rate="18.9949"/&gt;.
    /// Rates are per euro, so rand per dollar = ZAR / USD, rounded to 4 decimals.
    /// </summary>
    public static (decimal? Rate, DateOnly? Date) ReadEcb(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var cubes = doc.Descendants().Where(e => e.Name.LocalName == "Cube").ToList();
            var date = Day(cubes.Select(c => (string?)c.Attribute("time")).FirstOrDefault(t => t is not null));
            decimal? Rate(string currency) =>
                cubes.Where(c => (string?)c.Attribute("currency") == currency).Select(c => (string?)c.Attribute("rate"))
                    .Select(r => decimal.TryParse(r, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : (decimal?)null)
                    .FirstOrDefault();
            var usd = Rate("USD");
            var zarRate = Rate("ZAR");
            decimal? rate = usd is > 0 && zarRate is > 0 ? Math.Round(zarRate.Value / usd.Value, 4) : null;
            return (rate, date);
        }
        catch (XmlException)
        {
            return (null, null);
        }
    }

    private static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
