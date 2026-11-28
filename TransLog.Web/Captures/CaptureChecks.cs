using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Data;
using TransLog.Web.Fleet;

namespace TransLog.Web.Captures;

/// <summary>One thing a check found, before it is stored as a <see cref="CaptureFlag"/>.</summary>
public sealed record FoundFlag(string Rule, CheckLevel Level, string Message, string? FieldKey = null, int? OtherCaptureId = null);

/// <summary>A name a slip may print for a vehicle: its plate or a name used on slips (both normalised).</summary>
public sealed record KnownPlate(int VehicleId, string Name, string Plate);

/// <summary>
/// Part 5c1: the rules themselves, without the database (tested on their own). Fixed for every company for now;
/// a rule only runs when the slip's type has the fields it needs.
/// </summary>
public static class CheckRules
{
    public const string SamePhoto = "same_photo";
    public const string SameSlip = "same_slip";
    public const string SlipDate = "slip_date";
    public const string OldSlip = "old_slip";
    public const string Registration = "registration";
    public const string Required = "required";

    /// <summary>A phone slip dated more than this many days before its photo is an "old slip" (a note, not a problem).</summary>
    public const int OldSlipDays = 7;

    /// <summary>The field key that holds the registration on the built-in types.</summary>
    public const string RegistrationKey = "registration";

    /// <summary>The field key of the slip number on fuel slips (kept apart from the reference number).</summary>
    public const string SlipNumberKey = "slip_number";

    /// <summary>
    /// The slip date may not be later than the day the photo was taken (office uploads: the day it arrived).
    /// A phone slip much older than its photo gets a note; office uploads are often old slips, so they do not.
    /// </summary>
    public static FoundFlag? DateFlag(DateOnly? slipDate, DateTime capturedAtUtc, bool office, string? fieldKey = null)
    {
        if (slipDate is not DateOnly d)
            return null;
        var photoDay = DateOnly.FromDateTime(AppCulture.ToSast(capturedAtUtc));
        if (d > photoDay)
            return new(SlipDate, CheckLevel.Check,
                $"The slip date {Day(d)} is later than the {(office ? "upload" : "photo")} date {Day(photoDay)}.", fieldKey);
        if (!office && d < photoDay.AddDays(-OldSlipDays))
        {
            var days = photoDay.DayNumber - d.DayNumber;
            return new(OldSlip, CheckLevel.Note, $"Old slip: dated {Day(d)}, photographed {Day(photoDay)} ({days} days later).", fieldKey);
        }
        return null;
    }

    /// <summary>Required fields of the type that have no value.</summary>
    public static List<FoundFlag> RequiredFlags(IEnumerable<PromptField> fields, IReadOnlyDictionary<string, string?> data) =>
        fields.Where(f => f.Required && (!data.TryGetValue(f.Key, out var v) || string.IsNullOrWhiteSpace(v)))
            .Select(f => new FoundFlag(Required, CheckLevel.Check, f.Label + " was not read.", f.Key))
            .ToList();

    /// <summary>
    /// The printed registration must be a known vehicle (plate or name used on slips). One character off is a
    /// "Did you mean"; a known vehicle other than the one the slip is linked to is flagged too. Empty: nothing here
    /// (a required registration is flagged by <see cref="RequiredFlags"/>).
    /// </summary>
    public static FoundFlag? RegistrationFlag(string? printed, IReadOnlyList<KnownPlate> known, int? linkedVehicleId, string? linkedPlate)
    {
        var n = Plates.Normalize(printed);
        if (n.Length == 0)
            return null;
        var exact = known.FirstOrDefault(k => k.Name == n);
        if (exact is not null)
        {
            if (linkedVehicleId is int linked && linked != exact.VehicleId)
                return new(Registration, CheckLevel.Check,
                    $"The slip shows {exact.Plate}, but it is linked to {linkedPlate ?? "another vehicle"}.", RegistrationKey);
            return null;
        }
        var near = known.Where(k => OneOff(k.Name, n)).Select(k => k.Plate).Distinct().ToList();
        return near.Count == 1
            ? new(Registration, CheckLevel.Check, $"Registration {n} is not a known vehicle. Did you mean {near[0]}?", RegistrationKey)
            : new(Registration, CheckLevel.Check, $"Registration {n} is not one of the company's vehicles.", RegistrationKey);
    }

    /// <summary>True when the two differ by exactly one letter (changed, added or left out); both at least 4 long.</summary>
    public static bool OneOff(string a, string b)
    {
        if (a.Length < 4 || b.Length < 4 || a == b || Math.Abs(a.Length - b.Length) > 1)
            return false;
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j])
            {
                i++;
                j++;
                continue;
            }
            if (++edits > 1)
                return false;
            if (a.Length > b.Length)
                i++;
            else if (b.Length > a.Length)
                j++;
            else
            {
                i++;
                j++;
            }
        }
        edits += (a.Length - i) + (b.Length - j);
        return edits == 1;
    }

    /// <summary>A reference or slip number for comparing: letters and digits only, upper case ("s-023 0410" → "S0230410").</summary>
    public static string RefKey(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : new string(text.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>The numbers that identify a slip: its reference number and, when the type has one, its slip number.</summary>
    public static HashSet<string> RefKeys(string? referenceNo, IReadOnlyDictionary<string, string?> data)
    {
        var keys = new HashSet<string>();
        if (RefKey(referenceNo) is { Length: > 0 } r)
            keys.Add(r);
        if (data.TryGetValue(SlipNumberKey, out var slip) && RefKey(slip) is { Length: > 0 } s)
            keys.Add(s);
        return keys;
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// Part 5c1: runs the checks on one slip and stores what they found (its flags are replaced). Runs on arrival (same
/// photo), after the AI read, after a driver corrects values, after Remove (for the slips that pointed at it) and
/// Restore, and once for slips from before 5c (the worker). Runs without a login too, so every query ignores the
/// tenant filter and names the company itself. Only the newer of two duplicates is flagged.
/// </summary>
public class CaptureChecks(AppDbContext db, CaptureLive live)
{
    /// <summary>The note on a slip that was not read because the same photo was sent before.</summary>
    public const string NotReadNote = "Not read: the same photo was sent before.";

    /// <summary>Runs the checks on a tracked capture and saves. With <paramref name="others"/>, newer slips that turn
    /// out to be duplicates of this one are checked again too (they may have been read first).</summary>
    public async Task<List<FoundFlag>> RunAsync(Capture c, bool others = true)
    {
        var (found, newer) = await FindAsync(c);

        await db.CaptureFlags.IgnoreQueryFilters().Where(f => f.CompanyId == c.CompanyId && f.CaptureId == c.Id).ExecuteDeleteAsync();
        var now = DateTime.UtcNow;
        foreach (var f in found)
        {
            db.CaptureFlags.Add(new CaptureFlag
            {
                CompanyId = c.CompanyId,
                CaptureId = c.Id,
                Rule = f.Rule,
                FieldKey = f.FieldKey,
                Level = f.Level,
                Message = f.Message.Length > 300 ? f.Message[..300] : f.Message,
                OtherCaptureId = f.OtherCaptureId,
                CreatedAt = now,
            });
        }
        c.ChecksAt = now;
        await db.SaveChangesAsync();

        if (others)
            await RecheckAsync(c.CompanyId, newer);
        return found;
    }

    /// <summary>After a slip is removed: the slips whose flags point at it are checked again (the duplicate note goes).</summary>
    public async Task RecheckPointingAtAsync(int companyId, int captureId)
    {
        var ids = await db.CaptureFlags.IgnoreQueryFilters()
            .Where(f => f.CompanyId == companyId && f.OtherCaptureId == captureId && f.CaptureId != captureId)
            .Select(f => f.CaptureId).Distinct().ToListAsync();
        await RecheckAsync(companyId, ids);
    }

    private async Task RecheckAsync(int companyId, IEnumerable<int> ids)
    {
        foreach (var id in ids.Distinct())
        {
            var other = await db.Captures.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId);
            if (other is null)
                continue;
            await RunAsync(other, others: false);
            var driverUserId = other.DriverId is int d
                ? await db.Drivers.IgnoreQueryFilters().Where(x => x.Id == d && x.CompanyId == companyId).Select(x => x.UserId).FirstOrDefaultAsync()
                : null;
            await live.ChangedAsync(companyId, other.Id, other.Status, false, other.CapturedByUserId, driverUserId);
        }
    }

    /// <summary>What the rules find, plus newer slips (not removed) that are duplicates of this one.</summary>
    private async Task<(List<FoundFlag> Found, List<int> Newer)> FindAsync(Capture c)
    {
        var found = new List<FoundFlag>();
        var newer = new List<int>();
        var companyId = c.CompanyId;
        var pool = db.Captures.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.Id != c.Id && x.Status != CaptureStatus.Removed);

        // 1. The same photo (same file hash) as another slip of the company.
        var hashes = await db.CaptureImages.IgnoreQueryFilters()
            .Where(i => i.CompanyId == companyId && i.CaptureId == c.Id)
            .Select(i => i.Sha256).ToListAsync();
        if (hashes.Count > 0)
        {
            var same = await pool.Where(x => x.Images.Any(i => hashes.Contains(i.Sha256))).Select(x => x.Id).OrderBy(x => x).ToListAsync();
            var older = same.Where(x => x < c.Id).DefaultIfEmpty().First();
            if (older > 0)
                found.Add(new(CheckRules.SamePhoto, CheckLevel.Check, $"Same photo as #{older}.", null, older));
            newer.AddRange(same.Where(x => x > c.Id));
        }

        // The rest needs what the AI read.
        if (c.AiReadAt is null || c.CaptureTypeId is not int typeId)
            return (found, newer);
        var fields = PromptRules.FieldsFromJson(await db.CaptureTypes.Where(t => t.Id == typeId).Select(t => t.FieldsJson).FirstOrDefaultAsync());
        var data = CaptureReader.ReadDataJson(c.DataJson);

        // 2. The same slip photographed again: same type, slip date and amount, and the same reference or slip number.
        var refs = CheckRules.RefKeys(c.ReferenceNo, data);
        if (refs.Count > 0 && c.EventDate is DateOnly day)
        {
            var amount = c.Amount;
            var candidates = await pool
                .Where(x => x.CaptureTypeId == typeId && x.EventDate == day && x.Amount == amount)
                .Select(x => new { x.Id, x.ReferenceNo, x.DataJson })
                .ToListAsync();
            var same = candidates
                .Where(x => CheckRules.RefKeys(x.ReferenceNo, CaptureReader.ReadDataJson(x.DataJson)).Overlaps(refs))
                .Select(x => x.Id).OrderBy(x => x).ToList();
            var older = same.Where(x => x < c.Id).DefaultIfEmpty().First();
            if (older > 0)
                found.Add(new(CheckRules.SameSlip, CheckLevel.Check, $"Possible duplicate of #{older}: same number, date and amount.", null, older));
            newer.AddRange(same.Where(x => x > c.Id));
        }

        // 3. The slip date.
        var office = await db.CaptureImages.IgnoreQueryFilters()
            .Where(i => i.CompanyId == companyId && i.CaptureId == c.Id)
            .OrderBy(i => i.SortOrder).Select(i => (ImageSource?)i.Source).FirstOrDefaultAsync() == ImageSource.Office;
        var dateKey = fields.FirstOrDefault(f => f.Core == "EventDate")?.Key;
        if (CheckRules.DateFlag(c.EventDate, c.CapturedAt, office, dateKey) is { } dateFlag)
            found.Add(dateFlag);

        // 4. The registration (types with a "registration" field).
        if (fields.Any(f => f.Key == CheckRules.RegistrationKey) && data.TryGetValue(CheckRules.RegistrationKey, out var printed)
            && !string.IsNullOrWhiteSpace(printed))
        {
            var vehicles = await db.Vehicles.IgnoreQueryFilters().Where(v => v.CompanyId == companyId)
                .Select(v => new { v.Id, v.RegistrationNo }).ToListAsync();
            var aliases = await db.VehicleAliases.IgnoreQueryFilters().Where(a => a.CompanyId == companyId)
                .Select(a => new { a.VehicleId, a.Alias }).ToListAsync();
            var plates = vehicles.ToDictionary(v => v.Id, v => v.RegistrationNo);
            var known = vehicles.Select(v => new KnownPlate(v.Id, v.RegistrationNo, v.RegistrationNo))
                .Concat(aliases.Where(a => plates.ContainsKey(a.VehicleId)).Select(a => new KnownPlate(a.VehicleId, a.Alias, plates[a.VehicleId])))
                .ToList();
            var linkedPlate = c.VehicleId is int vid && plates.TryGetValue(vid, out var p) ? p : null;
            if (CheckRules.RegistrationFlag(printed, known, c.VehicleId, linkedPlate) is { } regFlag)
                found.Add(regFlag);
        }

        // 5. Required fields.
        found.AddRange(CheckRules.RequiredFlags(fields, data));
        return (found, newer);
    }
}
