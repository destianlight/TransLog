using System.ComponentModel.DataAnnotations;

namespace TransLog.Web.Data;

/// <summary>Where a capture is in its life. Stored as a number; never reorder.</summary>
public enum CaptureStatus
{
    Uploading = 0,

    /// <summary>Received and waiting for the AI to read it (Part 5).</summary>
    Processing = 1,

    NeedsReview = 2,
    Approved = 3,
    Rejected = 4,
    Failed = 5,

    /// <summary>Part 5b2: removed by the driver or the office (a mistake, wrong photo, duplicate). Never read, never counted;
    /// the photo stays. The office can restore it.</summary>
    Removed = 6,
}

/// <summary>How a photo got into TransLog. Stored as a number; never reorder.</summary>
public enum ImageSource
{
    /// <summary>Taken with the TransLog camera page or the phone's own camera.</summary>
    Camera = 0,

    /// <summary>Picked from the phone's gallery (could be an older photo).</summary>
    Gallery = 1,

    /// <summary>Added by an office user (Part 4b).</summary>
    Office = 2,
}

/// <summary>Who turned the photo. Stored as a number; never reorder.</summary>
public enum RotatedBy
{
    Driver = 0,
    Ai = 1,
    Reviewer = 2,

    /// <summary>Turned by the office user before uploading (Part 4b).</summary>
    Office = 3,
}

/// <summary>
/// One scan: a slip, ticket, odometer or receipt. One generic table for every type (Part 4a holds only the capture side;
/// the type, AI and review columns come in Parts 5 and 6). Never deleted.
/// </summary>
public class Capture
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    /// <summary>
    /// Made on the phone for each photo. A retry or a double tap sends the same key, so the same photo is never stored twice.
    /// Unique per company.
    /// </summary>
    public Guid ClientKey { get; set; }

    /// <summary>The driver's linked vehicle when the photo was sent; empty when they had none (the reviewer sets it).</summary>
    public int? VehicleId { get; set; }

    public Vehicle? Vehicle { get; set; }

    public int? DriverId { get; set; }

    public Driver? Driver { get; set; }

    /// <summary>The login that sent it (the driver, or an office user: Part 4b office capture).</summary>
    public int CapturedByUserId { get; set; }

    /// <summary>UTC. When the photo was taken, by the phone's clock (a photo can wait on the phone without signal).</summary>
    public DateTime CapturedAt { get; set; }

    /// <summary>UTC. When the server received it.</summary>
    public DateTime ReceivedAt { get; set; }

    public CaptureStatus Status { get; set; } = CaptureStatus.Processing;

    public List<CaptureImage> Images { get; set; } = [];

    // ---- Part 5a2b2: what the AI read (filled by the background worker) ----

    /// <summary>The detected type (null until read, or when the type was not sure).</summary>
    public int? CaptureTypeId { get; set; }

    public CaptureType? CaptureType { get; set; }

    /// <summary>Step 1's confidence in the type: high, medium or low.</summary>
    [MaxLength(10)]
    public string? TypeConfidence { get; set; }

    /// <summary>Slip date: the transaction date printed on the slip (South African date, no time zone).</summary>
    public DateOnly? EventDate { get; set; }

    // Core fields; each type relabels them (Quantity is litres on a fuel slip, net kg on a weighbridge ticket).
    public decimal? Amount { get; set; }

    public decimal? Quantity { get; set; }

    public decimal? Odometer { get; set; }

    [MaxLength(100)]
    public string? ReferenceNo { get; set; }

    [MaxLength(200)]
    public string? Vendor { get; set; }

    /// <summary>Step 1's answer as received.</summary>
    public string? DetectRawJson { get; set; }

    /// <summary>Step 2's answer as received; never edited (compared with DataJson later for accuracy).</summary>
    public string? AiRawJson { get; set; }

    /// <summary>The values as {"key": "value"}: starts as the AI's values, edited by the reviewer (Part 6).</summary>
    public string? DataJson { get; set; }

    /// <summary>Why the slip needs a look ("Type not sure", "Could not be read: …") or why it still waits.</summary>
    [MaxLength(500)]
    public string? ErrorMessage { get; set; }

    // Prompt versions used.
    public int? SystemVersion { get; set; }

    public int? DetectVersion { get; set; }

    public int? TypeVersion { get; set; }

    // Provider, tokens and cost (estimates from the tokens the AI reports).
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

    /// <summary>When the AI finished (UTC) and how long the whole read took.</summary>
    public DateTime? AiReadAt { get; set; }

    public int? AiMilliseconds { get; set; }

    // The queue: a capture with Status Processing is waiting to be read (no separate job table).

    /// <summary>Reads that ended in a provider problem (no answer, 429, 5xx …); after 4 the slip goes to review.</summary>
    public int AiAttempts { get; set; }

    /// <summary>Not read again before this time (UTC); null = as soon as possible.</summary>
    public DateTime? AiNextTryAt { get; set; }

    /// <summary>Taken by a worker until this time (UTC); a read that stopped half way is picked up again after it.</summary>
    public DateTime? AiLockedUntil { get; set; }

    // ---- Part 5b2: soft delete ----

    /// <summary>When it was removed (UTC); null when not removed.</summary>
    public DateTime? RemovedAt { get; set; }

    public int? RemovedByUserId { get; set; }

    /// <summary>The status before it was removed; Restore puts it back.</summary>
    public CaptureStatus? StatusBeforeRemove { get; set; }

    // ---- Part 5c1: checks (validation rules) ----

    /// <summary>When the checks last ran (UTC); null = not yet (slips from before 5c are checked once by the worker).</summary>
    public DateTime? ChecksAt { get; set; }

    /// <summary>What the checks found the last time they ran (replaced every time).</summary>
    public List<CaptureFlag> Flags { get; set; } = [];

    // ---- Part 6a: the office review ----

    /// <summary>When the office approved or rejected it (UTC); null while it waits.</summary>
    public DateTime? ReviewedAt { get; set; }

    public int? ReviewedByUserId { get; set; }

    /// <summary>Why it was rejected (null when approved or not reviewed).</summary>
    public RejectReason? RejectReason { get; set; }

    /// <summary>The reviewer's words with a reject (shown to the driver).</summary>
    [MaxLength(300)]
    public string? ReviewNote { get; set; }

    /// <summary>Part 6b: the office chose the type (the slip is read again with it, step 1 skipped).</summary>
    public int? TypeChosenByUserId { get; set; }

    // ---- Part 7a: category, photo checks, retake ----

    /// <summary>The category from the type's list (the AI's pick, or the office's or driver's choice); null = none.</summary>
    [MaxLength(50)]
    public string? Category { get; set; }

    /// <summary>What the AI suggested when no category of the list fitted (listed on SysAdmin › Category suggestions).</summary>
    [MaxLength(50)]
    public string? CategorySuggestion { get; set; }

    /// <summary>The company's photo checks as asked and answered in step 2 (json list of <see cref="TransLog.Web.Captures.PhotoCheckAnswer"/>).</summary>
    public string? PhotoChecksJson { get; set; }

    /// <summary>This slip is a retake of that slip (the driver tapped "Photograph it again"). No FK, set by TransLog.</summary>
    public int? RetakeOfCaptureId { get; set; }

    /// <summary>This slip was replaced by that retake (it went to Removed). No FK, set by TransLog.</summary>
    public int? ReplacedByCaptureId { get; set; }
}

/// <summary>Part 6a: why the office rejected a slip. Stored as a number; never reorder.</summary>
public enum RejectReason
{
    /// <summary>Not a slip (a wheel, a selfie, a blank page).</summary>
    NotASlip = 0,

    /// <summary>Cannot be read: the driver is asked to photograph it again.</summary>
    Retake = 1,

    /// <summary>The same slip was sent before.</summary>
    Duplicate = 2,

    /// <summary>Anything else; the note says what.</summary>
    Other = 3,
}

/// <summary>Part 5c1: how serious a check result is. Stored as a number; never reorder.</summary>
public enum CheckLevel
{
    /// <summary>Needs a look (orange): a duplicate, a date after the photo, an unknown registration, a missing value.</summary>
    Check = 0,

    /// <summary>Good to know (grey): an old slip.</summary>
    Note = 1,
}

/// <summary>
/// Part 5c1: one thing the checks found on a slip ("Possible duplicate of #12"). Worked out from the slip's values, so
/// the rows of a slip are replaced each time its checks run (the only rows TransLog deletes). The slip is never changed.
/// </summary>
public class CaptureFlag
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int CaptureId { get; set; }

    public Capture? Capture { get; set; }

    /// <summary>Which rule (see <c>CheckRules</c>): same_photo, same_slip, slip_date, old_slip, registration, required.</summary>
    [MaxLength(40)]
    public string Rule { get; set; } = "";

    /// <summary>The field it is about, when there is one.</summary>
    [MaxLength(40)]
    public string? FieldKey { get; set; }

    public CheckLevel Level { get; set; }

    [MaxLength(300)]
    public string Message { get; set; } = "";

    /// <summary>The other slip of the company (duplicates). Set by TransLog itself, so no foreign key.</summary>
    public int? OtherCaptureId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Part 5b2: one changed value on a capture (by the driver on his slip page, later by the reviewer). One row per field
/// per save, never edited. AiRawJson keeps the AI's answer; the first OldValue of a field is what the AI read.
/// </summary>
public class CaptureEdit
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int CaptureId { get; set; }

    public Capture? Capture { get; set; }

    [MaxLength(40)]
    public string FieldKey { get; set; } = "";

    [MaxLength(500)]
    public string? OldValue { get; set; }

    [MaxLength(500)]
    public string? NewValue { get; set; }

    public int UserId { get; set; }

    /// <summary>True when the driver changed it (shown as "changed by the driver").</summary>
    public bool ByDriver { get; set; }

    /// <summary>UTC.</summary>
    public DateTime At { get; set; }
}

/// <summary>
/// A photo of a capture. The files live on disk (see Storage/FileStore.cs); only their paths are stored here.
/// One photo per capture for now; SortOrder allows more pages later.
/// </summary>
public class CaptureImage : IHasAddress
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int CaptureId { get; set; }

    public Capture? Capture { get; set; }

    /// <summary>Relative path under the file store, for example "captures/12/2026/11/abc.jpg".</summary>
    [MaxLength(200)]
    public string FilePath { get; set; } = "";

    /// <summary>Small copy (about 320 px) made by the phone, for lists.</summary>
    [MaxLength(200)]
    public string? ThumbPath { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public int Bytes { get; set; }

    /// <summary>SHA-256 of the stored file, 64 hex characters (finds the same photo sent twice).</summary>
    [MaxLength(64)]
    public string Sha256 { get; set; } = "";

    public int SortOrder { get; set; }

    /// <summary>0, 90, 180 or 270 degrees clockwise, already applied to the stored file.</summary>
    public int Rotation { get; set; }

    public RotatedBy? RotatedBy { get; set; }

    public ImageSource Source { get; set; }

    /// <summary>Location fix from the phone when the photo was taken; empty when the driver said no or there was no fix.</summary>
    public decimal? Latitude { get; set; }

    public decimal? Longitude { get; set; }

    /// <summary>Metres.</summary>
    public int? Accuracy { get; set; }

    /// <summary>UTC. When the phone got the fix.</summary>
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
}

/// <summary>
/// Part 7a: a yes/no question about the whole photo for one slip type of one company ("Is an open diesel cap
/// visible?"), answered by the AI in step 2 at no extra call. Managed by the company (Owner, Admin) and SysAdmins.
/// Tied to the type's key, so it also applies when the company gets its own version of that type.
/// </summary>
public class PhotoCheck
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    [MaxLength(40)]
    public string TypeKey { get; set; } = "";

    [MaxLength(300)]
    public string Question { get; set; } = "";

    /// <summary>On a "no" or "unsure" answer the driver is asked once to photograph the slip again.</summary>
    public bool AskRetake { get; set; }

    public bool IsActive { get; set; } = true;

    public int SortOrder { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public int? UpdatedByUserId { get; set; }
}
