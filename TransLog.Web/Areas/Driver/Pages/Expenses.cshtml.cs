using System.Text.Json;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Reporting;
using TransLog.Web.Security;

// The folder is Areas/Driver, but the namespace is DriverArea so it does not clash with the Driver class.
namespace TransLog.Web.Areas.DriverArea.Pages;

/// <summary>
/// My expenses (Part 8b2): the driver's own spending, from the expense receipts and (unless switched off) the fuel slips he sent.
/// The same counting rule as the office reports: slips being checked or approved count (checked ones are marked); removed and
/// rejected slips never do. A driver sees only his own slips.
/// </summary>
public class ExpensesModel(AppDbContext db, SpendReports reports) : PageModel
{
    public DateOnly From { get; private set; }

    public DateOnly To { get; private set; }

    public bool WithFuel { get; private set; } = true;

    public bool HasDriver { get; private set; }

    public SpendResult Result { get; private set; } = new(SpendKind.All, default, default, new List<SpendLine>());

    public List<SpendGroup> Groups { get; private set; } = new();

    public List<SpendRange> Ranges { get; private set; } = new();

    public string ChartJson { get; private set; } = "{}";

    public async Task OnGetAsync(string? from, string? to, string? withFuel)
    {
        (From, To) = FuelFmt.Range(from, to);
        WithFuel = !(withFuel is "0" || string.Equals(withFuel, "false", StringComparison.OrdinalIgnoreCase));
        Ranges = SpendCalc.Ranges(DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow)));

        var userId = User.GetUserId();
        // The tenant filter keeps this inside the driver's own company.
        var driverId = await db.Drivers.AsNoTracking().Where(d => d.UserId == userId).Select(d => (int?)d.Id).FirstOrDefaultAsync();
        HasDriver = driverId is not null;

        Result = await reports.RunAsync(WithFuel ? SpendKind.All : SpendKind.Expense, From, To, driverId: driverId, userId: userId);
        Groups = Result.ByCategory();

        var chart = new
        {
            kind = "driver",
            categories = Groups.Where(g => g.Totals.Amount > 0).Select(g => new { name = g.Name, amount = Math.Round(g.Totals.Amount, 2) }).ToList(),
            months = new { labels = new List<string>(), series = new List<object>() },
        };
        ChartJson = JsonSerializer.Serialize(chart);
    }

    /// <summary>A link to this page with the current dates and the fuel switch.</summary>
    public string Link(DateOnly? start = null, DateOnly? end = null, bool? withFuel = null)
    {
        var url = "/driver/expenses?from=" + FuelFmt.Day(start ?? From) + "&to=" + FuelFmt.Day(end ?? To);
        return (withFuel ?? WithFuel) ? url : url + "&withFuel=0";
    }
}
