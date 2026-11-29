using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Reporting;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Reports;

/// <summary>
/// What the Fuel spending and Expenses pages share (Part 8b), for every office role: the dates (with shortcuts), the vehicle
/// filter, the views By category / By vehicle / By driver, a month chart, a category chart, the slips behind a line and the CSV.
/// The two pages only say which kind of slip they show.
/// </summary>
public abstract class SpendPageModel(AppDbContext db, SpendReports reports, SpendKind kind) : PageModel
{
    public const string ByCategoryView = "category";
    public const string ByVehicleView = "vehicle";
    public const string ByDriverView = "driver";

    public SpendKind Kind { get; protected set; } = kind;

    /// <summary>True on the Expenses page, which can include the fuel slips ("Include fuel", on by default).</summary>
    public virtual bool CanToggleFuel => false;

    /// <summary>The address of the page, without a query.</summary>
    public abstract string Route { get; }

    public abstract string Title { get; }

    public DateOnly From { get; private set; }

    public DateOnly To { get; private set; }

    public int? VehicleId { get; private set; }

    /// <summary>"category", "vehicle" or "driver".</summary>
    public string View { get; private set; } = ByCategoryView;

    public SpendResult Result { get; private set; } = new(SpendKind.Fuel, default, default, new List<SpendLine>());

    public List<SpendGroup> Groups { get; private set; } = new();

    public SpendGroup? Selected { get; private set; }

    public List<SelectListItem> VehicleChoices { get; private set; } = new();

    public List<SpendRange> Ranges { get; private set; } = new();

    /// <summary>The data for the charts, as json for the page script.</summary>
    public string ChartJson { get; private set; } = "{}";

    /// <summary>Owner, Admin and Capturer can open Check slips.</summary>
    public bool CanCheck => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Capturer);

    public bool IsFuel => Kind == SpendKind.Fuel;

    /// <summary>Fuel slips and receipts together.</summary>
    public bool IsAll => Kind == SpendKind.All;

    public static string NormalView(string? view) =>
        string.Equals(view, ByVehicleView, StringComparison.OrdinalIgnoreCase) ? ByVehicleView
        : string.Equals(view, ByDriverView, StringComparison.OrdinalIgnoreCase) ? ByDriverView
        : ByCategoryView;

    protected async Task LoadAsync(string? from, string? to, int? vehicleId, string? view, string? detail)
    {
        (From, To) = FuelFmt.Range(from, to);
        View = NormalView(view);
        Ranges = SpendCalc.Ranges(DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow)));

        VehicleChoices = await db.Vehicles.AsNoTracking().OrderBy(v => v.RegistrationNo)
            .Select(v => new SelectListItem(v.IsActive ? v.RegistrationNo : v.RegistrationNo + " (off)", v.Id.ToString()))
            .ToListAsync();
        // A vehicle id of another company is not in the list: ignore it.
        VehicleId = vehicleId is int id && VehicleChoices.Any(c => c.Value == id.ToString(CultureInfo.InvariantCulture)) ? id : null;

        Result = await reports.RunAsync(Kind, From, To, VehicleId);
        Groups = View == ByVehicleView ? Result.ByVehicle() : View == ByDriverView ? Result.ByDriver() : Result.ByCategory();
        Selected = detail is null ? null : Groups.FirstOrDefault(g => string.Equals(g.Key, detail, StringComparison.OrdinalIgnoreCase));
        ChartJson = BuildChart();
    }

    protected async Task<IActionResult> CsvResultAsync(string? from, string? to, int? vehicleId)
    {
        var (start, end) = FuelFmt.Range(from, to);
        var exists = vehicleId is int id && await db.Vehicles.AnyAsync(v => v.Id == id);
        var result = await reports.RunAsync(Kind, start, end, exists ? vehicleId : null);
        var name = IsFuel ? "fuel-spending" : "expenses";
        return File(FuelCsv.Bytes(SpendCsv.Build(result)), "text/csv; charset=utf-8", $"{name}-{FuelFmt.Day(start)}-to-{FuelFmt.Day(end)}.csv");
    }

    private string BuildChart()
    {
        var months = Result.Months();
        var chart = new
        {
            kind = IsFuel ? "fuel" : IsAll ? "all" : "expense",
            categories = Result.ByCategory()
                .Where(g => g.Totals.Amount > 0)
                .Select(g => new { name = g.Name, amount = Math.Round(g.Totals.Amount, 2) })
                .ToList(),
            months = new
            {
                labels = months.Labels,
                series = months.Series
                    .Where(s => s.Values.Any(v => v > 0))
                    .Select(s => new { name = s.Name, values = s.Values })
                    .ToList(),
            },
        };
        return JsonSerializer.Serialize(chart);
    }

    /// <summary>The name of a line's vehicle for the tables.</summary>
    public static string VehicleName(SpendLine l) => l.Vehicle.Length == 0 ? SpendCalc.NoVehicle : l.Vehicle;

    /// <summary>A link to this report with the current filters, optionally another view, dates, a line to open, or the CSV handler.</summary>
    public string Link(string? view = null, string? detail = null, string? handler = null, DateOnly? start = null, DateOnly? end = null, bool? withFuel = null)
    {
        var q = new QueryBuilder();
        if (handler is not null)
            q.Add("handler", handler);
        q.Add("from", FuelFmt.Day(start ?? From));
        q.Add("to", FuelFmt.Day(end ?? To));
        if (VehicleId is int v)
            q.Add("vehicleId", v.ToString(CultureInfo.InvariantCulture));
        // Expenses without fuel is the only state that needs saying; with fuel is the default.
        if (CanToggleFuel && !(withFuel ?? IsAll))
            q.Add("withFuel", "0");
        var name = view ?? View;
        if (name != ByCategoryView && handler is null)
            q.Add("view", name);
        if (detail is not null)
            q.Add("detail", detail);
        return Route + q.ToQueryString();
    }
}
