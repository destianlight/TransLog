using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Captures;

/// <summary>
/// Part 6a: the office review page for one slip, opened from the Captures list: the photo beside a form drawn from the
/// type's fields, the AI's confidence on filled fields, the check lines with what to do, vehicle and driver, the edit
/// history, and Approve / Reject (each also "and next"). Every office role may open it; Owner, Admin and Capturer may
/// change it (Viewers see it read-only, their posts are not found). Other companies' slips are not found.
/// </summary>
public class ReviewModel(AppDbContext db, CaptureActions actions, CaptureReview review) : PageModel
{
    /// <summary>One field of the type with its value now, what the AI read, its confidence and who changed it.</summary>
    public sealed record FieldView(PromptField Field, string? Value, string? AiValue, string? Confidence, string? ChangedBy, List<FlagView> Flags)
    {
        public bool Changed => ChangedBy is not null;
    }

    /// <summary>One line of the edit history: when, who, what, old → new.</summary>
    public sealed record EditView(DateTime At, string Who, bool ByDriver, string Label, string? Old, string? New);

    /// <summary>A check line with its explanation.</summary>
    public sealed record CheckView(FlagView Flag, string? FieldKey, string Explain);

    public Capture Slip { get; private set; } = null!;

    public int? ImageId { get; private set; }

    public CaptureImage? Image { get; private set; }

    public string? TypeName { get; private set; }

    public string? Vehicle { get; private set; }

    public string? Driver { get; private set; }

    public string SentBy { get; private set; } = "";

    public string? ReviewedBy { get; private set; }

    public List<FieldView> Fields { get; private set; } = [];

    /// <summary>Part 7a: the type's categories (empty = the type has none).</summary>
    public List<string> Categories { get; private set; } = [];

    public List<CheckView> Checks { get; private set; } = [];

    public List<EditView> History { get; private set; } = [];

    public List<SelectListItem> VehicleChoices { get; private set; } = [];

    public List<SelectListItem> DriverChoices { get; private set; } = [];

    /// <summary>Part 6b: the company's types for "Read as this type".</summary>
    public List<SelectListItem> TypeChoices { get; private set; } = [];

    /// <summary>Owner, Admin or Capturer (Viewers only look).</summary>
    public bool CanReview { get; private set; }

    /// <summary>Being checked and the user may review: the form and the buttons are shown.</summary>
    public bool Editable { get; private set; }

    public bool CanApprove { get; private set; }

    /// <summary>The next slip to check (Skip); null when this is the only one.</summary>
    public int? NextId { get; private set; }

    /// <summary>Other slips being checked.</summary>
    public int MoreToCheck { get; private set; }

    public int OpenChecks => Checks.Count(c => c.Flag.Level == CheckLevel.Check);

    public List<string> Errors { get; private set; } = [];

    /// <summary>The reject form after an error.</summary>
    public RejectReason? Reason { get; private set; }

    public string? Note { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (!await LoadAsync(id))
            return NotFound();
        return Page();
    }

    public Task<IActionResult> OnPostSaveAsync(int id) => SaveThenAsync(id, approve: false, next: false);

    public Task<IActionResult> OnPostApproveAsync(int id, bool next) => SaveThenAsync(id, approve: true, next);

    public async Task<IActionResult> OnPostRejectAsync(int id, int? reason, string? note, bool next)
    {
        if (!await LoadAsync(id) || !CanReview)
            return NotFound();
        RejectReason? r = reason is int n && Enum.IsDefined(typeof(RejectReason), n) ? (RejectReason)n : null;
        var error = await review.RejectAsync(Slip, User.GetUserId()!.Value, r, note);
        if (error is not null)
        {
            Errors.Add(error);
            Reason = r;
            Note = note;
            return Page();
        }
        return await AfterAsync(id, next, "Rejected.");
    }

    // ---- Part 6b: read again ----

    /// <summary>Read again as the type the office chose (step 1 skipped).</summary>
    public async Task<IActionResult> OnPostTypeAsync(int id, int? typeId)
    {
        if (!await LoadAsync(id) || !CanReview)
            return NotFound();
        var type = (await review.TypesAsync(Slip.CompanyId)).FirstOrDefault(t => t.Id == typeId);
        if (type is null)
        {
            Errors.Add("Choose the type of this slip.");
            return Page();
        }
        return await SentAsync(id, await review.ReadAgainAsync(Slip, User.GetUserId()!.Value, type, "Read again as " + type.Name, chosen: true));
    }

    /// <summary>Read again from the start (the AI finds the type again).</summary>
    public async Task<IActionResult> OnPostReadAsync(int id)
    {
        if (!await LoadAsync(id) || !CanReview)
            return NotFound();
        return await SentAsync(id, await review.ReadAgainAsync(Slip, User.GetUserId()!.Value, null, "Read again (the AI finds the type)"));
    }

    /// <summary>
    /// The photo turned in the browser (page-review.js): files <c>photo</c> and <c>thumb</c>, field <c>turn</c> (90, 180,
    /// 270 clockwise). Sent by script: answers {"ok": true} or 400 {"ok": false, "error": "…"}.
    /// </summary>
    public async Task<IActionResult> OnPostTurnAsync(int id)
    {
        if (!await LoadAsync(id) || !CanReview)
            return NotFound();
        var form = await Request.ReadFormAsync();
        var turn = int.TryParse(form["turn"], NumberStyles.None, CultureInfo.InvariantCulture, out var t) ? t : 0;
        var photo = await BytesAsync(form.Files["photo"], CaptureUpload.MaxPhotoBytes);
        var thumb = await BytesAsync(form.Files["thumb"], CaptureUpload.MaxThumbBytes);
        var error = photo is null ? "No turned photo was sent, or it is too big." : await review.TurnAsync(Slip, photo, thumb, turn, User.GetUserId()!.Value);
        if (error is null)
        {
            // 6b fix 1: saved only; when the read looks weak the page asks once whether to read it again.
            var why = CaptureReview.WeakRead(Slip, OpenChecks, Fields.Count(f => !f.Changed && f.Value is not null && f.Confidence == "low"));
            TempData["Message"] = "Photo turned and saved.";
            if (why.Count > 0)
                TempData["AskReadAgain"] = string.Join(", ", why);
        }
        if (Request.Headers["X-Requested-With"] == "fetch")
            return error is null ? new JsonResult(new { ok = true }) : new JsonResult(new { ok = false, error }) { StatusCode = 400 };
        if (error is not null)
            return await SentAsync(id, error);
        return RedirectToPage(new { id });
    }

    /// <summary>6b fix 1: read again with the slip's own type (after a turn); without a type the AI finds it.</summary>
    public async Task<IActionResult> OnPostAgainAsync(int id)
    {
        if (!await LoadAsync(id) || !CanReview)
            return NotFound();
        var type = Slip.CaptureTypeId is int t ? (await review.TypesAsync(Slip.CompanyId)).FirstOrDefault(x => x.Id == t) ?? Slip.CaptureType : null;
        var what = "Read again with the turned photo" + (type is null ? "" : " as " + type.Name);
        return await SentAsync(id, await review.ReadAgainAsync(Slip, User.GetUserId()!.Value, type, what));
    }

    private static async Task<byte[]?> BytesAsync(IFormFile? file, int max)
    {
        if (file is null || file.Length == 0 || file.Length > max)
            return null;
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        return ms.ToArray();
    }

    private async Task<IActionResult> SentAsync(int id, string? error)
    {
        if (error is not null)
        {
            Errors.Add(error);
            await LoadAsync(id);
            return Page();
        }
        TempData["Message"] = "Sent to the AI again. This page updates by itself when it is read.";
        return RedirectToPage(new { id });
    }

    /// <summary>Saves vehicle, driver and values (nothing when one value is wrong), then approves when asked.</summary>
    private async Task<IActionResult> SaveThenAsync(int id, bool approve, bool next)
    {
        if (!await LoadAsync(id) || !CanReview)
            return NotFound();
        if (!CaptureReview.Reviewable(Slip))
        {
            Errors.Add(await review.AlreadyAsync(Slip));
            return Page();
        }

        var userId = User.GetUserId()!.Value;
        var input = new Dictionary<string, string?>();
        foreach (var f in Fields)
        {
            if (Request.Form.TryGetValue("v." + f.Field.Key, out var posted))
                input[f.Field.Key] = posted.ToString();
        }
        if (Categories.Count > 0 && Request.Form.TryGetValue("category", out var category))
            input[CaptureReview.CategoryKey] = category.ToString();
        var changed = 0;
        if (input.Count > 0 && Slip.CaptureTypeId is not null)
        {
            var (errors, count) = await actions.SaveValuesAsync(Slip, Fields.Select(f => f.Field).ToList(), input, userId, byDriver: false, Categories);
            if (errors.Count > 0)
            {
                Errors = errors;
                Fields = Fields.Select(f => f with { Value = input.TryGetValue(f.Field.Key, out var v) ? v : f.Value }).ToList();
                return Page();
            }
            changed = count;
        }

        if (Request.Form.ContainsKey("vehicleId") || Request.Form.ContainsKey("driverId"))
        {
            var vehicleId = Request.Form.ContainsKey("vehicleId") ? ParseId(Request.Form["vehicleId"]) : Slip.VehicleId;
            var driverId = Request.Form.ContainsKey("driverId") ? ParseId(Request.Form["driverId"]) : Slip.DriverId;
            var linksChanged = vehicleId != Slip.VehicleId || driverId != Slip.DriverId;
            if (await review.SetLinksAsync(Slip, vehicleId, driverId, userId) is string linkError)
            {
                Errors.Add(linkError);
                return Page();
            }
            if (linksChanged)
                changed++;
        }

        if (!approve)
        {
            TempData["Message"] = changed == 0 ? "Nothing changed." : "Saved.";
            return RedirectToPage(new { id });
        }
        if (await review.ApproveAsync(Slip, userId) is string error)
        {
            Errors.Add(error);
            await LoadAsync(id);
            return Page();
        }
        return await AfterAsync(id, next, "Approved.");
    }

    /// <summary>"and next": the next slip to check, or the list when none are left. Else this slip again.</summary>
    private async Task<IActionResult> AfterAsync(int id, bool next, string done)
    {
        if (!next)
        {
            TempData["Message"] = done;
            return RedirectToPage(new { id });
        }
        var nextId = await review.NextAsync(id, Slip.ReceivedAt);
        if (nextId is int n)
        {
            TempData["Message"] = done + " #" + id.ToString(CultureInfo.InvariantCulture) + " is done; here is the next slip.";
            return RedirectToPage(new { id = n });
        }
        TempData["Message"] = done + " All slips are checked.";
        return LocalRedirect("/company/captures");
    }

    private static int? ParseId(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    private async Task<bool> LoadAsync(int id)
    {
        // The tenant filter keeps it to this company.
        var slip = await db.Captures
            .Include(c => c.CaptureType)
            .Include(c => c.Vehicle)
            .Include(c => c.Driver)
            .Include(c => c.Images)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (slip is null)
            return false;

        Slip = slip;
        Image = slip.Images.OrderBy(i => i.SortOrder).FirstOrDefault();
        ImageId = Image?.Id;
        TypeName = slip.CaptureType?.Name;
        Vehicle = slip.Vehicle?.RegistrationNo;
        Driver = slip.Driver is { } d ? d.FirstName + " " + d.Surname : null;
        CanReview = CaptureReview.MayReview(User);
        Editable = CanReview && CaptureReview.Reviewable(slip);
        CanApprove = CanReview && CaptureReview.MayApprove(slip);

        // Names of this company's users only (AppUser has no tenant filter).
        var edits = await db.CaptureEdits.AsNoTracking().Where(e => e.CaptureId == id).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync();
        var userIds = edits.Select(e => e.UserId).Append(slip.CapturedByUserId)
            .Concat(slip.ReviewedByUserId is int r ? new[] { r } : Array.Empty<int>()).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && u.CompanyId == slip.CompanyId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName);
        string Name(int userId) => names.TryGetValue(userId, out var n) ? n : "someone";
        SentBy = Name(slip.CapturedByUserId);
        ReviewedBy = slip.ReviewedByUserId is int rb ? Name(rb) : null;

        // Checks: "#12" links to the other slip's review page.
        var flags = await db.CaptureFlags.AsNoTracking().Where(f => f.CaptureId == id)
            .OrderBy(f => f.Level).ThenBy(f => f.Id).ToListAsync();
        Checks = flags.Select(f => new CheckView(
                new FlagView(f.Level, f.Message, f.OtherCaptureId,
                    f.OtherCaptureId is int o ? "/company/captures/" + o.ToString(CultureInfo.InvariantCulture) : null),
                f.FieldKey, CaptureReview.Explain(f.Rule)))
            .ToList();

        // Fields with the AI's value and confidence (from AiRawJson, never edited) and who changed them since.
        var fields = PromptRules.FieldsFromJson(slip.CaptureType?.FieldsJson);
        Categories = PromptRules.CategoriesFromJson(slip.CaptureType?.CategoriesJson);
        if (slip.Category is string own && !Categories.Contains(own))
            Categories.Add(own); // a name taken off the list later stays choosable on this slip
        var ai = AiValues(fields, slip.AiRawJson);
        var data = CaptureReader.ReadDataJson(slip.DataJson);
        var sinceRead = edits.LastOrDefault(e => e.FieldKey == CaptureReview.ReadKey)?.Id ?? 0;
        Fields = fields.Select(f =>
            {
                // Part 6b: after a read again, only changes made since count (the values came from the new read).
                var mine = edits.Where(e => e.FieldKey == f.Key && e.Id > sinceRead).ToList();
                ai.TryGetValue(f.Key, out var read);
                var last = mine.LastOrDefault();
                return new FieldView(f,
                    data.TryGetValue(f.Key, out var v) ? v : null,
                    mine.Count > 0 ? mine[0].OldValue : read?.Value,
                    read?.Confidence,
                    last is null ? null : Name(last.UserId) + (last.ByDriver ? " (driver)" : ""),
                    Checks.Where(c => c.FieldKey == f.Key).Select(c => c.Flag).ToList());
            })
            .ToList();

        var labels = fields.ToDictionary(f => f.Key, f => f.Label);
        History = edits.OrderByDescending(e => e.At).ThenByDescending(e => e.Id)
            .Select(e => new EditView(e.At, Name(e.UserId), e.ByDriver,
                e.FieldKey == CaptureReview.VehicleKey ? "Vehicle" : e.FieldKey == CaptureReview.DriverKey ? "Driver"
                    : e.FieldKey == CaptureReview.ReadKey ? "Read again"
                    : e.FieldKey == CaptureReview.PhotoKey ? "Photo"
                    : e.FieldKey == CaptureReview.CategoryKey ? "Category"
                    : labels.TryGetValue(e.FieldKey, out var l) ? l : e.FieldKey,
                e.OldValue, e.NewValue))
            .ToList();

        if (Editable)
        {
            VehicleChoices = await db.Vehicles.AsNoTracking()
                .Where(v => v.IsActive || v.Id == slip.VehicleId)
                .OrderBy(v => v.RegistrationNo)
                .Select(v => new SelectListItem(v.IsActive ? v.RegistrationNo : v.RegistrationNo + " (off)", v.Id.ToString(), v.Id == slip.VehicleId))
                .ToListAsync();
            DriverChoices = await db.Drivers.AsNoTracking()
                .Where(x => x.IsActive || x.Id == slip.DriverId)
                .OrderBy(x => x.FirstName).ThenBy(x => x.Surname)
                .Select(x => new SelectListItem(x.IsActive ? x.FirstName + " " + x.Surname : x.FirstName + " " + x.Surname + " (off)", x.Id.ToString(), x.Id == slip.DriverId))
                .ToListAsync();
            TypeChoices = (await review.TypesAsync(slip.CompanyId))
                .Select(t => new SelectListItem(t.Name, t.Id.ToString(CultureInfo.InvariantCulture), t.Id == slip.CaptureTypeId))
                .ToList();
        }

        if (slip.Status == CaptureStatus.NeedsReview)
        {
            NextId = await review.NextAsync(id, slip.ReceivedAt);
            MoreToCheck = await db.Captures.CountAsync(c => c.Status == CaptureStatus.NeedsReview && c.Id != id);
        }
        return true;
    }

    /// <summary>The AI's value and confidence per field key, from step 2's answer (empty when it cannot be read).</summary>
    public static Dictionary<string, ReadValue> AiValues(List<PromptField> fields, string? aiRawJson)
    {
        if (string.IsNullOrWhiteSpace(aiRawJson) || fields.Count == 0)
            return new();
        try
        {
            var read = new SlipRead();
            SlipReader.ReadFields(read, fields, aiRawJson);
            return read.Values.ToDictionary(v => v.Key);
        }
        catch (System.Text.Json.JsonException)
        {
            return new();
        }
    }

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Time(DateTime utc) => AppCulture.ToSast(utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The value for a date box (yyyy-MM-dd), or empty when it is not a date.</summary>
    public static string DateBox(string? value) => SlipReader.Date(value) is DateOnly d ? Day(d) : "";
}
