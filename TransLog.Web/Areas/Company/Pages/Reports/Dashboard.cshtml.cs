using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Reporting;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Reports;

/// <summary>How one tile shows its change against the compared period.</summary>
public sealed record DashChange(ChangeKind Kind, string Text, string Arrow, string Tone, string Before)
{
    /// <summary>The Bootstrap colour of the change: green for a good move, red for a bad one, grey otherwise.</summary>
    public string ToneClass => Tone == "good" ? "text-success" : Tone == "bad" ? "text-danger" : "text-body-secondary";
}

/// <summary>One tile of the dashboard. <c>Change</c> is null for a tile that has no compared figure (slips waiting to be checked).</summary>
public sealed record DashTile(string Key, string Label, string Value, string Sub, string Link, DashChange? Change);

/// <summary>
/// Dashboard (Part 8b3), for every office role: this period (this month so far by default) against the compared period (the same
/// days of the month before, or the period of the same length right before), as tiles and Chart.js charts. It only shows what the
/// other reports work out, with the same counting rule: slips being checked or approved count; removed and rejected never do.
/// </summary>
public class DashboardModel(AppDbContext db, DashboardReports reports) : PageModel
{
    public const string Route = "/company/reports/dashboard";

    public DateOnly From { get; private set; }

    public DateOnly To { get; private set; }

    /// <summary>True when the typed dates were longer than two years and were cut.</summary>
    public bool Limited { get; private set; }

    public int? VehicleId { get; private set; }

    public DashboardResult Result { get; private set; } = null!;

    public List<DashTile> Tiles { get; private set; } = new();

    public List<SelectListItem> VehicleChoices { get; private set; } = new();

    public List<SpendRange> Ranges { get; private set; } = new();

    /// <summary>The data for the charts, as json for the page script.</summary>
    public string ChartJson { get; private set; } = "{}";

    /// <summary>Owner, Admin and Capturer can open Check slips.</summary>
    public bool CanCheck => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Capturer);

    public async Task OnGetAsync(string? from, string? to, int? vehicleId)
    {
        var today = DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow));
        var range = DashboardCalc.Range(from, to, today);
        From = range.From;
        To = range.To;
        Limited = range.Limited;
        Ranges = DashboardCalc.Ranges(today);

        VehicleChoices = await db.Vehicles.AsNoTracking().OrderBy(v => v.RegistrationNo)
            .Select(v => new SelectListItem(v.IsActive ? v.RegistrationNo : v.RegistrationNo + " (off)", v.Id.ToString()))
            .ToListAsync();
        // A vehicle id of another company is not in the list: ignore it.
        VehicleId = vehicleId is int id && VehicleChoices.Any(c => c.Value == id.ToString(CultureInfo.InvariantCulture)) ? id : null;

        Result = await reports.RunAsync(From, To, VehicleId);
        Tiles = BuildTiles();
        ChartJson = BuildChart();
    }

    private static DashChange Show(DashboardChange change, bool goodWhenUp, string before) =>
        new(change.Kind, DashboardFmt.Percent(change), DashboardFmt.Arrow(change.Kind), change.Tone(goodWhenUp), before);

    private List<DashTile> BuildTiles()
    {
        var r = Result;
        var tiles = new List<DashTile>
        {
            new("total", "Total spend", FuelFmt.Rand(r.Total.Amount), DashboardFmt.Slips(r.Total.Slips),
                ReportLink("/company/reports/expenses"),
                Show(r.TotalChange, false, "Before: " + FuelFmt.Rand(r.TotalBefore.Amount))),
            new("fuel", "Fuel", FuelFmt.Rand(r.Fuel.Amount),
                SpendCalc.Percent(r.Fuel.Amount, r.Total.Amount) + " of the total",
                ReportLink("/company/reports/fuel-spending"),
                Show(r.FuelChange, false, "Before: " + FuelFmt.Rand(r.FuelBefore.Amount))),
            new("expenses", "Expenses", FuelFmt.Rand(r.Expense.Amount),
                SpendCalc.Percent(r.Expense.Amount, r.Total.Amount) + " of the total",
                ReportLink("/company/reports/expenses", "withFuel", "0"),
                Show(r.ExpenseChange, false, "Before: " + FuelFmt.Rand(r.ExpenseBefore.Amount))),
            new("kpl", "Km per litre", FuelFmt.Num(r.Km.KmPerLitre, "0.00"),
                r.Km.Pairs == 1 ? "1 fill counted" : r.Km.Pairs + " fills counted",
                ReportLink("/company/reports/fuel"),
                Show(r.KmPerLitreChange, true, "Before: " + FuelFmt.Num(r.KmBefore.KmPerLitre, "0.00"))),
            new("rpk", "Fuel rand per km", FuelFmt.Rand(r.Km.RandPerKm), "Diesel and Petrol only",
                ReportLink("/company/reports/fuel"),
                Show(r.RandPerKmChange, false, "Before: " + FuelFmt.Rand(r.KmBefore.RandPerKm))),
            new("tocheck", "Slips still to check", r.ToCheck.ToString(CultureInfo.InvariantCulture),
                r.ToCheck == 0 ? "None waiting now" : "Waiting now, all dates",
                CanCheck ? "/company/captures?handler=Next" : "/company/captures",
                null),
        };
        return tiles;
    }

    private string BuildChart()
    {
        var r = Result;
        var p = r.Periods;
        var chart = new
        {
            kind = "dashboard",
            categories = r.Categories
                .Where(g => g.Totals.Amount > 0)
                .Select(g => new { name = g.Name, amount = Math.Round(g.Totals.Amount, 2) })
                .ToList(),
            months = new
            {
                labels = r.Months.Labels,
                series = r.Months.Series
                    .Where(s => s.Values.Any(v => v > 0))
                    .Select(s => new { name = s.Name, values = s.Values })
                    .ToList(),
            },
            vehicles = r.Vehicles
                .Select(v => new { name = v.Name, fuel = Math.Round(v.Fuel, 2), expenses = Math.Round(v.Expenses, 2) })
                .ToList(),
            compare = new
            {
                nowLabel = FuelFmt.Day(p.From) + " to " + FuelFmt.Day(p.To),
                beforeLabel = FuelFmt.Day(p.BeforeFrom) + " to " + FuelFmt.Day(p.BeforeTo),
                rows = r.Compare
                    .Select(c => new { name = c.Name, now = Math.Round(c.Now, 2), before = Math.Round(c.Before, 2) })
                    .ToList(),
            },
        };
        return JsonSerializer.Serialize(chart);
    }

    /// <summary>A link to this dashboard for other dates (the date shortcuts), keeping the vehicle.</summary>
    public string Link(DateOnly start, DateOnly end)
    {
        var q = new QueryBuilder();
        q.Add("from", FuelFmt.Day(start));
        q.Add("to", FuelFmt.Day(end));
        if (VehicleId is int v)
            q.Add("vehicleId", v.ToString(CultureInfo.InvariantCulture));
        return Route + q.ToQueryString();
    }

    /// <summary>A link to another report with the dates of this period and the vehicle (and one more setting if given).</summary>
    public string ReportLink(string route, string? key = null, string? value = null)
    {
        var q = new QueryBuilder();
        q.Add("from", FuelFmt.Day(From));
        q.Add("to", FuelFmt.Day(To));
        if (VehicleId is int v)
            q.Add("vehicleId", v.ToString(CultureInfo.InvariantCulture));
        if (key is not null && value is not null)
            q.Add(key, value);
        return route + q.ToQueryString();
    }
}
