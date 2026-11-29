using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.DriverArea.Pages.Notes;

/// <summary>Part 9a: one of the driver's own notes; others are not found. He can remove it.</summary>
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
}
