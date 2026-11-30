using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TransLog.Web.Ai;
using TransLog.Web.Data;

namespace TransLog.Web.Places;

/// <summary>Part 9g: the address for one point, and where it came from.</summary>
public sealed record ResolvedAddress(LookupStatus Status, string Address = "", AddressSource Source = AddressSource.None,
    bool Approximate = false, bool FromSaved = false)
{
    /// <summary>Part 9g fix 1: the steps on the way, for the SysAdmin log ("Geo: failed (…) 3012 ms; Nominatim: found 420 ms").</summary>
    public string Trail { get; init; } = "";

    /// <summary>Milliseconds the whole lookup took.</summary>
    public int Ms { get; init; }

    public AddressOutcome? Outcome => Status switch
    {
        LookupStatus.Found when FromSaved => AddressOutcome.SavedReused,
        LookupStatus.Found => Source switch
        {
            AddressSource.Geo => AddressOutcome.Geo,
            AddressSource.Nominatim => AddressOutcome.Nominatim,
            _ => AddressOutcome.Geoapify,
        },
        LookupStatus.NothingHere => AddressOutcome.NothingHere,
        LookupStatus.Failed => AddressOutcome.Failed,
        _ => null,
    };
}

/// <summary>
/// Part 9g: finds the address of a point. First a saved address within 50 m and under 6 months old (no call);
/// else TransLog Geo, then Nominatim, then Geoapify; the first address found is saved for the next point nearby.
/// </summary>
public class AddressResolver(AppDbContext db, IEnumerable<IAddressLookup> lookups, IOptionsMonitor<AddressOptions> options, AddressSkipper skipper)
{
    public IReadOnlyList<IAddressLookup> Lookups { get; } = lookups.ToList();

    /// <summary>False when no service is set up (no Geo key, Nominatim off, no Geoapify key): nothing is tried.</summary>
    public bool AnyOn => Lookups.Any(l => l.IsOn);

    public async Task<ResolvedAddress> ResolveAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
    {
        var total = Stopwatch.StartNew();
        if (await NearestSavedAsync(latitude, longitude, ct) is KnownPlace saved)
            return new ResolvedAddress(LookupStatus.Found, saved.Address, saved.Source, saved.Approximate, FromSaved: true)
            {
                Trail = "Saved address within " + options.CurrentValue.SameWithinMetres + " m (found by " + saved.Source + " on "
                    + saved.FoundAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")",
                Ms = (int)total.ElapsedMilliseconds,
            };

        var failed = false;
        var anyOn = false;
        var steps = new List<string>();
        foreach (var lookup in Lookups)
        {
            if (!lookup.IsOn)
            {
                steps.Add(lookup.Source + ": off");
                continue;
            }
            anyOn = true;
            if (skipper.ShouldSkip(lookup.Source))
            {
                // failed a moment ago: not asked now. Counts as a failure so a "no address" from a later service is not final.
                steps.Add(lookup.Source + ": skipped (failed recently)");
                failed = true;
                continue;
            }
            var watch = Stopwatch.StartNew();
            var answer = await lookup.FindAsync(latitude, longitude, ct);
            var what = answer.Status switch
            {
                LookupStatus.Found => answer.Approximate ? "found (approximate)" : "found",
                LookupStatus.NothingHere => "no address there",
                _ => "failed (" + (answer.Error ?? "no answer") + ")",
            };
            steps.Add(lookup.Source + ": " + what + " " + watch.ElapsedMilliseconds + " ms");
            if (answer.Status == LookupStatus.Failed)
                skipper.Failed(lookup.Source, options.CurrentValue.SkipAfterFailure);
            else
                skipper.Worked(lookup.Source);
            if (answer.Status == LookupStatus.Found)
            {
                db.KnownPlaces.Add(new KnownPlace
                {
                    Latitude = Math.Round(latitude, 6),
                    Longitude = Math.Round(longitude, 6),
                    Address = answer.Address,
                    Source = lookup.Source,
                    Approximate = answer.Approximate,
                    FoundAt = DateTime.UtcNow,
                });
                await db.SaveChangesAsync(ct);
                return new ResolvedAddress(LookupStatus.Found, answer.Address, lookup.Source, answer.Approximate)
                {
                    Trail = Join(steps),
                    Ms = (int)total.ElapsedMilliseconds,
                };
            }
            if (answer.Status == LookupStatus.Failed)
                failed = true;
        }
        if (!anyOn)
            return new ResolvedAddress(LookupStatus.Off) { Trail = Join(steps) };
        return new ResolvedAddress(failed ? LookupStatus.Failed : LookupStatus.NothingHere)
        {
            Trail = Join(steps),
            Ms = (int)total.ElapsedMilliseconds,
        };
    }

    private static string Join(List<string> steps)
    {
        var text = string.Join("; ", steps);
        return text.Length <= 600 ? text : text[..600];
    }

    /// <summary>The closest saved address within <see cref="AddressOptions.SameWithinMetres"/> that is not too old.</summary>
    public async Task<KnownPlace?> NearestSavedAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        var metres = Math.Clamp(o.SameWithinMetres, 1, 1000);
        var since = DateTime.UtcNow.AddDays(-Math.Max(1, o.KeepDays));
        var dLat = (decimal)(metres / MetresPerDegree);
        var dLon = (decimal)(metres / (MetresPerDegree * Math.Max(0.1, Math.Cos((double)latitude * Math.PI / 180))));
        decimal minLat = latitude - dLat, maxLat = latitude + dLat, minLon = longitude - dLon, maxLon = longitude + dLon;
        var near = await db.KnownPlaces.AsNoTracking()
            .Where(p => p.Latitude >= minLat && p.Latitude <= maxLat && p.Longitude >= minLon && p.Longitude <= maxLon && p.FoundAt >= since)
            .OrderByDescending(p => p.FoundAt)
            .Take(50)
            .ToListAsync(ct);
        return near
            .Select(p => (Place: p, Distance: Metres(latitude, longitude, p.Latitude, p.Longitude)))
            .Where(x => x.Distance <= metres)
            .OrderBy(x => x.Distance)
            .Select(x => x.Place)
            .FirstOrDefault();
    }

    public const double MetresPerDegree = 111_320.0;

    /// <summary>Distance in metres between two points (haversine).</summary>
    public static double Metres(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double r = 6_371_000;
        double ToRad(decimal d) => (double)d * Math.PI / 180;
        var dLat = ToRad(lat2 - lat1);
        var dLon = ToRad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}

/// <summary>
/// Part 9g: fills <c>Address</c> on slip photos, notes and location steps that have a location and no address yet
/// (also old ones). Runs without a login, so every query ignores the tenant filter. A row is claimed with a conditional
/// update (safe when two copies of the app run). When every service fails, it waits 5 min, 30 min, 2 h, 12 h; after
/// 5 failed tries it stops (SysAdmin › Addresses › Try again).
/// </summary>
public class AddressFiller(AppDbContext db, AddressResolver resolver)
{
    public const int MaxTries = 5;

    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan[] RetryWaits =
        [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(12)];

    public bool AnyOn => resolver.AnyOn;

    private sealed record Point(int Id, int RefId, int CompanyId, decimal Latitude, decimal Longitude, int Tries, DateTime? At);

    /// <summary>Fills up to <paramref name="max"/> rows of each kind. Returns how many were looked at.</summary>
    public async Task<int> FillAsync(int max, CancellationToken ct = default)
    {
        if (!resolver.AnyOn)
            return 0;
        var done = await CaptureImagesAsync(max, ct) + await NotesAsync(max, ct) + await AnswersAsync(max, ct);
        if (done > 0)
            await TrimLogAsync(ct);
        return done;
    }

    /// <summary>Part 9g fix 1: one row in the SysAdmin lookup log (nothing is logged while no service is set up).</summary>
    private async Task LogAsync(AddressKind kind, Point p, ResolvedAddress r, CancellationToken ct)
    {
        if (r.Outcome is not AddressOutcome outcome)
            return;
        db.AddressLogs.Add(new AddressLog
        {
            At = DateTime.UtcNow,
            Kind = kind,
            RowId = p.RefId,
            CompanyId = p.CompanyId,
            Latitude = p.Latitude,
            Longitude = p.Longitude,
            Outcome = outcome,
            Address = r.Address,
            Trail = r.Trail,
            Ms = r.Ms,
            Attempt = p.Tries + 1,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The log keeps the newest 1 000 lookups (the page shows 100).</summary>
    public const int KeepLog = 1000;

    private async Task TrimLogAsync(CancellationToken ct)
    {
        var newest = await db.AddressLogs.MaxAsync(l => (int?)l.Id, ct);
        if (newest is int top && top > KeepLog)
            await db.AddressLogs.Where(l => l.Id <= top - KeepLog).ExecuteDeleteAsync(ct);
    }

    private static DateTime NextTry(int tries) => DateTime.UtcNow + RetryWaits[Math.Clamp(tries - 1, 0, RetryWaits.Length - 1)];

    private async Task<int> CaptureImagesAsync(int max, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var points = await db.CaptureImages.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.Latitude != null && i.Longitude != null && i.Address == null && i.AddressTries < MaxTries
                && (i.AddressAt == null || i.AddressAt <= now))
            .OrderByDescending(i => i.Id)
            .Take(max)
            .Select(i => new Point(i.Id, i.CaptureId, i.CompanyId, i.Latitude!.Value, i.Longitude!.Value, i.AddressTries, i.AddressAt))
            .ToListAsync(ct);
        var done = 0;
        foreach (var p in points)
        {
            DateTime? until = DateTime.UtcNow + LockTime;
            var taken = await db.CaptureImages.IgnoreQueryFilters()
                .Where(i => i.Id == p.Id && i.Address == null && i.AddressAt == p.At)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.AddressAt, until), ct);
            if (taken != 1)
                continue;
            done++;
            var r = await resolver.ResolveAsync(p.Latitude, p.Longitude, ct);
            await LogAsync(AddressKind.SlipPhoto, p, r, ct);
            DateTime? at = (r.Status is LookupStatus.Found or LookupStatus.NothingHere) ? DateTime.UtcNow : NextTry(p.Tries + 1);
            if (r.Status is LookupStatus.Found or LookupStatus.NothingHere)
                await db.CaptureImages.IgnoreQueryFilters().Where(i => i.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.Address, r.Address).SetProperty(i => i.AddressSource, r.Source)
                        .SetProperty(i => i.AddressAt, at), ct);
            else if (r.Status == LookupStatus.Failed)
                await db.CaptureImages.IgnoreQueryFilters().Where(i => i.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.AddressTries, p.Tries + 1).SetProperty(i => i.AddressAt, at), ct);
            else
                await db.CaptureImages.IgnoreQueryFilters().Where(i => i.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.AddressAt, p.At), ct); // switched off meanwhile: as it was
        }
        return done;
    }

    private async Task<int> NotesAsync(int max, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var points = await db.Notes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Latitude != null && n.Longitude != null && n.Address == null && n.AddressTries < MaxTries
                && (n.AddressAt == null || n.AddressAt <= now))
            .OrderByDescending(n => n.Id)
            .Take(max)
            .Select(n => new Point(n.Id, n.Id, n.CompanyId, n.Latitude!.Value, n.Longitude!.Value, n.AddressTries, n.AddressAt))
            .ToListAsync(ct);
        var done = 0;
        foreach (var p in points)
        {
            DateTime? until = DateTime.UtcNow + LockTime;
            var taken = await db.Notes.IgnoreQueryFilters()
                .Where(n => n.Id == p.Id && n.Address == null && n.AddressAt == p.At)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.AddressAt, until), ct);
            if (taken != 1)
                continue;
            done++;
            var r = await resolver.ResolveAsync(p.Latitude, p.Longitude, ct);
            await LogAsync(AddressKind.Note, p, r, ct);
            DateTime? at = (r.Status is LookupStatus.Found or LookupStatus.NothingHere) ? DateTime.UtcNow : NextTry(p.Tries + 1);
            if (r.Status is LookupStatus.Found or LookupStatus.NothingHere)
                await db.Notes.IgnoreQueryFilters().Where(n => n.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.Address, r.Address).SetProperty(n => n.AddressSource, r.Source)
                        .SetProperty(n => n.AddressAt, at), ct);
            else if (r.Status == LookupStatus.Failed)
                await db.Notes.IgnoreQueryFilters().Where(n => n.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.AddressTries, p.Tries + 1).SetProperty(n => n.AddressAt, at), ct);
            else
                await db.Notes.IgnoreQueryFilters().Where(n => n.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.AddressAt, p.At), ct);
        }
        return done;
    }

    private async Task<int> AnswersAsync(int max, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var points = await db.NoteAnswers.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Latitude != null && a.Longitude != null && a.Address == null && a.AddressTries < MaxTries
                && (a.AddressAt == null || a.AddressAt <= now))
            .OrderByDescending(a => a.Id)
            .Take(max)
            .Select(a => new Point(a.Id, a.NoteId, a.CompanyId, a.Latitude!.Value, a.Longitude!.Value, a.AddressTries, a.AddressAt))
            .ToListAsync(ct);
        var done = 0;
        foreach (var p in points)
        {
            DateTime? until = DateTime.UtcNow + LockTime;
            var taken = await db.NoteAnswers.IgnoreQueryFilters()
                .Where(a => a.Id == p.Id && a.Address == null && a.AddressAt == p.At)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AddressAt, until), ct);
            if (taken != 1)
                continue;
            done++;
            var r = await resolver.ResolveAsync(p.Latitude, p.Longitude, ct);
            await LogAsync(AddressKind.NoteStep, p, r, ct);
            DateTime? at = (r.Status is LookupStatus.Found or LookupStatus.NothingHere) ? DateTime.UtcNow : NextTry(p.Tries + 1);
            if (r.Status is LookupStatus.Found or LookupStatus.NothingHere)
                await db.NoteAnswers.IgnoreQueryFilters().Where(a => a.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.Address, r.Address).SetProperty(a => a.AddressSource, r.Source)
                        .SetProperty(a => a.AddressAt, at), ct);
            else if (r.Status == LookupStatus.Failed)
                await db.NoteAnswers.IgnoreQueryFilters().Where(a => a.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.AddressTries, p.Tries + 1).SetProperty(a => a.AddressAt, at), ct);
            else
                await db.NoteAnswers.IgnoreQueryFilters().Where(a => a.Id == p.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.AddressAt, p.At), ct);
        }
        return done;
    }

    /// <summary>Rows still waiting for an address (tries left) and rows given up on (5 failed tries).</summary>
    public async Task<(int Waiting, int GaveUp)> CountsAsync(CancellationToken ct = default)
    {
        var waiting = await db.CaptureImages.IgnoreQueryFilters().CountAsync(i => i.Latitude != null && i.Address == null && i.AddressTries < MaxTries, ct)
            + await db.Notes.IgnoreQueryFilters().CountAsync(n => n.Latitude != null && n.Address == null && n.AddressTries < MaxTries, ct)
            + await db.NoteAnswers.IgnoreQueryFilters().CountAsync(a => a.Latitude != null && a.Address == null && a.AddressTries < MaxTries, ct);
        var gaveUp = await db.CaptureImages.IgnoreQueryFilters().CountAsync(i => i.Latitude != null && i.Address == null && i.AddressTries >= MaxTries, ct)
            + await db.Notes.IgnoreQueryFilters().CountAsync(n => n.Latitude != null && n.Address == null && n.AddressTries >= MaxTries, ct)
            + await db.NoteAnswers.IgnoreQueryFilters().CountAsync(a => a.Latitude != null && a.Address == null && a.AddressTries >= MaxTries, ct);
        return (waiting, gaveUp);
    }

    /// <summary>SysAdmin "Try again": rows given up on (and rows waiting for a retry) are tried again at once.</summary>
    public async Task<int> RetryAllAsync(CancellationToken ct = default)
    {
        DateTime? none = null;
        return await db.CaptureImages.IgnoreQueryFilters().Where(i => i.Latitude != null && i.Address == null && i.AddressTries > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.AddressTries, 0).SetProperty(i => i.AddressAt, none), ct)
            + await db.Notes.IgnoreQueryFilters().Where(n => n.Latitude != null && n.Address == null && n.AddressTries > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.AddressTries, 0).SetProperty(n => n.AddressAt, none), ct)
            + await db.NoteAnswers.IgnoreQueryFilters().Where(a => a.Latitude != null && a.Address == null && a.AddressTries > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AddressTries, 0).SetProperty(a => a.AddressAt, none), ct);
    }
}

/// <summary>
/// Part 9g: fills addresses in the background, never in the way of a slip or a note. Looks every 15 s
/// (Address:Worker:EverySeconds); after a look that found work it carries on at once. Sleeps while no service is set up.
/// </summary>
public sealed class AddressWorker(IServiceScopeFactory scopes, AddressQueue queue, IConfiguration config, ILogger<AddressWorker> log) : BackgroundService
{
    public const int Batch = 10;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Address:Worker:Enabled", true))
            return;
        var every = TimeSpan.FromSeconds(Math.Max(1, config.GetValue("Address:Worker:EverySeconds", 120)));
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, config.GetValue("Address:Worker:StartDelaySeconds", 30))), stop);
            while (!stop.IsCancellationRequested)
            {
                var signal = queue.Signal;
                var wait = every;
                try
                {
                    using var scope = scopes.CreateScope();
                    var filler = scope.ServiceProvider.GetRequiredService<AddressFiller>();
                    if (!filler.AnyOn)
                        wait = TimeSpan.FromMinutes(5);
                    else if (await filler.FillAsync(Batch, stop) > 0)
                        wait = TimeSpan.FromMilliseconds(500);
                }
                catch (Exception ex) when (!stop.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Address filler failed; trying again in a minute");
                    wait = TimeSpan.FromMinutes(1);
                }
                await AiQueue.WaitAsync(signal, wait, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // the app is stopping; a claimed row is picked up again after its lock time
        }
    }
}
