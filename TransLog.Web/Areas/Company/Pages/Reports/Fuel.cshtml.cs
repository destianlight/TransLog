using System.Globalization;
using System.Text;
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
/// Fuel report (Part 8a), for every office role: km per litre, litres per 100 km and fuel cost per km for each vehicle or
/// each driver, from the fuel slips being checked or approved (removed and rejected slips never count). Tap a line to see
/// every fill behind it; Download CSV gives one line per fuel slip.
/// </summary>
public class FuelModel(AppDbContext db, FuelReports reports) : PageModel
{
    public DateOnly From { get; private set; }

    public DateOnly To { get; private set; }

    public int? VehicleId { get; private set; }

    /// <summary>True: one line per driver (each pair belongs to the driver who made the later fill); false: one line per vehicle.</summary>
    public bool ByDriver { get; private set; }

    public int? Detail { get; private set; }

    public FuelResult Result { get; private set; } = new(default, default, [], 0);

    public List<FuelGroup> Groups { get; private set; } = [];

    public FuelGroup? Selected { get; private set; }

    public List<SelectListItem> VehicleChoices { get; private set; } = [];

    /// <summary>The data for the charts, as json for the page script.</summary>
    public string ChartJson { get; private set; } = "{}";

    /// <summary>Owner, Admin and Capturer can open Check slips.</summary>
    public bool CanCheck => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Capturer);

    public async Task OnGetAsync(string? from, string? to, int? vehicleId, string? view, int? detail)
    {
        (From, To) = FuelFmt.Range(from, to);
        VehicleId = vehicleId;
        ByDriver = string.Equals(view, "driver", StringComparison.OrdinalIgnoreCase);
        Detail = detail;

        VehicleChoices = await db.Vehicles.AsNoTracking().OrderBy(v => v.RegistrationNo)
            .Select(v => new SelectListItem(v.IsActive ? v.RegistrationNo : v.RegistrationNo + " (off)", v.Id.ToString()))
            .ToListAsync();
        // A vehicle id of another company is not in the list: ignore it.
        if (vehicleId is int id && VehicleChoices.All(c => c.Value != id.ToString(CultureInfo.InvariantCulture)))
            VehicleId = null;

        Result = await reports.RunAsync(From, To, VehicleId);
        Groups = ByDriver ? Result.ByDriver() : Result.ByVehicle();
        Selected = detail is int d ? Groups.FirstOrDefault(g => g.Id == d) : null;
        ChartJson = BuildChart();
    }

    public async Task<IActionResult> OnGetCsvAsync(string? from, string? to, int? vehicleId)
    {
        var (start, end) = FuelFmt.Range(from, to);
        var exists = vehicleId is int id && await db.Vehicles.AnyAsync(v => v.Id == id);
        var result = await reports.RunAsync(start, end, exists ? vehicleId : null);
        // A byte order mark first, so Excel opens it as UTF-8.
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(FuelCsv.Build(result))).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"fuel-report-{FuelFmt.Day(start)}-to-{FuelFmt.Day(end)}.csv");
    }

    private static decimal? Round(decimal? v) => v is decimal d ? Math.Round(d, 2) : null;

    private string BuildChart()
    {
        var bars = Groups.Where(g => g.Totals.Pairs > 0)
            .Select(g => new { name = g.Name, kpl = Round(g.Totals.KmPerLitre), rpk = Round(g.Totals.RandPerKm) })
            .ToList();
        var detail = Selected is null ? null : new
        {
            name = Selected.Name,
            points = Selected.Rows.Where(r => r.Kind == FuelRowKind.Pair)
                .Select(r => new { label = FuelFmt.Day(r.Fill.Day), kpl = Round(r.KmPerLitre), odd = r.Odd })
                .ToList(),
        };
        return JsonSerializer.Serialize(new { by = ByDriver ? "driver" : "vehicle", bars, detail });
    }

    /// <summary>A link to this report with the current filters, optionally another view, a line to open, or the CSV handler.</summary>
    public string Link(string? view = null, int? detail = null, string? handler = null)
    {
        var q = new QueryBuilder();
        if (handler is not null)
            q.Add("handler", handler);
        q.Add("from", FuelFmt.Day(From));
        q.Add("to", FuelFmt.Day(To));
        if (VehicleId is int v)
            q.Add("vehicleId", v.ToString(CultureInfo.InvariantCulture));
        var name = view ?? (ByDriver ? "driver" : "vehicle");
        if (name == "driver" && handler is null)
            q.Add("view", "driver");
        if (detail is int d)
            q.Add("detail", d.ToString(CultureInfo.InvariantCulture));
        return "/company/reports/fuel" + q.ToQueryString();
    }
}
