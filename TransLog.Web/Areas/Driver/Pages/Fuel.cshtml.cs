using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Reporting;
using TransLog.Web.Security;

// The folder is Areas/Driver, but the namespace is DriverArea so it does not clash with the Driver class.
namespace TransLog.Web.Areas.DriverArea.Pages;

/// <summary>
/// My fuel (Part 8a): the driver's own km per litre and fuel cost per km. Every slip he sent counts except removed and
/// rejected ones (the same rule as the office report); slips still being checked are marked. The km of a fill are counted
/// from the truck's previous fuel slip, which may be another driver's: only its odometer number is used.
/// </summary>
public class FuelModel(AppDbContext db, FuelReports reports) : PageModel
{
    public DateOnly From { get; private set; }

    public DateOnly To { get; private set; }

    public FuelResult Result { get; private set; } = new(default, default, [], 0);

    public bool HasDriver { get; private set; }

    public string ChartJson { get; private set; } = "{}";

    public async Task OnGetAsync(string? from, string? to)
    {
        (From, To) = FuelFmt.Range(from, to);
        var userId = User.GetUserId();
        // The tenant filter keeps this inside the driver's own company.
        var driverId = await db.Drivers.AsNoTracking().Where(d => d.UserId == userId).Select(d => (int?)d.Id).FirstOrDefaultAsync();
        HasDriver = driverId is not null;

        Result = await reports.RunAsync(From, To, driverId: driverId, userId: userId);

        var points = Result.Rows.Where(r => r.Kind == FuelRowKind.Pair)
            .Select(r => new { label = FuelFmt.Day(r.Fill.Day), kpl = r.KmPerLitre is decimal k ? Math.Round(k, 2) : (decimal?)null, odd = r.Odd })
            .ToList();
        ChartJson = JsonSerializer.Serialize(new { by = "driver", bars = Array.Empty<object>(), detail = new { name = "My fills", points } });
    }
}
