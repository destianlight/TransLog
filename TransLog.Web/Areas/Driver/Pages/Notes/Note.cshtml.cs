using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.DriverArea.Pages.Notes;

/// <summary>
/// Part 9a: one of the driver's own notes; others are not found. He can remove it. Part 9b2: he answers "This looks
/// like &lt;step&gt;. Is it?" (Answer, sent by page-note-answer.js without a page load) and takes a photo again (Retake).
/// </summary>
[RequestSizeLimit(NoteRules.MaxRequestBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = NoteRules.MaxRequestBytes)]
public class NoteModel(NoteService notes) : PageModel
{
    public NoteDetail Detail { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await notes.DetailAsync(User, id) is not { } detail)
            return NotFound();
        Detail = detail;
        return Page();
    }

    public async Task<IActionResult> OnPostRemoveAsync(int id)
    {
        if (await notes.DetailAsync(User, id) is not { } detail)
            return NotFound();
        await notes.RemoveAsync(detail.Note, User.GetUserId()!.Value, byDriver: true);
        TempData["Message"] = "Note removed.";
        return LocalRedirect("/driver/notes");
    }

    /// <summary>Part 9b2: Yes / No. Answers JSON { ok, step, retake } or { ok: false, error } to fetch; else loads the page again.</summary>
    public async Task<IActionResult> OnPostAnswerAsync(int id, int photoId, bool yes)
    {
        var result = await notes.AnswerAsync(User, id, photoId, yes);
        if (Request.Headers.XRequestedWith == "fetch")
            return new JsonResult(new { ok = result.Ok, error = result.Error, step = result.StepName, retake = result.OfferRetake });
        TempData["Message"] = result.Ok ? (yes ? "The photo is now " + result.StepName + "." : "Kept as an extra photo.") : result.Error;
        return LocalRedirect("/driver/notes/" + id);
    }

    /// <summary>Part 9b2: the photo taken again (multipart: photoId, photo, thumb). Answers { ok } or, with status 400, { error }.</summary>
    public async Task<IActionResult> OnPostRetakeAsync(int id)
    {
        if (!Request.HasFormContentType)
            return BadRequest(new { error = "No photo arrived. Try again." });
        var form = await Request.ReadFormAsync();
        var file = form.Files["photo"];
        if (!int.TryParse(form["photoId"], out var photoId) || file is null || file.Length == 0)
            return BadRequest(new { error = "No photo arrived. Try again." });
        if (file.Length > NoteRules.MaxPhotoBytes)
            return BadRequest(new { error = "The photo is too big." });
        var photo = await ReadAsync(file);
        var thumbFile = form.Files["thumb"];
        var thumb = thumbFile is { Length: > 0 } && thumbFile.Length <= NoteRules.MaxThumbBytes ? await ReadAsync(thumbFile) : null;
        var result = await notes.RetakeAsync(User, id, photoId, photo, thumb);
        return result.Ok ? new JsonResult(new { ok = true }) : BadRequest(new { error = result.Error });
    }

    private static async Task<byte[]> ReadAsync(IFormFile file)
    {
        using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms);
        return ms.ToArray();
    }
}
