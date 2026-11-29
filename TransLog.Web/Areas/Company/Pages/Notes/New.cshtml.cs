using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Notes;
using TransLog.Web.Security;

namespace TransLog.Web.Areas.CompanyArea.Pages.Notes;

/// <summary>
/// Part 9a: an office note (Owner, Admin, Capturer): /company/notes/new, optionally ?vehicleId=, ?driverId= or
/// ?captureId= from a vehicle, driver or slip page. Sent at once by page-note-form.js to the Send handler.
/// </summary>
[RequestSizeLimit(NoteRules.MaxRequestBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = NoteRules.MaxRequestBytes)]
public class NewModel(AppDbContext db, NoteService notes, NoteSetup setup) : PageModel
{
    public NoteFormView Form { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int? vehicleId, int? driverId, int? captureId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        await setup.EnsureDefaultsAsync(companyId);

        // A slip page passes its slip, with its vehicle and driver.
        var slip = captureId is int c
            ? await db.Captures.AsNoTracking().Where(x => x.Id == c).Select(x => new { x.Id, x.VehicleId, x.DriverId }).FirstOrDefaultAsync()
            : null;
        var vehicle = vehicleId ?? slip?.VehicleId;
        var driver = driverId ?? slip?.DriverId;
        if (vehicle is null && driver is int d)
            vehicle = await notes.LinkedVehicleAsync(d);
        Form = new NoteFormView("office", "/company/notes/new?handler=Send", "/company/notes/",
            await setup.CategoriesAsync(activeOnly: true), await notes.VehicleChoicesAsync(vehicle), await notes.DriverChoicesAsync(driver),
            null, slip?.Id, slip is null ? null : "About slip #" + slip.Id);
        return Page();
    }

    public async Task<IActionResult> OnPostSendAsync()
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int userId)
            return BadRequest(new { error = "Log in again." });
        var (upload, error) = await NoteUpload.ReadAsync(Request);
        if (upload is null)
            return BadRequest(new { error });
        var result = await notes.SaveForOfficeAsync(companyId, userId, upload);
        return result.Ok
            ? new JsonResult(new { ok = true, id = result.NoteId, duplicate = result.Duplicate })
            : BadRequest(new { error = result.Error });
    }
}
