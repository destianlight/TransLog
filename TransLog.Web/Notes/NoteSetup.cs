using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Notes;

/// <summary>
/// Part 9a: the company's note categories and their photo plans (Company ▾ › Note categories, Owner and Admin).
/// Part 9e: a plan is a workflow of up to 10 steps of any kind (photo, voice note, video, location, text, Yes/No), each
/// optionally required.
/// Every company starts with General, Damage and Breakdown. Categories are switched off, never deleted; Copy makes
/// a new one from a proven one. Every change goes to the company's Activity log. Methods answer an error or null.
/// </summary>
public class NoteSetup(AppDbContext db, AuditLogger audit)
{
    /// <summary>Adds the starting categories when the company has none at all (first visit to a notes page).</summary>
    public async Task EnsureDefaultsAsync(int companyId)
    {
        if (await db.NoteCategories.IgnoreQueryFilters().AnyAsync(c => c.CompanyId == companyId))
            return;
        var now = DateTime.UtcNow;
        for (var i = 0; i < NoteRules.Defaults.Length; i++)
            db.NoteCategories.Add(new NoteCategory { CompanyId = companyId, Name = NoteRules.Defaults[i], SortOrder = i, CreatedAt = now, UpdatedAt = now });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Two pages opened at once and the other one added them.
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>The company's categories with their steps, in order (switched-off ones last when all are asked for).</summary>
    public async Task<List<NoteCategory>> CategoriesAsync(bool activeOnly)
    {
        var list = await db.NoteCategories.AsNoTracking()
            .Include(c => c.Steps)
            .Where(c => !activeOnly || c.IsActive)
            .OrderByDescending(c => c.IsActive).ThenBy(c => c.SortOrder).ThenBy(c => c.Name)
            .ToListAsync();
        foreach (var c in list)
            c.Steps = c.Steps.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToList();
        return list;
    }

    public async Task<string?> AddCategoryAsync(int companyId, int userId, string? name)
    {
        var clean = NoteRules.Line(name, NoteRules.MaxCategoryName);
        var names = await db.NoteCategories.Select(c => c.Name).ToListAsync();
        if (names.Count >= NoteRules.MaxCategories)
            return "A company can have at most " + NoteRules.MaxCategories + " categories. Switch one off and rename it instead.";
        if (NoteRules.CheckCategoryName(clean, names) is string error)
            return error;
        var now = DateTime.UtcNow;
        var order = await db.NoteCategories.Select(c => (int?)c.SortOrder).MaxAsync() ?? -1;
        db.NoteCategories.Add(new NoteCategory { CompanyId = companyId, Name = clean!, SortOrder = order + 1, CreatedAt = now, UpdatedAt = now, UpdatedByUserId = userId });
        audit.Add("NoteCategoryAdded", clean, companyId);
        await db.SaveChangesAsync();
        return null;
    }

    public async Task<string?> SaveCategoryAsync(int companyId, int userId, int categoryId, string? name, bool isActive)
    {
        var category = await db.NoteCategories.FirstOrDefaultAsync(c => c.Id == categoryId);
        if (category is null)
            return "Not found.";
        var clean = NoteRules.Line(name, NoteRules.MaxCategoryName);
        var others = await db.NoteCategories.Where(c => c.Id != categoryId).Select(c => c.Name).ToListAsync();
        if (NoteRules.CheckCategoryName(clean, others) is string error)
            return error;
        if (category.Name == clean && category.IsActive == isActive)
            return null;
        var details = category.Name == clean ? clean : category.Name + " → " + clean;
        category.Name = clean!;
        category.IsActive = isActive;
        category.UpdatedAt = DateTime.UtcNow;
        category.UpdatedByUserId = userId;
        audit.Add("NoteCategoryChanged", details + (isActive ? "" : " (off)"), companyId);
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>A new category with the same photo plan, named "… (copy)"; returns its id.</summary>
    public async Task<(int? Id, string? Error)> CopyCategoryAsync(int companyId, int userId, int categoryId)
    {
        var source = await db.NoteCategories.AsNoTracking().Include(c => c.Steps).FirstOrDefaultAsync(c => c.Id == categoryId);
        if (source is null)
            return (null, "Not found.");
        var names = await db.NoteCategories.Select(c => c.Name).ToListAsync();
        if (names.Count >= NoteRules.MaxCategories)
            return (null, "A company can have at most " + NoteRules.MaxCategories + " categories.");
        var now = DateTime.UtcNow;
        var order = await db.NoteCategories.Select(c => (int?)c.SortOrder).MaxAsync() ?? -1;
        var copy = new NoteCategory
        {
            CompanyId = companyId,
            Name = NoteRules.CopyName(source.Name, names),
            SortOrder = order + 1,
            CreatedAt = now,
            UpdatedAt = now,
            UpdatedByUserId = userId,
            Steps = source.Steps.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Select((s, i) => new NoteStep
            {
                CompanyId = companyId,
                Name = s.Name,
                Instruction = s.Instruction,
                Insight = s.Insight,
                SortOrder = i,
                Kind = s.Kind,
                Required = s.Required,
            }).ToList(),
        };
        db.NoteCategories.Add(copy);
        audit.Add("NoteCategoryCopied", source.Name + " → " + copy.Name, companyId);
        await db.SaveChangesAsync();
        return (copy.Id, null);
    }

    public async Task<string?> AddStepAsync(int companyId, int categoryId, string? name, string? instruction, string? insight,
        NoteStepKind kind = NoteStepKind.Photo, bool isRequired = false)
    {
        var category = await db.NoteCategories.Include(c => c.Steps).FirstOrDefaultAsync(c => c.Id == categoryId);
        if (category is null)
            return "Not found.";
        var clean = NoteRules.Line(name, NoteRules.MaxStepName);
        if (NoteRules.CheckStep(clean, category.Steps.Count, adding: true) is string error)
            return error;
        if (NoteRules.CheckKind(kind, category.Steps.Select(x => x.Kind)) is string kindError)
            return kindError;
        category.Steps.Add(new NoteStep
        {
            CompanyId = companyId,
            Name = clean!,
            Instruction = NoteRules.Line(instruction, NoteRules.MaxInstruction),
            // Part 9e: only photos are checked by the AI.
            Insight = kind == NoteStepKind.Photo ? NoteRules.Line(insight, NoteRules.MaxInsight) : null,
            SortOrder = category.Steps.Count == 0 ? 0 : category.Steps.Max(s => s.SortOrder) + 1,
            Kind = kind,
            Required = isRequired,
        });
        category.UpdatedAt = DateTime.UtcNow;
        audit.Add("NoteStepAdded", category.Name + ": " + clean, companyId);
        await db.SaveChangesAsync();
        return null;
    }

    public async Task<string?> SaveStepAsync(int companyId, int stepId, string? name, string? instruction, string? insight,
        NoteStepKind? kind = null, bool? isRequired = null)
    {
        var step = await db.NoteSteps.Include(s => s.Category).FirstOrDefaultAsync(s => s.Id == stepId);
        if (step is null)
            return "Not found.";
        var clean = NoteRules.Line(name, NoteRules.MaxStepName);
        if (NoteRules.CheckStep(clean, 0, adding: false) is string error)
            return error;
        var newKind = kind ?? step.Kind;
        if (newKind != step.Kind)
        {
            var others = await db.NoteSteps.Where(x => x.CategoryId == step.CategoryId && x.Id != step.Id).Select(x => x.Kind).ToListAsync();
            if (NoteRules.CheckKind(newKind, others) is string kindError)
                return kindError;
        }
        step.Name = clean!;
        step.Instruction = NoteRules.Line(instruction, NoteRules.MaxInstruction);
        step.Kind = newKind;
        if (isRequired is bool req)
            step.Required = req;
        // Part 9e: only photos are checked by the AI.
        step.Insight = newKind == NoteStepKind.Photo ? NoteRules.Line(insight, NoteRules.MaxInsight) : null;
        audit.Add("NoteStepChanged", step.Category!.Name + ": " + clean, companyId);
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Moves a step one place up (-1) or down (+1) in its plan.</summary>
    public async Task<string?> MoveStepAsync(int stepId, int by)
    {
        var step = await db.NoteSteps.FirstOrDefaultAsync(s => s.Id == stepId);
        if (step is null)
            return "Not found.";
        var steps = await db.NoteSteps.Where(s => s.CategoryId == step.CategoryId).OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToListAsync();
        var i = steps.FindIndex(s => s.Id == stepId);
        var j = i + (by < 0 ? -1 : 1);
        if (j < 0 || j >= steps.Count)
            return null;
        (steps[i], steps[j]) = (steps[j], steps[i]);
        for (var k = 0; k < steps.Count; k++)
            steps[k].SortOrder = k;
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Removes a step from the plan (photos already taken keep its name).</summary>
    public async Task<string?> RemoveStepAsync(int companyId, int stepId)
    {
        var step = await db.NoteSteps.Include(s => s.Category).FirstOrDefaultAsync(s => s.Id == stepId);
        if (step is null)
            return "Not found.";
        db.NoteSteps.Remove(step);
        audit.Add("NoteStepRemoved", step.Category!.Name + ": " + step.Name, companyId);
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>
    /// The category list as JSON for the note page script: id, name and the plan's steps (id, name, instruction; Part 9e:
    /// kind as a number and required).
    /// </summary>
    public static string PlansJson(IEnumerable<NoteCategory> categories) =>
        System.Text.Json.JsonSerializer.Serialize(categories.Select(c => new
        {
            id = c.Id,
            name = c.Name,
            steps = c.Steps.Select(s => new { id = s.Id, name = s.Name, instruction = s.Instruction ?? "", kind = (int)s.Kind, @required = s.Required }),
        }));

    public static string IdText(int id) => id.ToString(CultureInfo.InvariantCulture);
}
