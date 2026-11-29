using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Captures;

/// <summary>Part 7a: one photo check as it is put to the AI in step 2 (as "check_1", "check_2", … in this order).</summary>
public sealed record PhotoCheckAsk(int Id, string Question, bool AskRetake);

/// <summary>Part 7a: one photo check as asked and answered on a slip (stored in <see cref="Capture.PhotoChecksJson"/>).</summary>
public sealed class PhotoCheckAnswer
{
    public int Id { get; set; }

    /// <summary>The question as it was asked (an edited question never changes old answers).</summary>
    public string Question { get; set; } = "";

    public bool AskRetake { get; set; }

    /// <summary>yes, no or unsure (a missing or odd answer counts as unsure).</summary>
    public string Answer { get; set; } = PhotoCheckRules.Unsure;

    public string? Reason { get; set; }

    [JsonIgnore]
    public bool Passed => Answer == PhotoCheckRules.Yes;
}

/// <summary>One slip type with the company's photo checks for it (the Photo checks pages).</summary>
public sealed record PhotoCheckGroup(string TypeKey, string TypeName, bool TypeInUse, List<PhotoCheck> Checks);

/// <summary>What the shared partial _PhotoChecks needs: the groups and the page address its forms post to.</summary>
public sealed record PhotoChecksView(List<PhotoCheckGroup> Groups, string Url, string? Message, string? Error, string? OpenType);

/// <summary>Part 7a: the rules for photo checks, without the database (tested on their own).</summary>
public static class PhotoCheckRules
{
    public const string Yes = "yes";
    public const string No = "no";
    public const string Unsure = "unsure";

    /// <summary>At most this many checks per type and company (keeps the step 2 prompt short).</summary>
    public const int MaxPerType = 5;

    public const int MaxQuestion = 300;

    public const int MaxReason = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Clean(string? question) =>
        string.Join(' ', (question ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The problem with a question, or null.</summary>
    public static string? Check(string question)
    {
        if (question.Length == 0)
            return "Type the question, for example \"Is an open diesel cap visible?\".";
        if (question.Length > MaxQuestion)
            return $"The question can have at most {MaxQuestion} characters.";
        return null;
    }

    /// <summary>"Yes", "NO.", "not sure" → yes, no, unsure.</summary>
    public static string Answer(string? text)
    {
        var t = (text ?? "").Trim().Trim('.', '!').ToLowerInvariant();
        return t switch
        {
            "yes" or "y" or "true" => Yes,
            "no" or "n" or "false" => No,
            _ => Unsure,
        };
    }

    public static string? ToJson(IReadOnlyCollection<PhotoCheckAnswer> answers) =>
        answers.Count == 0 ? null : JsonSerializer.Serialize(answers, Json);

    public static List<PhotoCheckAnswer> FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<PhotoCheckAnswer>>(json, Json) ?? new List<PhotoCheckAnswer>();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The check line for a failed answer: Photo check "Is …?": no (only the slip is in the photo).</summary>
    public static string Line(PhotoCheckAnswer a) =>
        $"Photo check \"{a.Question}\": {a.Answer}" + (string.IsNullOrWhiteSpace(a.Reason) ? "." : $" ({a.Reason.Trim().TrimEnd('.')}).");

    /// <summary>
    /// The checks the driver is asked to retake for: failed, with ask retake on. Asked once only: never on a slip
    /// that is itself a retake, and never on office uploads (no driver at the camera).
    /// </summary>
    public static List<PhotoCheckAnswer> RetakeFor(IEnumerable<PhotoCheckAnswer> answers, bool isRetake, bool office) =>
        isRetake || office ? new List<PhotoCheckAnswer>() : answers.Where(a => a.AskRetake && !a.Passed).ToList();

    /// <summary>The text the driver sees: "Please photograph it again: Is an open diesel cap visible?"</summary>
    public static string RetakeText(IReadOnlyList<PhotoCheckAnswer> failed) =>
        "Please photograph it again: " + string.Join(" ", failed.Select(a => Ended(a.Question)));

    private static string Ended(string question)
    {
        var q = question.Trim();
        return q.EndsWith('?') || q.EndsWith('.') ? q : q + ".";
    }
}

/// <summary>
/// Part 7a: the company's photo checks (Company ▾ › Photo checks for Owner and Admin, SysAdmin › company › Photo checks).
/// Every change goes to the company's activity log. Queries name the company, so SysAdmin pages (no company in the
/// login) and the background reader work too.
/// </summary>
public class PhotoChecks(AppDbContext db, AuditLogger audit, IHttpContextAccessor http)
{
    /// <summary>The active checks for one type of one company, in order, as put to the AI (at most <see cref="PhotoCheckRules.MaxPerType"/>).</summary>
    public static async Task<List<PhotoCheckAsk>> ForTypeAsync(AppDbContext context, int companyId, string typeKey, CancellationToken ct = default) =>
        await context.PhotoChecks.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.TypeKey == typeKey && x.IsActive)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Take(PhotoCheckRules.MaxPerType)
            .Select(x => new PhotoCheckAsk(x.Id, x.Question, x.AskRetake))
            .ToListAsync(ct);

    private IQueryable<PhotoCheck> Of(int companyId) => db.PhotoChecks.IgnoreQueryFilters().Where(x => x.CompanyId == companyId);

    /// <summary>Every type the company has (effective prompts), each with its checks; checks of types it no longer has come last.</summary>
    public async Task<List<PhotoCheckGroup>> GroupsAsync(int companyId)
    {
        var types = (await PromptSet.ForCompanyAsync(db, companyId)).Types;
        var checks = await Of(companyId).AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
        var groups = types.Select(t => new PhotoCheckGroup(t.Key, t.Name, true, checks.Where(c => c.TypeKey == t.Key).ToList())).ToList();
        var known = types.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var g in checks.Where(c => !known.Contains(c.TypeKey)).GroupBy(c => c.TypeKey))
            groups.Add(new PhotoCheckGroup(g.Key, g.Key, false, g.ToList()));
        return groups;
    }

    /// <summary>Adds a check; returns the problem or null.</summary>
    public async Task<string?> AddAsync(int companyId, string? typeKey, string? question, bool askRetake)
    {
        var q = PhotoCheckRules.Clean(question);
        if (PhotoCheckRules.Check(q) is string error)
            return error;
        var types = (await PromptSet.ForCompanyAsync(db, companyId)).Types;
        var type = types.FirstOrDefault(t => t.Key == typeKey);
        if (type is null)
            return "Choose one of the company's slip types.";
        var existing = await Of(companyId).Where(x => x.TypeKey == type.Key).ToListAsync();
        if (existing.Count(x => x.IsActive) >= PhotoCheckRules.MaxPerType)
            return $"{type.Name} already has {PhotoCheckRules.MaxPerType} checks that are on. Switch one off or remove it first.";
        if (existing.Any(x => string.Equals(x.Question, q, StringComparison.OrdinalIgnoreCase)))
            return "This question is already in the list.";

        var now = DateTime.UtcNow;
        db.PhotoChecks.Add(new PhotoCheck
        {
            CompanyId = companyId,
            TypeKey = type.Key,
            Question = q,
            AskRetake = askRetake,
            IsActive = true,
            SortOrder = existing.Count == 0 ? 1 : existing.Max(x => x.SortOrder) + 1,
            CreatedAt = now,
            UpdatedAt = now,
            UpdatedByUserId = http.HttpContext?.User.GetUserId(),
        });
        audit.Add("PhotoCheckAdded", $"{type.Name}: {q}{(askRetake ? " (ask to retake)" : "")}", companyId);
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Changes the question, ask retake and on/off; returns the problem or null ("not found" for another company's check).</summary>
    public async Task<string?> UpdateAsync(int companyId, int id, string? question, bool askRetake, bool isActive)
    {
        var check = await Of(companyId).FirstOrDefaultAsync(x => x.Id == id);
        if (check is null)
            return "Not found.";
        var q = PhotoCheckRules.Clean(question);
        if (PhotoCheckRules.Check(q) is string error)
            return error;
        if (isActive && !check.IsActive
            && await Of(companyId).CountAsync(x => x.TypeKey == check.TypeKey && x.IsActive && x.Id != id) >= PhotoCheckRules.MaxPerType)
            return $"This type already has {PhotoCheckRules.MaxPerType} checks that are on. Switch one off first.";

        var changes = new List<string>();
        if (check.Question != q) changes.Add($"question \"{check.Question}\" → \"{q}\"");
        if (check.AskRetake != askRetake) changes.Add(askRetake ? "ask to retake on" : "ask to retake off");
        if (check.IsActive != isActive) changes.Add(isActive ? "on" : "off");
        if (changes.Count == 0)
            return null;
        check.Question = q;
        check.AskRetake = askRetake;
        check.IsActive = isActive;
        check.UpdatedAt = DateTime.UtcNow;
        check.UpdatedByUserId = http.HttpContext?.User.GetUserId();
        audit.Add("PhotoCheckChanged", $"{check.TypeKey}: {string.Join(", ", changes)}", companyId);
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Removes a check. Slips already read keep the question and answer they got.</summary>
    public async Task<string?> RemoveAsync(int companyId, int id)
    {
        var check = await Of(companyId).FirstOrDefaultAsync(x => x.Id == id);
        if (check is null)
            return "Not found.";
        db.PhotoChecks.Remove(check);
        audit.Add("PhotoCheckRemoved", $"{check.TypeKey}: {check.Question}", companyId);
        await db.SaveChangesAsync();
        return null;
    }
}
