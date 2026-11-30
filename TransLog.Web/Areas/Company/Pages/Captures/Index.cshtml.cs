using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Captures;

/// <summary>
/// The company's captures (Part 4b), for every office role including Viewers. Newest first, 25 per page; filters for
/// dates, driver, vehicle and All / Busy / Done. Part 5b: the dates are slip dates (the photo date until a slip is read),
/// and rows are fetched again one by one when a live message arrives.
/// The tenant filter keeps it to this company.
/// </summary>
public class IndexModel(AppDbContext db, CaptureActions actions, CaptureReview review) : PageModel
{
    public const int PageSize = 25;

    public record Row(int CaptureId, int? ImageId, DateTime CapturedAt, string? Driver, string? Vehicle, CaptureStatus Status,
        ImageSource? Source, bool HasLocation, string By)
    {
        // Part 5a2b2: what the AI read.
        public string? TypeName { get; init; }

        /// <summary>Part 9g: the photo's address ("" or null = none yet).</summary>
        public string? Address { get; init; }

        public DateOnly? EventDate { get; init; }

        /// <summary>Why it needs a look ("Type not sure", "Could not be read: …"); only shown while being checked.</summary>
        public string? Note { get; init; }

        /// <summary>The values read, as (label, value), only those with a value, in the type's field order.</summary>
        public List<(string Label, string Value)> Values { get; init; } = [];

        /// <summary>Part 5b: the AI is reading it right now.</summary>
        public bool Reading { get; init; }

        // Part 5b2: removed slips.
        public DateTime? RemovedAt { get; init; }

        public string? RemovedBy { get; init; }

        /// <summary>Part 7a: replaced by the driver's retake (that slip's id), and a retake of (that slip's id).</summary>
        public int? ReplacedBy { get; init; }

        public int? RetakeOf { get; init; }

        /// <summary>Show Remove / Restore (Owner, Admin, Capturer) and the filters to come back to. On the row itself,
        /// because a partial returned by a handler does not get the page's ViewData.</summary>
        public bool CanRemove { get; init; }

        public string Back { get; init; } = "";

        /// <summary>Part 5c1: what the checks found (checks first, then notes).</summary>
        public List<FlagView> Flags { get; init; } = [];

        /// <summary>Part 5c1: not read because the same photo was sent before; Read anyway (Owner, Admin, Capturer).</summary>
        public bool CanReadAnyway { get; init; }

        /// <summary>Part 6a: why it was rejected (the driver sees the same words).</summary>
        public string? RejectText { get; init; }
    }

    /// <summary>Part 5b2: Owner, Admin and Capturer may remove and restore slips (not Viewers).</summary>
    public bool CanRemove => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Capturer);

    /// <summary>Part 5b2: the current filters as a query string ("?show=busy&amp;p=2"), to come back to after Remove or Restore.</summary>
    public string Back { get; private set; } = "";

    public List<Row> Rows { get; private set; } = [];

    public List<SelectListItem> DriverChoices { get; private set; } = [];

    public List<SelectListItem> VehicleChoices { get; private set; } = [];

    public CaptureShow Show { get; private set; }

    public DateOnly? From { get; private set; }

    public DateOnly? To { get; private set; }

    public int? DriverId { get; private set; }

    public int? VehicleId { get; private set; }

    /// <summary>6b fix 2: a type key, or <see cref="NoType"/> for slips read without a type ("Type not sure").</summary>
    public string? TypeKey { get; private set; }

    public const string NoType = "none";

    public List<SelectListItem> TypeChoices { get; private set; } = [];

    /// <summary>Part 5c1: show only this slip (the "#12" links of the checks); every status, removed too.</summary>
    public int? SlipId { get; private set; }

    public int PageNo { get; private set; } = 1;

    public bool HasNext { get; private set; }

    /// <summary>Part 6a: slips being checked ("To check: N · Start").</summary>
    public int ToCheck { get; private set; }

    /// <summary>6b fix 2: the list opens on Busy (slips still waiting, being read or being checked).</summary>
    public const CaptureShow DefaultShow = CaptureShow.Busy;

    public bool Filtered => Show != DefaultShow || From is not null || To is not null || DriverId is not null || VehicleId is not null || SlipId is not null || TypeKey is not null;

    public async Task OnGetAsync(string? show, string? from, string? to, int? driverId, int? vehicleId, int p = 1, int? slip = null, string? type = null)
    {
        ReadFilters(show, from, to, driverId, vehicleId, p, slip, type);
        var query = ApplyFilters(db.Captures.AsNoTracking());

        // Newest photo first, so an old slip sent today is still on top.
        Rows = await RowsAsync(query
            .OrderByDescending(c => c.CapturedAt).ThenByDescending(c => c.Id)
            .Skip((PageNo - 1) * PageSize)
            .Take(PageSize + 1));

        HasNext = Rows.Count > PageSize;
        if (HasNext)
            Rows.RemoveAt(Rows.Count - 1);

        await LoadChoicesAsync();
        ToCheck = await review.ToCheckAsync();
    }

    /// <summary>Part 6a: "Start" opens the oldest slip being checked; none left → the list.</summary>
    public async Task<IActionResult> OnGetNextAsync()
    {
        var first = await review.Queue().Select(c => (int?)c.Id).FirstOrDefaultAsync();
        if (first is int id)
            return LocalRedirect("/company/captures/" + id.ToString(CultureInfo.InvariantCulture));
        TempData["Message"] = "There are no slips to check.";
        return LocalRedirect("/company/captures");
    }

    private void ReadFilters(string? show, string? from, string? to, int? driverId, int? vehicleId, int p, int? slip = null, string? type = null)
    {
        SlipId = slip is > 0 ? slip : null;
        Show = string.IsNullOrEmpty(show) ? DefaultShow : CaptureProgress.ParseShow(show);
        TypeKey = string.IsNullOrWhiteSpace(type) || type.Length > 40 ? null : type.Trim().ToLowerInvariant();
        From = AppCulture.ParseDay(from);
        To = AppCulture.ParseDay(to);
        DriverId = driverId is > 0 ? driverId : null;
        VehicleId = vehicleId is > 0 ? vehicleId : null;
        PageNo = Math.Clamp(p, 1, 10_000);
        var values = With(page: PageNo);
        Back = values.Count == 0 ? "" : "?" + string.Join("&", values.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
    }

    private IQueryable<Capture> ApplyFilters(IQueryable<Capture> captures)
    {
        if (SlipId is int only)
            return captures.Where(c => c.Id == only);
        var query = CaptureProgress.Filter(captures, Show);
        // Part 5b: From and To are slip dates (photo date while a slip has none yet).
        if (From is DateOnly f)
            query = CaptureProgress.FromDay(query, f);
        if (To is DateOnly t)
            query = CaptureProgress.ToDay(query, t);
        if (DriverId is int d)
            query = query.Where(c => c.DriverId == d);
        if (VehicleId is int v)
            query = query.Where(c => c.VehicleId == v);
        // 6b fix 2: by type key (a company's own version of a type has the same key), or read without a type.
        if (TypeKey == NoType)
            query = query.Where(c => c.CaptureTypeId == null && c.AiReadAt != null);
        else if (TypeKey is string key)
            query = query.Where(c => c.CaptureType != null && c.CaptureType.Key == key);
        return query;
    }

    private async Task LoadChoicesAsync()
    {
        DriverChoices = (await db.Drivers.AsNoTracking()
                .OrderByDescending(x => x.IsActive).ThenBy(x => x.FirstName).ThenBy(x => x.Surname)
                .Select(x => new { x.Id, Name = x.FirstName + " " + x.Surname, x.IsActive })
                .ToListAsync())
            .Select(x => new SelectListItem(x.IsActive ? x.Name : x.Name + " (off)", x.Id.ToString(CultureInfo.InvariantCulture), x.Id == DriverId))
            .ToList();
        VehicleChoices = (await db.Vehicles.AsNoTracking()
                .OrderByDescending(x => x.IsActive).ThenBy(x => x.RegistrationNo)
                .Select(x => new { x.Id, x.RegistrationNo, x.IsActive })
                .ToListAsync())
            .Select(x => new SelectListItem(x.IsActive ? x.RegistrationNo : x.RegistrationNo + " (off)", x.Id.ToString(CultureInfo.InvariantCulture), x.Id == VehicleId))
            .ToList();
        if (User.GetCompanyId() is int companyId)
        {
            TypeChoices = (await TransLog.Web.Ai.PromptSet.ForCompanyAsync(db, companyId)).Types
                .Select(t => new SelectListItem(t.Name, t.Key, t.Key == TypeKey))
                .ToList();
            TypeChoices.Add(new SelectListItem("Type not sure", NoType, TypeKey == NoType));
        }
    }

    /// <summary>
    /// Part 5b: one row again, for the live update (page-capture-live.js). Other companies' slips are not found.
    /// The page's filters come along (for Back); with <paramref name="match"/> (5b2, a new slip to put on top) the row is
    /// only found when it fits those filters.
    /// </summary>
    public async Task<IActionResult> OnGetRowAsync(int id, bool match, string? show, string? from, string? to, int? driverId, int? vehicleId, int p = 1, int? slip = null, string? type = null)
    {
        ReadFilters(show, from, to, driverId, vehicleId, p, slip, type);
        var query = match ? ApplyFilters(db.Captures.AsNoTracking()) : db.Captures.AsNoTracking();
        var rows = await RowsAsync(query.Where(c => c.Id == id));
        return rows.Count == 0 ? NotFound() : Partial(RowView, rows[0]);
    }

    /// <summary>Part 5b2: soft delete (a wrong photo, a duplicate). Also for approved or rejected slips.</summary>
    public async Task<IActionResult> OnPostRemoveAsync(int id, string? back)
    {
        if (!CanRemove || await db.Captures.FirstOrDefaultAsync(c => c.Id == id) is not { } capture)
            return NotFound();
        await actions.RemoveAsync(capture, User.GetUserId()!.Value, byDriver: false);
        return Ajax ? new JsonResult(new { ok = true }) : BackTo(back);
    }

    public async Task<IActionResult> OnPostRestoreAsync(int id, string? back)
    {
        if (!CanRemove || await db.Captures.FirstOrDefaultAsync(c => c.Id == id) is not { } capture)
            return NotFound();
        await actions.RestoreAsync(capture);
        return Ajax ? new JsonResult(new { ok = true }) : BackTo(back);
    }

    /// <summary>Part 5c1: read a slip that was skipped because the same photo was sent before.</summary>
    public async Task<IActionResult> OnPostReadAsync(int id, string? back)
    {
        if (!CanRemove || await db.Captures.FirstOrDefaultAsync(c => c.Id == id) is not { } capture)
            return NotFound();
        await actions.ReadAnywayAsync(capture);
        return BackTo(back);
    }

    /// <summary>Part 6a: sent by site.js (data-ajax): answer {"ok": true} instead of a redirect; the row leaves the page.</summary>
    private bool Ajax => Request.Headers["X-Requested-With"] == "fetch";

    private IActionResult BackTo(string? back) =>
        LocalRedirect("/company/captures" + (back is { Length: > 1 } b && b[0] == '?' && !b.Contains('\\') ? b : ""));

    public const string RowView = "/Areas/Company/Pages/Captures/_CaptureRow.cshtml";

    /// <summary>Rows for an ordered and paged query (the tenant filter keeps it to this company).</summary>
    private async Task<List<Row>> RowsAsync(IQueryable<Capture> query)
    {
        var now = DateTime.UtcNow;
        var rows = await query
            .Select(c => new
            {
                c.Id,
                ImageId = c.Images.OrderBy(i => i.SortOrder).Select(i => (int?)i.Id).FirstOrDefault(),
                c.CapturedAt,
                Driver = c.Driver != null ? c.Driver.FirstName + " " + c.Driver.Surname : null,
                Vehicle = c.Vehicle != null ? c.Vehicle.RegistrationNo : null,
                c.Status,
                Source = c.Images.OrderBy(i => i.SortOrder).Select(i => (ImageSource?)i.Source).FirstOrDefault(),
                HasLocation = c.Images.Any(i => i.Latitude != null),
                Address = c.Images.OrderBy(i => i.SortOrder).Select(i => i.Address).FirstOrDefault(), // Part 9g
                c.CapturedByUserId,
                TypeName = c.CaptureType != null ? (c.Category != null ? c.CaptureType.Name + " · " + c.Category : c.CaptureType.Name) : null, // Part 7a: "Fuel slip · Diesel"
                FieldsJson = c.CaptureType != null ? c.CaptureType.FieldsJson : null,
                c.EventDate,
                c.ErrorMessage,
                c.DataJson,
                Reading = c.Status == CaptureStatus.Processing && c.AiLockedUntil != null && c.AiLockedUntil > now,
                c.RemovedAt,
                c.RemovedByUserId,
                c.ReplacedByCaptureId,
                c.RetakeOfCaptureId,
                NotRead = c.Status == CaptureStatus.NeedsReview && c.AiReadAt == null && c.ErrorMessage == CaptureChecks.NotReadNote,
                c.RejectReason,
                c.ReviewNote,
            })
            .ToListAsync();

        // Part 5c1: the checks' results; "#12" links to that one slip on this list.
        var captureIds = rows.Select(r => r.Id).ToList();
        var flags = (await db.CaptureFlags.AsNoTracking()
                .Where(f => captureIds.Contains(f.CaptureId))
                .OrderBy(f => f.Level).ThenBy(f => f.Id)
                .Select(f => new { f.CaptureId, f.Level, f.Message, f.OtherCaptureId })
                .ToListAsync())
            .ToLookup(f => f.CaptureId, f => new FlagView(f.Level, f.Message, f.OtherCaptureId,
                f.OtherCaptureId is int o ? "/company/captures?slip=" + o.ToString(CultureInfo.InvariantCulture) : null));

        // Users have no tenant filter, so only names of this company's users are looked up.
        var companyId = User.GetCompanyId();
        var ids = rows.Select(r => r.CapturedByUserId).Concat(rows.Where(r => r.RemovedByUserId != null).Select(r => r.RemovedByUserId!.Value)).Distinct().ToList();
        var names = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.CompanyId == companyId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName);

        return rows.Select(r => new Row(r.Id, r.ImageId, r.CapturedAt, r.Driver, r.Vehicle, r.Status, r.Source, r.HasLocation,
            names.TryGetValue(r.CapturedByUserId, out var n) ? n : "")
        {
            TypeName = r.TypeName,
            Address = r.Address,
            EventDate = r.EventDate,
            Note = r.Status == CaptureStatus.NeedsReview ? r.ErrorMessage : null,
            Values = ValuesOf(r.FieldsJson, r.DataJson),
            Reading = r.Reading,
            RemovedAt = r.RemovedAt,
            RemovedBy = r.RemovedByUserId is int by && names.TryGetValue(by, out var rn) ? rn : null,
            ReplacedBy = r.ReplacedByCaptureId,
            RetakeOf = r.RetakeOfCaptureId,
            CanRemove = CanRemove,
            Back = Back,
            Flags = flags[r.Id].ToList(),
            CanReadAnyway = CanRemove && r.NotRead,
            RejectText = r.Status == CaptureStatus.Rejected ? CaptureReview.ReasonText(r.RejectReason, r.ReviewNote) : null,
        }).ToList();
    }

    /// <summary>Query values for a link that keeps the current filters, with the chip or page changed.</summary>
    public Dictionary<string, string> With(CaptureShow? show = null, int? page = null)
    {
        var values = new Dictionary<string, string>();
        var s = show ?? Show;
        if (s != DefaultShow)
            values["show"] = s.ToString().ToLowerInvariant();
        if (From is DateOnly f)
            values["from"] = Day(f);
        if (To is DateOnly t)
            values["to"] = Day(t);
        if (DriverId is int d)
            values["driverId"] = d.ToString(CultureInfo.InvariantCulture);
        if (VehicleId is int v)
            values["vehicleId"] = v.ToString(CultureInfo.InvariantCulture);
        if (TypeKey is string key)
            values["type"] = key;
        if (page is > 1)
            values["p"] = page.Value.ToString(CultureInfo.InvariantCulture);
        if (SlipId is int only && show is null) // a chip shows the whole list again
            values["slip"] = only.ToString(CultureInfo.InvariantCulture);
        return values;
    }

    /// <summary>Part 5a2b2: the read values with the type's labels (keys the type no longer has keep their key).</summary>
    public static List<(string Label, string Value)> ValuesOf(string? fieldsJson, string? dataJson)
    {
        var data = TransLog.Web.Ai.CaptureReader.ReadDataJson(dataJson);
        if (data.Count == 0)
            return [];
        var labels = TransLog.Web.Ai.PromptRules.FieldsFromJson(fieldsJson).ToDictionary(f => f.Key, f => f.Label);
        return data.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .Select(kv => (labels.TryGetValue(kv.Key, out var label) ? label : kv.Key, kv.Value!))
            .ToList();
    }

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
