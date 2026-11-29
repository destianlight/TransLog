using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;

namespace TransLog.Web.Reporting;

/// <summary>How a figure moved against the compared period (Part 8b3).</summary>
public enum ChangeKind
{
    /// <summary>One of the two periods has no figure (for example no fuel pairs): nothing to compare.</summary>
    None = 0,

    /// <summary>The same to the cent (or to two decimals).</summary>
    Same = 1,

    Up = 2,

    Down = 3,

    /// <summary>The compared period had nothing (0), this period has something: a percentage would be meaningless.</summary>
    New = 4,
}

/// <summary>A figure in this period against the same figure in the compared period.</summary>
public sealed record DashboardChange(decimal? Now, decimal? Before)
{
    public ChangeKind Kind
    {
        get
        {
            if (Now is not decimal n || Before is not decimal b)
                return ChangeKind.None;
            if (Math.Round(n, 2) == Math.Round(b, 2))
                return ChangeKind.Same;
            if (b <= 0)
                return ChangeKind.New;
            return n > b ? ChangeKind.Up : ChangeKind.Down;
        }
    }

    public decimal? Diff => Now is decimal n && Before is decimal b ? n - b : null;

    /// <summary>The change as a percentage of the compared period; null when that was 0 or one figure is missing.</summary>
    public decimal? Percent => Now is decimal n && Before is decimal b && b > 0 ? (n - b) / b * 100 : null;

    /// <summary>"good", "bad" or "neutral": whether the move is a good one. More km per litre is good; more spending is not.</summary>
    public string Tone(bool goodWhenUp) => Kind switch
    {
        ChangeKind.Up => goodWhenUp ? "good" : "bad",
        ChangeKind.Down => goodWhenUp ? "bad" : "good",
        _ => "neutral",
    };
}

/// <summary>Text for the dashboard tiles.</summary>
public static class DashboardFmt
{
    /// <summary>"+12.3%", "-5.0%", "new", "no change" or a dash.</summary>
    public static string Percent(DashboardChange c) => c.Kind switch
    {
        ChangeKind.Up or ChangeKind.Down when c.Percent is decimal p =>
            (p > 0 ? "+" : p < 0 ? "-" : "") + Math.Abs(p).ToString("0.0", AppCulture.ZA) + "%",
        ChangeKind.New => "new",
        ChangeKind.Same => "no change",
        _ => "–",
    };

    public static string Arrow(ChangeKind kind) => kind switch
    {
        ChangeKind.Up => "▲",
        ChangeKind.Down => "▼",
        ChangeKind.New => "▲",
        _ => "",
    };

    public static string Slips(int n) => n == 1 ? "1 slip" : n.ToString(CultureInfo.InvariantCulture) + " slips";
}

/// <summary>The period of the dashboard and the period it is compared with.</summary>
public sealed record DashboardPeriods(DateOnly From, DateOnly To, DateOnly BeforeFrom, DateOnly BeforeTo, bool SameDays)
{
    public int Days => To.DayNumber - From.DayNumber + 1;

    public int BeforeDays => BeforeTo.DayNumber - BeforeFrom.DayNumber + 1;

    /// <summary>"the same days of the month before" or "the 10 days before".</summary>
    public string BeforeText => SameDays ? "the same days of the month before" : BeforeDays == 1 ? "the day before" : "the " + BeforeDays + " days before";
}

/// <summary>The dates the page really uses (typed dates are kept inside the limits).</summary>
public sealed record DashboardRange(DateOnly From, DateOnly To, bool Limited);

/// <summary>One bar of the "spend per vehicle" chart: rand on fuel and rand on everything else.</summary>
public sealed record DashboardVehicle(string Name, decimal Fuel, decimal Expenses);

/// <summary>One category in the two-period comparison chart.</summary>
public sealed record DashboardCompareRow(string Name, decimal Now, decimal Before);

/// <summary>The sums and periods of the dashboard (Part 8b3), without a database so they can be tested alone.</summary>
public static class DashboardCalc
{
    /// <summary>A period longer than this is cut to its last days (about two years).</summary>
    public const int MaxDays = 732;

    /// <summary>The month bars show this many months up to the end of the period.</summary>
    public const int MonthsShown = 6;

    /// <summary>The vehicle chart shows this many vehicles; the rest are added up as "Other vehicles".</summary>
    public const int TopVehicles = 10;

    public const string OtherVehicles = "Other vehicles";

    private static readonly DateOnly Earliest = new(2000, 1, 1);
    private static readonly DateOnly Latest = new(2100, 12, 31);

    private static DateOnly Clamp(DateOnly d) => d < Earliest ? Earliest : d > Latest ? Latest : d;

    /// <summary>
    /// The dates from the query string. Nothing typed = this month so far. Only "to" typed = the first of that month up to it.
    /// A "from" after the "to" gives that one day. A period over <see cref="MaxDays"/> days is cut to its last days.
    /// </summary>
    public static DashboardRange Range(string? startText, string? endText, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(startText) && string.IsNullOrWhiteSpace(endText))
            return new DashboardRange(new DateOnly(today.Year, today.Month, 1), today, false);

        var end = Clamp(AppCulture.ParseDay(endText) ?? today);
        var start = Clamp(AppCulture.ParseDay(startText) ?? new DateOnly(end.Year, end.Month, 1));
        if (start > end)
            return new DashboardRange(end, end, false);
        if (end.DayNumber - start.DayNumber + 1 > MaxDays)
            return new DashboardRange(end.AddDays(-(MaxDays - 1)), end, true);
        return new DashboardRange(start, end, false);
    }

    /// <summary>
    /// The compared period. A calendar month, or the start of one (the 1st up to a day of the same month), is compared with the same
    /// days of the month before: 1–29 Nov against 1–29 Oct, and the whole of Oct against the whole of Sep. Any other period is compared
    /// with the period of the same length right before it.
    /// </summary>
    public static DashboardPeriods Compare(DateOnly start, DateOnly end)
    {
        if (start.Day == 1 && end.Year == start.Year && end.Month == start.Month)
        {
            var first = start.AddMonths(-1);
            var last = Math.Min(end.Day, DateTime.DaysInMonth(first.Year, first.Month));
            return new DashboardPeriods(start, end, first, new DateOnly(first.Year, first.Month, last), true);
        }

        var days = end.DayNumber - start.DayNumber + 1;
        var beforeEnd = start.AddDays(-1);
        return new DashboardPeriods(start, end, beforeEnd.AddDays(-(days - 1)), beforeEnd, false);
    }

    /// <summary>The first day of the first month of the month bars.</summary>
    public static DateOnly MonthsStart(DateOnly end) => new DateOnly(end.Year, end.Month, 1).AddMonths(-(MonthsShown - 1));

    /// <summary>The date shortcuts of the dashboard: the spending shortcuts plus the last 30 days.</summary>
    public static List<SpendRange> Ranges(DateOnly today)
    {
        var list = SpendCalc.Ranges(today);
        list.Insert(2, new SpendRange("Last 30 days", today.AddDays(-29), today));
        return list;
    }

    public static List<SpendLine> Between(IEnumerable<SpendLine> lines, DateOnly start, DateOnly end) =>
        lines.Where(l => l.Day >= start && l.Day <= end).ToList();

    /// <summary>Rand per vehicle (biggest first), split into fuel and the rest. Slips with no vehicle are "No vehicle".</summary>
    public static List<DashboardVehicle> Vehicles(IEnumerable<SpendLine> lines)
    {
        var all = SpendCalc.ByVehicle(lines)
            .Select(g => new DashboardVehicle(
                g.Name,
                g.Lines.Where(l => l.Fuel).Sum(l => l.Amount ?? 0),
                g.Lines.Where(l => !l.Fuel).Sum(l => l.Amount ?? 0)))
            .Where(v => v.Fuel + v.Expenses > 0)
            .ToList();
        if (all.Count <= TopVehicles)
            return all;
        var top = all.Take(TopVehicles).ToList();
        var rest = all.Skip(TopVehicles).ToList();
        top.Add(new DashboardVehicle(OtherVehicles, rest.Sum(v => v.Fuel), rest.Sum(v => v.Expenses)));
        return top;
    }

    /// <summary>Every category of either period with its rand in each, the biggest of this period first.</summary>
    public static List<DashboardCompareRow> CompareRows(IEnumerable<SpendLine> now, IEnumerable<SpendLine> before)
    {
        var rows = new Dictionary<string, (string Name, decimal Now, decimal Before)>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in SpendCalc.ByCategory(now))
            rows[g.Name] = (g.Name, g.Totals.Amount, 0);
        foreach (var g in SpendCalc.ByCategory(before))
        {
            rows.TryGetValue(g.Name, out var row);
            rows[g.Name] = (row.Name ?? g.Name, row.Now, g.Totals.Amount);
        }

        return rows.Values
            .Where(r => r.Now > 0 || r.Before > 0)
            .OrderByDescending(r => r.Now)
            .ThenByDescending(r => r.Before)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => new DashboardCompareRow(r.Name, r.Now, r.Before))
            .ToList();
    }
}

/// <summary>Everything the dashboard page shows for one run.</summary>
public sealed record DashboardResult(
    DashboardPeriods Periods,
    SpendTotals Total, SpendTotals TotalBefore,
    SpendTotals Fuel, SpendTotals FuelBefore,
    SpendTotals Expense, SpendTotals ExpenseBefore,
    FuelTotals Km, FuelTotals KmBefore,
    int ToCheck,
    List<SpendGroup> Categories,
    SpendMonths Months,
    List<DashboardVehicle> Vehicles,
    List<DashboardCompareRow> Compare)
{
    public DashboardChange TotalChange => new(Total.Amount, TotalBefore.Amount);

    public DashboardChange FuelChange => new(Fuel.Amount, FuelBefore.Amount);

    public DashboardChange ExpenseChange => new(Expense.Amount, ExpenseBefore.Amount);

    public DashboardChange KmPerLitreChange => new(Km.KmPerLitre, KmBefore.KmPerLitre);

    public DashboardChange RandPerKmChange => new(Km.RandPerKm, KmBefore.RandPerKm);

    /// <summary>True when neither period has a counted slip.</summary>
    public bool Empty => Total.Slips == 0 && TotalBefore.Slips == 0;
}

/// <summary>
/// The dashboard (Part 8b3): this period against the compared period. It only puts together what the other reports work out:
/// <see cref="SpendReports"/> (fuel slips and receipts, one run over all the dates the page needs, then split by day) and
/// <see cref="FuelReports"/> (km per litre and rand per km, one run per period). So the same counting rule applies everywhere:
/// slips being checked or approved count; removed, rejected and not-read slips never do.
/// </summary>
public sealed class DashboardReports(AppDbContext db, SpendReports spend, FuelReports fuel)
{
    /// <summary>Runs the dashboard for the company of the login (the tenant filter).</summary>
    public async Task<DashboardResult> RunAsync(DateOnly start, DateOnly end, int? vehicleId = null)
    {
        var p = DashboardCalc.Compare(start, end);
        var monthsStart = DashboardCalc.MonthsStart(end);
        var earliest = p.BeforeFrom < monthsStart ? p.BeforeFrom : monthsStart;

        // One run for every slip of the three windows (this period, the compared period, the month bars); the days split them.
        var all = await spend.RunAsync(SpendKind.All, earliest, end, vehicleId);
        var now = DashboardCalc.Between(all.Lines, p.From, p.To);
        var before = DashboardCalc.Between(all.Lines, p.BeforeFrom, p.BeforeTo);
        var months = SpendCalc.Months(DashboardCalc.Between(all.Lines, monthsStart, end), monthsStart, end);

        // The same context runs these one after the other.
        var km = (await fuel.RunAsync(p.From, p.To, vehicleId)).Total;
        var kmBefore = (await fuel.RunAsync(p.BeforeFrom, p.BeforeTo, vehicleId)).Total;

        // Slips waiting for a check right now, every date: the number Check slips shows on Company home.
        var toCheck = await db.Captures.CountAsync(c => c.Status == CaptureStatus.NeedsReview);

        return new DashboardResult(
            p,
            SpendCalc.Total(now), SpendCalc.Total(before),
            SpendCalc.Total(now.Where(l => l.Fuel)), SpendCalc.Total(before.Where(l => l.Fuel)),
            SpendCalc.Total(now.Where(l => !l.Fuel)), SpendCalc.Total(before.Where(l => !l.Fuel)),
            km, kmBefore,
            toCheck,
            SpendCalc.ByCategory(now),
            months,
            DashboardCalc.Vehicles(now),
            DashboardCalc.CompareRows(now, before));
    }
}
