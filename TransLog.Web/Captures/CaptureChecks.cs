using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Data;
using TransLog.Web.Fleet;

namespace TransLog.Web.Captures;

/// <summary>One thing a check found, before it is stored as a <see cref="CaptureFlag"/>.</summary>
public sealed record FoundFlag(string Rule, CheckLevel Level, string Message, string? FieldKey = null, int? OtherCaptureId = null);

/// <summary>Part 5c2: an earlier odometer reading of a vehicle: from a slip (its id) or typed on the vehicle page (no id).</summary>
public sealed record OdoReading(decimal Km, DateOnly Day, int? CaptureId);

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

    // Part 5c2: the number checks.
    public const string Sum = "sum";
    public const string Vat = "vat";
    public const string Weight = "weight";
    public const string OdometerRule = "odometer";
    public const string Tank = "tank";
    public const string Price = "price";

    // Part 7a.
    public const string CategoryRule = "category";
    public const string PhotoCheckRule = "photo_check";

    /// <summary>An odometer may go up at most this much per day since the last reading.</summary>
    public const decimal MaxKmPerDay = 1500m;

    /// <summary>The days of fuel slips the usual price per litre is worked out from, and how many slips it needs.</summary>
    public const int PriceDays = 30;
    public const int PriceMinSlips = 5;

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

    /// <summary>
    /// Required fields of the type that have no value. A missing registration on a slip that is linked to a vehicle is
    /// only a note (many fuel slips print none; 5c2).
    /// </summary>
    public static List<FoundFlag> RequiredFlags(IEnumerable<PromptField> fields, IReadOnlyDictionary<string, string?> data, string? linkedPlate = null) =>
        fields.Where(f => f.Required && (!data.TryGetValue(f.Key, out var v) || string.IsNullOrWhiteSpace(v)))
            .Select(f => f.Key == RegistrationKey && linkedPlate is not null
                ? new FoundFlag(Required, CheckLevel.Note, $"{f.Label} was not read; the slip is linked to {linkedPlate}.", f.Key)
                : new FoundFlag(Required, CheckLevel.Check, f.Label + " was not read.", f.Key))
            .ToList();

    // ---- Part 5c2: the number checks. Each needs all its values; a missing one means the check is skipped. ----

    /// <summary>Litres × price per litre must be the amount, within R1 or 1%.</summary>
    public static FoundFlag? SumFlag(decimal? litres, decimal? pricePerLitre, decimal? amount)
    {
        if (litres is not decimal l || pricePerLitre is not decimal p || amount is not decimal a || l <= 0 || p <= 0 || a <= 0)
            return null;
        var expected = l * p;
        return Math.Abs(expected - a) <= Math.Max(1m, a * 0.01m)
            ? null
            : new(Sum, CheckLevel.Check, $"Litres × price per litre is {Rand(expected)}, but the amount is {Rand(a)}.", "amount");
    }

    /// <summary>Printed VAT must be 15/115 of the amount, within R0.50. No VAT or 0 (zero-rated) is not checked.</summary>
    public static FoundFlag? VatFlag(decimal? vat, decimal? amount)
    {
        if (vat is not decimal v || amount is not decimal a || v <= 0 || a <= 0)
            return null;
        var expected = Math.Round(a * 15m / 115m, 2);
        return Math.Abs(v - expected) <= 0.50m
            ? null
            : new(Vat, CheckLevel.Check, $"VAT is {Rand(v)}, but 15% VAT in {Rand(a)} is {Rand(expected)}.", "vat");
    }

    /// <summary>Gross minus tare must be the net mass, within 20 kg or 0.5% of the gross.</summary>
    public static FoundFlag? WeightFlag(decimal? gross, decimal? tare, decimal? net)
    {
        if (gross is not decimal g || tare is not decimal t || net is not decimal n || g <= 0)
            return null;
        var expected = g - t;
        return Math.Abs(expected - n) <= Math.Max(20m, g * 0.005m)
            ? null
            : new(Weight, CheckLevel.Check, $"Gross {Num(g)} kg − tare {Num(t)} kg is {Num(expected)} kg, but the net is {Num(n)} kg.", "net_kg");
    }

    /// <summary>
    /// The odometer may not be lower than the vehicle's last reading, and may go up at most <see cref="MaxKmPerDay"/>
    /// per day since then (at least one day).
    /// </summary>
    public static FoundFlag? OdometerFlag(decimal? km, DateOnly day, OdoReading? last, string fieldKey)
    {
        if (km is not decimal k || last is null)
            return null;
        var from = last.CaptureId is int id ? $"#{id.ToString(CultureInfo.InvariantCulture)} on {Day(last.Day)}" : $"the vehicle page, {Day(last.Day)}";
        if (k < last.Km)
            return new(OdometerRule, CheckLevel.Check, $"Odometer {Num(k)} km is lower than the last reading of {Num(last.Km)} km ({from}).", fieldKey, last.CaptureId);
        var days = Math.Max(1, day.DayNumber - last.Day.DayNumber);
        var up = k - last.Km;
        return up <= MaxKmPerDay * days
            ? null
            : new(OdometerRule, CheckLevel.Check,
                $"Odometer went up {Num(up)} km in {days} {(days == 1 ? "day" : "days")} since the last reading ({from}); more than {Num(MaxKmPerDay)} km a day.",
                fieldKey, last.CaptureId);
    }

    /// <summary>Litres may not be more than the vehicle's tank plus 5%.</summary>
    public static FoundFlag? TankFlag(decimal? litres, decimal? tank, string? plate)
    {
        if (litres is not decimal l || tank is not decimal t || t <= 0 || l <= t * 1.05m)
            return null;
        return new(Tank, CheckLevel.Check, $"{Num(l)} litres is more than the tank of {plate ?? "the vehicle"} ({Num(t)} litres).", "litres");
    }

    /// <summary>The price per litre printed, or worked out from the amount and litres.</summary>
    public static decimal? PricePerLitre(decimal? printed, decimal? litres, decimal? amount) =>
        printed is > 0 ? printed
        : litres is > 0 && amount is > 0 ? (decimal?)Math.Round(amount.Value / litres.Value, 3)
        : null;

    /// <summary>The price per litre must be within 15% of the company's usual price (median of recent slips, at least 5).</summary>
    public static FoundFlag? PriceFlag(decimal? price, IReadOnlyCollection<decimal> recent)
    {
        if (price is not decimal p || recent.Count < PriceMinSlips)
            return null;
        var usual = Median(recent);
        if (usual <= 0 || Math.Abs(p - usual) <= usual * 0.15m)
            return null;
        return new(Price, CheckLevel.Check,
            $"Price per litre {Rand(p)} is far from the usual {Rand(usual)} (last {PriceDays} days).", "price_per_litre");
    }

    /// <summary>
    /// Part 7a: a type with categories needs one. Only while the slip is being checked (approved and older slips are
    /// left alone). With the AI's suggestion it is a grey note, without one an orange check.
    /// </summary>
    public static FoundFlag? CategoryFlag(bool typeHasCategories, string? category, string? suggestion, bool beingChecked)
    {
        if (!typeHasCategories || category is not null || !beingChecked)
            return null;
        return string.IsNullOrWhiteSpace(suggestion)
            ? new FoundFlag(CategoryRule, CheckLevel.Check, "No category was chosen.")
            : new FoundFlag(CategoryRule, CheckLevel.Note, $"No category fits; the AI suggests \"{suggestion}\".");
    }

    /// <summary>Part 7a: one orange line per photo check that was not answered yes.</summary>
    public static List<FoundFlag> PhotoCheckFlags(IEnumerable<PhotoCheckAnswer> answers) =>
        answers.Where(a => !a.Passed).Select(a => new FoundFlag(PhotoCheckRule, CheckLevel.Check, PhotoCheckRules.Line(a))).ToList();

    public static decimal Median(IReadOnlyCollection<decimal> values)
    {
        var sorted = values.OrderBy(x => x).ToList();
        if (sorted.Count == 0)
            return 0;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2m;
    }

    /// <summary>"R8 250.75" (South African spaces).</summary>
    public static string Rand(decimal v) => "R" + v.ToString("#,0.00", AppCulture.ZA);

    /// <summary>"123 456" or "412.5".</summary>
    public static string Num(decimal v) => v.ToString("#,0.##", AppCulture.ZA);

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

    /// <summary>
    /// Part 5c2: raised whenever the rules change, so read slips are checked again once (by the worker, no AI).
    /// Stored as the platform setting <see cref="VersionKey"/>. 1 = 5c1, 2 = 5c2.
    /// </summary>
    public const int RulesVersion = 3; // 3 = Part 7a (category, photo checks, price per litre by category)

    public const string VersionKey = "Checks.Version";

    /// <summary>
    /// At startup: when the rules are newer than the stored version, every read slip is marked as not checked, and
    /// <see cref="CaptureReader.CheckOldAsync"/> checks them again a few at a time. Returns how many were marked.
    /// </summary>
    public static async Task<int> CheckAgainWhenRulesChangedAsync(AppDbContext context)
    {
        var version = RulesVersion.ToString(CultureInfo.InvariantCulture);
        var row = await context.PlatformSettings.FirstOrDefaultAsync(s => s.Key == VersionKey);
        if (row?.Value == version)
            return 0;
        var marked = await context.Captures.IgnoreQueryFilters()
            .Where(c => c.ChecksAt != null && c.AiReadAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ChecksAt, (DateTime?)null));
        if (row is null)
        {
            row = new PlatformSetting { Key = VersionKey };
            context.PlatformSettings.Add(row);
        }
        row.Value = version;
        row.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        return marked;
    }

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

    /// <summary>The most slips checked again after one vehicle change (newest first).</summary>
    public const int VehicleRecheckMax = 200;

    /// <summary>
    /// Part 6a fix 1: after a vehicle is added or changed (registration, names used on slips, tank, odometer, on/off),
    /// the company's slips still being checked that are linked to it or have a registration line are checked again,
    /// so an old "not one of the company's vehicles" line goes at once. No AI; each sends a live message.
    /// </summary>
    public async Task<int> RecheckForVehicleAsync(int companyId, int vehicleId)
    {
        var ids = await db.Captures.IgnoreQueryFilters()
            .Where(c => c.CompanyId == companyId && c.Status == CaptureStatus.NeedsReview
                        && (c.VehicleId == vehicleId || c.Flags.Any(f => f.Rule == CheckRules.Registration)))
            .OrderByDescending(c => c.Id)
            .Select(c => c.Id)
            .Take(VehicleRecheckMax)
            .ToListAsync();
        await RecheckAsync(companyId, ids);
        return ids.Count;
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
        var samePhotoOf = 0;
        var hashes = await db.CaptureImages.IgnoreQueryFilters()
            .Where(i => i.CompanyId == companyId && i.CaptureId == c.Id)
            .Select(i => i.Sha256).ToListAsync();
        if (hashes.Count > 0)
        {
            var same = await pool.Where(x => x.Images.Any(i => hashes.Contains(i.Sha256))).Select(x => x.Id).OrderBy(x => x).ToListAsync();
            samePhotoOf = same.Where(x => x < c.Id).DefaultIfEmpty().First();
            if (samePhotoOf > 0)
                found.Add(new(CheckRules.SamePhoto, CheckLevel.Check, $"Same photo as #{samePhotoOf}.", null, samePhotoOf));
            newer.AddRange(same.Where(x => x > c.Id));
        }

        // The rest needs what the AI read.
        if (c.AiReadAt is null || c.CaptureTypeId is not int typeId)
            return (found, newer);
        var typeRow = await db.CaptureTypes.Where(t => t.Id == typeId).Select(t => new { t.FieldsJson, t.CategoriesJson }).FirstOrDefaultAsync();
        var fields = PromptRules.FieldsFromJson(typeRow?.FieldsJson);
        var data = CaptureReader.ReadDataJson(c.DataJson);
        decimal? Value(string key) => fields.Any(f => f.Key == key) && data.TryGetValue(key, out var v) ? SlipReader.Number(v) : null;

        // The linked vehicle (5c2: plate, tank, odometer typed on the vehicle page).
        var vehicle = c.VehicleId is int vehicleId
            ? await db.Vehicles.IgnoreQueryFilters().Where(v => v.Id == vehicleId && v.CompanyId == companyId)
                .Select(v => new { v.RegistrationNo, v.TankCapacity, v.CurrentOdometer, v.CreatedAt }).FirstOrDefaultAsync()
            : null;

        // 2. The same slip photographed again: same type, slip date and amount, and the same reference or slip number.
        //    Not when it is already the same photo as that slip (one line is enough; 5c2).
        var refs = CheckRules.RefKeys(c.ReferenceNo, data);
        if (refs.Count > 0 && c.EventDate is DateOnly slipDay)
        {
            var amount = c.Amount;
            var candidates = await pool
                .Where(x => x.CaptureTypeId == typeId && x.EventDate == slipDay && x.Amount == amount)
                .Select(x => new { x.Id, x.ReferenceNo, x.DataJson })
                .ToListAsync();
            var same = candidates
                .Where(x => CheckRules.RefKeys(x.ReferenceNo, CaptureReader.ReadDataJson(x.DataJson)).Overlaps(refs))
                .Select(x => x.Id).OrderBy(x => x).ToList();
            var older = same.Where(x => x < c.Id).DefaultIfEmpty().First();
            if (older > 0 && older != samePhotoOf)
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
            if (CheckRules.RegistrationFlag(printed, known, c.VehicleId, vehicle?.RegistrationNo) is { } regFlag)
                found.Add(regFlag);
        }

        // 5. Required fields (a missing registration is only a note when the slip is linked to a vehicle).
        found.AddRange(CheckRules.RequiredFlags(fields, data, vehicle?.RegistrationNo));

        // ---- Part 5c2: the number checks ----

        // 6. Sums: litres × price = amount (fuel), VAT (receipts), gross − tare = net (weighbridge).
        if (CheckRules.SumFlag(Value("litres"), Value("price_per_litre"), Value("amount")) is { } sumFlag)
            found.Add(sumFlag);
        if (CheckRules.VatFlag(Value("vat"), Value("amount")) is { } vatFlag)
            found.Add(vatFlag);
        if (CheckRules.WeightFlag(Value("gross_kg"), Value("tare_kg"), Value("net_kg")) is { } weightFlag)
            found.Add(weightFlag);

        // 7. Odometer against the vehicle's last reading: the latest earlier slip of the vehicle (slips being checked
        //    count too), else the reading typed on the vehicle page when the vehicle existed by then.
        var odoField = fields.FirstOrDefault(f => f.Core == "Odometer");
        if (odoField is not null && c.Odometer is decimal km && c.VehicleId is int vid && vehicle is not null)
        {
            var day = c.EventDate ?? DateOnly.FromDateTime(AppCulture.ToSast(c.CapturedAt));
            var capturedAt = c.CapturedAt;
            var prev = await pool
                .Where(x => x.VehicleId == vid && x.Odometer != null && x.EventDate != null
                    && (x.EventDate < day || (x.EventDate == day && x.CapturedAt < capturedAt)))
                .OrderByDescending(x => x.EventDate).ThenByDescending(x => x.CapturedAt).ThenByDescending(x => x.Id)
                .Select(x => new { x.Id, x.Odometer, x.EventDate })
                .FirstOrDefaultAsync();
            OdoReading? last = null;
            if (prev is not null)
                last = new OdoReading(prev.Odometer!.Value, prev.EventDate!.Value, prev.Id);
            else if (vehicle.CurrentOdometer is int typed && DateOnly.FromDateTime(AppCulture.ToSast(vehicle.CreatedAt)) is var added && added <= day)
                last = new OdoReading(typed, added, null);
            if (CheckRules.OdometerFlag(km, day, last, odoField.Key) is { } odoFlag)
                found.Add(odoFlag);
        }

        // 8. Litres against the vehicle's tank.
        if (CheckRules.TankFlag(Value("litres"), vehicle?.TankCapacity, vehicle?.RegistrationNo) is { } tankFlag)
            found.Add(tankFlag);

        // 10. Part 7a: the category, and the company's photo checks as answered by the AI.
        if (CheckRules.CategoryFlag(PromptRules.CategoriesFromJson(typeRow?.CategoriesJson).Count > 0, c.Category, c.CategorySuggestion,
                c.Status == CaptureStatus.NeedsReview) is { } categoryFlag)
            found.Add(categoryFlag);
        found.AddRange(CheckRules.PhotoCheckFlags(PhotoCheckRules.FromJson(c.PhotoChecksJson)));

        // 9. Price per litre against the company's usual price: fuel slips of the same type over the last 30 days up to
        //    the slip date; needs at least 5. Part 7a: the same category (Diesel with Diesel) when the slip has one,
        //    else the same fuel type text as before.
        if (fields.Any(f => f.Key == "litres") && c.EventDate is DateOnly priceDay
            && CheckRules.PricePerLitre(Value("price_per_litre"), Value("litres"), Value("amount")) is decimal price)
        {
            var start = priceDay.AddDays(-CheckRules.PriceDays);
            var category = c.Category;
            var recentQuery = pool
                .Where(x => x.CaptureTypeId == typeId && x.AiReadAt != null && x.EventDate != null && x.EventDate >= start && x.EventDate <= priceDay);
            if (category is not null)
                recentQuery = recentQuery.Where(x => x.Category == category);
            var recent = await recentQuery
                .OrderByDescending(x => x.EventDate)
                .Select(x => x.DataJson)
                .Take(500)
                .ToListAsync();
            var fuelType = category is null && data.TryGetValue("fuel_type", out var ft) ? CheckRules.RefKey(ft) : "";
            var prices = new List<decimal>();
            foreach (var json in recent)
            {
                var d = CaptureReader.ReadDataJson(json);
                if (fuelType.Length > 0 && (!d.TryGetValue("fuel_type", out var oft) || CheckRules.RefKey(oft) != fuelType))
                    continue;
                d.TryGetValue("price_per_litre", out var pp);
                d.TryGetValue("litres", out var pl);
                d.TryGetValue("amount", out var pa);
                if (CheckRules.PricePerLitre(SlipReader.Number(pp), SlipReader.Number(pl), SlipReader.Number(pa)) is decimal other)
                    prices.Add(other);
            }
            if (CheckRules.PriceFlag(price, prices) is { } priceFlag)
                found.Add(priceFlag);
        }
        return (found, newer);
    }
}
