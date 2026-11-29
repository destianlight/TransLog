using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Captures;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages;

/// <summary>
/// Part 7a: Company ▾ › Photo checks (Owner and Admin): the company's yes/no questions per slip type, answered by the
/// AI when a slip is read, with Ask to retake on or off. SysAdmins manage the same list on the company's SysAdmin page.
/// </summary>
public class PhotoChecksModel(PhotoChecks photoChecks) : PageModel
{
    public const string PageUrl = "/company/photochecks";

    public PhotoChecksView Checks { get; private set; } = new(new List<PhotoCheckGroup>(), PageUrl, null, null, null);

    private int CompanyId => User.GetCompanyId()!.Value;

    public async Task OnGetAsync() => await LoadAsync(null, null);

    public Task<IActionResult> OnPostAddAsync(string? typeKey, string? question, bool askRetake) =>
        AfterAsync(photoChecks.AddAsync(CompanyId, typeKey, question, askRetake), "Check added.", typeKey);

    public Task<IActionResult> OnPostSaveAsync(int checkId, string? question, bool askRetake, bool isActive) =>
        AfterAsync(photoChecks.UpdateAsync(CompanyId, checkId, question, askRetake, isActive), "Saved.", null);

    public Task<IActionResult> OnPostRemoveAsync(int checkId) =>
        AfterAsync(photoChecks.RemoveAsync(CompanyId, checkId), "Check removed.", null);

    private async Task<IActionResult> AfterAsync(Task<string?> work, string done, string? openType)
    {
        var error = await work;
        if (error == "Not found.")
            return NotFound();
        if (error is not null)
        {
            await LoadAsync(error, openType);
            return Page();
        }
        TempData["Message"] = done;
        return RedirectToPage();
    }

    private async Task LoadAsync(string? error, string? openType) =>
        Checks = new PhotoChecksView(await photoChecks.GroupsAsync(CompanyId), PageUrl, TempData["Message"] as string, error, openType);
}
