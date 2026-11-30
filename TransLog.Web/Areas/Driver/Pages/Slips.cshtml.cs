using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using TransLog.Web.Security;

// The folder is Areas/Driver, but the namespace is DriverArea so it does not clash with the Driver class.
namespace TransLog.Web.Areas.DriverArea.Pages;

/// <summary>
/// My slips: photos still waiting on the phone (drawn by page-capture-queue.js) and the driver's sent captures.
/// Part 4b: the 15 most recent first with "Show 15 more", chips All / Busy / Done, and one day to show.
/// Part 5b: the type and slip date show (photo date small); the day filter uses the slip date (photo date until read);
/// rows are fetched again one by one when a live message arrives.
/// </summary>
public class SlipsModel(AppDbContext db) : PageModel
{
    public const int PageSize = 15;

    public record SlipRow(int CaptureId, int? ImageId, DateTime CapturedAt, string? Vehicle, CaptureStatus Status, ImageSource? Source, bool HasLocation)
    {
        // Part 5b
        public string? TypeName { get; init; }

        public DateOnly? EventDate { get; init; }

        public bool Reading { get; init; }

        /// <summary>Part 5c1: a check found something to look at (a small warning sign on the row).</summary>
        public bool HasChecks { get; init; }

        /// <summary>Part 9g: the photo's address ("" or null = none yet).</summary>
        public string? Address { get; init; }

        // Part 6a: why the office rejected it.
        public RejectReason? RejectReason { get; init; }

        public string? ReviewNote { get; init; }

        // Part 7a: the photo check answers, to ask once for a retake.
        public string? PhotoChecksJson { get; init; }

        public bool IsRetake { get; init; }

        public bool RetakeWanted => Status == CaptureStatus.NeedsReview
            && PhotoCheckRules.RetakeFor(PhotoCheckRules.FromJson(PhotoChecksJson), IsRetake, Source == ImageSource.Office).Count > 0;
    }

    public const string RowView = "/Areas/Driver/Pages/_SlipRow.cshtml";

    public List<SlipRow> Slips { get; private set; } = [];

    public CaptureShow Show { get; private set; }

    /// <summary>The South African day to show; null shows every day.</summary>
    public DateOnly? Day { get; private set; }

    public int Take { get; private set; } = PageSize;

    public bool HasMore { get; private set; }

    public bool Filtered => Show != CaptureShow.All || Day is not null;

    public async Task OnGetAsync(string? show, string? day, int take = PageSize)
    {
        ReadFilters(show, day);
        Take = Math.Clamp(take / PageSize * PageSize, PageSize, 20 * PageSize);

        var query = ApplyFilters(Mine());

        Slips = await RowsAsync(query
            .OrderByDescending(c => c.CapturedAt).ThenByDescending(c => c.Id)
            .Take(Take + 1));

        HasMore = Slips.Count > Take;
        if (HasMore)
            Slips.RemoveAt(Slips.Count - 1);
    }

    /// <summary>
    /// Part 5b: one row again, for the live update. Only the driver's own slips. Part 5b2: with <paramref name="match"/>
    /// (a new slip to put on top) only when it fits the page's filters; removed slips never.
    /// </summary>
    public async Task<IActionResult> OnGetRowAsync(int id, bool match, string? show, string? day)
    {
        ReadFilters(show, day);
        var query = match ? ApplyFilters(Mine()) : Mine();
        var rows = await RowsAsync(query.Where(c => c.Id == id));
        return rows.Count == 0 ? NotFound() : Partial(RowView, rows[0]);
    }

    private void ReadFilters(string? show, string? day)
    {
        Show = CaptureProgress.ParseShow(show);
        if (Show == CaptureShow.Removed)
            Show = CaptureShow.All; // drivers do not see removed slips
        Day = AppCulture.ParseDay(day);
    }

    /// <summary>All, Busy and Done leave removed slips out; one day by the slip date (photo date until read).</summary>
    private IQueryable<Capture> ApplyFilters(IQueryable<Capture> query)
    {
        query = CaptureProgress.Filter(query, Show);
        if (Day is DateOnly d)
            query = CaptureProgress.OnDay(query, d);
        return query;
    }

    /// <summary>Slips this driver sent or that are his (the tenant filter keeps it inside his company).</summary>
    private IQueryable<Capture> Mine()
    {
        var userId = User.GetUserId();
        return db.Captures.AsNoTracking().Where(c => c.CapturedByUserId == userId || c.Driver!.UserId == userId);
    }

    private static Task<List<SlipRow>> RowsAsync(IQueryable<Capture> query)
    {
        var now = DateTime.UtcNow;
        return query
            .Select(c => new SlipRow(
                c.Id,
                c.Images.OrderBy(i => i.SortOrder).Select(i => (int?)i.Id).FirstOrDefault(),
                c.CapturedAt,
                c.Vehicle != null ? c.Vehicle.RegistrationNo : null,
                c.Status,
                c.Images.OrderBy(i => i.SortOrder).Select(i => (ImageSource?)i.Source).FirstOrDefault(),
                c.Images.Any(i => i.Latitude != null))
            {
                TypeName = c.CaptureType != null ? (c.Category != null ? c.CaptureType.Name + " · " + c.Category : c.CaptureType.Name) : null, // Part 7a: "Fuel slip · Diesel"
                EventDate = c.EventDate,
                Reading = c.Status == CaptureStatus.Processing && c.AiLockedUntil != null && c.AiLockedUntil > now,
                HasChecks = c.Flags.Any(f => f.Level == CheckLevel.Check),
                Address = c.Images.OrderBy(i => i.SortOrder).Select(i => i.Address).FirstOrDefault(),
                RejectReason = c.RejectReason,
                ReviewNote = c.ReviewNote,
                PhotoChecksJson = c.PhotoChecksJson,
                IsRetake = c.RetakeOfCaptureId != null,
            })
            .ToListAsync();
    }

    /// <summary>Query values for a link that keeps the current filters, with some changed.</summary>
    public Dictionary<string, string> With(CaptureShow? show = null, int? take = null)
    {
        var s = show ?? Show;
        var values = new Dictionary<string, string>();
        if (s != CaptureShow.All)
            values["show"] = s.ToString().ToLowerInvariant();
        if (Day is DateOnly d)
            values["day"] = d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (take is int t && t > PageSize)
            values["take"] = t.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return values;
    }
}
