using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Notes;

/// <summary>
/// Part 9a: one note for the office. Opening it marks it viewed for the whole company (the first time); Mark unviewed
/// sets it back. Owner, Admin and Capturer remove and restore notes; Viewers only read.
/// </summary>
public class NoteModel(NoteService notes) : PageModel
{
    public NoteDetail Detail { get; private set; } = null!;

    public bool CanChange => NoteService.OfficeMayChange(User);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await notes.DetailAsync(User, id) is not { } detail)
            return NotFound();
        if (detail.Note.ViewedAt is null && detail.Note.RemovedAt is null && User.GetUserId() is int userId)
        {
            await notes.MarkViewedAsync(detail.Note, userId);
            detail.Note.ViewedAt = DateTime.UtcNow;
            detail = detail with { ViewedBy = User.GetFullName() };
        }
        Detail = detail;
        return Page();
    }

    public async Task<IActionResult> OnPostUnviewedAsync(int id)
    {
        if (await notes.DetailAsync(User, id) is not { } detail)
            return NotFound();
        await notes.MarkUnviewedAsync(detail.Note.Id);
        TempData["Message"] = "Note #" + detail.Note.Id + " is marked as new again.";
        return LocalRedirect("/company/notes");
    }

    public async Task<IActionResult> OnPostRemoveAsync(int id)
    {
        if (!CanChange || await notes.DetailAsync(User, id) is not { } detail)
            return NotFound();
        await notes.RemoveAsync(detail.Note, User.GetUserId()!.Value, byDriver: false);
        TempData["Message"] = "Note removed.";
        return LocalRedirect("/company/notes/" + detail.Note.Id);
    }

    public async Task<IActionResult> OnPostRestoreAsync(int id)
    {
        if (!CanChange || await notes.DetailAsync(User, id) is not { } detail)
            return NotFound();
        await notes.RestoreAsync(detail.Note);
        TempData["Message"] = "Note restored.";
        return LocalRedirect("/company/notes/" + detail.Note.Id);
    }
}
