using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TransLog.Web.Data;
using TransLog.Web.Places;

namespace TransLog.Web.Areas.SysAdmin.Pages;

/// <summary>
/// Part 9g: the address services (which are set up, how many addresses are saved and waiting) and "Try a point".
/// The keys are GitHub secrets (GEO_API_KEY, GEOAPIFY_KEY) written by Deploy; this page never shows them.
/// </summary>
public partial class AddressesModel(AppDbContext db, AddressResolver resolver, AddressFiller filler, AddressQueue queue, IOptionsMonitor<AddressOptions> options, AddressSkipper skipper, GeoNearbyLookup nearby, GeoapifyNearbyLookup geoapifyNearby) : PageModel
{
    public record ServiceView(string Name, bool IsOn, string Note);

    public record TryView(string Name, string Result, string? Address, bool Ok, long Ms);

    public List<ServiceView> Services { get; private set; } = [];

    public int Saved { get; private set; }

    public int Waiting { get; private set; }

    public int GaveUp { get; private set; }

    public AddressOptions Settings => options.CurrentValue;

    /// <summary>"-22.894700, 30.530412", or a Google Maps link with the point in it.</summary>
    [BindProperty]
    public string? Point { get; set; }

    public string? PointError { get; private set; }

    /// <summary>"none", or what to look for near the point: fuel, toll, tyres, repair, truck_stop (TransLog Geo /nearby).</summary>
    [BindProperty]
    public string Kind { get; set; } = "fuel";

    /// <summary>Metres around the point for the nearby look-up.</summary>
    [BindProperty]
    public int Radius { get; set; } = 2000;

    public record NearbyView(string Service, string? Credit, NearbyAnswer Answer);

    /// <summary>The nearby results of "Try a point", one per service (empty when not asked).</summary>
    public List<NearbyView> Nearby { get; private set; } = [];

    public string KindLabel => Kind switch
    {
        "fuel" => "fuel stations",
        "toll" => "toll plazas",
        "tyres" => "tyre shops",
        "repair" => "repairers",
        "truck_stop" => "truck stops",
        _ => "",
    };

    public List<TryView> Tried { get; private set; } = [];

    /// <summary>The saved address within 50 m that a slip at this point would get (null = none: a service is asked).</summary>
    public string? SavedNear { get; private set; }

    public bool TriedPoint { get; private set; }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostTryAsync(CancellationToken ct)
    {
        if (!TryParse(Point, out var lat, out var lon))
        {
            PointError = "Type the point as latitude, longitude (for example -22.894700, 30.530412).";
            await LoadAsync();
            return Page();
        }
        TriedPoint = true;
        Point = AddressText.Number(lat) + ", " + AddressText.Number(lon);
        SavedNear = (await resolver.NearestSavedAsync(lat, lon, ct))?.Address;
        foreach (var lookup in resolver.Lookups)
        {
            var watch = Stopwatch.StartNew();
            var answer = await lookup.FindAsync(lat, lon, ct);
            watch.Stop();
            // Try a point always asks every service (it never skips); a good answer also ends that service's skipping.
            if (answer.Status is LookupStatus.Found or LookupStatus.NothingHere)
                skipper.Worked(lookup.Source);
            var result = answer.Status switch
            {
                LookupStatus.Found => answer.Approximate ? "Found (approximate: no road within 100 m)" : "Found",
                LookupStatus.NothingHere => "No address there",
                LookupStatus.Off => "Not set up",
                _ => "Failed: " + answer.Error,
            };
            Tried.Add(new TryView(lookup.Name, result, answer.Status == LookupStatus.Found ? answer.Address : null,
                answer.Status == LookupStatus.Found, answer.Status == LookupStatus.Off ? 0 : watch.ElapsedMilliseconds));
        }
        if (Kind != "none")
        {
            Kind = GeoNearbyLookup.Kinds.Contains(Kind) ? Kind : "fuel";
            Radius = Math.Clamp(Radius, 1, 50000);
            Nearby.Add(new NearbyView("TransLog Geo", AddressText.Osm, await nearby.FindAsync(lat, lon, Kind, Radius, 5, ct)));
            Nearby.Add(new NearbyView("Geoapify", GeoapifyNearbyLookup.Credit, await geoapifyNearby.FindAsync(lat, lon, Kind, Radius, 5, ct)));
        }
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostRetryAsync(CancellationToken ct)
    {
        var n = await filler.RetryAllAsync(ct);
        queue.Wake();
        TempData["Message"] = n == 1 ? "1 location will be tried again." : n.ToString(CultureInfo.InvariantCulture) + " locations will be tried again.";
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        var o = options.CurrentValue;
        foreach (var lookup in resolver.Lookups)
        {
            var note = lookup.Source switch
            {
                AddressSource.Geo => lookup.IsOn ? o.GeoUrl : "No key: add the GitHub secret GEO_API_KEY (the same value as on the Geo service), then run Deploy.",
                AddressSource.Nominatim => lookup.IsOn ? "Free, at most 1 call a second; asked only when Geo has no answer." : "Switched off (Address:Nominatim).",
                AddressSource.Geoapify => lookup.IsOn ? "Asked last." : "No key: add the GitHub secret GEOAPIFY_KEY, then run Deploy (optional).",
                _ => "",
            };
            Services.Add(new ServiceView(lookup.Name, lookup.IsOn, note));
        }
        Saved = await db.KnownPlaces.CountAsync();
        (Waiting, GaveUp) = await filler.CountsAsync();
    }

    /// <summary>Reads "lat, lon" (also from a Google Maps link); South Africa's numbers are a dot decimal here.</summary>
    public static bool TryParse(string? text, out decimal lat, out decimal lon)
    {
        lat = lon = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var m = PointRegex().Match(text);
        if (!m.Success
            || !decimal.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lat)
            || !decimal.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
            return false;
        return lat is >= -90m and <= 90m && lon is >= -180m and <= 180m;
    }

    [GeneratedRegex(@"(-?\d{1,3}\.\d+)\s*,\s*(-?\d{1,3}\.\d+)")]
    private static partial Regex PointRegex();
}
