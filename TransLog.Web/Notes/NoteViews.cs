using Microsoft.AspNetCore.Mvc.Rendering;
using TransLog.Web.Data;

namespace TransLog.Web.Notes;

/// <summary>
/// Part 9a: what the shared note form (Pages/Shared/_NoteForm.cshtml, page-note-form.js) needs. Mode "driver" keeps the
/// note on the phone first (page-note-queue.js); "office" sends it at once.
/// </summary>
public sealed record NoteFormView(
    string Mode,
    string SendUrl,
    string DoneUrl,
    List<NoteCategory> Categories,
    List<SelectListItem> Vehicles,
    List<SelectListItem>? Drivers,
    int? CategoryId,
    int? CaptureId,
    string? CaptureText)
{
    /// <summary>Part 9c: voice notes per note and their longest length (the phone stops recording there).</summary>
    public int MaxVoices => NoteRules.MaxVoices;

    public int MaxVoiceSeconds => NoteRules.MaxVoiceSeconds;

    /// <summary>Part 9d: videos per note, their longest length and the most the phone may send.</summary>
    public int MaxVideos => NoteRules.MaxVideos;

    public int MaxVideoSeconds => NoteRules.MaxVideoSeconds;

    public int MaxVideoBytes => NoteRules.MaxVideoBytes;

    public bool IsDriver => Mode == "driver";
}

/// <summary>A row on a list, with where it opens.</summary>
public sealed record NoteRowView(NoteRow Row, string Href, bool ShowBy);

/// <summary>
/// Part 9a: the notes box on a vehicle, driver or slip page (Pages/Shared/_NotesBox.cshtml): the latest notes about it
/// and Add a note. A driver sees only his own notes.
/// </summary>
public sealed record NotesBoxQuery(int? VehicleId = null, int? DriverId = null, int? CaptureId = null);

/// <summary>Part 9a: one note as shown on its page (Pages/Shared/_NoteBody.cshtml).</summary>
public sealed record NoteDetail(
    Note Note,
    string? Category,
    string? Vehicle,
    string? Driver,
    string By,
    string? ViewedBy,
    string? RemovedBy,
    List<NotePhotoView> Photos,
    bool ForDriver,
    List<NoteVoiceView> Voices,
    List<NoteVideoView> Videos,
    List<NoteAnswer> Answers);

/// <summary>Part 9b: the answer of Test a photo on Note categories (nothing stored, no cost shown).</summary>
public sealed record NoteTestView(string? Error, NoteCheckResult? Result, string? Reason, string? LooksLike, int TestsLeft);
