using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Data;
using TransLog.Web.Storage;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Notes;

/// <summary>
/// Part 9a: Company ▾ › Note categories (Owner and Admin): the company's categories and, per category, the photos to
/// take (a plan of up to 5, each with an instruction for the driver and an AI insight used from Part 9b). Copy makes a
/// new category from a proven one. Categories are switched off, never deleted.
/// Part 9b: Test a photo (per photo step, with the insight as typed) asks the AI at once and shows the answer. Nothing is
/// stored; at most <see cref="NoteCheckRules.TestsPerDay"/> tests a day. No costs shown.
/// Part 9e: up to 10 steps of any kind (photo, voice note, video, location, text, Yes/No), each with a Required switch.
/// "Test a free photo" is gone (free photos are no longer matched to steps).
/// Part 9f: saving a category or a step, adding, moving and removing a step work without a page load: a post with
/// X-Requested-With: fetch gets the category back as HTML (_SetupCategory, header X-Done = what was done) or
/// {ok: false, error} so nothing typed is lost. Without that header everything works as before (redirect or page).
/// </summary>
[RequestSizeLimit(10 * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 10 * 1024 * 1024)]
public class SetupModel(NoteSetup setup, NoteChecker checker, AppDbContext db, AuditLogger audit) : PageModel
{
    public List<NoteCategory> Categories { get; private set; } = new();

    public string? Error { get; private set; }

    /// <summary>The category whose box stays open after a post.</summary>
    public int? OpenId { get; private set; }

    private int CompanyId => User.GetCompanyId()!.Value;

    private int UserId => User.GetUserId()!.Value;

    public async Task OnGetAsync(int? open)
    {
        await setup.EnsureDefaultsAsync(CompanyId);
        OpenId = open;
        Categories = await setup.CategoriesAsync(activeOnly: false);
    }

    public Task<IActionResult> OnPostAddCategoryAsync(string? name) =>
        AfterAsync(setup.AddCategoryAsync(CompanyId, UserId, name), "Category added.", null);

    public Task<IActionResult> OnPostSaveCategoryAsync(int categoryId, string? name, bool isActive) =>
        AfterAsync(setup.SaveCategoryAsync(CompanyId, UserId, categoryId, name, isActive), "Saved.", categoryId);

    public async Task<IActionResult> OnPostCopyCategoryAsync(int categoryId)
    {
        var (id, error) = await setup.CopyCategoryAsync(CompanyId, UserId, categoryId);
        return await AfterAsync(Task.FromResult(error), "Copied. Rename it and change its steps.", id ?? categoryId);
    }

    public Task<IActionResult> OnPostAddStepAsync(int categoryId, string? name, string? instruction, string? insight, int? kind, bool isRequired) =>
        AfterAsync(setup.AddStepAsync(CompanyId, categoryId, name, instruction, insight, NoteRules.Kind(kind), isRequired), "Step added.", categoryId);

    public Task<IActionResult> OnPostSaveStepAsync(int categoryId, int stepId, string? name, string? instruction, string? insight, int? kind, bool isRequired) =>
        AfterAsync(setup.SaveStepAsync(CompanyId, stepId, name, instruction, insight, kind is null ? null : NoteRules.Kind(kind), isRequired), "Saved.", categoryId);

    public Task<IActionResult> OnPostMoveStepAsync(int categoryId, int stepId, int by) =>
        AfterAsync(setup.MoveStepAsync(stepId, by), "Moved.", categoryId);

    public Task<IActionResult> OnPostRemoveStepAsync(int categoryId, int stepId) =>
        AfterAsync(setup.RemoveStepAsync(CompanyId, stepId), "Step removed.", categoryId);

    /// <summary>
    /// Part 9b: Test a photo: the photo is checked against <paramref name="insight"/> as typed for the photo step
    /// <paramref name="stepId"/>. Answers a piece of HTML for the page script. Part 9e: photo steps only (no free photo).
    /// </summary>
    public async Task<IActionResult> OnPostTestAsync(int categoryId, int? stepId, string? name, string? insight, IFormFile? photo, CancellationToken ct)
    {
        var category = (await setup.CategoriesAsync(activeOnly: false)).FirstOrDefault(c => c.Id == categoryId);
        if (category is null || stepId is not int sid || category.Steps.All(s => s.Id != sid || s.Kind != NoteStepKind.Photo))
            return NotFound();
        var day = DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow));
        var since = AppCulture.SastDayStartUtc(day);
        var used = await db.AuditLogs.CountAsync(a => a.Action == NoteCheckRules.TestAction && a.CreatedAt >= since, ct);
        var left = Math.Max(0, NoteCheckRules.TestsPerDay - used);

        NoteTestView Answer(string error) => new(error, null, null, null, left);

        if (left == 0)
            return Result(Answer("Today's " + NoteCheckRules.TestsPerDay + " tests are used up. Try again tomorrow."));
        var candidates = new List<NoteCandidate>();
        var step = category.Steps.First(s => s.Id == sid);
        var text = NoteRules.Line(insight, NoteRules.MaxInsight);
        if (text is null)
            return Result(Answer("Write the AI insight first: what the photo must show."));
        var plan = new NoteCandidate(sid, category.Id, category.Name, NoteRules.Line(name, NoteRules.MaxStepName) ?? step.Name, text);
        if (photo is null || photo.Length == 0 || photo.Length > NoteRules.MaxPhotoBytes)
            return Result(Answer("Choose a photo (JPEG, at most 8 MB)."));
        byte[] bytes;
        using (var ms = new MemoryStream((int)photo.Length))
        {
            await photo.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }
        if (JpegInfo.Read(bytes) is null)
            return Result(Answer("This photo cannot be used. Choose a JPEG photo."));

        var read = await checker.CheckAsync(CompanyId, bytes, plan, candidates, ct);
        if (read.Called)
        {
            left--;
            var what = plan.Label + ": ";
            audit.Add(NoteCheckRules.TestAction, what + (read.Outcome == ReadOutcome.Read ? NoteCheckRules.Label(read.Result).ToLowerInvariant() : "not checked"), CompanyId);
            await db.SaveChangesAsync(ct);
        }
        if (read.Outcome != ReadOutcome.Read)
            return Result(Answer(read.Outcome == ReadOutcome.NoProvider
                ? "The AI is not available right now. Notes are still sent; their photos show Not checked."
                : "The AI did not answer. Try again in a minute."));
        if (read.Result == NoteCheckResult.NoMatch)
            return Result(new NoteTestView(null, NoteCheckResult.NoMatch, null, null, left));
        return Result(new NoteTestView(null, read.Result, read.Reason, null, left));
    }

    private PartialViewResult Result(NoteTestView view) => Partial("/Areas/Company/Pages/Notes/_NoteTestResult.cshtml", view);

    private bool IsFetch => Request.Headers["X-Requested-With"] == "fetch";

    private async Task<IActionResult> AfterAsync(Task<string?> work, string done, int? open)
    {
        var error = await work;
        if (error == "Not found.")
            return NotFound();
        if (IsFetch && open is int cardId)
        {
            if (error is not null)
                return new JsonResult(new { ok = false, error });
            var category = (await setup.CategoriesAsync(activeOnly: false)).FirstOrDefault(c => c.Id == cardId);
            if (category is null)
                return NotFound();
            Response.Headers["X-Done"] = done;
            return Partial("/Areas/Company/Pages/Notes/_SetupCategory.cshtml", new NoteSetupCard(category, true));
        }
        if (error is not null)
        {
            Error = error;
            OpenId = open;
            Categories = await setup.CategoriesAsync(activeOnly: false);
            return Page();
        }
        TempData["Message"] = done;
        return open is int o ? RedirectToPage(null, null, new { open = o }, "cat" + NoteSetup.IdText(o)) : RedirectToPage();
    }
}

/// <summary>Part 9f: one category box on Note categories (<c>_SetupCategory.cshtml</c>); <see cref="Open"/> = unfolded.</summary>
public sealed record NoteSetupCard(NoteCategory Category, bool Open);
