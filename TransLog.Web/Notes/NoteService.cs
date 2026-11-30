using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using TransLog.Web.Security;
using TransLog.Web.Storage;

namespace TransLog.Web.Notes;

/// <summary>One photo of a note as it arrives: the file, its preview and the plan step it was taken for (or none).</summary>
public sealed record NotePhotoUpload(byte[] Photo, byte[]? Thumb, int? StepId);

/// <summary>Part 9c: one voice note as it arrives: the recording and its length in seconds as the phone measured it.</summary>
public sealed record NoteVoiceUpload(byte[] Audio, int? Seconds, int? StepId = null);

/// <summary>Part 9d: one video as it arrives: the recording, its length in seconds and a still picture from it (JPEG, may be missing).</summary>
public sealed record NoteVideoUpload(byte[] Video, int? Seconds, byte[]? Thumb, int? StepId = null);

/// <summary>
/// Part 9e: the answer to a location, text or Yes/No step as it arrives (fields <c>ans_0</c> = the step's id, with
/// <c>ansText_0</c>, <c>ansYes_0</c> ("true"/"false"), or <c>ansLat_0</c>, <c>ansLng_0</c>, <c>ansAcc_0</c>, <c>ansAt_0</c>).
/// </summary>
public sealed record NoteAnswerUpload(int StepId, string? Text, bool? YesNo, decimal? Latitude, decimal? Longitude, int? Accuracy, DateTime? LocationTimeUtc);

/// <summary>
/// Part 9a: one note as it arrives from the driver's phone (page-note-queue.js) or the office page, in one multipart post:
/// fields <c>clientKey</c>, <c>createdAt</c> and <c>locAt</c> (milliseconds since 1970, UTC), <c>categoryId</c>, <c>text</c>,
/// <c>vehicleId</c>, <c>driverId</c> (office), <c>captureId</c>, <c>lat</c>, <c>lng</c>, <c>acc</c>; files <c>photo_0</c> …
/// with <c>thumb_0</c> … and fields <c>step_0</c> …; Part 9c: files <c>voice_0</c> … <c>voice_2</c> with fields
/// <c>voiceSecs_0</c> …; Part 9d: file <c>video_0</c> with field <c>videoSecs_0</c> and still picture <c>videoThumb_0</c>.
/// Part 9e: fields <c>voiceStep_0</c> … and <c>videoStep_0</c> (the step a recording was made in) and the answers
/// (<see cref="NoteAnswerUpload"/>). Numbers use "." (invariant culture).
/// </summary>
public sealed record NoteUpload
{
    public Guid ClientKey { get; init; }

    public DateTime? CreatedAtUtc { get; init; }

    public int? CategoryId { get; init; }

    public string? Text { get; init; }

    public int? VehicleId { get; init; }

    public int? DriverId { get; init; }

    public int? CaptureId { get; init; }

    public decimal? Latitude { get; init; }

    public decimal? Longitude { get; init; }

    public int? Accuracy { get; init; }

    public DateTime? LocationTimeUtc { get; init; }

    public List<NotePhotoUpload> Photos { get; init; } = new();

    /// <summary>Part 9c.</summary>
    public List<NoteVoiceUpload> Voices { get; init; } = new();

    /// <summary>Part 9c: voice notes too big to keep (skipped; the note is kept).</summary>
    public int SkippedVoices { get; init; }

    /// <summary>Part 9d.</summary>
    public List<NoteVideoUpload> Videos { get; init; } = new();

    /// <summary>Part 9d: videos too big to keep (skipped; the note is kept).</summary>
    public int SkippedVideos { get; init; }

    /// <summary>Part 9e: answers to location, text and Yes/No steps.</summary>
    public List<NoteAnswerUpload> Answers { get; init; } = new();

    /// <summary>Reads the form. Returns an error only when the request itself is unusable (no key, a file far too big).</summary>
    public static async Task<(NoteUpload? Upload, string? Error)> ReadAsync(HttpRequest request)
    {
        if (!request.HasFormContentType)
            return (null, NoteRules.EmptyNote);
        var form = await request.ReadFormAsync();
        if (!Guid.TryParse(form["clientKey"], out var key) || key == Guid.Empty)
            return (null, "The note has no key. Make it again.");

        var photos = new List<NotePhotoUpload>();
        for (var i = 0; i < NoteRules.MaxPhotos; i++)
        {
            var file = form.Files["photo_" + i.ToString(CultureInfo.InvariantCulture)];
            if (file is null || file.Length == 0)
                continue;
            if (file.Length > NoteRules.MaxPhotoBytes)
                return (null, "A photo is too big.");
            byte[]? thumb = null;
            var thumbFile = form.Files["thumb_" + i.ToString(CultureInfo.InvariantCulture)];
            if (thumbFile is { Length: > 0 } && thumbFile.Length <= NoteRules.MaxThumbBytes)
                thumb = await ReadAllAsync(thumbFile);
            photos.Add(new NotePhotoUpload(await ReadAllAsync(file), thumb, Id(form["step_" + i.ToString(CultureInfo.InvariantCulture)])));
        }

        // Part 9c: voice notes. One that is too big is skipped, never the note.
        var voices = new List<NoteVoiceUpload>();
        var skippedVoices = 0;
        for (var i = 0; i < NoteRules.MaxVoices; i++)
        {
            var index = i.ToString(CultureInfo.InvariantCulture);
            var file = form.Files["voice_" + index];
            if (file is null || file.Length == 0)
                continue;
            if (file.Length > NoteRules.MaxVoiceBytes)
            {
                skippedVoices++;
                continue;
            }
            voices.Add(new NoteVoiceUpload(await ReadAllAsync(file), Int(form["voiceSecs_" + index]), Id(form["voiceStep_" + index])));
        }

        // Part 9d: the video. One that is too big is skipped, never the note.
        var videos = new List<NoteVideoUpload>();
        var skippedVideos = 0;
        for (var i = 0; i < NoteRules.MaxVideos; i++)
        {
            var index = i.ToString(CultureInfo.InvariantCulture);
            var file = form.Files["video_" + index];
            if (file is null || file.Length == 0)
                continue;
            if (file.Length > NoteRules.MaxVideoBytes)
            {
                skippedVideos++;
                continue;
            }
            byte[]? still = null;
            var stillFile = form.Files["videoThumb_" + index];
            if (stillFile is { Length: > 0 } && stillFile.Length <= NoteRules.MaxThumbBytes)
                still = await ReadAllAsync(stillFile);
            videos.Add(new NoteVideoUpload(await ReadAllAsync(file), Int(form["videoSecs_" + index]), still, Id(form["videoStep_" + index])));
        }

        // Part 9e: answers to location, text and Yes/No steps (one per step; what does not fit is dropped in SaveAsync).
        var answers = new List<NoteAnswerUpload>();
        for (var i = 0; i < NoteRules.MaxSteps; i++)
        {
            var index = i.ToString(CultureInfo.InvariantCulture);
            if (Id(form["ans_" + index]) is not int answerStep)
                continue;
            string? yes = form["ansYes_" + index];
            decimal? aLat = Dec(form["ansLat_" + index]), aLng = Dec(form["ansLng_" + index]);
            if (aLat is null || aLng is null || aLat < -90m || aLat > 90m || aLng < -180m || aLng > 180m)
                aLat = aLng = null;
            var aAcc = aLat is null ? null : Int(form["ansAcc_" + index]);
            if (aAcc is < 0)
                aAcc = null;
            if (aAcc is > 100_000)
                aAcc = 100_000;
            answers.Add(new NoteAnswerUpload(answerStep, form["ansText_" + index],
                yes == "true" ? true : yes == "false" ? false : (bool?)null,
                aLat is null ? null : Math.Round(aLat.Value, 6), aLng is null ? null : Math.Round(aLng.Value, 6), aAcc,
                aLat is null ? null : Millis(form["ansAt_" + index])));
        }

        decimal? lat = Dec(form["lat"]), lng = Dec(form["lng"]);
        if (lat is null || lng is null || lat < -90m || lat > 90m || lng < -180m || lng > 180m)
            lat = lng = null;
        var acc = lat is null ? null : Int(form["acc"]);
        if (acc is < 0)
            acc = null;
        if (acc is > 100_000)
            acc = 100_000;

        return (new NoteUpload
        {
            ClientKey = key,
            CreatedAtUtc = Millis(form["createdAt"]),
            CategoryId = Id(form["categoryId"]),
            Text = form["text"],
            VehicleId = Id(form["vehicleId"]),
            DriverId = Id(form["driverId"]),
            CaptureId = Id(form["captureId"]),
            Latitude = lat is null ? null : Math.Round(lat.Value, 6),
            Longitude = lng is null ? null : Math.Round(lng.Value, 6),
            Accuracy = acc,
            LocationTimeUtc = lat is null ? null : Millis(form["locAt"]),
            Photos = photos,
            Voices = voices,
            SkippedVoices = skippedVoices,
            Videos = videos,
            SkippedVideos = skippedVideos,
            Answers = answers,
        }, null);
    }

    private static async Task<byte[]> ReadAllAsync(IFormFile file)
    {
        using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms);
        return ms.ToArray();
    }

    private static int? Int(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static int? Id(string? s) => Int(s) is int v && v > 0 ? v : null;

    private static decimal? Dec(string? s) =>
        decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static DateTime? Millis(string? s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms > 0 && ms < 32_503_680_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime
            : null;
}

public sealed record NoteSaveResult(bool Ok, int? NoteId = null, bool Duplicate = false, string? Error = null, int Skipped = 0)
{
    public static NoteSaveResult Fail(string error) => new(false, Error: error);
}

/// <summary>A note in a list (office Notes, My notes, the notes box on a vehicle, driver or slip page).</summary>
public sealed record NoteRow(int Id, DateTime CreatedAt, string? Category, string? Preview, string? Vehicle, string? Driver,
    int? CaptureId, string By, bool Viewed, bool Removed, bool HasLocation, List<int> PhotoIds, int AiRemarks = 0, int Voices = 0,
    int Videos = 0, int? VideoThumbId = null, int Missing = 0, string? Address = null);

/// <summary>Part 9c: a voice note on the note page ("Voice note 2 · 0:45").</summary>
public sealed record NoteVoiceView(int Id, int Number, int? Seconds, string ContentType, string? StepName = null);

/// <summary>Part 9d: a video on the note page ("Video · 0:24"), with its still picture when the phone made one.</summary>
public sealed record NoteVideoView(int Id, int Number, int? Seconds, string ContentType, bool HasThumb, string? StepName = null);

/// <summary>A photo on the note page. Part 9b: the AI check (null = nothing checked) and, for a free photo, the step it looks like.</summary>
/// <param name="AskStep">Part 9b2 (driver): "This looks like <AskStep>. Is it?".</param>
/// <param name="OffersRetake">Part 9b2 (driver): "Take it again?" now; <paramref name="RetakeAfterYes"/>: after a Yes.</param>
/// <param name="ByDriver">Part 9b2: the driver chose this step (his Yes).</param>
/// <param name="SaidNo">Part 9b2: the step the AI thought it was when the driver said No.</param>
/// <param name="RetakeResult">Part 9b2: the old photo was taken again; the new photo's check (Waiting while checked).</param>
/// <param name="IsRetake">Part 9b2: this photo was taken again for another one ("Again: <step>").</param>
public sealed record NotePhotoView(int Id, string? StepName, bool HasThumb, NoteCheckResult? Result = null, string? Reason = null, string? LooksLike = null,
    string? AskStep = null, bool OffersRetake = false, bool RetakeAfterYes = false, bool ByDriver = false, string? SaidNo = null,
    bool Retaken = false, NoteCheckResult? RetakeResult = null, bool IsRetake = false);

/// <summary>Part 9b2: what a Yes / No or a retake did (shown to the driver; JSON for the page).</summary>
public sealed record NoteAnswerResult(bool Ok, string? Error = null, string? StepName = null, bool OfferRetake = false)
{
    public static NoteAnswerResult Fail(string error) => new(false, error);
}

/// <summary>
/// Part 9a: saves notes and answers who may see them. A note is never refused for missing information: a category,
/// vehicle, driver or slip that does not fit is simply left off, and photos that cannot be used are skipped. Only an
/// empty note (no text, no photo) is refused.
/// </summary>
public class NoteService(AppDbContext db, IFileStore files, AuditLogger audit, CaptureLive live, TransLog.Web.Ai.AiQueue aiQueue, TransLog.Web.Places.AddressQueue addressQueue, ILogger<NoteService> log)
{
    /// <summary>The notes this user may see: a driver only his own; office users every note of the company (tenant filter).</summary>
    public IQueryable<Note> Visible(ClaimsPrincipal user)
    {
        var notes = db.Notes.AsNoTracking();
        if (user.IsInRole(Roles.Driver))
        {
            var userId = user.GetUserId();
            return notes.Where(n => n.CreatedByUserId == userId);
        }
        return Roles.Company.Any(user.IsInRole) ? notes : notes.Where(n => false);
    }

    /// <summary>Owner, Admin and Capturer add notes in the office, and remove and restore any note.</summary>
    public static bool OfficeMayChange(ClaimsPrincipal user) =>
        user.IsInRole(Roles.Owner) || user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Capturer);

    /// <summary>A driver's note: the driver is himself; the vehicle, slip and category must be his company's (the slip his own).</summary>
    public async Task<NoteSaveResult> SaveForDriverAsync(int userId, NoteUpload upload)
    {
        var driver = await db.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.UserId == userId);
        if (driver is null)
            return NoteSaveResult.Fail("Your login is not linked to a driver. Ask your company to check your driver details.");

        int? captureId = null;
        if (upload.CaptureId is int c && await db.Captures.AnyAsync(x => x.Id == c && (x.CapturedByUserId == userId || x.DriverId == driver.Id)))
            captureId = c;
        return await SaveAsync(driver.CompanyId, userId, byDriver: true, upload with { DriverId = driver.Id, CaptureId = captureId });
    }

    /// <summary>An office note (Owner, Admin, Capturer): no location; the time is when it arrives.</summary>
    public async Task<NoteSaveResult> SaveForOfficeAsync(int companyId, int userId, NoteUpload upload)
    {
        int? driverId = upload.DriverId is int d && await db.Drivers.AnyAsync(x => x.Id == d) ? d : null;
        int? captureId = upload.CaptureId is int c && await db.Captures.AnyAsync(x => x.Id == c) ? c : null;
        return await SaveAsync(companyId, userId, byDriver: false, upload with
        {
            DriverId = driverId,
            CaptureId = captureId,
            CreatedAtUtc = null,
            Latitude = null,
            Longitude = null,
            Accuracy = null,
            LocationTimeUtc = null,
        });
    }

    private async Task<NoteSaveResult> SaveAsync(int companyId, int userId, bool byDriver, NoteUpload upload)
    {
        if (await FindAsync(upload.ClientKey) is int already)
            return new NoteSaveResult(true, already, Duplicate: true);

        // Only what fits is kept; nothing here refuses the note.
        int? vehicleId = upload.VehicleId is int v && await db.Vehicles.AnyAsync(x => x.Id == v) ? v : null;
        var category = upload.CategoryId is int cat
            ? await db.NoteCategories.AsNoTracking().Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == cat)
            : null;

        var now = DateTime.UtcNow;
        var createdAt = upload.CreatedAtUtc is { } t && t <= now.AddMinutes(10) && t >= now.AddDays(-60) ? t : now;
        var folder = string.Create(CultureInfo.InvariantCulture, $"notes/{companyId}/{now:yyyy}/{now:MM}");

        var note = new Note
        {
            CompanyId = companyId,
            ClientKey = upload.ClientKey,
            CategoryId = category?.Id,
            Text = NoteRules.Text(upload.Text),
            VehicleId = vehicleId,
            DriverId = upload.DriverId,
            CaptureId = upload.CaptureId,
            CreatedByUserId = userId,
            ByDriver = byDriver,
            CreatedAt = createdAt,
            ReceivedAt = now,
            Latitude = upload.Latitude,
            Longitude = upload.Longitude,
            Accuracy = upload.Accuracy,
            LocationTime = upload.LocationTimeUtc,
        };

        var written = new List<string>();
        var skipped = 0;
        var usedSteps = new HashSet<int>();
        foreach (var p in upload.Photos.Take(NoteRules.MaxPhotos))
        {
            var size = JpegInfo.Read(p.Photo);
            if (size is null || size.Value.Width > CaptureUpload.MaxSide || size.Value.Height > CaptureUpload.MaxSide)
            {
                skipped++;
                continue;
            }
            // A step must be one of the chosen category's, and each step holds one photo; otherwise it is an extra photo.
            var step = p.StepId is int sid && category is not null && !usedSteps.Contains(sid)
                ? category.Steps.FirstOrDefault(s => s.Id == sid && s.Kind == NoteStepKind.Photo)
                : null;
            if (step is not null)
                usedSteps.Add(step.Id);

            var name = Guid.NewGuid().ToString("N");
            var path = $"{folder}/{name}.jpg";
            var thumb = p.Thumb is { } th && JpegInfo.Read(th) is not null ? th : null;
            var thumbPath = thumb is null ? null : $"{folder}/{name}-t.jpg";
            await files.SaveAsync(path, p.Photo);
            written.Add(path);
            if (thumbPath is not null)
            {
                await files.SaveAsync(thumbPath, thumb!);
                written.Add(thumbPath);
            }
            note.Attachments.Add(new NoteAttachment
            {
                CompanyId = companyId,
                Kind = NoteAttachmentKind.Photo,
                FilePath = path,
                ThumbPath = thumbPath,
                ContentType = "image/jpeg",
                Bytes = p.Photo.Length,
                Width = size.Value.Width,
                Height = size.Value.Height,
                StepId = step?.Id,
                StepName = step?.Name,
                StepSource = step is null ? null : NoteStepSource.Plan,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(p.Photo)),
            });
        }

        // Part 9c: voice notes (never checked by the AI). The file type comes from the recording itself.
        skipped += upload.SkippedVoices;
        foreach (var voice in upload.Voices.Take(NoteRules.MaxVoices))
        {
            if (NoteRules.VoiceFormat(voice.Audio) is not { } format)
            {
                skipped++;
                continue;
            }
            // Part 9e: recorded in a voice step of the note's category (each step holds one), or a free voice note.
            var voiceStep = voice.StepId is int vsid && category is not null && !usedSteps.Contains(vsid)
                ? category.Steps.FirstOrDefault(s => s.Id == vsid && s.Kind == NoteStepKind.Voice)
                : null;
            if (voiceStep is not null)
                usedSteps.Add(voiceStep.Id);
            var path = $"{folder}/{Guid.NewGuid():N}{format.Extension}";
            await files.SaveAsync(path, voice.Audio);
            written.Add(path);
            note.Attachments.Add(new NoteAttachment
            {
                CompanyId = companyId,
                StepId = voiceStep?.Id,
                StepName = voiceStep?.Name,
                StepSource = voiceStep is null ? null : NoteStepSource.Plan,
                Kind = NoteAttachmentKind.Voice,
                FilePath = path,
                ContentType = format.ContentType,
                Bytes = voice.Audio.Length,
                DurationSeconds = NoteRules.VoiceSeconds(voice.Seconds),
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(voice.Audio)),
            });
        }

        // Part 9d: the video (never checked by the AI). The file type comes from the recording; the still picture is kept
        // only when it is a real JPEG.
        skipped += upload.SkippedVideos;
        foreach (var film in upload.Videos.Take(NoteRules.MaxVideos))
        {
            if (NoteRules.VideoFormat(film.Video) is not { } format)
            {
                skipped++;
                continue;
            }
            var filmStep = film.StepId is int fsid && category is not null && !usedSteps.Contains(fsid)
                ? category.Steps.FirstOrDefault(s => s.Id == fsid && s.Kind == NoteStepKind.Video)
                : null;
            if (filmStep is not null)
                usedSteps.Add(filmStep.Id);
            var name = Guid.NewGuid().ToString("N");
            var path = $"{folder}/{name}{format.Extension}";
            var still = film.Thumb is { } st && JpegInfo.Read(st) is not null ? st : null;
            var stillPath = still is null ? null : $"{folder}/{name}-t.jpg";
            await files.SaveAsync(path, film.Video);
            written.Add(path);
            if (stillPath is not null)
            {
                await files.SaveAsync(stillPath, still!);
                written.Add(stillPath);
            }
            note.Attachments.Add(new NoteAttachment
            {
                CompanyId = companyId,
                Kind = NoteAttachmentKind.Video,
                StepId = filmStep?.Id,
                StepName = filmStep?.Name,
                StepSource = filmStep is null ? null : NoteStepSource.Plan,
                FilePath = path,
                ThumbPath = stillPath,
                ContentType = format.ContentType,
                Bytes = film.Video.Length,
                DurationSeconds = NoteRules.VideoSeconds(film.Seconds),
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(film.Video)),
            });
        }

        // Part 9e: answers to location, text and Yes/No steps of the note's category, one per step; an empty answer is no answer.
        if (category is not null)
        {
            var planOrder = category.Steps.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Select(s => s.Id).ToList();
            foreach (var given in upload.Answers)
            {
                if (usedSteps.Contains(given.StepId) || category.Steps.FirstOrDefault(s => s.Id == given.StepId) is not { } answerStep)
                    continue;
                var answer = new NoteAnswer
                {
                    CompanyId = companyId,
                    StepId = answerStep.Id,
                    StepName = answerStep.Name,
                    Kind = answerStep.Kind,
                    SortOrder = planOrder.IndexOf(answerStep.Id),
                };
                if (answerStep.Kind == NoteStepKind.Text && NoteRules.Line(given.Text, NoteRules.MaxAnswerText) is string typed)
                    answer.Text = typed;
                else if (answerStep.Kind == NoteStepKind.YesNo && given.YesNo is bool yesNo)
                    answer.YesNo = yesNo;
                else if (answerStep.Kind == NoteStepKind.Location && given.Latitude is decimal aLat && given.Longitude is decimal aLng)
                {
                    answer.Latitude = aLat;
                    answer.Longitude = aLng;
                    answer.Accuracy = given.Accuracy;
                    answer.LocationTime = given.LocationTimeUtc;
                }
                else
                    continue;
                usedSteps.Add(answerStep.Id);
                note.Answers.Add(answer);
            }

            // Part 9e: a driver's note may be sent without its required steps (nothing blocks a driver); the office sees
            // them flagged. Office notes are never flagged.
            if (byDriver)
            {
                var missing = category.Steps.Where(s => s.Required && !usedSteps.Contains(s.Id))
                    .OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Select(s => s.Name).ToList();
                note.MissingCount = missing.Count;
                note.MissingSteps = NoteRules.MissingText(missing);
            }
        }

        // Part 9b: drivers' photos taken in a photo step with an insight wait for the AI check. Office notes are not
        // checked. Part 9e: extra photos are no longer matched to a step (and so never checked).
        if (byDriver && note.Attachments.Count > 0)
        {
            foreach (var a in note.Attachments.Where(x => x.Kind == NoteAttachmentKind.Photo))
            {
                var step = a.StepId is int sid ? category!.Steps.First(x => x.Id == sid) : null;
                if (step is not null && !string.IsNullOrWhiteSpace(step.Insight))
                {
                    a.AiResult = NoteCheckResult.Waiting;
                    a.AiStepId = step.Id;
                    a.AiStepName = step.Name;
                    a.AiCategoryId = category!.Id;
                    a.AiInsight = step.Insight;
                }
            }
        }

        Sort(note.Attachments, category);

        if (note.Text is null && note.Attachments.Count == 0 && note.Answers.Count == 0)
            return NoteSaveResult.Fail(NoteRules.EmptyNote);

        db.Notes.Add(note);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            // The same note arrived twice at once: keep the first, remove this one's files.
            foreach (var path in written)
                files.Delete(path);
            db.ChangeTracker.Clear();
            if (await FindAsync(upload.ClientKey) is int first)
                return new NoteSaveResult(true, first, Duplicate: true);
            log.LogError(ex, "Saving note {Key} failed", upload.ClientKey);
            throw;
        }

        await live.NoteAsync(companyId, note.Id, userId);
        addressQueue.Wake(); // Part 9g fix 1: the address of its location is looked up at once
        if (note.Attachments.Any(a => a.AiResult == NoteCheckResult.Waiting))
            aiQueue.Wake();
        return new NoteSaveResult(true, note.Id, Skipped: skipped);
    }

    /// <summary>Plan photos first in the plan's order, then the extras (and retakes) in the order they were taken.</summary>
    private static void Sort(List<NoteAttachment> attachments, NoteCategory? category)
    {
        var order = category?.Steps.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Select(s => s.Id).ToList() ?? new List<int>();
        var sorted = attachments
            .Select((a, i) => (a, i))
            .OrderBy(x => x.a.StepId is int s && order.Contains(s) ? order.IndexOf(s) : NoteRules.MaxSteps + 1)
            .ThenBy(x => x.a.Id == 0 ? x.i : x.a.SortOrder)
            .ThenBy(x => x.i)
            .Select(x => x.a)
            .ToList();
        for (var i = 0; i < sorted.Count; i++)
            sorted[i].SortOrder = i;
    }

    /// <summary>The driver's own note, not removed, with its photos and its category's plan (null when not his).</summary>
    private async Task<Note?> OwnNoteAsync(ClaimsPrincipal user, int noteId)
    {
        if (!user.IsInRole(Roles.Driver))
            return null;
        return await Visible(user).AsTracking()
            .Include(n => n.Attachments)
            .Include(n => n.Category).ThenInclude(c => c!.Steps)
            .FirstOrDefaultAsync(n => n.Id == noteId && n.RemovedAt == null);
    }

    /// <summary>
    /// Part 9b2: the driver answers "This looks like <step>. Is it?". Yes: the photo takes that step (StepSource Driver);
    /// its AI check stays (it was checked against that step). No: a plain extra photo.
    /// </summary>
    public async Task<NoteAnswerResult> AnswerAsync(ClaimsPrincipal user, int noteId, int photoId, bool yes)
    {
        var note = await OwnNoteAsync(user, noteId);
        var a = note?.Attachments.FirstOrDefault(x => x.Id == photoId && x.Kind == NoteAttachmentKind.Photo);
        if (note is null || a is null)
            return NoteAnswerResult.Fail("This photo is not on your note.");
        var filled = new HashSet<int>(note.Attachments.Where(x => x.Id != a.Id && x.StepId != null).Select(x => x.StepId!.Value));
        if (!NoteCheckRules.AsksIsIt(a, note.CategoryId, filled))
            return NoteAnswerResult.Fail("This photo has no question any more.");
        var step = note.Category?.Steps.FirstOrDefault(x => x.Id == a.AiStepId);
        if (yes && step is null)
            return NoteAnswerResult.Fail("That photo was taken out of the category's plan.");

        a.DriverAnswer = yes ? NoteDriverAnswer.Yes : NoteDriverAnswer.No;
        a.DriverAnsweredAt = DateTime.UtcNow;
        if (yes)
        {
            a.StepId = step!.Id;
            a.StepName = step.Name;
            a.StepSource = NoteStepSource.Driver;
            Sort(note.Attachments, note.Category);
        }
        await db.SaveChangesAsync();
        await live.NoteCheckedAsync(note.CompanyId, note.Id, note.CreatedByUserId);
        return new NoteAnswerResult(true, StepName: a.StepName, OfferRetake: yes && NoteCheckRules.OffersRetake(a, false));
    }

    /// <summary>
    /// Part 9b2: "Take it again?" The new photo is added to the note as another photo (the old one keeps its step) and
    /// waits for the AI check against the old photo's step. Offered once per photo.
    /// </summary>
    public async Task<NoteAnswerResult> RetakeAsync(ClaimsPrincipal user, int noteId, int photoId, byte[] photo, byte[]? thumb)
    {
        var note = await OwnNoteAsync(user, noteId);
        var old = note?.Attachments.FirstOrDefault(x => x.Id == photoId && x.Kind == NoteAttachmentKind.Photo);
        if (note is null || old is null)
            return NoteAnswerResult.Fail("This photo is not on your note.");
        if (!NoteCheckRules.OffersRetake(old, note.Attachments.Any(x => x.RetakeOfId == old.Id)))
            return NoteAnswerResult.Fail("This photo was already taken again.");
        var size = JpegInfo.Read(photo);
        if (size is null || size.Value.Width > CaptureUpload.MaxSide || size.Value.Height > CaptureUpload.MaxSide)
            return NoteAnswerResult.Fail("This photo cannot be used. Take it again.");

        var now = DateTime.UtcNow;
        var folder = string.Create(CultureInfo.InvariantCulture, $"notes/{note.CompanyId}/{now:yyyy}/{now:MM}");
        var name = Guid.NewGuid().ToString("N");
        var path = $"{folder}/{name}.jpg";
        var useThumb = thumb is not null && JpegInfo.Read(thumb) is not null ? thumb : null;
        var thumbPath = useThumb is null ? null : $"{folder}/{name}-t.jpg";
        await files.SaveAsync(path, photo);
        if (thumbPath is not null)
            await files.SaveAsync(thumbPath, useThumb!);

        note.Attachments.Add(new NoteAttachment
        {
            CompanyId = note.CompanyId,
            NoteId = note.Id,
            Kind = NoteAttachmentKind.Photo,
            FilePath = path,
            ThumbPath = thumbPath,
            ContentType = "image/jpeg",
            Bytes = photo.Length,
            Width = size.Value.Width,
            Height = size.Value.Height,
            SortOrder = note.Attachments.Count == 0 ? 0 : note.Attachments.Max(x => x.SortOrder) + 1,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(photo)),
            RetakeOfId = old.Id,
            AiResult = NoteCheckResult.Waiting,
            AiStepId = old.AiStepId,
            AiStepName = old.StepName,
            AiCategoryId = old.AiCategoryId,
            AiInsight = old.AiInsight,
        });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Sent twice at once (the unique index keeps one retake per photo).
            files.Delete(path);
            if (thumbPath is not null)
                files.Delete(thumbPath);
            db.ChangeTracker.Clear();
            return NoteAnswerResult.Fail("This photo was already taken again.");
        }
        aiQueue.Wake();
        await live.NoteCheckedAsync(note.CompanyId, note.Id, note.CreatedByUserId);
        return new NoteAnswerResult(true, StepName: old.StepName);
    }

    private Task<int?> FindAsync(Guid key) =>
        db.Notes.Where(n => n.ClientKey == key).Select(n => (int?)n.Id).FirstOrDefaultAsync();

    /// <summary>The rows for a list (the caller filters, orders and pages).</summary>
    public async Task<List<NoteRow>> RowsAsync(IQueryable<Note> query)
    {
        var raw = await query.Select(n => new
        {
            n.Id,
            n.CreatedAt,
            Category = n.Category == null ? null : n.Category.Name,
            n.Text,
            Vehicle = n.Vehicle == null ? null : n.Vehicle.RegistrationNo,
            Driver = n.Driver == null ? null : n.Driver.FirstName + " " + n.Driver.Surname,
            n.CaptureId,
            Author = db.Users.Where(u => u.Id == n.CreatedByUserId).Select(u => u.FullName).FirstOrDefault(),
            n.ByDriver,
            Viewed = n.ViewedAt != null,
            Removed = n.RemovedAt != null,
            HasLocation = n.Latitude != null,
            n.Address, // Part 9g
            PhotoIds = n.Attachments.Where(a => a.Kind == NoteAttachmentKind.Photo).OrderBy(a => a.SortOrder).Select(a => a.Id).ToList(),
            Voices = n.Attachments.Count(a => a.Kind == NoteAttachmentKind.Voice),
            Videos = n.Attachments.Count(a => a.Kind == NoteAttachmentKind.Video),
            n.MissingCount,
            VideoThumbId = n.Attachments.Where(a => a.Kind == NoteAttachmentKind.Video && a.ThumbPath != null).OrderBy(a => a.SortOrder).Select(a => (int?)a.Id).FirstOrDefault(),
            // Part 9b2: as NoteCheckRules.CountsAsRemark (a No, or a Confirmed retake, settles it).
            Remarks = n.Attachments.Count(a => (a.AiResult == NoteCheckResult.NotConfirmed || a.AiResult == NoteCheckResult.Unsure)
                && a.DriverAnswer != NoteDriverAnswer.No
                && !n.Attachments.Any(r => r.RetakeOfId == a.Id && r.AiResult == NoteCheckResult.Confirmed)),
        }).ToListAsync();
        return raw.Select(r => new NoteRow(r.Id, r.CreatedAt, r.Category, NoteRules.Preview(r.Text), r.Vehicle, r.Driver, r.CaptureId,
            NoteRules.By(r.Author, r.ByDriver), r.Viewed, r.Removed, r.HasLocation, r.PhotoIds, r.Remarks, r.Voices,
            r.Videos, r.VideoThumbId, r.MissingCount, r.Address)).ToList();
    }

    /// <summary>Active vehicles for the note form (the chosen one stays in the list even when switched off).</summary>
    public async Task<List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem>> VehicleChoicesAsync(int? selected)
    {
        var list = await db.Vehicles.AsNoTracking()
            .Where(v => v.IsActive || v.Id == selected)
            .OrderBy(v => v.RegistrationNo)
            .Select(v => new { v.Id, v.RegistrationNo, v.FleetNo })
            .ToListAsync();
        return list.Select(v => new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem(
            v.FleetNo is null ? v.RegistrationNo : v.RegistrationNo + " (" + v.FleetNo + ")",
            v.Id.ToString(CultureInfo.InvariantCulture), v.Id == selected)).ToList();
    }

    public async Task<List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem>> DriverChoicesAsync(int? selected)
    {
        var list = await db.Drivers.AsNoTracking()
            .Where(d => d.IsActive || d.Id == selected)
            .OrderBy(d => d.FirstName).ThenBy(d => d.Surname)
            .Select(d => new { d.Id, Name = d.FirstName + " " + d.Surname })
            .ToListAsync();
        return list.Select(d => new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem(d.Name,
            d.Id.ToString(CultureInfo.InvariantCulture), d.Id == selected)).ToList();
    }

    /// <summary>The vehicle a driver drives now (his open link), or null.</summary>
    public Task<int?> LinkedVehicleAsync(int driverId) =>
        db.DriverVehicleLinks.Where(l => l.DriverId == driverId && l.UnlinkedAt == null).Select(l => (int?)l.VehicleId).FirstOrDefaultAsync();

    /// <summary>One note with what its page shows, or null when this user may not see it.</summary>
    public async Task<NoteDetail?> DetailAsync(ClaimsPrincipal user, int noteId)
    {
        var note = await Visible(user).AsTracking()
            .Include(n => n.Category)
            .Include(n => n.Vehicle)
            .Include(n => n.Driver)
            .Include(n => n.Attachments)
            .Include(n => n.Answers)
            .FirstOrDefaultAsync(n => n.Id == noteId);
        if (note is null)
            return null;
        var ids = new[] { note.CreatedByUserId, note.ViewedByUserId ?? 0, note.RemovedByUserId ?? 0 };
        var names = await db.Users.Where(u => ids.Contains(u.Id) && u.CompanyId == note.CompanyId)
            .Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName);
        string? Name(int? id) => id is int i && names.TryGetValue(i, out var n) ? n : null;
        var all = note.Attachments.Where(a => a.Kind == NoteAttachmentKind.Photo).ToList();
        var forDriver = user.IsInRole(Roles.Driver);
        var open = note.RemovedAt is null;
        var photos = all.OrderBy(a => a.SortOrder).Select(a => PhotoView(a, all, note, forDriver && open)).ToList();
        var voices = note.Attachments.Where(a => a.Kind == NoteAttachmentKind.Voice).OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
            .Select((a, i) => new NoteVoiceView(a.Id, i + 1, a.DurationSeconds, a.ContentType, a.StepName)).ToList();
        var videos = note.Attachments.Where(a => a.Kind == NoteAttachmentKind.Video).OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
            .Select((a, i) => new NoteVideoView(a.Id, i + 1, a.DurationSeconds, a.ContentType, a.ThumbPath is not null, a.StepName)).ToList();
        var answers = note.Answers.OrderBy(a => a.SortOrder).ThenBy(a => a.Id).ToList();
        return new NoteDetail(note, note.Category?.Name, note.Vehicle?.RegistrationNo, note.Driver?.FullName,
            NoteRules.By(Name(note.CreatedByUserId), note.ByDriver), Name(note.ViewedByUserId), Name(note.RemovedByUserId),
            photos, forDriver, voices, videos, answers);
    }

    /// <summary>One photo as shown: the AI check, and (Part 9b2) the driver's question, answer and retake.</summary>
    private static NotePhotoView PhotoView(NoteAttachment a, List<NoteAttachment> all, Note note, bool driverMayAct)
    {
        var retake = all.FirstOrDefault(x => x.RetakeOfId == a.Id);
        var saidNo = a.DriverAnswer == NoteDriverAnswer.No;
        var result = a.AiResult is NoteCheckResult.NoMatch || saidNo ? null : a.AiResult;
        var matched = a.StepId is null && a.RetakeOfId is null && !saidNo
            && (a.AiResult is NoteCheckResult.Confirmed or NoteCheckResult.NotConfirmed or NoteCheckResult.Unsure);
        var looksLike = matched ? a.AiStepName : null;
        // Part 9e: the driver is no longer asked "This looks like <step>. Is it?" (free photos are not matched any more);
        // what was answered before 9e still shows.
        string? ask = null;
        var offers = driverMayAct && NoteCheckRules.OffersRetake(a, retake is not null);
        var afterYes = ask is not null && retake is null && NoteCheckRules.IsRemark(a.AiResult);
        var name = a.StepName ?? (a.RetakeOfId is not null ? "Again: " + (a.AiStepName ?? "photo") : null);
        return new NotePhotoView(a.Id, name, a.ThumbPath is not null,
            result,
            a.AiResult is NoteCheckResult.Waiting || saidNo ? null : a.AiReason,
            looksLike,
            ask, offers, afterYes,
            a.StepSource == NoteStepSource.Driver,
            saidNo ? a.AiStepName : null,
            retake is not null,
            retake?.AiResult,
            a.RetakeOfId is not null);
    }

    /// <summary>New notes the office has not opened yet (removed ones not counted).</summary>
    public Task<int> UnviewedAsync() => db.Notes.CountAsync(n => n.ViewedAt == null && n.RemovedAt == null);

    /// <summary>An office user opens a note: the first one marks it viewed for the whole company.</summary>
    public async Task MarkViewedAsync(Note note, int userId)
    {
        if (note.ViewedAt is not null)
            return;
        await db.Notes.Where(n => n.Id == note.Id && n.ViewedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ViewedAt, DateTime.UtcNow).SetProperty(n => n.ViewedByUserId, userId));
    }

    public Task MarkUnviewedAsync(int noteId) =>
        db.Notes.Where(n => n.Id == noteId)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ViewedAt, (DateTime?)null).SetProperty(n => n.ViewedByUserId, (int?)null));

    public async Task RemoveAsync(Note note, int userId, bool byDriver)
    {
        if (note.RemovedAt is not null)
            return;
        note.RemovedAt = DateTime.UtcNow;
        note.RemovedByUserId = userId;
        audit.Add("NoteRemoved", "#" + note.Id.ToString(CultureInfo.InvariantCulture) + (byDriver ? " by the driver" : ""), note.CompanyId);
        await db.SaveChangesAsync();
    }

    public async Task RestoreAsync(Note note)
    {
        if (note.RemovedAt is null)
            return;
        note.RemovedAt = null;
        note.RemovedByUserId = null;
        audit.Add("NoteRestored", "#" + note.Id.ToString(CultureInfo.InvariantCulture), note.CompanyId);
        await db.SaveChangesAsync();
    }
}
