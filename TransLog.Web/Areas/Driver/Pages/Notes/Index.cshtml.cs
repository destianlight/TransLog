using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Notes;

namespace TransLog.Web.Areas.DriverArea.Pages.Notes;

/// <summary>Part 9a: My notes: notes still on the phone (page-note-queue.js) on top, then the driver's own notes, newest first.</summary>
public class IndexModel(NoteService notes) : PageModel
{
    public const int Step = 20;

    public List<NoteRow> Rows { get; private set; } = new();

    public int Take { get; private set; } = Step;

    public bool HasMore { get; private set; }

    public async Task OnGetAsync(int take = Step)
    {
        Take = Math.Clamp(take, Step, 500);
        Rows = await notes.RowsAsync(notes.Visible(User)
            .Where(n => n.RemovedAt == null)
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Take(Take + 1));
        HasMore = Rows.Count > Take;
        if (HasMore)
            Rows.RemoveAt(Rows.Count - 1);
    }
}
