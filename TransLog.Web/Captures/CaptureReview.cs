using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Security;

namespace TransLog.Web.Captures;

/// <summary>
/// Part 6a: the office review of a slip: set or change its vehicle and driver, approve, reject, and find the next slip
/// to check. Value corrections go through <see cref="CaptureActions.SaveValuesAsync"/> (same history as the driver's).
/// The caller loaded the capture through the tenant filter and checked that the user may review.
/// </summary>
public class CaptureReview(AppDbContext db, AuditLogger audit, CaptureActions actions, CaptureChecks checks)
{
    /// <summary>The CaptureEdit field keys for the vehicle and the driver (no type field starts with "@").</summary>
    public const string VehicleKey = "@vehicle";
    public const string DriverKey = "@driver";

    public const int MaxNote = 300;

    /// <summary>The office may change the vehicle, driver and values, approve or reject only while it is being checked.</summary>
    public static bool Reviewable(Capture c) => c.Status == CaptureStatus.NeedsReview;

    /// <summary>Approve needs a known type (otherwise there are no values to report on).</summary>
    public static bool MayApprove(Capture c) => Reviewable(c) && c.CaptureTypeId is not null;

    /// <summary>Owner, Admin and Capturer review; Viewers only look.</summary>
    public static bool MayReview(System.Security.Claims.ClaimsPrincipal user) =>
        user.IsInRole(Roles.Owner) || user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Capturer);

    /// <summary>The reasons offered on Reject, in this order.</summary>
    public static readonly RejectReason[] Reasons = [RejectReason.NotASlip, RejectReason.Retake, RejectReason.Duplicate, RejectReason.Other];

    public static string ReasonLabel(RejectReason r) => r switch
    {
        RejectReason.NotASlip => "Not a slip",
        RejectReason.Retake => "Cannot be read: please photograph it again",
        RejectReason.Duplicate => "Sent twice",
        _ => "Other",
    };

    /// <summary>What the driver and the office see: "Sent twice" or "Sent twice: the note".</summary>
    public static string ReasonText(RejectReason? reason, string? note)
    {
        var label = reason is RejectReason r ? (r == RejectReason.Other && !string.IsNullOrWhiteSpace(note) ? "" : ReasonLabel(r)) : "";
        if (string.IsNullOrWhiteSpace(note))
            return label.Length > 0 ? label : "No reason given";
        return label.Length > 0 ? label + ": " + note.Trim() : note.Trim();
    }

    /// <summary>One sentence per check rule: what it means and what to do (review page).</summary>
    public static string Explain(string rule) => rule switch
    {
        CheckRules.SamePhoto => "The very same photo file was sent before. Open the other slip to compare; usually remove this one.",
        CheckRules.SameSlip => "Another slip has the same number, date and amount. Compare the two photos; if it is the same paper slip, remove one.",
        CheckRules.SlipDate => "Look at the date printed on the slip. If the AI misread it, fix the slip date.",
        CheckRules.OldSlip => "Fine when the driver sent an old slip on purpose.",
        CheckRules.Registration => "Pick the right vehicle, or fix the registration. If slips often print it like this, add it to the vehicle's names used on slips.",
        CheckRules.Required => "Fill it in from the photo, or leave it empty when it is not printed.",
        CheckRules.Sum => "Litres, price per litre or the amount is probably misread. Compare them with the photo.",
        CheckRules.Vat => "The VAT or the amount is probably misread. Compare them with the photo.",
        CheckRules.Weight => "Gross, tare or net is probably misread. Compare them with the photo.",
        CheckRules.OdometerRule => "Check the odometer on the photo. A wrong reading on the earlier slip can also cause this.",
        CheckRules.Tank => "Check the litres. The tank size on the vehicle page may also be wrong or missing.",
        CheckRules.Price => "Check the price per litre and the amount; a different fuel or a misread can cause this.",
        _ => "",
    };

    /// <summary>
    /// Sets the vehicle and driver (null = none). Only the company's own (tenant filter); others are refused.
    /// Each change is a CaptureEdit row with the plate or name; the checks run again. Returns an error or null.
    /// </summary>
    public async Task<string?> SetLinksAsync(Capture c, int? vehicleId, int? driverId, int userId)
    {
        if (vehicleId == c.VehicleId && driverId == c.DriverId)
            return null;
        string? newPlate = null, newDriver = null;
        if (vehicleId is int v)
        {
            newPlate = await db.Vehicles.Where(x => x.Id == v).Select(x => x.RegistrationNo).FirstOrDefaultAsync();
            if (newPlate is null)
                return "Vehicle not found.";
        }
        if (driverId is int d)
        {
            newDriver = await db.Drivers.Where(x => x.Id == d).Select(x => x.FirstName + " " + x.Surname).FirstOrDefaultAsync();
            if (newDriver is null)
                return "Driver not found.";
        }

        var now = DateTime.UtcNow;
        var changed = new List<string>();
        if (vehicleId != c.VehicleId)
        {
            var oldPlate = c.VehicleId is int ov ? await db.Vehicles.Where(x => x.Id == ov).Select(x => x.RegistrationNo).FirstOrDefaultAsync() : null;
            Edit(c, VehicleKey, oldPlate, newPlate, userId, now);
            c.VehicleId = vehicleId;
            changed.Add("Vehicle");
        }
        if (driverId != c.DriverId)
        {
            var oldDriver = c.DriverId is int od ? await db.Drivers.Where(x => x.Id == od).Select(x => x.FirstName + " " + x.Surname).FirstOrDefaultAsync() : null;
            Edit(c, DriverKey, oldDriver, newDriver, userId, now);
            c.DriverId = driverId;
            changed.Add("Driver");
        }
        audit.Add("CaptureEdited", $"#{c.Id}: {string.Join(", ", changed)}", c.CompanyId);
        await db.SaveChangesAsync();
        await checks.RunAsync(c); // registration, odometer and tank depend on the vehicle
        await actions.NotifyAsync(c);
        return null;
    }

    private void Edit(Capture c, string key, string? old, string? value, int userId, DateTime now) =>
        db.CaptureEdits.Add(new CaptureEdit
        {
            CompanyId = c.CompanyId,
            CaptureId = c.Id,
            FieldKey = key,
            OldValue = old,
            NewValue = value,
            UserId = userId,
            ByDriver = false,
            At = now,
        });

    /// <summary>
    /// Approves a slip that is being checked and has a type. Returns an error or null. Safe when two people press at
    /// once: only the first one changes it (a conditional update), the second gets <see cref="AlreadyAsync"/>.
    /// </summary>
    public async Task<string?> ApproveAsync(Capture c, int userId)
    {
        if (!Reviewable(c))
            return await AlreadyAsync(c);
        if (c.CaptureTypeId is null)
            return "This slip has no type yet, so it cannot be approved.";
        return await DecideAsync(c, userId, CaptureStatus.Approved, null, null);
    }

    public async Task<string?> RejectAsync(Capture c, int userId, RejectReason? reason, string? note)
    {
        if (!Reviewable(c))
            return await AlreadyAsync(c);
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (reason is not RejectReason r || !Reasons.Contains(r))
            return "Choose why the slip is rejected.";
        if (r == RejectReason.Other && note is null)
            return "Say why the slip is rejected.";
        if (note is { Length: > MaxNote })
            return $"The note may have at most {MaxNote} characters.";
        return await DecideAsync(c, userId, CaptureStatus.Rejected, r, note);
    }

    private async Task<string?> DecideAsync(Capture c, int userId, CaptureStatus status, RejectReason? reason, string? note)
    {
        var now = DateTime.UtcNow;
        var done = await db.Captures
            .Where(x => x.Id == c.Id && x.Status == CaptureStatus.NeedsReview)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.ReviewedAt, now)
                .SetProperty(x => x.ReviewedByUserId, userId)
                .SetProperty(x => x.RejectReason, reason)
                .SetProperty(x => x.ReviewNote, note));
        if (done == 0)
        {
            await db.Entry(c).ReloadAsync();
            return await AlreadyAsync(c);
        }
        audit.Add(status == CaptureStatus.Approved ? "CaptureApproved" : "CaptureRejected",
            status == CaptureStatus.Approved ? $"#{c.Id}" : $"#{c.Id}: {ReasonText(reason, note)}", c.CompanyId);
        await db.SaveChangesAsync();
        // The update went straight to the database; the tracked copy follows without being saved again.
        db.Entry(c).State = EntityState.Detached;
        c.Status = status;
        c.ReviewedAt = now;
        c.ReviewedByUserId = userId;
        c.RejectReason = reason;
        c.ReviewNote = note;
        await actions.NotifyAsync(c);
        return null;
    }

    /// <summary>"Already approved by Anna, 2026-11-28 14:02." (or the slip's other state).</summary>
    public async Task<string> AlreadyAsync(Capture c)
    {
        var who = c.ReviewedByUserId is int by
            ? await db.Users.Where(u => u.Id == by && u.CompanyId == c.CompanyId).Select(u => u.FullName).FirstOrDefaultAsync()
            : null;
        var when = c.ReviewedAt is DateTime at ? AppCulture.ToSast(at).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null;
        var tail = (who is null ? "" : " by " + who) + (when is null ? "" : ", " + when) + ".";
        return c.Status switch
        {
            CaptureStatus.Approved => "Already approved" + tail,
            CaptureStatus.Rejected => "Already rejected" + tail,
            CaptureStatus.Removed => "This slip was removed.",
            CaptureStatus.Uploading or CaptureStatus.Processing => "This slip is being read; try again in a moment.",
            _ => "This slip can no longer be changed.",
        };
    }

    /// <summary>Slips being checked, oldest first (the review queue).</summary>
    public IQueryable<Capture> Queue() =>
        db.Captures.Where(c => c.Status == CaptureStatus.NeedsReview).OrderBy(c => c.ReceivedAt).ThenBy(c => c.Id);

    /// <summary>The next slip to check after this one in the queue (oldest first, then from the start); null when none.</summary>
    public async Task<int?> NextAsync(int afterId, DateTime afterReceivedAt)
    {
        var after = await db.Captures
            .Where(c => c.Status == CaptureStatus.NeedsReview && c.Id != afterId
                        && (c.ReceivedAt > afterReceivedAt || (c.ReceivedAt == afterReceivedAt && c.Id > afterId)))
            .OrderBy(c => c.ReceivedAt).ThenBy(c => c.Id)
            .Select(c => (int?)c.Id).FirstOrDefaultAsync();
        return after ?? await Queue().Where(c => c.Id != afterId).Select(c => (int?)c.Id).FirstOrDefaultAsync();
    }

    public Task<int> ToCheckAsync() => db.Captures.CountAsync(c => c.Status == CaptureStatus.NeedsReview);
}
