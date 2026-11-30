using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;

namespace TransLog.Web.Areas.SysAdmin.Pages;

/// <summary>Part 9g fix 1: the last 100 address lookups, for SysAdmins: what was asked, who answered, how long it took.</summary>
public class AddressLogModel(AppDbContext db) : PageModel
{
    public const int Shown = 100;

    public record Line(DateTime At, string Kind, int RowId, string Company, decimal Latitude, decimal Longitude, AddressOutcome Outcome,
        string Address, string Trail, int Ms, int Attempt);

    public List<Line> Lines { get; private set; } = [];

    /// <summary>How the shown lookups ended, as (outcome, count), most first.</summary>
    public List<(AddressOutcome Outcome, int Count)> Counts { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var raw = await db.AddressLogs.AsNoTracking().OrderByDescending(l => l.Id).Take(Shown).ToListAsync();
        var ids = raw.Select(l => l.CompanyId).Distinct().ToList();
        var names = await db.Companies.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name);
        Lines = raw.Select(l => new Line(l.At, KindText(l.Kind), l.RowId, names.TryGetValue(l.CompanyId, out var n) ? n : "?",
            l.Latitude, l.Longitude, l.Outcome, l.Address, l.Trail, l.Ms, l.Attempt)).ToList();
        Counts = raw.GroupBy(l => l.Outcome).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
    }

    public static string KindText(AddressKind kind) => kind switch
    {
        AddressKind.SlipPhoto => "Slip",
        AddressKind.Note => "Note",
        _ => "Note step of note",
    };

    public static string OutcomeText(AddressOutcome o) => o switch
    {
        AddressOutcome.SavedReused => "Saved address reused",
        AddressOutcome.Geo => "TransLog Geo",
        AddressOutcome.Nominatim => "Nominatim",
        AddressOutcome.Geoapify => "Geoapify",
        AddressOutcome.NothingHere => "No address there",
        _ => "Failed (tried again later)",
    };

    public static string OutcomeBadge(AddressOutcome o) => o switch
    {
        AddressOutcome.SavedReused => "text-bg-secondary",
        AddressOutcome.Geo => "text-bg-success",
        AddressOutcome.Nominatim or AddressOutcome.Geoapify => "text-bg-primary",
        AddressOutcome.NothingHere => "text-bg-warning",
        _ => "text-bg-danger",
    };

    public static string Point(decimal lat, decimal lon) =>
        lat.ToString("0.000000", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.000000", CultureInfo.InvariantCulture);
}
