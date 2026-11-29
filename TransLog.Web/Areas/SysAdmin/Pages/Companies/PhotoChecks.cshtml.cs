using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Captures;
using TransLog.Web.Data;

namespace TransLog.Web.Areas.SysAdmin.Pages.Companies;

/// <summary>Part 7a: a company's photo checks, managed by a SysAdmin (the same list as the company's Photo checks page).</summary>
public class PhotoChecksModel(AppDbContext db, PhotoChecks photoChecks) : PageModel
{
    public string CompanyName { get; private set; } = "";

    public int CompanyId { get; private set; }

    public PhotoChecksView Checks { get; private set; } = new(new List<PhotoCheckGroup>(), "", null, null, null);

    private string PageUrl => "/sysadmin/companies/photochecks/" + CompanyId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public async Task<IActionResult> OnGetAsync(int id) => await FindAsync(id) ? await LoadAsync(null, null) : NotFound();

    public async Task<IActionResult> OnPostAddAsync(int id, string? typeKey, string? question, bool askRetake) =>
        await FindAsync(id) ? await AfterAsync(await photoChecks.AddAsync(id, typeKey, question, askRetake), "Check added.", typeKey) : NotFound();

    public async Task<IActionResult> OnPostSaveAsync(int id, int checkId, string? question, bool askRetake, bool isActive) =>
        await FindAsync(id) ? await AfterAsync(await photoChecks.UpdateAsync(id, checkId, question, askRetake, isActive), "Saved.", null) : NotFound();

    public async Task<IActionResult> OnPostRemoveAsync(int id, int checkId) =>
        await FindAsync(id) ? await AfterAsync(await photoChecks.RemoveAsync(id, checkId), "Check removed.", null) : NotFound();

    private async Task<bool> FindAsync(int id)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (company is null)
            return false;
        CompanyId = company.Id;
        CompanyName = company.Name;
        return true;
    }

    private async Task<IActionResult> AfterAsync(string? error, string done, string? openType)
    {
        if (error == "Not found.")
            return NotFound();
        if (error is not null)
            return await LoadAsync(error, openType);
        TempData["Message"] = done;
        return Redirect(PageUrl);
    }

    private async Task<IActionResult> LoadAsync(string? error, string? openType)
    {
        Checks = new PhotoChecksView(await photoChecks.GroupsAsync(CompanyId), PageUrl, TempData["Message"] as string, error, openType);
        return Page();
    }
}
