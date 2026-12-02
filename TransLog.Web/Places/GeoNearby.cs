using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TransLog.Web.Places;

/// <summary>One fuel station, toll plaza, tyre shop, repairer or truck stop from TransLog Geo.</summary>
public sealed record NearbyItem(string Name, string Brand, bool Diesel, string Kind, int Metres, double Lat, double Lon, string Note = "");

/// <summary>How a /nearby call ended.</summary>
public sealed record NearbyAnswer(bool Ok, string Message, long Ms, IReadOnlyList<NearbyItem> Items);

/// <summary>
/// TransLog Geo's /nearby: the nearest fuel stations, toll plazas, tyre shops, repairers or truck stops around a point.
/// Uses the same address (Address:GeoUrl) and key (Address:GeoKey, the GitHub secret GEO_API_KEY) as the address lookup.
/// </summary>
public sealed class GeoNearbyLookup(IHttpClientFactory http, IOptionsMonitor<AddressOptions> options)
{
    public static readonly string[] Kinds = ["fuel", "toll", "tyres", "repair", "truck_stop"];

    public bool IsOn => !string.IsNullOrWhiteSpace(options.CurrentValue.GeoKey) && !string.IsNullOrWhiteSpace(options.CurrentValue.GeoUrl);

    public async Task<NearbyAnswer> FindAsync(decimal latitude, decimal longitude, string kind, int radiusMetres, int limit, CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        if (!IsOn)
            return new NearbyAnswer(false, "Not set up: no Geo key", 0, []);
        var url = o.GeoUrl.TrimEnd('/') + "/nearby?lat=" + AddressText.Number(latitude) + "&lon=" + AddressText.Number(longitude)
            + "&kind=" + Uri.EscapeDataString(kind) + "&radius=" + radiusMetres + "&limit=" + limit;
        var watch = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(o.TimeoutSeconds, 1, 30)));
            using var client = http.CreateClient(AddressOptions.HttpName);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("X-Api-Key", o.GeoKey.Trim());
            using var response = await client.SendAsync(request, cts.Token);
            var body = await response.Content.ReadAsStringAsync(cts.Token);
            watch.Stop();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new NearbyAnswer(false, "Key refused (HTTP " + (int)response.StatusCode + ")", watch.ElapsedMilliseconds, []);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new NearbyAnswer(false, "This Geo service has no /nearby yet: deploy the new TransLogGeo", watch.ElapsedMilliseconds, []);
            if (!response.IsSuccessStatusCode)
                return new NearbyAnswer(false, "HTTP " + (int)response.StatusCode + ": " + ErrorText(body), watch.ElapsedMilliseconds, []);

            using var json = JsonDocument.Parse(body);
            var items = new List<NearbyItem>();
            if (json.RootElement.TryGetProperty("items", out var array) && array.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in array.EnumerateArray())
                    items.Add(new NearbyItem(
                        AddressText.Text(it, "name") ?? "",
                        AddressText.Text(it, "brand") ?? "",
                        it.TryGetProperty("diesel", out var d) && d.ValueKind == JsonValueKind.True,
                        AddressText.Text(it, "kind") ?? kind,
                        it.TryGetProperty("metres", out var m) && m.TryGetInt32(out var mi) ? mi : 0,
                        it.TryGetProperty("lat", out var la) && la.ValueKind == JsonValueKind.Number ? la.GetDouble() : 0,
                        it.TryGetProperty("lon", out var lo) && lo.ValueKind == JsonValueKind.Number ? lo.GetDouble() : 0));
            }
            return new NearbyAnswer(true, items.Count == 0 ? "Nothing within " + radiusMetres + " m" : "Found " + items.Count, watch.ElapsedMilliseconds, items);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new NearbyAnswer(false, "No answer within " + o.TimeoutSeconds + " s", watch.ElapsedMilliseconds, []);
        }
        catch (HttpRequestException ex)
        {
            return new NearbyAnswer(false, ex.Message, watch.ElapsedMilliseconds, []);
        }
        catch (JsonException)
        {
            return new NearbyAnswer(false, "Answer was not JSON", watch.ElapsedMilliseconds, []);
        }
    }

    private static string ErrorText(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (AddressText.Text(doc.RootElement, "error") is { Length: > 0 } text)
                return text;
        }
        catch (JsonException)
        {
            // not JSON: show the start of it
        }
        return string.IsNullOrWhiteSpace(body) ? "(no text)" : AddressText.Cut(body.Trim());
    }
}

/// <summary>
/// Geoapify Places (free plan: 3,000 credits a day, one credit a call; "Powered by Geoapify" must be shown next to its results).
/// Used by SysAdmin › Addresses › Try a point, to compare with TransLog Geo. Uses the key Address:GeoapifyKey (GitHub secret GEOAPIFY_KEY).
/// Geoapify has categories for fuel stations and vehicle repairers only: no tyre shops, toll plazas or truck stops.
/// </summary>
public sealed class GeoapifyNearbyLookup(IHttpClientFactory http, IOptionsMonitor<AddressOptions> options)
{
    public const string Credit = "© OpenStreetMap contributors · Powered by Geoapify";

    public bool IsOn => !string.IsNullOrWhiteSpace(options.CurrentValue.GeoapifyKey);

    /// <summary>The Geoapify category for one of TransLog's kinds (null = Geoapify has none).</summary>
    public static string? Category(string kind) => kind switch
    {
        "fuel" => "service.vehicle.fuel",
        "repair" => "service.vehicle.repair",
        _ => null,
    };

    public async Task<NearbyAnswer> FindAsync(decimal latitude, decimal longitude, string kind, int radiusMetres, int limit, CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        if (!IsOn)
            return new NearbyAnswer(false, "Not set up: no Geoapify key (GitHub secret GEOAPIFY_KEY)", 0, []);
        var category = Category(kind);
        if (category is null)
            return new NearbyAnswer(false, "Geoapify has no category for this: only fuel stations and repairers", 0, []);
        var lat = AddressText.Number(latitude);
        var lon = AddressText.Number(longitude);
        var url = "https://api.geoapify.com/v2/places?categories=" + category
            + "&filter=circle:" + lon + "," + lat + "," + radiusMetres
            + "&bias=proximity:" + lon + "," + lat
            + "&limit=" + limit + "&apiKey=" + Uri.EscapeDataString(o.GeoapifyKey.Trim());
        var watch = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(o.TimeoutSeconds, 1, 30)));
            using var client = http.CreateClient(AddressOptions.HttpName);
            using var response = await client.GetAsync(url, cts.Token);
            var body = await response.Content.ReadAsStringAsync(cts.Token);
            watch.Stop();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new NearbyAnswer(false, "Key refused (HTTP " + (int)response.StatusCode + ")", watch.ElapsedMilliseconds, []);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return new NearbyAnswer(false, "Daily limit or speed limit reached (HTTP 429)", watch.ElapsedMilliseconds, []);
            if (!response.IsSuccessStatusCode)
                return new NearbyAnswer(false, "HTTP " + (int)response.StatusCode, watch.ElapsedMilliseconds, []);

            using var json = JsonDocument.Parse(body);
            var items = new List<NearbyItem>();
            if (json.RootElement.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in features.EnumerateArray())
                {
                    if (!f.TryGetProperty("properties", out var p) || p.ValueKind != JsonValueKind.Object)
                        continue;
                    var name = AddressText.Text(p, "name");
                    var line = AddressText.Text(p, "address_line2") ?? AddressText.Text(p, "formatted") ?? "";
                    items.Add(new NearbyItem(
                        string.IsNullOrWhiteSpace(name) ? "(no name)" : name,
                        "",
                        false,
                        kind,
                        p.TryGetProperty("distance", out var d) && d.ValueKind == JsonValueKind.Number ? (int)Math.Round(d.GetDouble()) : 0,
                        p.TryGetProperty("lat", out var la) && la.ValueKind == JsonValueKind.Number ? la.GetDouble() : 0,
                        p.TryGetProperty("lon", out var lo) && lo.ValueKind == JsonValueKind.Number ? lo.GetDouble() : 0,
                        line));
                }
            }
            return new NearbyAnswer(true, items.Count == 0 ? "Nothing within " + radiusMetres + " m" : "Found " + items.Count, watch.ElapsedMilliseconds, items);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new NearbyAnswer(false, "No answer within " + o.TimeoutSeconds + " s", watch.ElapsedMilliseconds, []);
        }
        catch (HttpRequestException ex)
        {
            return new NearbyAnswer(false, ex.Message, watch.ElapsedMilliseconds, []);
        }
        catch (JsonException)
        {
            return new NearbyAnswer(false, "Answer was not JSON", watch.ElapsedMilliseconds, []);
        }
    }
}
