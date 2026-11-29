using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.DriverArea.Pages.Notes;

/// <summary>
/// Part 9a: the driver writes a note (/driver/notes/new, optionally ?vehicleId= or ?captureId= from a slip page). The
/// vehicle starts as his linked truck. The note is kept on the phone and sent by page-note-queue.js to the Send handler.
/// </summary>
[RequestSizeLimit(NoteRules.MaxRequestBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = NoteRules.MaxRequestBytes)]
public class NewModel(AppDbContext db, NoteService notes, NoteSetup setup) : PageModel
{
    public bool HasDriver { get; private set; }

    public NoteFormView Form { get; private set; } = null!;

    public async Task OnGetAsync(int? vehicleId, int? captureId)
    {
        var userId = User.GetUserId();
        var driver = await db.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.UserId == userId);
        HasDriver = driver is not null;
        if (driver is null)
            return;

        await setup.EnsureDefaultsAsync(driver.CompanyId);
        // A slip page passes its slip: only the driver's own slips count.
        int? slip = captureId is int c && await db.Captures.AnyAsync(x => x.Id == c && (x.CapturedByUserId == userId || x.DriverId == driver.Id)) ? c : null;
        var vehicle = vehicleId ?? (slip is int s ? await db.Captures.Where(x => x.Id == s).Select(x => x.VehicleId).FirstOrDefaultAsync() : null)
            ?? await notes.LinkedVehicleAsync(driver.Id);
        Form = new NoteFormView("driver", "/driver/notes/new?handler=Send", "/driver/notes",
            await setup.CategoriesAsync(activeOnly: true), await notes.VehicleChoicesAsync(vehicle), null, null, slip,
            slip is int n ? "About your slip #" + n : null);
    }

    /// <summary>Receives one note. Answers { ok, id, duplicate } or, with status 400, { error } (the phone stops retrying it).</summary>
    public async Task<IActionResult> OnPostSendAsync()
    {
        if (User.GetUserId() is not int userId)
            return BadRequest(new { error = "Log in again." });
        var (upload, error) = await NoteUpload.ReadAsync(Request);
        if (upload is null)
            return BadRequest(new { error });
        var result = await notes.SaveForDriverAsync(userId, upload);
        return result.Ok
            ? new JsonResult(new { ok = true, id = result.NoteId, duplicate = result.Duplicate })
            : BadRequest(new { error = result.Error });
    }
}
