using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.SysAdmin.Pages;

/// <summary>Part 5a2a: app-wide AI values. Every change goes to the audit log with the old value.</summary>
public class SettingsModel(AppDbContext db, AiProviders providers, AuditLogger audit, ExchangeRates rates) : PageModel
{
    [BindProperty]
    public string? Provider { get; set; }

    [BindProperty]
    public string? UsdToZar { get; set; }

    [BindProperty]
    public bool AutoRotate { get; set; }

    /// <summary>Part 5d1: fetch the rate once a day in the background.</summary>
    [BindProperty]
    public bool DailyRate { get; set; }

    /// <summary>Part 5d1: what Get rate found (or why not).</summary>
    public string? RateFound { get; private set; }

    public bool RateFoundOk { get; private set; }

    /// <summary>Providers that can be chosen (on, with a key), plus the current one if it cannot.</summary>
    public List<(string Key, string Name, bool Usable)> Choices { get; private set; } = [];

    public DateTime? RateUpdatedAt { get; private set; }

    public async Task OnGetAsync()
    {
        Provider = await PlatformSettings.GetAsync(db, PlatformSettings.ProviderKey) ?? PlatformSettings.DefaultProvider;
        UsdToZar = AiPricing.Show(await PlatformSettings.UsdToZarAsync(db));
        AutoRotate = await PlatformSettings.AutoRotateAsync(db);
        DailyRate = await PlatformSettings.DailyRateAsync(db);
        await LoadAsync();
    }

    /// <summary>Part 5d1: Get rate fills the box (nothing is saved until Save); the other values stay as typed.</summary>
    public async Task<IActionResult> OnPostRateAsync(CancellationToken ct)
    {
        ModelState.Clear();
        var found = await rates.GetAsync(ct);
        RateFoundOk = found.Ok;
        if (found.Ok)
        {
            UsdToZar = AiPricing.Show(found.Rate);
            RateFound = found.Describe() + ". Tap Save to use it.";
        }
        else
        {
            RateFound = found.Error;
        }
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        ModelState.Clear();
        var current = await PlatformSettings.GetAsync(db, PlatformSettings.ProviderKey) ?? PlatformSettings.DefaultProvider;
        var usable = await providers.UsableAsync();
        var key = (Provider ?? "").Trim();
        if (key != current && usable.All(p => p.Key != key))
            ModelState.AddModelError(string.Empty, "Choose a provider that is on and has an API key.");

        var rate = AiPricing.ParseNumber(UsdToZar);
        if (rate is null || rate < 5 || rate > 100)
            ModelState.AddModelError(string.Empty, "Enter the rand price of one US dollar, for example 16.50.");

        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        var userId = User.GetUserId();
        var changed = await PlatformSettings.SetAsync(db, audit, userId, PlatformSettings.ProviderKey, key);
        changed |= await PlatformSettings.SetAsync(db, audit, userId, PlatformSettings.UsdToZarKey, AiPricing.Show(rate));
        changed |= await PlatformSettings.SetAsync(db, audit, userId, PlatformSettings.AutoRotateKey, AutoRotate ? "true" : "false");
        changed |= await PlatformSettings.SetAsync(db, audit, userId, PlatformSettings.DailyRateKey, DailyRate ? "true" : "false");
        await db.SaveChangesAsync();

        TempData["Message"] = changed ? "Saved." : "Nothing changed.";
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        var usable = await providers.UsableAsync();
        Choices = usable.Select(p => (p.Key, p.Name, true)).ToList();
        if (Provider is string current && Choices.All(c => c.Key != current))
        {
            var p = await db.AiProviders.AsNoTracking().FirstOrDefaultAsync(x => x.Key == current);
            Choices.Insert(0, (current, (p?.Name ?? current) + " (off or no key: slips cannot be read)", false));
        }
        RateUpdatedAt = await db.PlatformSettings.AsNoTracking().Where(s => s.Key == PlatformSettings.UsdToZarKey)
            .Select(s => (DateTime?)s.UpdatedAt).FirstOrDefaultAsync();
    }
}
