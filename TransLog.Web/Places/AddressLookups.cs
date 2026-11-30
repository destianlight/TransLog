using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TransLog.Web.Data;

namespace TransLog.Web.Places;

/// <summary>
/// Part 9g: settings under "Address" in appsettings.json. The keys are never in the repository: Deploy writes them into
/// appsettings.Production.json from the GitHub secrets GEO_API_KEY and GEOAPIFY_KEY.
/// </summary>
public sealed class AddressOptions
{
    public const string Section = "Address";

    public const string HttpName = "address";

    /// <summary>TransLog's own Geo service.</summary>
    public string GeoUrl { get; set; } = "https://trans-log-geo.duckdns.org";

    /// <summary>Sent as X-Api-Key; the same value as GEO_API_KEY on the Geo service. Empty = Geo is skipped.</summary>
    public string GeoKey { get; set; } = "";

    /// <summary>The free OpenStreetMap service (at most 1 call a second, used only when Geo has no answer).</summary>
    public bool Nominatim { get; set; } = true;

    /// <summary>Empty = Geoapify is skipped.</summary>
    public string GeoapifyKey { get; set; } = "";

    /// <summary>Each call gives up after this many seconds and the next service is asked. The same for every service.</summary>
    public int TimeoutSeconds { get; set; } = 6;

    /// <summary>After a service fails it is skipped for this many lookups (kept in memory only, lost on restart), then tried again.</summary>
    public int SkipAfterFailure { get; set; } = 5;

    /// <summary>A saved address this close to the new point is used without asking a service.</summary>
    public int SameWithinMetres { get; set; } = 50;

    /// <summary>A saved address older than this is not used (a new one is looked up and saved).</summary>
    public int KeepDays { get; set; } = 183;
}

/// <summary>Part 9g: how a lookup ended.</summary>
public enum LookupStatus
{
    Found,

    /// <summary>The service answered but has no address there (the sea, outside its data).</summary>
    NothingHere,

    /// <summary>No answer: timed out, refused, wrong key, service down.</summary>
    Failed,

    /// <summary>Not set up (no key) or switched off.</summary>
    Off,
}

public sealed record AddressAnswer(LookupStatus Status, string Address = "", bool Approximate = false, string? Error = null)
{
    public static AddressAnswer Fail(string error) => new(LookupStatus.Failed, Error: error);

    public static readonly AddressAnswer Nothing = new(LookupStatus.NothingHere);

    public static readonly AddressAnswer IsOff = new(LookupStatus.Off);
}

/// <summary>Part 9g: one address service. Registered in the order they are asked: Geo, Nominatim, Geoapify.</summary>
public interface IAddressLookup
{
    AddressSource Source { get; }

    /// <summary>Shown on the SysAdmin Addresses page.</summary>
    string Name { get; }

    bool IsOn { get; }

    Task<AddressAnswer> FindAsync(decimal latitude, decimal longitude, CancellationToken ct = default);
}

/// <summary>Part 9g: the credit line under an address and the short text of an address.</summary>
public static class AddressText
{
    public const string Osm = "© OpenStreetMap contributors";

    public const int MaxLength = 300;

    public static string Credit(AddressSource source) => source == AddressSource.Geoapify ? Osm + " · Powered by Geoapify" : Osm;

    /// <summary>The parts that have text, without repeats, joined with ", " (at most 300 characters).</summary>
    public static string Join(params string?[] parts)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>();
        foreach (var p in parts)
        {
            var t = p?.Trim();
            if (!string.IsNullOrEmpty(t) && seen.Add(t))
                kept.Add(t);
        }
        return Cut(string.Join(", ", kept));
    }

    public static string Cut(string text) => text.Length <= MaxLength ? text : text[..MaxLength];

    public static string Number(decimal value) => Math.Round(value, 6).ToString(CultureInfo.InvariantCulture);

    internal static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Runs one call with the timeout of Address:TimeoutSeconds; turns every problem into a Failed answer.</summary>
    internal static async Task<AddressAnswer> CallAsync(IHttpClientFactory http, HttpRequestMessage request, int timeoutSeconds,
        Func<HttpStatusCode, JsonElement, AddressAnswer> read, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 30)));
            using var client = http.CreateClient(AddressOptions.HttpName);
            using var response = await client.SendAsync(request, cts.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return AddressAnswer.Fail("key refused (HTTP " + (int)response.StatusCode + ")");
            if (!response.IsSuccessStatusCode)
                return AddressAnswer.Fail("HTTP " + (int)response.StatusCode);
            await using var body = await response.Content.ReadAsStreamAsync(cts.Token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: cts.Token);
            return read(response.StatusCode, json.RootElement);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return AddressAnswer.Fail("no answer within " + timeoutSeconds + " s");
        }
        catch (HttpRequestException ex)
        {
            return AddressAnswer.Fail(ex.Message);
        }
        catch (JsonException)
        {
            return AddressAnswer.Fail("answer was not JSON");
        }
    }
}

/// <summary>Part 9g: TransLog's own Geo service: GET /reverse?lat=&amp;lon= with X-Api-Key.</summary>
public sealed class GeoAddressLookup(IHttpClientFactory http, IOptionsMonitor<AddressOptions> options) : IAddressLookup
{
    public AddressSource Source => AddressSource.Geo;

    public string Name => "TransLog Geo";

    public bool IsOn => !string.IsNullOrWhiteSpace(options.CurrentValue.GeoKey) && !string.IsNullOrWhiteSpace(options.CurrentValue.GeoUrl);

    public Task<AddressAnswer> FindAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        if (!IsOn)
            return Task.FromResult(AddressAnswer.IsOff);
        var url = o.GeoUrl.TrimEnd('/') + "/reverse?lat=" + AddressText.Number(latitude) + "&lon=" + AddressText.Number(longitude);
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Api-Key", o.GeoKey.Trim());
        return AddressText.CallAsync(http, request, o.TimeoutSeconds, (_, root) =>
        {
            var found = root.TryGetProperty("found", out var f) && f.ValueKind == JsonValueKind.True;
            var address = AddressText.Text(root, "address");
            if (!found || string.IsNullOrWhiteSpace(address))
                return AddressAnswer.Nothing;
            var approximate = root.TryGetProperty("approximate", out var a) && a.ValueKind == JsonValueKind.True;
            return new AddressAnswer(LookupStatus.Found, AddressText.Cut(address.Trim()), approximate);
        }, ct);
    }
}

/// <summary>
/// Part 9g: the free OpenStreetMap service. Its rules: at most 1 call a second, a User-Agent that names the app,
/// and the credit line. Only asked when Geo has no answer, so it stays far below that.
/// </summary>
public sealed class NominatimLookup(IHttpClientFactory http, IOptionsMonitor<AddressOptions> options) : IAddressLookup
{
    public const string Url = "https://nominatim.openstreetmap.org/reverse";

    private static readonly SemaphoreSlim OneAtATime = new(1, 1);
    private static DateTime _lastCall = DateTime.MinValue;

    public AddressSource Source => AddressSource.Nominatim;

    public string Name => "OpenStreetMap Nominatim (free)";

    public bool IsOn => options.CurrentValue.Nominatim;

    public async Task<AddressAnswer> FindAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        if (!IsOn)
            return AddressAnswer.IsOff;
        await OneAtATime.WaitAsync(ct);
        try
        {
            var wait = _lastCall.AddMilliseconds(1100) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct);
            _lastCall = DateTime.UtcNow;
            var url = Url + "?format=jsonv2&zoom=17&addressdetails=1&accept-language=en&lat=" + AddressText.Number(latitude)
                + "&lon=" + AddressText.Number(longitude);
            return await AddressText.CallAsync(http, new HttpRequestMessage(HttpMethod.Get, url), o.TimeoutSeconds, (_, root) => Read(root), ct);
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    /// <summary>"R71, Tzaneen, Greater Tzaneen, Limpopo" from Nominatim's address parts.</summary>
    public static AddressAnswer Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
            return AddressAnswer.Nothing;
        if (!root.TryGetProperty("address", out var a) || a.ValueKind != JsonValueKind.Object)
        {
            var name = AddressText.Text(root, "display_name");
            return string.IsNullOrWhiteSpace(name) ? AddressAnswer.Nothing : new AddressAnswer(LookupStatus.Found, AddressText.Cut(name.Trim()));
        }
        string? T(string key) => AddressText.Text(a, key);
        var road = T("road");
        var street = road is null ? null : (T("house_number") is string no ? no + " " + road : road);
        var near = T("suburb") ?? T("village") ?? T("hamlet") ?? T("neighbourhood");
        var town = T("city") ?? T("town") ?? T("municipality");
        var country = T("country_code") is string cc && !cc.Equals("za", StringComparison.OrdinalIgnoreCase) ? T("country") : null;
        var text = AddressText.Join(street, near, town, T("state"), country);
        if (text.Length == 0)
            text = AddressText.Cut((AddressText.Text(root, "display_name") ?? "").Trim());
        return text.Length == 0 ? AddressAnswer.Nothing : new AddressAnswer(LookupStatus.Found, text);
    }
}

/// <summary>Part 9g: Geoapify (needs a key; its free plan wants "Powered by Geoapify" next to the address).</summary>
public sealed class GeoapifyLookup(IHttpClientFactory http, IOptionsMonitor<AddressOptions> options) : IAddressLookup
{
    public const string Url = "https://api.geoapify.com/v1/geocode/reverse";

    public AddressSource Source => AddressSource.Geoapify;

    public string Name => "Geoapify";

    public bool IsOn => !string.IsNullOrWhiteSpace(options.CurrentValue.GeoapifyKey);

    public Task<AddressAnswer> FindAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        if (!IsOn)
            return Task.FromResult(AddressAnswer.IsOff);
        var url = Url + "?format=json&lang=en&lat=" + AddressText.Number(latitude) + "&lon=" + AddressText.Number(longitude)
            + "&apiKey=" + Uri.EscapeDataString(o.GeoapifyKey.Trim());
        return AddressText.CallAsync(http, new HttpRequestMessage(HttpMethod.Get, url), o.TimeoutSeconds, (_, root) => Read(root), ct);
    }

    public static AddressAnswer Read(JsonElement root)
    {
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0)
            return AddressAnswer.Nothing;
        var r = results[0];
        string? T(string key) => AddressText.Text(r, key);
        var road = T("street");
        var street = road is null ? null : (T("housenumber") is string no ? no + " " + road : road);
        var country = T("country_code") is string cc && !cc.Equals("za", StringComparison.OrdinalIgnoreCase) ? T("country") : null;
        var text = AddressText.Join(street, T("suburb") ?? T("village") ?? T("district"), T("city") ?? T("town") ?? T("county"), T("state"), country);
        if (text.Length == 0)
            text = AddressText.Cut((T("formatted") ?? "").Trim());
        return text.Length == 0 ? AddressAnswer.Nothing : new AddressAnswer(LookupStatus.Found, text);
    }
}

/// <summary>Part 9g: an address to show (partial Pages/Shared/_Address.cshtml) with its credit line.</summary>
public sealed record AddressView(string? Address, AddressSource Source)
{
    public bool Has => !string.IsNullOrEmpty(Address);

    public static AddressView Of(IHasAddress? row) => row is null ? new AddressView(null, AddressSource.None) : new AddressView(row.Address, row.AddressSource);
}
