using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Captures;

/// <summary>One suggestion: a name the AI gave when none of a type's categories fitted, with how often it came.</summary>
public sealed record CategorySuggestion(int TypeId, string TypeKey, string TypeName, bool GlobalType, string Name,
    int Slips, int Companies, int BeingChecked, DateTime LastAt);

/// <summary>
/// Part 7a: SysAdmin › AI ▾ › Category suggestions. Nothing is ever added to a list by itself: a SysAdmin adds a
/// suggestion to the type's list (a new version of the type; the slips with it get the category) or ignores it
/// (the suggestion is cleared on those slips). Across companies, so every query ignores the tenant filter.
/// </summary>
public class CategorySuggestions(AppDbContext db, PromptService prompts, CaptureChecks checks, AuditLogger audit)
{
    /// <summary>At most this many slips are looked at (newest first).</summary>
    public const int MaxSlips = 5000;

    /// <summary>At most this many slips being checked get their check lines again after Add or Ignore.</summary>
    public const int RecheckMax = 200;

    private IQueryable<Capture> Open() => db.Captures.IgnoreQueryFilters()
        .Where(c => c.CategorySuggestion != null && c.Category == null && c.CaptureTypeId != null && c.Status != CaptureStatus.Removed);

    public async Task<List<CategorySuggestion>> ListAsync()
    {
        var rows = await Open()
            .OrderByDescending(c => c.ReceivedAt)
            .Take(MaxSlips)
            .Select(c => new
            {
                TypeId = c.CaptureTypeId!.Value,
                TypeKey = c.CaptureType!.Key,
                TypeName = c.CaptureType.Name,
                Global = c.CaptureType.Scope == PromptScope.Global,
                Suggestion = c.CategorySuggestion!,
                c.CompanyId,
                c.Status,
                c.ReceivedAt,
            })
            .ToListAsync();
        return rows
            .GroupBy(r => (r.TypeId, Lower: PromptRules.CleanCategory(r.Suggestion).ToLowerInvariant()))
            .Select(g => new CategorySuggestion(
                g.Key.TypeId, g.First().TypeKey, g.First().TypeName, g.First().Global,
                // the spelling used most often
                g.GroupBy(r => PromptRules.CleanCategory(r.Suggestion)).OrderByDescending(x => x.Count()).First().Key,
                g.Count(), g.Select(r => r.CompanyId).Distinct().Count(), g.Count(r => r.Status == CaptureStatus.NeedsReview),
                g.Max(r => r.ReceivedAt)))
            .OrderByDescending(s => s.Slips).ThenBy(s => s.TypeName).ThenBy(s => s.Name)
            .ToList();
    }

    /// <summary>The slips of that type entry with that suggestion (capitals and spaces ignored).</summary>
    private async Task<List<Capture>> SlipsAsync(int typeId, string name)
    {
        var key = PromptRules.CleanCategory(name).ToLowerInvariant();
        var slips = await Open().Where(c => c.CaptureTypeId == typeId).ToListAsync();
        return slips.Where(c => PromptRules.CleanCategory(c.CategorySuggestion).ToLowerInvariant() == key).ToList();
    }

    /// <summary>Adds the name to the type's list as a new version and gives the slips with it that category. Returns the problem or null.</summary>
    public async Task<string?> AddAsync(int typeId, string? name)
    {
        var clean = PromptRules.CleanCategory(name);
        if (clean.Length is 0 or > PromptRules.MaxCategoryLength)
            return "That name cannot be a category.";
        var type = await prompts.FindAsync(typeId);
        if (type is null || type.Kind != PromptKind.Type)
            return "Not found.";

        var input = PromptService.InputFrom(type);
        var category = PromptRules.MatchCategory(input.Categories, clean);
        if (category is null)
        {
            input.Categories.Add(clean);
            var saved = await prompts.UpdateAsync(type.Id, input, "PromptUpdated", $"category \"{clean}\" added from Category suggestions");
            if (!saved.Ok)
                return string.Join(" ", saved.Errors.Select(e => e.Message));
            category = clean;
        }

        var slips = await SlipsAsync(type.Id, clean);
        foreach (var c in slips)
        {
            c.Category = category;
            c.CategorySuggestion = null;
        }
        audit.Add("CategorySuggestionAdded", $"{type.Key}: \"{category}\" ({slips.Count} slips)");
        await db.SaveChangesAsync();
        await RecheckAsync(slips);
        return null;
    }

    /// <summary>Clears the suggestion on those slips (they then show "No category was chosen" while being checked).</summary>
    public async Task<string?> IgnoreAsync(int typeId, string? name)
    {
        var type = await db.CaptureTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == typeId);
        if (type is null)
            return "Not found.";
        var slips = await SlipsAsync(typeId, name ?? "");
        foreach (var c in slips)
            c.CategorySuggestion = null;
        audit.Add("CategorySuggestionIgnored", $"{type.Key}: \"{PromptRules.CleanCategory(name)}\" ({slips.Count} slips)");
        await db.SaveChangesAsync();
        await RecheckAsync(slips);
        return null;
    }

    private async Task RecheckAsync(List<Capture> slips)
    {
        foreach (var c in slips.Where(c => c.Status == CaptureStatus.NeedsReview).Take(RecheckMax))
            await checks.RunAsync(c, others: false);
    }
}
