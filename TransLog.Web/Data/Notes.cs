using System.ComponentModel.DataAnnotations;

namespace TransLog.Web.Data;

/// <summary>Part 9: what a note attachment is. Stored as a number; never reorder. Voice since 9c, Video since 9d.</summary>
public enum NoteAttachmentKind
{
    Photo = 0,
    Voice = 1,
    Video = 2,
}

/// <summary>
/// Part 9e: what a step of a category asks the driver for. Stored as a number; never reorder. Steps made before 9e are
/// photos.
/// </summary>
public enum NoteStepKind
{
    Photo = 0,
    Voice = 1,
    Video = 2,

    /// <summary>The phone's position when the driver taps "Add my location".</summary>
    Location = 3,

    /// <summary>A short typed answer ("Seal number").</summary>
    Text = 4,

    /// <summary>Yes or No ("Load strapped?").</summary>
    YesNo = 5,
}

/// <summary>Part 9: how a photo got its step. Stored as a number; never reorder.</summary>
public enum NoteStepSource
{
    /// <summary>Taken in that step of the category's plan.</summary>
    Plan = 0,

    /// <summary>Part 9b: the AI recognised it as that step (a free photo).</summary>
    Ai = 1,

    /// <summary>Part 9b: the driver confirmed the AI's match.</summary>
    Driver = 2,
}

/// <summary>
/// Part 9b: what the AI said about a note photo. Stored as a number; never reorder. Null on a photo = nothing to check
/// (office notes, a step without an insight, no steps to compare a free photo with, photos from before 9b).
/// </summary>
public enum NoteCheckResult
{
    /// <summary>In the queue: the background worker checks it soon.</summary>
    Waiting = 0,

    /// <summary>The photo shows what the insight asks for.</summary>
    Confirmed = 1,

    /// <summary>The photo does not show it (the driver may take it again in 9b2; never forced).</summary>
    NotConfirmed = 2,

    /// <summary>The AI could not tell (blurred, too dark, partly hidden).</summary>
    Unsure = 3,

    /// <summary>The AI was not available (no key, provider down after the retries) or could not answer. The note is complete.</summary>
    NotChecked = 4,

    /// <summary>A free photo that matches none of the steps: just an extra photo (nothing is shown).</summary>
    NoMatch = 5,
}

/// <summary>Part 9b2: the driver's answer to "This looks like <step>. Is it?". Stored as a number; never reorder.</summary>
public enum NoteDriverAnswer
{
    /// <summary>The photo took the step (StepSource Driver).</summary>
    Yes = 0,

    /// <summary>A plain extra photo: the AI's match and result no longer count.</summary>
    No = 1,
}

/// <summary>
/// Part 9a: a note category of a company (General, Damage, Breakdown, Load covered …). A category may carry a plan:
/// up to 5 photos to take, each with an instruction for the driver and (Part 9b) an insight the AI checks.
/// Never deleted, only switched off; Copy makes a new category from a proven one.
/// </summary>
public class NoteCategory
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    [MaxLength(50)]
    public string Name { get; set; } = "";

    public bool IsActive { get; set; } = true;

    public int SortOrder { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public int? UpdatedByUserId { get; set; }

    public List<NoteStep> Steps { get; set; } = [];
}

/// <summary>
/// Part 9a: one photo of a category's plan ("Trailer from the back"). Part 9e: one step of the category's workflow: a
/// photo, a voice note, a video, the location, a short text or Yes/No, optionally required. Configuration: removing a step
/// deletes the row; what was taken keeps the step's name (<see cref="NoteAttachment.StepName"/>, <see cref="NoteAnswer.StepName"/>).
/// </summary>
public class NoteStep
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int CategoryId { get; set; }

    public NoteCategory? Category { get; set; }

    /// <summary>Short name of the photo, for example "Trailer from the back".</summary>
    [MaxLength(80)]
    public string Name { get; set; } = "";

    /// <summary>What the driver is told before taking it ("Stand behind the trailer so the whole back is in the photo").</summary>
    [MaxLength(300)]
    public string? Instruction { get; set; }

    /// <summary>Part 9b: what the photo must show, checked by the AI ("The back flap is closed and strapped"). Photo steps only.</summary>
    [MaxLength(500)]
    public string? Insight { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Part 9e: what the step asks for (Photo for steps made before 9e).</summary>
    public NoteStepKind Kind { get; set; }

    /// <summary>
    /// Part 9e: a driver's note without it is still sent (nothing blocks a driver), but the office sees it flagged
    /// (<see cref="Note.MissingSteps"/>).
    /// </summary>
    public bool Required { get; set; }
}

/// <summary>
/// Part 9a: a note by a driver or the office: text, photos and the place it was made, optionally about a vehicle,
/// a driver and a slip. Nothing about a note is required except that it holds something. Never deleted, only removed.
/// </summary>
public class Note : IHasAddress
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    /// <summary>Made on the phone; the same key twice stores one note (the phone may send it again).</summary>
    public Guid ClientKey { get; set; }

    public int? CategoryId { get; set; }

    public NoteCategory? Category { get; set; }

    [MaxLength(2000)]
    public string? Text { get; set; }

    public int? VehicleId { get; set; }

    public Vehicle? Vehicle { get; set; }

    /// <summary>The driver it is about (a driver's own notes: himself).</summary>
    public int? DriverId { get; set; }

    public Driver? Driver { get; set; }

    /// <summary>The slip it is about (made from a slip page).</summary>
    public int? CaptureId { get; set; }

    public Capture? Capture { get; set; }

    public int CreatedByUserId { get; set; }

    /// <summary>True when a driver made it (from his phone).</summary>
    public bool ByDriver { get; set; }

    /// <summary>UTC. When it was made, by the phone's clock (a note can wait on the phone without signal).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC. When the server received it.</summary>
    public DateTime ReceivedAt { get; set; }

    /// <summary>Where it was made (drivers only, when the phone allowed it).</summary>
    public decimal? Latitude { get; set; }

    public decimal? Longitude { get; set; }

    /// <summary>Metres.</summary>
    public int? Accuracy { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? LocationTime { get; set; }

    // ---- Part 9g: the address of the location, filled in the background (Places/AddressFiller.cs) ----

    /// <summary>"P277/1, near Vondwe, Thulamela, Limpopo". Null = not looked up yet; "" = looked up, no address found there.</summary>
    [MaxLength(300)]
    public string? Address { get; set; }

    /// <summary>Which service gave the address (for the credit line under it).</summary>
    public AddressSource AddressSource { get; set; }

    /// <summary>UTC. When the address was filled; while <see cref="Address"/> is null: not before this time (lock or retry wait).</summary>
    public DateTime? AddressAt { get; set; }

    /// <summary>Failed tries (every service down or timed out); the filler gives up after 5.</summary>
    public int AddressTries { get; set; }

    /// <summary>When an office user first opened it (UTC); null = new / unviewed. "Mark unviewed" clears it.</summary>
    public DateTime? ViewedAt { get; set; }

    public int? ViewedByUserId { get; set; }

    /// <summary>When it was removed (UTC); null when not removed.</summary>
    public DateTime? RemovedAt { get; set; }

    public int? RemovedByUserId { get; set; }

    /// <summary>
    /// Part 9e: how many required steps of its category a driver's note was sent without (0 = complete, office notes always
    /// 0). Worked out when the note arrives, so a later change of the category does not change it.
    /// </summary>
    public int MissingCount { get; set; }

    /// <summary>Part 9e: their names, "Seal number, Trailer from the back" (null when none).</summary>
    [MaxLength(500)]
    public string? MissingSteps { get; set; }

    public List<NoteAttachment> Attachments { get; set; } = [];

    /// <summary>Part 9e: the answers to location, text and Yes/No steps.</summary>
    public List<NoteAnswer> Answers { get; set; } = [];
}

/// <summary>
/// Part 9e: the answer to a location, text or Yes/No step of a note (photos, voice notes and videos taken in a step are
/// <see cref="NoteAttachment"/>s with a StepId). One per step per note. Never sent to the AI.
/// </summary>
public class NoteAnswer : IHasAddress
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int NoteId { get; set; }

    public Note? Note { get; set; }

    /// <summary>The step it answers (no FK: steps can be removed).</summary>
    public int StepId { get; set; }

    /// <summary>The step's name when it was answered.</summary>
    [MaxLength(80)]
    public string StepName { get; set; } = "";

    public NoteStepKind Kind { get; set; }

    /// <summary>A text step's answer.</summary>
    [MaxLength(300)]
    public string? Text { get; set; }

    /// <summary>A Yes/No step's answer.</summary>
    public bool? YesNo { get; set; }

    /// <summary>A location step's position.</summary>
    public decimal? Latitude { get; set; }

    public decimal? Longitude { get; set; }

    /// <summary>Metres.</summary>
    public int? Accuracy { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? LocationTime { get; set; }

    // ---- Part 9g: the address of the location, filled in the background (Places/AddressFiller.cs) ----

    /// <summary>"P277/1, near Vondwe, Thulamela, Limpopo". Null = not looked up yet; "" = looked up, no address found there.</summary>
    [MaxLength(300)]
    public string? Address { get; set; }

    /// <summary>Which service gave the address (for the credit line under it).</summary>
    public AddressSource AddressSource { get; set; }

    /// <summary>UTC. When the address was filled; while <see cref="Address"/> is null: not before this time (lock or retry wait).</summary>
    public DateTime? AddressAt { get; set; }

    /// <summary>Failed tries (every service down or timed out); the filler gives up after 5.</summary>
    public int AddressTries { get; set; }

    /// <summary>The step's place in the plan when the note was sent.</summary>
    public int SortOrder { get; set; }
}

/// <summary>
/// Part 9a: a photo of a note; Part 9c: also a voice note; Part 9d: also a video (its still picture in ThumbPath). The file lives in the file store (notes/{company}/…), never in
/// the database.
/// </summary>
public class NoteAttachment
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int NoteId { get; set; }

    public Note? Note { get; set; }

    public NoteAttachmentKind Kind { get; set; }

    [MaxLength(200)]
    public string FilePath { get; set; } = "";

    [MaxLength(200)]
    public string? ThumbPath { get; set; }

    [MaxLength(50)]
    public string ContentType { get; set; } = "image/jpeg";

    public int Bytes { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    /// <summary>Part 9c: a voice note's length in seconds, as the phone measured it (at most 120); Part 9d: a video's (at most 30).</summary>
    public int? DurationSeconds { get; set; }

    public int SortOrder { get; set; }

    /// <summary>The plan step it was taken for (no FK: steps can be removed); null = an extra photo.</summary>
    public int? StepId { get; set; }

    /// <summary>The step's name when the photo was taken.</summary>
    [MaxLength(80)]
    public string? StepName { get; set; }

    public NoteStepSource? StepSource { get; set; }

    /// <summary>SHA-256 of the stored file, 64 hex characters.</summary>
    [MaxLength(64)]
    public string? Sha256 { get; set; }

    // ---- Part 9b: the AI check of this photo (background, like slips). Costs are shown only on SysAdmin pages. ----

    /// <summary>Null = nothing to check; Waiting = in the queue; otherwise the answer.</summary>
    public NoteCheckResult? AiResult { get; set; }

    /// <summary>The AI's short reason (or why it was not checked).</summary>
    [MaxLength(300)]
    public string? AiReason { get; set; }

    /// <summary>The step the photo was checked against: its own plan step, or the step the AI matched a free photo to.</summary>
    public int? AiStepId { get; set; }

    /// <summary>"Load covered › Trailer from the back" for a matched free photo; the step's name for a plan photo.</summary>
    [MaxLength(140)]
    public string? AiStepName { get; set; }

    /// <summary>The category of the matched step (9b2: a Yes gives a note without a category this one).</summary>
    public int? AiCategoryId { get; set; }

    /// <summary>The insight as it was checked (the company may change it later).</summary>
    [MaxLength(500)]
    public string? AiInsight { get; set; }

    public int AiAttempts { get; set; }

    /// <summary>UTC; not before this time (retries after a provider problem).</summary>
    public DateTime? AiNextTryAt { get; set; }

    /// <summary>UTC; taken by a worker until then.</summary>
    public DateTime? AiLockedUntil { get; set; }

    public int? AiPromptVersion { get; set; }

    public int? AiProviderId { get; set; }

    [MaxLength(100)]
    public string? AiModel { get; set; }

    public int? AiInputTokens { get; set; }

    public int? AiCachedTokens { get; set; }

    public int? AiOutputTokens { get; set; }

    public int? AiPriceId { get; set; }

    public bool? AiPeak { get; set; }

    public decimal? AiCostUsd { get; set; }

    public decimal? AiUsdToZar { get; set; }

    public decimal? AiCostZar { get; set; }

    /// <summary>UTC; when the AI answered (null when no call was made).</summary>
    public DateTime? AiReadAt { get; set; }

    public int? AiMilliseconds { get; set; }

    /// <summary>The AI's answer as it came (never edited).</summary>
    public string? AiRawJson { get; set; }

    // ---- Part 9b2: the driver's answer and Take it again ----

    /// <summary>The driver's answer to "This looks like <step>. Is it?" (free photos the AI matched); null = not answered.</summary>
    public NoteDriverAnswer? DriverAnswer { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? DriverAnsweredAt { get; set; }

    /// <summary>
    /// On a photo the driver took again: the photo it was taken again for (no FK). It has no step of its own and is
    /// checked against the old photo's step (AiStepId). At most one per photo (unique index).
    /// </summary>
    public int? RetakeOfId { get; set; }
}
