using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Captures;
using TransLog.Web.Data;

namespace TransLog.Web.Reporting;

/// <summary>What a fuel slip means for the km-per-litre figure (Part 8a).</summary>
public enum FuelRowKind
{
    /// <summary>The first odometer reading of the truck in the data: the km are counted from here.</summary>
    Start = 0,

    /// <summary>Km since the previous reading divided by the litres put in: a counted pair.</summary>
    Pair = 1,

    /// <summary>Left out of the figures, with the reason in the note (odometer not higher, litres not read).</summary>
    Skipped = 2,

    /// <summary>No odometer on the slip: its litres are added to the next slip that has one.</summary>
    NoOdometer = 3,
}

/// <summary>One fuel slip as the calculator sees it (read from the database by <see cref="FuelReports"/>).</summary>
public sealed record FuelFill(int CaptureId, int? VehicleId, string Vehicle, int? DriverId, string? Driver, int UserId,
    DateOnly Day, DateTime Photo, decimal? Litres, decimal? Odometer, decimal? Amount, bool Checking);

/// <summary>One line of the fuel report: a fuel slip and what it adds to the figures.</summary>
public sealed record FuelRow(FuelFill Fill, FuelRowKind Kind, string? Note)
{
    /// <summary>Km since the previous reading (pairs only).</summary>
    public decimal? Km { get; init; }

    /// <summary>The litres counted for the pair: this slip plus slips between without an odometer.</summary>
    public decimal? Litres { get; init; }

    /// <summary>The rand counted for the pair; null when this slip or a carried slip has no amount.</summary>
    public decimal? Amount { get; init; }

    public decimal? KmPerLitre { get; init; }

    public decimal? RandPerKm { get; init; }

    /// <summary>Far from the truck's usual km per litre (a part fill, a wrong reading, or fuel going missing). Still counted.</summary>
    public bool Odd { get; init; }

    public int? PreviousId { get; init; }

    public decimal? PreviousOdometer { get; init; }
}

/// <summary>The sums for a group of rows (a vehicle, a driver or everything).</summary>
public sealed record FuelTotals(int Fills, int Pairs, int Skipped, int Odd, int Checking, int NoAmount,
    decimal Km, decimal Litres, decimal AmountKm, decimal AmountLitres, decimal Amount)
{
    /// <summary>Total km divided by total litres of the counted pairs (not an average of averages).</summary>
    public decimal? KmPerLitre => Litres > 0 ? Km / Litres : null;

    public decimal? LitresPer100 => Km > 0 ? Litres / Km * 100 : null;

    /// <summary>Rand of the pairs that have an amount divided by their km.</summary>
    public decimal? RandPerKm => AmountKm > 0 ? Amount / AmountKm : null;

    public decimal? RandPerLitre => AmountLitres > 0 ? Amount / AmountLitres : null;
}

/// <summary>
/// The pairing rules of the fuel report (Part 8a), without a database so they can be tested alone.
/// Km per litre = the odometer difference between a truck's fuel slips divided by the litres of the later slip (the usual
/// full tank each time). The figure for a period is total km / total litres. Odd pairs are marked but still counted: a
/// low figure is also how fuel going missing shows.
/// </summary>
public static class FuelCalc
{
    /// <summary>A pair this much (40%) above or below the truck's median km per litre is marked.</summary>
    public const decimal OddShare = 0.40m;

    /// <summary>The median needs at least this many pairs before anything is marked.</summary>
    public const int OddMinPairs = 4;

    /// <summary>Fuel is Diesel and Petrol; AdBlue, oil and lubricants are not (a slip with no category counts as fuel).</summary>
    public static bool IsFuelCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
            return true;
        var c = category.ToLowerInvariant();
        return !c.Contains("adblue") && !c.Contains("oil") && !c.Contains("lube");
    }

    private static string Show(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// Pairs the fuel slips of ONE vehicle in date order. Slips before <paramref name="start"/> only serve as the starting
    /// reading and are not returned. Slips without an odometer give their litres to the next slip that has one; an odometer
    /// that does not rise is left out (its litres go on to the next pair); a slip with no litres starts the km again.
    /// </summary>
    public static List<FuelRow> Pair(IEnumerable<FuelFill> fills, DateOnly? start)
    {
        var rows = new List<FuelRow>();
        FuelFill? last = null;
        decimal carryLitres = 0;
        decimal? carryAmount = 0;

        void Carry(FuelFill f)
        {
            if (f.Litres is > 0)
            {
                carryLitres += f.Litres.Value;
                carryAmount = carryAmount is null || f.Amount is null ? null : carryAmount + f.Amount;
            }
        }

        foreach (var f in fills.OrderBy(x => x.Day).ThenBy(x => x.Photo).ThenBy(x => x.CaptureId))
        {
            var visible = start is null || f.Day >= start;

            if (f.Odometer is not decimal odo)
            {
                if (last is not null)
                    Carry(f);
                if (visible)
                    rows.Add(new FuelRow(f, FuelRowKind.NoOdometer, "No odometer on this slip. Its litres count with the next slip that has one."));
                continue;
            }

            if (last is null)
            {
                last = f;
                carryLitres = 0;
                carryAmount = 0;
                if (visible)
                    rows.Add(new FuelRow(f, FuelRowKind.Start, "First odometer reading: the km are counted from here."));
                continue;
            }

            var lastOdo = last.Odometer ?? 0;
            if (odo <= lastOdo)
            {
                Carry(f);
                if (visible)
                    rows.Add(new FuelRow(f, FuelRowKind.Skipped,
                        $"Odometer {Show(odo)} is not higher than the last reading {Show(lastOdo)} (#{last.CaptureId}). Not used; its litres count with the next slip."));
                continue;
            }

            var thisLitres = f.Litres ?? 0;
            if (thisLitres <= 0)
            {
                last = f;
                carryLitres = 0;
                carryAmount = 0;
                if (visible)
                    rows.Add(new FuelRow(f, FuelRowKind.Skipped, "Litres were not read on this slip, so there is no km per litre. The km count from here."));
                continue;
            }

            var km = odo - lastOdo;
            var litres = thisLitres + carryLitres;
            decimal? amount = f.Amount is null || carryAmount is null ? null : f.Amount + carryAmount;
            if (visible)
            {
                rows.Add(new FuelRow(f, FuelRowKind.Pair, null)
                {
                    Km = km,
                    Litres = litres,
                    Amount = amount,
                    KmPerLitre = km / litres,
                    RandPerKm = amount / km,
                    PreviousId = last.CaptureId,
                    PreviousOdometer = lastOdo,
                });
            }

            last = f;
            carryLitres = 0;
            carryAmount = 0;
        }

        return MarkOdd(rows);
    }

    /// <summary>Marks pairs far from the truck's median km per litre (needs <see cref="OddMinPairs"/> pairs).</summary>
    public static List<FuelRow> MarkOdd(List<FuelRow> rows)
    {
        var values = rows.Where(r => r.Kind == FuelRowKind.Pair && r.KmPerLitre is not null).Select(r => r.KmPerLitre!.Value).ToList();
        if (values.Count < OddMinPairs)
            return rows;
        var median = Median(values);
        if (median <= 0)
            return rows;

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Kind != FuelRowKind.Pair || r.KmPerLitre is not decimal k)
                continue;
            if (Math.Abs(k - median) / median > OddShare)
            {
                rows[i] = r with
                {
                    Odd = true,
                    Note = $"{k.ToString("0.00", CultureInfo.InvariantCulture)} km per litre is far from this truck's usual {median.ToString("0.00", CultureInfo.InvariantCulture)}. "
                        + (k > median ? "A part fill or a wrong odometer reading?" : "More fuel than the km explain: a wrong reading, or fuel going missing?"),
                };
            }
        }

        return rows;
    }

    public static decimal Median(List<decimal> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    public static FuelTotals Total(IEnumerable<FuelRow> rows)
    {
        int fills = 0, pairs = 0, skipped = 0, odd = 0, checking = 0, noAmount = 0;
        decimal km = 0, litres = 0, amountKm = 0, amountLitres = 0, amount = 0;
        foreach (var r in rows)
        {
            fills++;
            if (r.Fill.Checking)
                checking++;
            if (r.Kind == FuelRowKind.Skipped)
                skipped++;
            if (r.Kind != FuelRowKind.Pair)
                continue;
            pairs++;
            if (r.Odd)
                odd++;
            km += r.Km ?? 0;
            litres += r.Litres ?? 0;
            if (r.Amount is decimal a)
            {
                amount += a;
                amountKm += r.Km ?? 0;
                amountLitres += r.Litres ?? 0;
            }
            else
            {
                noAmount++;
            }
        }

        return new FuelTotals(fills, pairs, skipped, odd, checking, noAmount, km, litres, amountKm, amountLitres, amount);
    }
}

/// <summary>A vehicle or a driver in the report, with its rows and sums. <c>Id</c> 0 is "No driver".</summary>
public sealed record FuelGroup(int Id, string Name, FuelTotals Totals, List<FuelRow> Rows);

/// <summary>The answer of one report run.</summary>
public sealed record FuelResult(DateOnly From, DateOnly To, List<FuelRow> Rows, int NoVehicle)
{
    public FuelTotals Total => FuelCalc.Total(Rows);

    public List<FuelGroup> ByVehicle() => Rows
        .Where(r => r.Fill.VehicleId is not null)
        .GroupBy(r => r.Fill.VehicleId!.Value)
        .Select(g => new FuelGroup(g.Key, g.First().Fill.Vehicle, FuelCalc.Total(g), g.ToList()))
        .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>Each pair belongs to the driver who made the later fill.</summary>
    public List<FuelGroup> ByDriver() => Rows
        .GroupBy(r => r.Fill.DriverId ?? 0)
        .Select(g => new FuelGroup(g.Key, g.Key == 0 ? "No driver" : g.First().Fill.Driver ?? "Driver", FuelCalc.Total(g), g.ToList()))
        .OrderBy(g => g.Id == 0 ? 1 : 0)
        .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();
}

/// <summary>Number and money text for the report pages (South African spaces and the decimal point).</summary>
public static class FuelFmt
{
    public static string Num(decimal? v, string format = "#,0.##") => v is decimal d ? d.ToString(format, AppCulture.ZA) : "–";

    public static string Rand(decimal? v) => v is decimal d ? "R" + d.ToString("#,0.00", AppCulture.ZA) : "–";

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The report's date range from the query string: default the last 90 days up to today (South African time).</summary>
    public static (DateOnly From, DateOnly To) Range(string? fromText, string? toText)
    {
        var today = DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow));
        var t = AppCulture.ParseDay(toText) ?? today;
        var f = AppCulture.ParseDay(fromText) ?? t.AddDays(-89);
        return f > t ? (t, t) : (f, t);
    }
}

/// <summary>
/// The fuel report (Part 8a). Counts every fuel slip that is being checked or approved; removed and rejected slips (and
/// slips not read yet) never count. The same rule for the office and for the driver, because the slips being checked
/// become approved or rejected as the checks finish.
/// </summary>
public sealed class FuelReports(AppDbContext db)
{
    public const string TypeKey = "fuel";

    public static readonly CaptureStatus[] Counted = [CaptureStatus.NeedsReview, CaptureStatus.Approved];

    private sealed class Raw
    {
        public int Id { get; set; }
        public int? VehicleId { get; set; }
        public string? Plate { get; set; }
        public int? DriverId { get; set; }
        public string? Driver { get; set; }
        public int UserId { get; set; }
        public DateOnly? EventDate { get; set; }
        public DateTime CapturedAt { get; set; }
        public decimal? Litres { get; set; }
        public decimal? Odometer { get; set; }
        public decimal? Amount { get; set; }
        public CaptureStatus Status { get; set; }
    }

    /// <summary>Fuel slips (the type key "fuel", also a company's own version of it) that count; category Diesel or Petrol or none.</summary>
    private IQueryable<Capture> Base() => db.Captures.AsNoTracking().Where(c =>
        Counted.Contains(c.Status)
        && c.CaptureType != null && c.CaptureType.Key == TypeKey
        && (c.Category == null || (!c.Category.Contains("adblue") && !c.Category.Contains("oil") && !c.Category.Contains("lube"))));

    private static IQueryable<Raw> Project(IQueryable<Capture> query) => query.Select(c => new Raw
    {
        Id = c.Id,
        VehicleId = c.VehicleId,
        Plate = c.Vehicle != null ? c.Vehicle.RegistrationNo : null,
        DriverId = c.DriverId,
        Driver = c.Driver != null ? c.Driver.FirstName + " " + c.Driver.Surname : null,
        UserId = c.CapturedByUserId,
        EventDate = c.EventDate,
        CapturedAt = c.CapturedAt,
        Litres = c.Quantity,
        Odometer = c.Odometer,
        Amount = c.Amount,
        Status = c.Status,
    });

    private static FuelFill Map(Raw r) => new(r.Id, r.VehicleId, r.Plate ?? "", r.DriverId, r.Driver, r.UserId,
        r.EventDate ?? DateOnly.FromDateTime(AppCulture.ToSast(r.CapturedAt)), r.CapturedAt, r.Litres, r.Odometer, r.Amount,
        r.Status == CaptureStatus.NeedsReview);

    /// <summary>
    /// Runs the report for the company of the login (the tenant filter). With <paramref name="driverId"/> / <paramref name="userId"/>
    /// only that driver's pairs are returned (the driver's own page); the pairs still use the truck's slips of every driver.
    /// </summary>
    public async Task<FuelResult> RunAsync(DateOnly start, DateOnly end, int? vehicleId = null, int? driverId = null, int? userId = null)
    {
        var range = CaptureProgress.ToDay(CaptureProgress.FromDay(Base(), start), end);
        if (vehicleId is int v)
            range = range.Where(c => c.VehicleId == v);

        var scoped = driverId is not null || userId is not null;
        var uid = userId ?? -1;
        var did = driverId ?? -1;

        int noVehicle;
        List<int?> vehicleIds;
        if (scoped)
        {
            var mine = range.Where(c => c.CapturedByUserId == uid || c.DriverId == did);
            noVehicle = await mine.CountAsync(c => c.VehicleId == null);
            vehicleIds = await mine.Where(c => c.VehicleId != null).Select(c => c.VehicleId).Distinct().ToListAsync();
            // The pairs need every driver's slips of those trucks.
            range = range.Where(c => vehicleIds.Contains(c.VehicleId));
        }
        else
        {
            noVehicle = await range.CountAsync(c => c.VehicleId == null);
            range = range.Where(c => c.VehicleId != null);
            vehicleIds = await range.Select(c => c.VehicleId).Distinct().ToListAsync();
        }

        var fills = (await Project(range).ToListAsync()).Select(Map).ToList();

        // For each truck the last slip with an odometer before the first day, so the first fill of the period gets a pair.
        foreach (var id in vehicleIds)
        {
            var truck = id;
            var before = CaptureProgress.ToDay(Base().Where(c => c.VehicleId == truck && c.Odometer != null), start.AddDays(-1));
            var found = await Project(before.OrderByDescending(c => c.EventDate).ThenByDescending(c => c.CapturedAt).Take(10)).ToListAsync();
            var prior = found.Select(Map)
                .OrderByDescending(f => f.Day).ThenByDescending(f => f.Photo).ThenByDescending(f => f.CaptureId)
                .FirstOrDefault();
            if (prior is not null)
                fills.Add(prior);
        }

        var rows = new List<FuelRow>();
        foreach (var g in fills.Where(f => f.VehicleId is not null).GroupBy(f => f.VehicleId))
            rows.AddRange(FuelCalc.Pair(g, start));

        if (scoped)
            rows = rows.Where(r => r.Fill.UserId == uid || r.Fill.DriverId == did).ToList();

        rows = rows.OrderBy(r => r.Fill.Day).ThenBy(r => r.Fill.Photo).ThenBy(r => r.Fill.CaptureId).ToList();
        return new FuelResult(start, end, rows, noVehicle);
    }
}

/// <summary>The CSV of the fuel report (one line per fuel slip, everything counted or not, so it can be checked by hand).</summary>
public static class FuelCsv
{
    public static readonly string[] Header =
    [
        "Date", "Vehicle", "Driver", "Slip", "Status", "Odometer", "Km", "Litres", "Litres counted", "Km per litre", "Amount (R)", "R per km", "Note",
    ];

    /// <summary>A number with "." decimals and no thousands separator (Part 8b: shared with the spending CSVs).</summary>
    public static string Number(decimal? v, string format = "0.##") => v is decimal d ? d.ToString(format, CultureInfo.InvariantCulture) : "";

    /// <summary>The CSV text as bytes with a byte order mark first, so Excel opens it as UTF-8 (Part 8b: shared with the spending CSVs).</summary>
    public static byte[] Bytes(string csv) => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();

    /// <summary>Quotes a text when needed and stops a spreadsheet from running it as a formula.</summary>
    public static string Text(string? s)
    {
        s ??= "";
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0]))
            s = "'" + s;
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    public static string Build(FuelResult result)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(',', Header)).Append("\r\n");
        foreach (var r in result.Rows.OrderBy(x => x.Fill.Vehicle, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Fill.Day).ThenBy(x => x.Fill.Photo).ThenBy(x => x.Fill.CaptureId))
        {
            var f = r.Fill;
            var kind = r.Kind switch
            {
                FuelRowKind.Start => "Start",
                FuelRowKind.Pair => r.Odd ? "Counted (odd)" : "Counted",
                FuelRowKind.Skipped => "Not used",
                _ => "No odometer",
            };
            if (f.Checking)
                kind += ", being checked";
            sb.Append(string.Join(',', new[]
            {
                FuelFmt.Day(f.Day),
                Text(f.Vehicle),
                Text(f.Driver),
                "#" + f.CaptureId.ToString(CultureInfo.InvariantCulture),
                Text(kind),
                Number(f.Odometer),
                Number(r.Km),
                Number(f.Litres),
                Number(r.Litres),
                Number(r.KmPerLitre, "0.00"),
                Number(f.Amount, "0.00"),
                Number(r.RandPerKm, "0.00"),
                Text(r.Note),
            })).Append("\r\n");
        }

        return sb.ToString();
    }
}
