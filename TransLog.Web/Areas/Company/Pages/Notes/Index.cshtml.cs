using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Notes;

/// <summary>
/// Part 9a: the company's notes for every office role. New (unviewed) notes first, then newest first; 25 per page.
/// Chips All / New / Removed (Part 9b: AI remarks; Part 9e: Steps missing); filters category, vehicle, driver and slip. A live message shows "New notes · Show".
/// </summary>
public class IndexModel(NoteService notes, NoteSetup setup) : PageModel
{
    public const int PageSize = 25;

    public List<NoteRow> Rows { get; private set; } = new();

    public string Show { get; private set; } = "all";

    public int? CategoryId { get; private set; }

    public int? VehicleId { get; private set; }

    public int? DriverId { get; private set; }

    public int? SlipId { get; private set; }

    public int PageNo { get; private set; } = 1;

    public bool HasNext { get; private set; }

    public int Unviewed { get; private set; }

    /// <summary>Part 9b: notes (not removed) with a photo the AI did not confirm or was unsure about.</summary>
    public int Remarks { get; private set; }

    /// <summary>Part 9e: driver notes (not removed) sent without some of their category's required steps.</summary>
    public int Missing { get; private set; }

    private static readonly System.Linq.Expressions.Expression<Func<Note, bool>> Remarked = n =>
        n.RemovedAt == null && n.Attachments.Any(a => (a.AiResult == NoteCheckResult.NotConfirmed || a.AiResult == NoteCheckResult.Unsure)
            // Part 9b2: a No from the driver, or a Confirmed retake, settles the remark (NoteCheckRules.CountsAsRemark).
            && a.DriverAnswer != NoteDriverAnswer.No
            && !n.Attachments.Any(r => r.RetakeOfId == a.Id && r.AiResult == NoteCheckResult.Confirmed));

    public List<SelectListItem> CategoryChoices { get; private set; } = new();

    public List<SelectListItem> VehicleChoices { get; private set; } = new();

    public List<SelectListItem> DriverChoices { get; private set; } = new();

    public bool CanAdd => NoteService.OfficeMayChange(User);

    public bool CanSetUp => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin);

    public bool Filtered => Show != "all" || CategoryId is not null || VehicleId is not null || DriverId is not null || SlipId is not null;

    public async Task OnGetAsync(string? show, int? category, int? vehicleId, int? driverId, int? slip, int p = 1)
    {
        Show = show is "new" or "removed" or "ai" or "missing" ? show : "all";
        CategoryId = category is > 0 ? category : null;
        VehicleId = vehicleId is > 0 ? vehicleId : null;
        DriverId = driverId is > 0 ? driverId : null;
        SlipId = slip is > 0 ? slip : null;
        PageNo = Math.Clamp(p, 1, 10_000);

        var query = notes.Visible(User);
        query = Show switch
        {
            "new" => query.Where(n => n.RemovedAt == null && n.ViewedAt == null),
            "removed" => query.Where(n => n.RemovedAt != null),
            "ai" => query.Where(Remarked),
            "missing" => query.Where(n => n.RemovedAt == null && n.MissingCount > 0),
            _ => query.Where(n => n.RemovedAt == null),
        };
        if (CategoryId is int c)
            query = query.Where(n => n.CategoryId == c);
        if (VehicleId is int v)
            query = query.Where(n => n.VehicleId == v);
        if (DriverId is int d)
            query = query.Where(n => n.DriverId == d);
        if (SlipId is int s)
            query = query.Where(n => n.CaptureId == s);

        Rows = await notes.RowsAsync(query
            .OrderBy(n => n.ViewedAt == null ? 0 : 1).ThenByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Skip((PageNo - 1) * PageSize)
            .Take(PageSize + 1));
        HasNext = Rows.Count > PageSize;
        if (HasNext)
            Rows.RemoveAt(Rows.Count - 1);

        Unviewed = await notes.UnviewedAsync();
        Remarks = await notes.Visible(User).Where(Remarked).CountAsync();
        Missing = await notes.Visible(User).CountAsync(n => n.RemovedAt == null && n.MissingCount > 0);
        if (User.GetCompanyId() is int companyId)
            await setup.EnsureDefaultsAsync(companyId);
        CategoryChoices = (await setup.CategoriesAsync(activeOnly: false))
            .Select(x => new SelectListItem(x.IsActive ? x.Name : x.Name + " (off)", x.Id.ToString(CultureInfo.InvariantCulture), x.Id == CategoryId))
            .ToList();
        VehicleChoices = await notes.VehicleChoicesAsync(VehicleId);
        DriverChoices = await notes.DriverChoicesAsync(DriverId);
    }

    /// <summary>The filters as query values, with one changed.</summary>
    public Dictionary<string, string> With(string? show = null, int? page = null)
    {
        var values = new Dictionary<string, string>();
        var sh = show ?? Show;
        if (sh != "all")
            values["show"] = sh;
        if (CategoryId is int c)
            values["category"] = c.ToString(CultureInfo.InvariantCulture);
        if (VehicleId is int v)
            values["vehicleId"] = v.ToString(CultureInfo.InvariantCulture);
        if (DriverId is int d)
            values["driverId"] = d.ToString(CultureInfo.InvariantCulture);
        if (SlipId is int s)
            values["slip"] = s.ToString(CultureInfo.InvariantCulture);
        var pg = page ?? (show is null ? PageNo : 1);
        if (pg > 1)
            values["p"] = pg.ToString(CultureInfo.InvariantCulture);
        return values;
    }
}
