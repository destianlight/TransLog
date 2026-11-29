using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Captures;

namespace TransLog.Web.Areas.SysAdmin.Pages;

/// <summary>
/// Part 7a: the names the AI suggested when none of a type's categories fitted, with how many slips and companies
/// gave them. Add to the list (a new version of the type; those slips get the category) or Ignore. Never automatic.
/// </summary>
public class CategoriesModel(CategorySuggestions suggestions) : PageModel
{
    public List<CategorySuggestion> Suggestions { get; private set; } = [];

    public string? Error { get; private set; }

    public async Task OnGetAsync() => Suggestions = await suggestions.ListAsync();

    public async Task<IActionResult> OnPostAddAsync(int typeId, string? name)
    {
        Error = await suggestions.AddAsync(typeId, name);
        if (Error is not null)
        {
            Suggestions = await suggestions.ListAsync();
            return Page();
        }
        TempData["Message"] = $"\"{name}\" was added to the list.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostIgnoreAsync(int typeId, string? name)
    {
        Error = await suggestions.IgnoreAsync(typeId, name);
        if (Error is not null)
        {
            Suggestions = await suggestions.ListAsync();
            return Page();
        }
        TempData["Message"] = $"\"{name}\" was ignored.";
        return RedirectToPage();
    }
}
