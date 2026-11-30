using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using TransLog.Web.Storage;

namespace TransLog.Web.Notes;

/// <summary>Part 9b: a plan step a photo can be checked against (only steps with an AI insight).</summary>
public sealed record NoteCandidate(int StepId, int CategoryId, string Category, string Step, string Insight)
{
    /// <summary>"Load covered › Trailer from the back".</summary>
    public string Label => Category + " › " + Step;
}

/// <summary>Part 9b: what one check gave. No database writes: the worker stores it, Test a photo only shows it.</summary>
public sealed class NoteCheckRead
{
    public ReadOutcome Outcome { get; set; }

    /// <summary>Why it could not be checked (provider problem, no provider, bad answer).</summary>
    public string? Message { get; set; }

    public NoteCheckResult Result { get; set; } = NoteCheckResult.NotChecked;

    public string? Reason { get; set; }

    /// <summary>The step it was checked against (the plan step, or the step the AI matched a free photo to).</summary>
    public NoteCandidate? Step { get; set; }

    public AiProvider? Provider { get; set; }

    public string? Model { get; set; }

    public int? PromptVersion { get; set; }

    public string SystemText { get; set; } = "";

    public string TaskText { get; set; } = "";

    public string? Json { get; set; }

    public AiTokens Tokens { get; set; }

    public AiCost? Cost { get; set; }

    public TimeSpan Total { get; set; }

    /// <summary>True when the AI answered (tokens were used).</summary>
    public bool Called { get; set; }
}

/// <summary>Part 9b: the rules of a note photo check (no database, tested alone).</summary>
public static class NoteCheckRules
{
    public const int MaxTokens = 300;

    public const int MaxReason = 300;

    /// <summary>Test a photo on Note categories: at most this many per company per South African day (each is a paid call).</summary>
    public const int TestsPerDay = 30;

    public const string TestAction = "NoteCheckTested";

    /// <summary>
    /// The steps a free photo can be matched to: the steps of the note's own category's plan with an insight, not already
    /// filled on this note. Part 9b2: a note whose category has no plan (General, Damage …) has none: no plan, no AI.
    /// </summary>
    public static List<NoteCandidate> Candidates(NoteCategory? noteCategory, ISet<int> filled)
    {
        var list = new List<NoteCandidate>();
        if (noteCategory is null)
            return list;
        foreach (var s in noteCategory.Steps.OrderBy(s => s.SortOrder).ThenBy(s => s.Id))
        {
            // Part 9e: only photo steps are checked.
            if (s.Kind != NoteStepKind.Photo || string.IsNullOrWhiteSpace(s.Insight) || filled.Contains(s.Id))
                continue;
            list.Add(new NoteCandidate(s.Id, noteCategory.Id, noteCategory.Name, s.Name, s.Insight.Trim()));
        }
        return list;
    }

    /// <summary>
    /// Part 9b2: the driver is asked "This looks like <step>. Is it?": a free photo (not a retake) the AI matched to a step
    /// of the note's category, not answered yet, and that step has no photo yet.
    /// </summary>
    public static bool AsksIsIt(NoteAttachment a, int? noteCategoryId, ISet<int> filled) =>
        a.StepId is null && a.RetakeOfId is null && a.DriverAnswer is null
        && a.AiStepId is int step && !filled.Contains(step)
        && a.AiCategoryId is not null && a.AiCategoryId == noteCategoryId
        && (a.AiResult is NoteCheckResult.Confirmed or NoteCheckResult.NotConfirmed or NoteCheckResult.Unsure);

    /// <summary>
    /// Part 9b2: "Take it again?" is offered once for a photo in a step that is Not confirmed or Unsure (never for a retake,
    /// never twice).
    /// </summary>
    public static bool OffersRetake(NoteAttachment a, bool alreadyRetaken) =>
        !alreadyRetaken && a.RetakeOfId is null && a.StepId is not null && a.AiStepId is not null && IsRemark(a.AiResult);

    /// <summary>
    /// Part 9b2: a photo counts as an AI remark for the office: Not confirmed or Unsure, unless the driver said it is not
    /// that step, or its retake was Confirmed.
    /// </summary>
    public static bool CountsAsRemark(NoteCheckResult? result, NoteDriverAnswer? answer, NoteCheckResult? retake) =>
        IsRemark(result) && answer != NoteDriverAnswer.No && retake != NoteCheckResult.Confirmed;

    /// <summary>The question for a photo taken in a plan step.</summary>
    public static string PlanText(NoteCandidate step) =>
        "This photo was taken for this step:\n" + Line(1, step.Step, step.Insight) +
        "\n\nCheck the photo against what it must show. Answer with \"step\": \"s1\" and \"match\": \"high\".";

    /// <summary>The question for a free photo: pick a step (or none), then check it.</summary>
    public static string FreeText(IReadOnlyList<NoteCandidate> candidates)
    {
        var sb = new StringBuilder("Which of these steps is this photo meant for? Pick one, or none:\n");
        for (var i = 0; i < candidates.Count; i++)
            sb.Append(Line(i + 1, candidates[i].Label, candidates[i].Insight)).Append('\n');
        sb.Append("\nThen check the photo against what that step must show.");
        return sb.ToString();
    }

    private static string Line(int n, string name, string insight) =>
        "- s" + n.ToString(CultureInfo.InvariantCulture) + ": " + name + ". It must show: " + insight;

    /// <summary>
    /// Reads {"step", "match", "result", "reason"}. A plan photo always keeps its step. A free photo with no step, an
    /// unknown step or a low match is <see cref="NoteCheckResult.NoMatch"/>. A missing or odd result is Unsure.
    /// </summary>
    public static (NoteCheckResult Result, string? Reason, NoteCandidate? Step) Read(string json, NoteCandidate? plan, IReadOnlyList<NoteCandidate> candidates)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return (NoteCheckResult.Unsure, null, plan);
        var reason = Clean(Text(root, "reason"));
        var step = plan;
        if (plan is null)
        {
            var id = Text(root, "step")?.Trim().ToLowerInvariant();
            var match = Text(root, "match")?.Trim().ToLowerInvariant();
            if (id is null || !id.StartsWith('s') || !int.TryParse(id.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                || n < 1 || n > candidates.Count || match is "low")
                return (NoteCheckResult.NoMatch, null, null);
            step = candidates[n - 1];
        }
        return (Result(Text(root, "result")), reason, step);
    }

    /// <summary>"confirmed" / "not_confirmed" / "unsure" (also "yes", "no", "not confirmed"); anything else is Unsure.</summary>
    public static NoteCheckResult Result(string? text) =>
        (text ?? "").Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_') switch
        {
            "confirmed" or "yes" or "ok" => NoteCheckResult.Confirmed,
            "not_confirmed" or "no" or "notconfirmed" => NoteCheckResult.NotConfirmed,
            _ => NoteCheckResult.Unsure,
        };

    /// <summary>A remark for the office: the photo is not confirmed, or the AI was not sure.</summary>
    public static bool IsRemark(NoteCheckResult? r) => r is NoteCheckResult.NotConfirmed or NoteCheckResult.Unsure;

    public static string Label(NoteCheckResult r) => r switch
    {
        NoteCheckResult.Waiting => "Being checked",
        NoteCheckResult.Confirmed => "Confirmed",
        NoteCheckResult.NotConfirmed => "Not confirmed",
        NoteCheckResult.Unsure => "Unsure",
        NoteCheckResult.NotChecked => "Not checked",
        _ => "",
    };

    /// <summary>Bootstrap badge colours.</summary>
    public static string Badge(NoteCheckResult r) => r switch
    {
        NoteCheckResult.Confirmed => "text-bg-success",
        NoteCheckResult.NotConfirmed => "text-bg-danger",
        NoteCheckResult.Unsure => "text-bg-warning",
        _ => "text-bg-light border",
    };

    public static string Icon(NoteCheckResult r) => r switch
    {
        NoteCheckResult.Waiting => "hourglass-split",
        NoteCheckResult.Confirmed => "check-lg",
        NoteCheckResult.NotConfirmed => "x-lg",
        NoteCheckResult.Unsure => "question-circle",
        _ => "exclamation-triangle",
    };

    /// <summary>The waits after a provider problem (2, 10 and 30 minutes); the 4th problem leaves it Not checked.</summary>
    public static TimeSpan[] RetryWaits => CaptureReader.RetryWaits;

    public static int MaxAttempts => RetryWaits.Length + 1;

    /// <summary>
    /// What a check does to the photo. A provider problem waits and tries again (the 4th time: Not checked). No provider
    /// or an answer that cannot be used: Not checked at once. The note is never held up.
    /// </summary>
    public static void Apply(NoteAttachment a, NoteCheckRead r, DateTime now)
    {
        a.AiLockedUntil = null;
        if (r.Outcome == ReadOutcome.ProviderProblem)
        {
            a.AiAttempts++;
            if (a.AiAttempts < MaxAttempts)
            {
                a.AiNextTryAt = now + RetryWaits[a.AiAttempts - 1];
                a.AiReason = Cut("Waiting: " + r.Message);
                return;
            }
        }
        a.AiNextTryAt = null;
        a.AiPromptVersion = r.PromptVersion;
        if (r.Called)
        {
            a.AiProviderId = r.Provider?.Id;
            a.AiModel = r.Model is null ? null : Cut(r.Model, 100);
            a.AiInputTokens = r.Tokens.Input;
            a.AiCachedTokens = r.Tokens.Cached;
            a.AiOutputTokens = r.Tokens.Output;
            a.AiPriceId = r.Cost?.PriceId;
            a.AiPeak = r.Cost?.Peak;
            a.AiCostUsd = r.Cost?.Usd;
            a.AiUsdToZar = r.Cost?.UsdToZar;
            a.AiCostZar = r.Cost?.Zar;
            a.AiReadAt = now;
            a.AiMilliseconds = (int)Math.Min(int.MaxValue, r.Total.TotalMilliseconds);
            a.AiRawJson = r.Json;
        }

        if (r.Outcome != ReadOutcome.Read)
        {
            a.AiResult = NoteCheckResult.NotChecked;
            a.AiReason = r.Outcome switch
            {
                ReadOutcome.NoProvider => "The AI was not available.",
                ReadOutcome.ProviderProblem => Cut("The AI did not answer (" + r.Message + ")."),
                _ => "The AI could not answer.",
            };
            return;
        }

        a.AiResult = r.Result;
        a.AiReason = r.Result == NoteCheckResult.NoMatch ? null : r.Reason;
        if (r.Step is not null && r.Result != NoteCheckResult.NoMatch)
        {
            a.AiStepId = r.Step.StepId;
            a.AiCategoryId = r.Step.CategoryId;
            // A matched free photo: "Category › Step"; a plan photo or a retake (Part 9b2): the step's name.
            a.AiStepName = Cut(a.StepId is null && a.RetakeOfId is null ? r.Step.Label : r.Step.Step, 140);
            a.AiInsight = Cut(r.Step.Insight, 500);
        }
    }

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;
        var t = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Cut(t);
    }

    private static string Cut(string s, int max = MaxReason) => s.Length <= max ? s : s[..max].TrimEnd();

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => "yes",
                JsonValueKind.False => "no",
                _ => v.GetRawText(),
            }
            : null;
}

/// <summary>
/// Part 9b: checks one note photo with the company's AI provider: one upload and one call (retried once after a bad
/// answer), then the file is deleted. The SysAdmin Task prompt <c>note_check</c> is the system message; the step and its
/// insight (or the list of steps for a free photo) are the question. No database writes.
/// </summary>
public class NoteChecker(AppDbContext db, AiProviders providers, AiKeys keys, IVisionClientFactory factory)
{
    public async Task<NoteCheckRead> CheckAsync(int companyId, byte[] photo, NoteCandidate? plan, IReadOnlyList<NoteCandidate> candidates,
        CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var r = new NoteCheckRead { Step = plan };
        try
        {
            await RunAsync(r, companyId, photo, plan, candidates, ct);
        }
        finally
        {
            r.Total = watch.Elapsed;
        }
        return r;
    }

    private async Task RunAsync(NoteCheckRead r, int companyId, byte[] photo, NoteCandidate? plan, IReadOnlyList<NoteCandidate> candidates, CancellationToken ct)
    {
        var entry = await db.CaptureTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Key == PromptRules.NoteCheckKey && t.Scope == PromptScope.Global && t.IsActive, ct);
        r.SystemText = entry?.Prompt ?? PromptSeeds.All().Single(s => s.Key == PromptRules.NoteCheckKey).Prompt;
        r.PromptVersion = entry?.CurrentVersion;
        r.TaskText = plan is not null ? NoteCheckRules.PlanText(plan) : NoteCheckRules.FreeText(candidates);

        var provider = (await providers.ForCompanyAsync(companyId)).Provider;
        var apiKey = provider is null ? null : keys.KeyFor(provider);
        var client = provider is null || apiKey is null ? null : factory.Create(provider, apiKey);
        if (provider is null || client is null)
        {
            r.Outcome = ReadOutcome.NoProvider;
            r.Message = "No AI provider that is on and has a working API key.";
            return;
        }
        r.Provider = provider;
        r.Model = provider.Model;
        var at = DateTime.UtcNow;
        var price = await AiPricing.FindAsync(db, provider.Id, provider.Model, at);
        var rate = await PlatformSettings.UsdToZarAsync(db);

        var upload = await client.UploadAsync(photo, ct);
        if (!upload.Ok)
        {
            r.Outcome = upload.Failure == VisionFailure.Refused ? ReadOutcome.CouldNotRead : ReadOutcome.ProviderProblem;
            r.Message = upload.Error;
            return;
        }
        try
        {
            var answer = await client.AskAsync(r.SystemText, upload.FileId!, r.TaskText, NoteCheckRules.MaxTokens, ct);
            var tokens = answer.Tokens;
            if (answer.Failure == VisionFailure.BadAnswer)
            {
                answer = await client.AskAsync(r.SystemText, upload.FileId!, r.TaskText, NoteCheckRules.MaxTokens, ct);
                tokens = new AiTokens(tokens.Input + answer.Tokens.Input, tokens.Cached + answer.Tokens.Cached, tokens.Output + answer.Tokens.Output);
            }
            r.Tokens = tokens;
            r.Called = tokens.Input + tokens.Output > 0 || answer.Ok;
            r.Json = answer.Json;
            if (price is not null && r.Called)
                r.Cost = AiPricing.Cost(price, tokens, at, rate);
            if (!answer.Ok)
            {
                r.Outcome = answer.Failure == VisionFailure.Provider ? ReadOutcome.ProviderProblem : ReadOutcome.CouldNotRead;
                r.Message = answer.Error;
                return;
            }
            try
            {
                var (result, reason, step) = NoteCheckRules.Read(answer.Json!, plan, candidates);
                r.Result = result;
                r.Reason = reason;
                r.Step = step;
                r.Outcome = ReadOutcome.Read;
            }
            catch (JsonException)
            {
                r.Outcome = ReadOutcome.CouldNotRead;
                r.Message = "The answer was not a json object.";
            }
        }
        finally
        {
            await client.DeleteAsync(upload.FileId!, CancellationToken.None);
        }
    }
}

/// <summary>
/// Part 9b: the queue of note photos to check, run by the background worker after the slips. The attachment row is the
/// queue (AiResult Waiting, AiNextTryAt, AiLockedUntil). Runs without a login, so every query ignores the tenant filter.
/// </summary>
public class NotePhotoReader(AppDbContext db, NoteChecker checker, IFileStore files, CaptureLive live)
{
    public static Expression<Func<NoteAttachment, bool>> Waiting(DateTime now) => a =>
        a.AiResult == NoteCheckResult.Waiting
        && (a.AiNextTryAt == null || a.AiNextTryAt <= now)
        && (a.AiLockedUntil == null || a.AiLockedUntil < now);

    /// <summary>Takes the oldest waiting photo (null when there is none). Safe when two copies of the app run.</summary>
    public async Task<int?> ClaimAsync(CancellationToken ct = default)
    {
        for (var i = 0; i < 3; i++)
        {
            var now = DateTime.UtcNow;
            var id = await db.NoteAttachments.IgnoreQueryFilters().AsNoTracking()
                .Where(Waiting(now))
                .OrderBy(a => a.Id)
                .Select(a => (int?)a.Id)
                .FirstOrDefaultAsync(ct);
            if (id is null)
                return null;
            DateTime? until = now + CaptureReader.LockTime;
            var taken = await db.NoteAttachments.IgnoreQueryFilters()
                .Where(a => a.Id == id)
                .Where(Waiting(now))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AiLockedUntil, until), ct);
            if (taken == 1)
                return id;
        }
        return null;
    }

    /// <summary>Checks a claimed photo and stores the answer. Returns the result (null when it was no longer waiting).</summary>
    public async Task<NoteCheckResult?> ProcessAsync(int attachmentId, CancellationToken ct = default)
    {
        var a = await db.NoteAttachments.IgnoreQueryFilters().Include(x => x.Note)
            .FirstOrDefaultAsync(x => x.Id == attachmentId, ct);
        if (a is null || a.AiResult != NoteCheckResult.Waiting || a.Note is null)
            return null;
        var note = a.Note;

        if (note.RemovedAt is not null)
            return await DoneAsync(a, note, null, null);

        var categories = await db.NoteCategories.IgnoreQueryFilters().AsNoTracking().Include(c => c.Steps)
            .Where(c => c.CompanyId == a.CompanyId)
            .ToListAsync(ct);
        NoteCandidate? plan = null;
        var candidates = new List<NoteCandidate>();
        // Part 9b2: a retake has no step of its own; it is checked against the old photo's step.
        var planStep = a.StepId ?? (a.RetakeOfId is not null ? a.AiStepId : null);
        if (planStep is int stepId)
        {
            var step = categories.SelectMany(c => c.Steps).FirstOrDefault(s => s.Id == stepId);
            var cat = step is null ? null : categories.First(c => c.Id == step.CategoryId);
            if (step is null || string.IsNullOrWhiteSpace(step.Insight))
                return await DoneAsync(a, note, null, null); // the step or its insight was removed meanwhile: nothing to check
            plan = new NoteCandidate(step.Id, cat!.Id, cat.Name, step.Name, step.Insight.Trim());
        }
        else
        {
            var filled = await db.NoteAttachments.IgnoreQueryFilters()
                .Where(x => x.NoteId == a.NoteId && x.CompanyId == a.CompanyId && x.Id != a.Id && x.StepId != null)
                .Select(x => x.StepId!.Value).ToListAsync(ct);
            candidates = NoteCheckRules.Candidates(categories.FirstOrDefault(c => c.Id == note.CategoryId), new HashSet<int>(filled));
            if (candidates.Count == 0)
                return await DoneAsync(a, note, null, null);
        }

        var photo = await ReadFileAsync(a.FilePath, ct);
        if (photo is null)
            return await DoneAsync(a, note, NoteCheckResult.NotChecked, "The photo file is missing.");

        var read = await checker.CheckAsync(a.CompanyId, photo, plan, candidates, ct);
        NoteCheckRules.Apply(a, read, DateTime.UtcNow);
        await db.SaveChangesAsync(CancellationToken.None);
        if (a.AiResult != NoteCheckResult.Waiting)
            await live.NoteCheckedAsync(a.CompanyId, note.Id, note.CreatedByUserId);
        return a.AiResult;
    }

    private async Task<NoteCheckResult?> DoneAsync(NoteAttachment a, Note note, NoteCheckResult? result, string? reason)
    {
        a.AiResult = result;
        a.AiReason = reason;
        a.AiLockedUntil = null;
        a.AiNextTryAt = null;
        await db.SaveChangesAsync(CancellationToken.None);
        await live.NoteCheckedAsync(a.CompanyId, note.Id, note.CreatedByUserId);
        return result;
    }

    private async Task<byte[]?> ReadFileAsync(string path, CancellationToken ct)
    {
        await using var stream = files.OpenRead(path);
        if (stream is null)
            return null;
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        return ms.ToArray();
    }
}
