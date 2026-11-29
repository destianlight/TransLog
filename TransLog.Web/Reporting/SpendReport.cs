using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Captures;
using TransLog.Web.Data;

namespace TransLog.Web.Reporting;

/// <summary>Which spending report: fuel slips (every fuel category) or expense receipts (Part 8b).</summary>
public enum SpendKind
{
    Fuel = 0,
    Expense = 1,

    /// <summary>Fuel slips and expense receipts together (the Expenses page with "Include fuel" on).</summary>
    All = 2,
}

/// <summary>One fuel slip or expense receipt as the spending reports see it (read from the database by <see cref="SpendReports"/>).</summary>
public sealed record SpendLine(int CaptureId, int? VehicleId, string Vehicle, int? DriverId, string? Driver,
    DateOnly Day, DateTime Photo, string Category, string? Supplier, decimal? Litres, decimal? Amount, bool Checking, bool Fuel = false);

/// <summary>The sums for a group of slips (a category, a vehicle, a driver or everything).</summary>
public sealed record SpendTotals(int Slips, int Checking, int NoAmount, decimal Amount, decimal Litres, decimal PricedAmount, decimal PricedLitres)
{
    /// <summary>Rand per litre of the slips that have both an amount and litres.</summary>
    public decimal? RandPerLitre => PricedLitres > 0 ? PricedAmount / PricedLitres : null;

    /// <summary>The average rand of the slips that have an amount.</summary>
    public decimal? AveragePerSlip => Slips - NoAmount > 0 ? Amount / (Slips - NoAmount) : null;
}

/// <summary>A line of a spending table. <c>Key</c> is what the page puts in the address to open it (a category name or an id; "0" is no vehicle or no driver).</summary>
public sealed record SpendGroup(string Key, string Name, SpendTotals Totals, List<SpendLine> Lines);

/// <summary>One category's rand for each month of the chart.</summary>
public sealed record SpendSeries(string Name, List<decimal> Values);

/// <summary>The month chart: month labels (yyyy-MM) and one series per category.</summary>
public sealed record SpendMonths(List<string> Labels, List<SpendSeries> Series);

/// <summary>A date shortcut on the spending pages (This month, Last month, ...).</summary>
public sealed record SpendRange(string Label, DateOnly From, DateOnly To);

/// <summary>The sums and groupings of the spending reports (Part 8b), without a database so they can be tested alone.</summary>
public static class SpendCalc
{
    public const string NoCategory = "No category";
    public const string NoVehicle = "No vehicle";
    public const string NoDriver = "No driver";

    /// <summary>The month chart shows at most this many months (the latest ones).</summary>
    public const int MaxMonths = 36;

    public static string CategoryOf(string? category)
    {
        var c = (category ?? "").Trim();
        return c.Length == 0 ? NoCategory : c;
    }

    /// <summary>The words of a fuel type (as printed or read) turned into one of the four fuel categories, or null.</summary>
    public static string? FuelWord(string? text)
    {
        var t = (text ?? "").ToLowerInvariant();
        if (t.Contains("adblue") || t.Contains("ad blue") || t.Contains("urea"))
            return "AdBlue";
        if (t.Contains("diesel") || t.Contains("d50") || t.Contains("50ppm") || t.Contains("10ppm") || t.Contains("ppm"))
            return "Diesel";
        if (t.Contains("petrol") || t.Contains("unleaded") || t.Contains("ulp") || t.Contains("lrp") || t.Contains("octane"))
            return "Petrol";
        if (t.Contains("oil") || t.Contains("lube"))
            return "Oil";
        return null;
    }

    /// <summary>
    /// The category of a fuel slip. The saved category when there is one; else the fuel type the AI read from the slip (older slips
    /// were read before categories existed); else the truck's fuel; else plain "Fuel". So fuel never ends up as "No category".
    /// </summary>
    public static string FuelCategoryOf(string? category, string? dataJson, string? vehicleFuel)
    {
        var c = (category ?? "").Trim();
        if (c.Length > 0)
            return c;
        string? fromSlip = null;
        if (!string.IsNullOrWhiteSpace(dataJson))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(dataJson);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("fuel_type", out var ft) && ft.ValueKind == System.Text.Json.JsonValueKind.String)
                    fromSlip = ft.GetString();
            }
            catch (System.Text.Json.JsonException)
            {
                // Not json: treat as no fuel type.
            }
        }

        return FuelWord(fromSlip) ?? FuelWord(vehicleFuel) ?? "Fuel";
    }

    public static SpendTotals Total(IEnumerable<SpendLine> lines)
    {
        int slips = 0, checking = 0, noAmount = 0;
        decimal amount = 0, litres = 0, pricedAmount = 0, pricedLitres = 0;
        foreach (var l in lines)
        {
            slips++;
            if (l.Checking)
                checking++;
            if (l.Litres is decimal q)
                litres += q;
            if (l.Amount is decimal a)
            {
                amount += a;
                if (l.Litres is decimal ql && ql > 0)
                {
                    pricedAmount += a;
                    pricedLitres += ql;
                }
            }
            else
            {
                noAmount++;
            }
        }

        return new SpendTotals(slips, checking, noAmount, amount, litres, pricedAmount, pricedLitres);
    }

    private static List<SpendGroup> Order(IEnumerable<SpendGroup> groups) => groups
        .OrderByDescending(g => g.Totals.Amount)
        .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>One group per category (capitals ignored), the biggest spend first.</summary>
    public static List<SpendGroup> ByCategory(IEnumerable<SpendLine> lines) => Order(lines
        .GroupBy(l => l.Category, StringComparer.OrdinalIgnoreCase)
        .Select(g => new SpendGroup(g.Key, g.Key, Total(g), g.ToList())));

    /// <summary>One group per vehicle; slips with no vehicle are "No vehicle" (key 0).</summary>
    public static List<SpendGroup> ByVehicle(IEnumerable<SpendLine> lines) => Order(lines
        .GroupBy(l => l.VehicleId ?? 0)
        .Select(g => new SpendGroup(g.Key.ToString(CultureInfo.InvariantCulture), g.Key == 0 ? NoVehicle : g.First().Vehicle, Total(g), g.ToList())));

    /// <summary>One group per driver; slips with no driver are "No driver" (key 0).</summary>
    public static List<SpendGroup> ByDriver(IEnumerable<SpendLine> lines) => Order(lines
        .GroupBy(l => l.DriverId ?? 0)
        .Select(g => new SpendGroup(g.Key.ToString(CultureInfo.InvariantCulture), g.Key == 0 ? NoDriver : g.First().Driver ?? "Driver", Total(g), g.ToList())));

    /// <summary>
    /// The rand of each category in each month from the first to the last month of the dates (the latest
    /// <see cref="MaxMonths"/> months when the dates span more). Slips without an amount add nothing.
    /// </summary>
    public static SpendMonths Months(IEnumerable<SpendLine> lines, DateOnly start, DateOnly end)
    {
        var first = new DateOnly(start.Year, start.Month, 1);
        var last = new DateOnly(end.Year, end.Month, 1);
        var count = (last.Year - first.Year) * 12 + last.Month - first.Month + 1;
        if (count < 1)
            count = 1;
        if (count > MaxMonths)
        {
            first = last.AddMonths(-(MaxMonths - 1));
            count = MaxMonths;
        }

        var labels = Enumerable.Range(0, count).Select(i => first.AddMonths(i).ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToList();
        var series = new List<SpendSeries>();
        foreach (var g in ByCategory(lines))
        {
            var perMonth = g.Lines
                .GroupBy(l => l.Day.ToString("yyyy-MM", CultureInfo.InvariantCulture))
                .ToDictionary(x => x.Key, x => x.Sum(l => l.Amount ?? 0));
            var values = labels.Select(m => perMonth.TryGetValue(m, out var v) ? Math.Round(v, 2) : 0m).ToList();
            series.Add(new SpendSeries(g.Name, values));
        }

        return new SpendMonths(labels, series);
    }

    /// <summary>The date shortcuts: this month, last month, the last 90 days and this year (up to today).</summary>
    public static List<SpendRange> Ranges(DateOnly today)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        return new List<SpendRange>
        {
            new SpendRange("This month", month, today),
            new SpendRange("Last month", month.AddMonths(-1), month.AddDays(-1)),
            new SpendRange("Last 90 days", today.AddDays(-89), today),
            new SpendRange("This year", new DateOnly(today.Year, 1, 1), today),
        };
    }

    /// <summary>A share as text, "37.5%", or a dash when there is nothing to share.</summary>
    public static string Percent(decimal part, decimal whole) =>
        whole > 0 ? (part / whole * 100).ToString("0.0", AppCulture.ZA) + "%" : "–";
}

/// <summary>The answer of one spending report run: every counted slip of the dates, newest last.</summary>
public sealed record SpendResult(SpendKind Kind, DateOnly From, DateOnly To, List<SpendLine> Lines)
{
    public SpendTotals Total => SpendCalc.Total(Lines);

    public List<SpendGroup> ByCategory() => SpendCalc.ByCategory(Lines);

    public List<SpendGroup> ByVehicle() => SpendCalc.ByVehicle(Lines);

    public List<SpendGroup> ByDriver() => SpendCalc.ByDriver(Lines);

    public SpendMonths Months() => SpendCalc.Months(Lines, From, To);
}

/// <summary>
/// The spending reports (Part 8b): fuel slips per category (Diesel, Petrol, AdBlue, Oil) and expense receipts per category.
/// The same counting rule as the fuel report: slips being checked or approved count; removed, rejected and not-read slips never do.
/// </summary>
public sealed class SpendReports(AppDbContext db)
{
    public const string FuelKey = FuelReports.TypeKey;

    public const string ExpenseKey = "receipt";

    public static string TypeKeyOf(SpendKind kind) => kind == SpendKind.Fuel ? FuelKey : ExpenseKey;

    /// <summary>The slip types a report counts: one type, or both for <see cref="SpendKind.All"/>.</summary>
    public static string[] KeysOf(SpendKind kind) =>
        kind == SpendKind.All ? new[] { FuelKey, ExpenseKey } : new[] { TypeKeyOf(kind) };

    private sealed class Raw
    {
        public int Id { get; set; }
        public int? VehicleId { get; set; }
        public string? Plate { get; set; }
        public int? DriverId { get; set; }
        public string? Driver { get; set; }
        public DateOnly? EventDate { get; set; }
        public DateTime CapturedAt { get; set; }
        public decimal? Quantity { get; set; }
        public decimal? Amount { get; set; }
        public string? Category { get; set; }
        public string? Vendor { get; set; }
        public string? TypeKey { get; set; }
        public string? DataJson { get; set; }
        public string? VehicleFuel { get; set; }
        public CaptureStatus Status { get; set; }
    }

    /// <summary>The slips of that type (also a company's own version of it) that count.</summary>
    public IQueryable<Capture> Base(SpendKind kind)
    {
        var keys = KeysOf(kind);
        return db.Captures.AsNoTracking().Where(c =>
            FuelReports.Counted.Contains(c.Status) && c.CaptureType != null && keys.Contains(c.CaptureType.Key));
    }

    /// <summary>Runs the report for the company of the login (the tenant filter), by slip date (else photo date) in South African time.</summary>
    public async Task<SpendResult> RunAsync(SpendKind kind, DateOnly start, DateOnly end, int? vehicleId = null, int? driverId = null, int? userId = null)
    {
        var query = CaptureProgress.ToDay(CaptureProgress.FromDay(Base(kind), start), end);
        if (vehicleId is int v)
            query = query.Where(c => c.VehicleId == v);
        if (driverId is not null || userId is not null)
        {
            // A driver's own page: the slips he sent, or that are his (the same rule as My fuel).
            var uid = userId ?? -1;
            var did = driverId ?? -1;
            query = query.Where(c => c.CapturedByUserId == uid || c.DriverId == did);
        }

        var raw = await query.Select(c => new Raw
        {
            Id = c.Id,
            VehicleId = c.VehicleId,
            Plate = c.Vehicle != null ? c.Vehicle.RegistrationNo : null,
            DriverId = c.DriverId,
            Driver = c.Driver != null ? c.Driver.FirstName + " " + c.Driver.Surname : null,
            EventDate = c.EventDate,
            CapturedAt = c.CapturedAt,
            Quantity = c.Quantity,
            Amount = c.Amount,
            Category = c.Category,
            Vendor = c.Vendor,
            TypeKey = c.CaptureType != null ? c.CaptureType.Key : null,
            DataJson = c.DataJson,
            VehicleFuel = c.Vehicle != null ? c.Vehicle.FuelType : null,
            Status = c.Status,
        }).ToListAsync();

        var lines = raw
            .Select(r => new SpendLine(r.Id, r.VehicleId, r.Plate ?? "", r.DriverId, r.Driver,
                r.EventDate ?? DateOnly.FromDateTime(AppCulture.ToSast(r.CapturedAt)), r.CapturedAt,
                r.TypeKey == FuelKey ? SpendCalc.FuelCategoryOf(r.Category, r.DataJson, r.VehicleFuel) : SpendCalc.CategoryOf(r.Category), Clean(r.Vendor), r.TypeKey == FuelKey ? r.Quantity : null, r.Amount,
                r.Status == CaptureStatus.NeedsReview, r.TypeKey == FuelKey))
            .OrderBy(l => l.Day).ThenBy(l => l.Photo).ThenBy(l => l.CaptureId)
            .ToList();
        return new SpendResult(kind, start, end, lines);
    }

    private static string? Clean(string? s)
    {
        var t = (s ?? "").Trim();
        return t.Length == 0 ? null : t;
    }
}

/// <summary>The CSV of a spending report: one line per slip, so the sums can be checked by hand.</summary>
public static class SpendCsv
{
    public static readonly string[] FuelHeader = new[]
    {
        "Date", "Vehicle", "Driver", "Slip", "Status", "Category", "Supplier", "Litres", "Amount (R)", "R per litre",
    };

    public static readonly string[] ExpenseHeader = new[]
    {
        "Date", "Vehicle", "Driver", "Slip", "Status", "Category", "Supplier", "Amount (R)",
    };

    public static readonly string[] AllHeader = new[]
    {
        "Date", "Vehicle", "Driver", "Slip", "Status", "Type", "Category", "Supplier", "Litres", "Amount (R)",
    };

    public static string[] HeaderOf(SpendKind kind) => kind == SpendKind.Fuel ? FuelHeader : kind == SpendKind.All ? AllHeader : ExpenseHeader;

    public static string Build(SpendResult result)
    {
        var fuel = result.Kind == SpendKind.Fuel;
        var all = result.Kind == SpendKind.All;
        var sb = new StringBuilder();
        sb.Append(string.Join(',', HeaderOf(result.Kind))).Append("\r\n");
        foreach (var l in result.Lines)
        {
            var cells = new List<string>
            {
                FuelFmt.Day(l.Day),
                FuelCsv.Text(l.Vehicle),
                FuelCsv.Text(l.Driver),
                "#" + l.CaptureId.ToString(CultureInfo.InvariantCulture),
                FuelCsv.Text(l.Checking ? "Being checked" : "Approved"),
            };
            if (all)
                cells.Add(l.Fuel ? "Fuel" : "Expense");
            cells.Add(FuelCsv.Text(l.Category));
            cells.Add(FuelCsv.Text(l.Supplier));
            if (all)
            {
                cells.Add(FuelCsv.Number(l.Litres));
                cells.Add(FuelCsv.Number(l.Amount, "0.00"));
            }
            else if (fuel)
            {
                cells.Add(FuelCsv.Number(l.Litres));
                cells.Add(FuelCsv.Number(l.Amount, "0.00"));
                decimal? perLitre = l.Amount is decimal a && l.Litres is decimal q && q > 0 ? a / q : null;
                cells.Add(FuelCsv.Number(perLitre, "0.00"));
            }
            else
            {
                cells.Add(FuelCsv.Number(l.Amount, "0.00"));
            }

            sb.Append(string.Join(',', cells)).Append("\r\n");
        }

        return sb.ToString();
    }
}
