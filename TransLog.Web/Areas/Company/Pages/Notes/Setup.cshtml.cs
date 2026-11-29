using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Data;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Notes;

/// <summary>
/// Part 9a: Company ▾ › Note categories (Owner and Admin): the company's categories and, per category, the photos to
/// take (a plan of up to 5, each with an instruction for the driver and an AI insight used from Part 9b). Copy makes a
/// new category from a proven one. Categories are switched off, never deleted.
/// </summary>
public class SetupModel(NoteSetup setup) : PageModel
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
        return await AfterAsync(Task.FromResult(error), "Copied. Rename it and change its photos.", id ?? categoryId);
    }

    public Task<IActionResult> OnPostAddStepAsync(int categoryId, string? name, string? instruction, string? insight) =>
        AfterAsync(setup.AddStepAsync(CompanyId, categoryId, name, instruction, insight), "Photo added.", categoryId);

    public Task<IActionResult> OnPostSaveStepAsync(int categoryId, int stepId, string? name, string? instruction, string? insight) =>
        AfterAsync(setup.SaveStepAsync(CompanyId, stepId, name, instruction, insight), "Saved.", categoryId);

    public Task<IActionResult> OnPostMoveStepAsync(int categoryId, int stepId, int by) =>
        AfterAsync(setup.MoveStepAsync(stepId, by), "Moved.", categoryId);

    public Task<IActionResult> OnPostRemoveStepAsync(int categoryId, int stepId) =>
        AfterAsync(setup.RemoveStepAsync(CompanyId, stepId), "Photo removed from the plan.", categoryId);

    private async Task<IActionResult> AfterAsync(Task<string?> work, string done, int? open)
    {
        var error = await work;
        if (error == "Not found.")
            return NotFound();
        if (error is not null)
        {
            Error = error;
            OpenId = open;
            Categories = await setup.CategoriesAsync(activeOnly: false);
            return Page();
        }
        TempData["Message"] = done;
        return open is int o ? RedirectToPage(new { open = o }) : RedirectToPage();
    }
}
