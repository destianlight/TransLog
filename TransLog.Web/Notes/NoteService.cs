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

/// <summary>
/// Part 9a: one note as it arrives from the driver's phone (page-note-queue.js) or the office page, in one multipart post:
/// fields <c>clientKey</c>, <c>createdAt</c> and <c>locAt</c> (milliseconds since 1970, UTC), <c>categoryId</c>, <c>text</c>,
/// <c>vehicleId</c>, <c>driverId</c> (office), <c>captureId</c>, <c>lat</c>, <c>lng</c>, <c>acc</c>; files <c>photo_0</c> …
/// with <c>thumb_0</c> … and fields <c>step_0</c> …. Numbers use "." (invariant culture).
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
    int? CaptureId, string By, bool Viewed, bool Removed, bool HasLocation, List<int> PhotoIds, int AiRemarks = 0);

/// <summary>A photo on the note page. Part 9b: the AI check (null = nothing checked) and, for a free photo, the step it looks like.</summary>
public sealed record NotePhotoView(int Id, string? StepName, bool HasThumb, NoteCheckResult? Result = null, string? Reason = null, string? LooksLike = null);

/// <summary>
/// Part 9a: saves notes and answers who may see them. A note is never refused for missing information: a category,
/// vehicle, driver or slip that does not fit is simply left off, and photos that cannot be used are skipped. Only an
/// empty note (no text, no photo) is refused.
/// </summary>
public class NoteService(AppDbContext db, IFileStore files, AuditLogger audit, CaptureLive live, TransLog.Web.Ai.AiQueue aiQueue, ILogger<NoteService> log)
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
            var step = p.StepId is int sid && category is not null && !usedSteps.Contains(sid) ? category.Steps.FirstOrDefault(s => s.Id == sid) : null;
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

        // Part 9b: drivers' photos wait for the AI check when there is something to check them against: a plan photo
        // whose step has an insight, or a free photo when some step has one. Office notes are not checked.
        if (byDriver && note.Attachments.Count > 0)
        {
            var active = await db.NoteCategories.AsNoTracking().Include(x => x.Steps).Where(x => x.IsActive).ToListAsync();
            var freeSteps = NoteCheckRules.Candidates(category, active, usedSteps);
            foreach (var a in note.Attachments)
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
                else if (step is null && freeSteps.Count > 0)
                    a.AiResult = NoteCheckResult.Waiting;
            }
        }

        // Plan photos first in the plan's order, then the extras in the order they were taken.
        var order = category?.Steps.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Select(s => s.Id).ToList() ?? new List<int>();
        var sorted = note.Attachments
            .Select((a, i) => (a, i))
            .OrderBy(x => x.a.StepId is int s ? order.IndexOf(s) : NoteRules.MaxSteps + 1)
            .ThenBy(x => x.i)
            .Select(x => x.a)
            .ToList();
        for (var i = 0; i < sorted.Count; i++)
            sorted[i].SortOrder = i;

        if (note.Text is null && note.Attachments.Count == 0)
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
        if (note.Attachments.Any(a => a.AiResult == NoteCheckResult.Waiting))
            aiQueue.Wake();
        return new NoteSaveResult(true, note.Id, Skipped: skipped);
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
            PhotoIds = n.Attachments.Where(a => a.Kind == NoteAttachmentKind.Photo).OrderBy(a => a.SortOrder).Select(a => a.Id).ToList(),
            Remarks = n.Attachments.Count(a => a.AiResult == NoteCheckResult.NotConfirmed || a.AiResult == NoteCheckResult.Unsure),
        }).ToListAsync();
        return raw.Select(r => new NoteRow(r.Id, r.CreatedAt, r.Category, NoteRules.Preview(r.Text), r.Vehicle, r.Driver, r.CaptureId,
            NoteRules.By(r.Author, r.ByDriver), r.Viewed, r.Removed, r.HasLocation, r.PhotoIds, r.Remarks)).ToList();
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
            .FirstOrDefaultAsync(n => n.Id == noteId);
        if (note is null)
            return null;
        var ids = new[] { note.CreatedByUserId, note.ViewedByUserId ?? 0, note.RemovedByUserId ?? 0 };
        var names = await db.Users.Where(u => ids.Contains(u.Id) && u.CompanyId == note.CompanyId)
            .Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName);
        string? Name(int? id) => id is int i && names.TryGetValue(i, out var n) ? n : null;
        var photos = note.Attachments
            .Where(a => a.Kind == NoteAttachmentKind.Photo)
            .OrderBy(a => a.SortOrder)
            .Select(a => new NotePhotoView(a.Id, a.StepName, a.ThumbPath is not null,
                a.AiResult is NoteCheckResult.NoMatch ? null : a.AiResult,
                a.AiResult is NoteCheckResult.Waiting ? null : a.AiReason,
                a.StepId is null && a.AiResult is not (null or NoteCheckResult.NoMatch or NoteCheckResult.Waiting or NoteCheckResult.NotChecked) ? a.AiStepName : null))
            .ToList();
        return new NoteDetail(note, note.Category?.Name, note.Vehicle?.RegistrationNo, note.Driver?.FullName,
            NoteRules.By(Name(note.CreatedByUserId), note.ByDriver), Name(note.ViewedByUserId), Name(note.RemovedByUserId),
            photos, user.IsInRole(Roles.Driver));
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
