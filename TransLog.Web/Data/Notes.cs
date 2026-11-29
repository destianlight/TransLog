using System.ComponentModel.DataAnnotations;

namespace TransLog.Web.Data;

/// <summary>Part 9: what a note attachment is. Stored as a number; never reorder. Voice (9c) and Video (9d) come later.</summary>
public enum NoteAttachmentKind
{
    Photo = 0,
    Voice = 1,
    Video = 2,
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
/// Part 9a: one photo of a category's plan ("Trailer from the back"). Configuration: removing a step deletes the row;
/// photos keep the step's name (<see cref="NoteAttachment.StepName"/>).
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

    /// <summary>Part 9b: what the photo must show, checked by the AI ("The back flap is closed and strapped").</summary>
    [MaxLength(500)]
    public string? Insight { get; set; }

    public int SortOrder { get; set; }
}

/// <summary>
/// Part 9a: a note by a driver or the office: text, photos and the place it was made, optionally about a vehicle,
/// a driver and a slip. Nothing about a note is required except that it holds something. Never deleted, only removed.
/// </summary>
public class Note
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

    /// <summary>When an office user first opened it (UTC); null = new / unviewed. "Mark unviewed" clears it.</summary>
    public DateTime? ViewedAt { get; set; }

    public int? ViewedByUserId { get; set; }

    /// <summary>When it was removed (UTC); null when not removed.</summary>
    public DateTime? RemovedAt { get; set; }

    public int? RemovedByUserId { get; set; }

    public List<NoteAttachment> Attachments { get; set; } = [];
}

/// <summary>
/// Part 9a: a photo of a note (voice and video later). The file lives in the file store (notes/{company}/…), never in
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

    /// <summary>Voice and video (later).</summary>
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
}
