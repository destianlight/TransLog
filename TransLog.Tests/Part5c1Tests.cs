using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web;
using TransLog.Web.Ai;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using Capture = TransLog.Web.Data.Capture;

namespace TransLog.Tests;

/// <summary>Part 5c1 helpers: uploads with chosen bytes, slips made to look read, running the checks.</summary>
public static class ChecksFlow
{
    private static readonly Regex Token = new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");

    /// <summary>One photo through office capture with these exact bytes; returns the capture id.</summary>
    public static async Task<int> UploadAsync(Browser owner, byte[] photo, int? driverId = null, int? vehicleId = null)
    {
        var page = await owner.GetAsync("/company/capture");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = Token.Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Guid.NewGuid().ToString()), "clientKey");
        if (driverId is int d)
            form.Add(new StringContent(d.ToString(CultureInfo.InvariantCulture)), "driverId");
        if (vehicleId is int v)
            form.Add(new StringContent(v.ToString(CultureInfo.InvariantCulture)), "vehicleId");
        var content = new ByteArrayContent(photo);
        content.Headers.ContentType = new("image/jpeg");
        form.Add(content, "photo", "photo.jpg");
        var request = new HttpRequestMessage(HttpMethod.Post, "/company/capture?handler=Upload") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        var r = await owner.Client.SendAsync(request);
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, body);
        return int.Parse(Regex.Match(body, "\"id\"\\s*:\\s*(\\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>Makes a slip look read as a fuel slip with these values (as the worker stores it), without running the checks.</summary>
    public static async Task MakeFuelAsync(TestApp app, int id, Dictionary<string, string?> data, DateOnly? slipDate, decimal? amount, string? referenceNo)
    {
        var fuel = await Part5bFlow.InDbAsync(app, db => db.CaptureTypes.Where(t => t.Key == "fuel" && t.Scope == PromptScope.Global).Select(t => t.Id).SingleAsync());
        int? typeId = fuel;
        DateTime? readAt = DateTime.UtcNow;
        var json = System.Text.Json.JsonSerializer.Serialize(data);
        // Part 5c2: the core columns for litres and odometer, as the worker stores them.
        var litres = data.TryGetValue("litres", out var l) ? SlipReader.Number(l) : null;
        var odometer = data.TryGetValue("odometer", out var o) ? SlipReader.Number(o) : null;
        await Part5bFlow.InDbAsync(app, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Status, CaptureStatus.NeedsReview)
            .SetProperty(c => c.Quantity, litres)
            .SetProperty(c => c.Odometer, odometer)
            .SetProperty(c => c.CaptureTypeId, typeId)
            .SetProperty(c => c.EventDate, slipDate)
            .SetProperty(c => c.Amount, amount)
            .SetProperty(c => c.ReferenceNo, referenceNo)
            .SetProperty(c => c.DataJson, json)
            .SetProperty(c => c.Category, (string?)"Diesel") // Part 7a: read fuel slips have a category
            .SetProperty(c => c.AiReadAt, readAt)));
    }

    /// <summary>Runs the checks on one slip as the worker does after a read.</summary>
    public static async Task RunAsync(TestApp app, int id)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = await db.Captures.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
        await scope.ServiceProvider.GetRequiredService<CaptureChecks>().RunAsync(c);
    }

    public static Task<List<CaptureFlag>> FlagsAsync(TestApp app, int id) =>
        Part5bFlow.InDbAsync(app, db => db.CaptureFlags.IgnoreQueryFilters().Where(f => f.CaptureId == id).OrderBy(f => f.Id).ToListAsync());

    public static Task<int> CompanyIdAsync(TestApp app, string name) =>
        Part5bFlow.InDbAsync(app, db => db.Companies.Where(c => c.Name == name).Select(c => c.Id).SingleAsync());

    public static DateOnly TodaySa => DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow));
}

/// <summary>Part 5c1: duplicate checks, slip date, registration and required fields; shown on Captures and the driver's slip page.</summary>
public class Part5c1Tests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private static async Task<string> HtmlAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync();
    }

    private Task<Capture> LoadAsync(int id) => AiFlow.LoadAsync(app.Services, id);

    [Fact]
    public async Task The_same_photo_twice_is_not_read_and_the_office_can_read_it_anyway()
    {
        var owner = await _s.CompanyWithOwnerAsync("Same Photo Co", "owner@same-photo.test");
        var other = await _s.CompanyWithOwnerAsync("Same Photo Two Co", "owner@same-photo-two.test");
        var photo = TestJpeg.Fixed(1000, 1300);
        Assert.NotNull(TransLog.Web.Storage.JpegInfo.Read(photo));

        var first = await ChecksFlow.UploadAsync(owner, photo);
        var second = await ChecksFlow.UploadAsync(owner, photo);
        var elsewhere = await ChecksFlow.UploadAsync(other, photo);

        var a = await LoadAsync(first);
        Assert.Equal(CaptureStatus.Processing, a.Status);
        Assert.Null(a.ErrorMessage);
        var b = await LoadAsync(second);
        Assert.Equal(CaptureStatus.NeedsReview, b.Status);
        Assert.Equal(CaptureChecks.NotReadNote, b.ErrorMessage);
        Assert.Null(b.AiReadAt);
        Assert.NotNull(b.ChecksAt);
        Assert.Equal(CaptureStatus.Processing, (await LoadAsync(elsewhere)).Status); // another company: its own photo

        var flag = Assert.Single(await ChecksFlow.FlagsAsync(app, second));
        Assert.Equal(CheckRules.SamePhoto, flag.Rule);
        Assert.Equal(CheckLevel.Check, flag.Level);
        Assert.Equal(first, flag.OtherCaptureId);
        Assert.Empty(await ChecksFlow.FlagsAsync(app, first));
        Assert.Empty(await ChecksFlow.FlagsAsync(app, elsewhere));

        // The list shows the note, the link to #first and Read anyway.
        var list = await HtmlAsync(owner, "/company/captures");
        Assert.Contains("Not read: the same photo was sent before.", list);
        Assert.Contains($"Same photo as <a href=\"/company/captures?slip={first}\">#{first}</a>.", list);
        Assert.Contains("handler=Read", list);
        Assert.Contains("Read anyway", list);
        Assert.Contains("With checks", list);

        // The link shows that one slip; the chip shows only slips with checks.
        var only = await HtmlAsync(owner, $"/company/captures?slip={first}");
        Assert.Contains($"data-row=\"{first}\"", only);
        Assert.DoesNotContain($"data-row=\"{second}\"", only);
        Assert.Contains("Only slip #" + first, only);
        var checks = await HtmlAsync(owner, "/company/captures?show=checks");
        Assert.Contains($"data-row=\"{second}\"", checks);
        Assert.DoesNotContain($"data-row=\"{first}\"", checks);

        // A Viewer cannot read it anyway.
        var viewer = await _s.AddUserAndLoginAsync(owner, "Vic Viewer", "viewer@same-photo.test", "Viewer");
        Assert.DoesNotContain("Read anyway", await HtmlAsync(viewer, "/company/captures"));
        Assert.Equal(HttpStatusCode.NotFound,
            (await Scenario.PostToAsync(viewer, "/company/captures", $"/company/captures?handler=Read&id={second}", new())).StatusCode);

        // Read anyway: back in the queue, the note goes, the check stays.
        var r = await Scenario.PostToAsync(owner, "/company/captures", $"/company/captures?handler=Read&id={second}", new() { ["back"] = "?show=checks" });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/company/captures?show=checks", r.Headers.Location?.OriginalString);
        b = await LoadAsync(second);
        Assert.Equal(CaptureStatus.Processing, b.Status);
        Assert.Null(b.ErrorMessage);
        Assert.Single(await ChecksFlow.FlagsAsync(app, second));
        var logs = await Part5bFlow.InDbAsync(app, db => db.AuditLogs.IgnoreQueryFilters().Where(x => x.Action == "CaptureReadAnyway").Select(x => x.Details).ToListAsync());
        Assert.Contains($"#{second}", logs);

        // Removing the first slip: the second is checked again and the line goes.
        var removed = await Scenario.PostToAsync(owner, "/company/captures", $"/company/captures?handler=Remove&id={first}", new());
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Empty(await ChecksFlow.FlagsAsync(app, second));
    }

    [Fact]
    public async Task A_slip_photographed_again_is_a_possible_duplicate_of_the_older_one()
    {
        const string company = "Same Slip Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@same-slip.test");
        var driverId = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Sipho", "Twiceone", "0835550001");
        var older = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600), driverId);
        var newer = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600), driverId);
        var differs = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600), driverId);
        var day = ChecksFlow.TodaySa;
        var dayText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Dictionary<string, string?> Slip(string slipNo) => new()
        {
            ["registration"] = "LLT587NW", ["litres"] = "412.5", ["amount"] = "8250.75", ["odometer"] = "123456",
            ["slip_date"] = dayText, ["reference_no"] = "REF-1", ["slip_number"] = slipNo,
        };

        // The newer one is read first: nothing to compare with yet.
        await ChecksFlow.MakeFuelAsync(app, newer, Slip("s 0230410"), day, 8250.75m, "REF-1");
        await ChecksFlow.RunAsync(app, newer);
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, newer), f => f.Rule == CheckRules.SameSlip);

        // The older one is read later: the newer one is checked again and gets the line; the older one does not.
        await ChecksFlow.MakeFuelAsync(app, older, Slip("S0230410"), day, 8250.75m, "REF-1");
        await ChecksFlow.RunAsync(app, older);
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, older), f => f.Rule == CheckRules.SameSlip);
        var dup = Assert.Single(await ChecksFlow.FlagsAsync(app, newer), f => f.Rule == CheckRules.SameSlip);
        Assert.Equal(older, dup.OtherCaptureId);
        Assert.StartsWith($"Possible duplicate of #{older}", dup.Message);

        // Another amount is not a duplicate.
        await ChecksFlow.MakeFuelAsync(app, differs, Slip("S0230410"), day, 99m, "REF-1");
        await ChecksFlow.RunAsync(app, differs);
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, differs), f => f.Rule == CheckRules.SameSlip);

        // The driver sees it on his slip page with a link to his other slip, and a sign on My slips.
        var phone = await _s.LoginAsync("0835550001", "driver1");
        var page = await HtmlAsync(phone, $"/driver/slips/{newer}");
        Assert.Contains("Please check", page);
        Assert.Contains($"Possible duplicate of <a href=\"/driver/slips/{older}\">#{older}</a>", page);
        Assert.Contains("data-flag=\"check\"", await HtmlAsync(phone, "/driver/slips"));
        var row = await HtmlAsync(phone, $"/driver/slips?handler=Row&id={newer}");
        Assert.Contains("Please check", row);

        // The office sees it too; removing the older slip takes the line away.
        Assert.Contains($"Possible duplicate of <a href=\"/company/captures?slip={older}\">#{older}</a>", await HtmlAsync(owner, "/company/captures"));
        Assert.Equal(HttpStatusCode.Redirect,
            (await Scenario.PostToAsync(owner, "/company/captures", $"/company/captures?handler=Remove&id={older}", new())).StatusCode);
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, newer), f => f.Rule == CheckRules.SameSlip);

        // Restoring it brings the line back.
        Assert.Equal(HttpStatusCode.Redirect,
            (await Scenario.PostToAsync(owner, "/company/captures?show=removed", $"/company/captures?handler=Restore&id={older}", new())).StatusCode);
        Assert.Single(await ChecksFlow.FlagsAsync(app, newer), f => f.Rule == CheckRules.SameSlip);
    }

    [Fact]
    public async Task Registration_date_and_required_checks_go_when_the_driver_corrects_the_values()
    {
        const string company = "Plate Check Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@plate-check.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        await Part5bFlow.InDbAsync(app, async db =>
        {
            db.Vehicles.Add(new Vehicle { CompanyId = companyId, RegistrationNo = "LLT587NW", CreatedAt = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var driverId = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Thandi", "Plateone", "0835550002");
        var id = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600), driverId);
        var future = ChecksFlow.TodaySa.AddDays(3);
        await ChecksFlow.MakeFuelAsync(app, id, new()
        {
            ["registration"] = "LLT587NM",
            ["amount"] = "8250.75",
            ["slip_date"] = future.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        }, future, 8250.75m, null);
        await ChecksFlow.RunAsync(app, id);

        var flags = await ChecksFlow.FlagsAsync(app, id);
        Assert.Contains(flags, f => f.Rule == CheckRules.Registration && f.Message.Contains("Did you mean LLT587NW?"));
        Assert.Contains(flags, f => f.Rule == CheckRules.SlipDate && f.Message.Contains("later than the upload date"));
        Assert.Contains(flags, f => f.Rule == CheckRules.Required && f.FieldKey == "litres");
        Assert.Contains(flags, f => f.Rule == CheckRules.Required && f.FieldKey == "odometer");
        Assert.All(flags, f => Assert.Equal(CheckLevel.Check, f.Level));

        var phone = await _s.LoginAsync("0835550002", "driver1");
        var page = await HtmlAsync(phone, $"/driver/slips/{id}");
        Assert.Contains("Please check", page);
        Assert.Contains("Did you mean LLT587NW?", page);
        Assert.Contains("Litres was not read.", page);

        var r = await Scenario.PostToAsync(phone, $"/driver/slips/{id}", $"/driver/slips/{id}?handler=Save", new()
        {
            ["v.registration"] = "LLT 587 NW",
            ["v.litres"] = "412.5",
            ["v.odometer"] = "123456",
            ["v.slip_date"] = ChecksFlow.TodaySa.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Empty(await ChecksFlow.FlagsAsync(app, id));
        Assert.DoesNotContain("Please check", await HtmlAsync(phone, $"/driver/slips/{id}"));
    }

    [Fact]
    public async Task Slips_from_before_the_checks_are_checked_once_and_old_phone_slips_get_a_note()
    {
        var owner = await _s.CompanyWithOwnerAsync("Old Slip Co", "owner@old-slip.test");
        var id = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600));
        var photoDay = ChecksFlow.TodaySa;
        var slipDay = photoDay.AddDays(-30);
        await ChecksFlow.MakeFuelAsync(app, id, new()
        {
            ["registration"] = "ZZZ999GP", ["litres"] = "100", ["odometer"] = "5000",
            ["slip_date"] = slipDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        }, slipDay, null, null);
        // As if sent from a phone before 5c: no checks yet.
        DateTime? none = null;
        await Part5bFlow.InDbAsync(app, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.ChecksAt, none)));
        await Part5bFlow.InDbAsync(app, db => db.CaptureImages.IgnoreQueryFilters().Where(i => i.CaptureId == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.Source, ImageSource.Camera)));

        using (var scope = app.Services.CreateScope())
        {
            var job = scope.ServiceProvider.GetRequiredService<CaptureReader>();
            while (await job.CheckOldAsync(50) > 0)
            {
            }
        }

        var c = await LoadAsync(id);
        Assert.NotNull(c.ChecksAt);
        var flags = await ChecksFlow.FlagsAsync(app, id);
        var note = Assert.Single(flags, f => f.Rule == CheckRules.OldSlip);
        Assert.Equal(CheckLevel.Note, note.Level);
        Assert.Contains("30 days later", note.Message);
        Assert.Contains(flags, f => f.Rule == CheckRules.Registration && f.Message.Contains("not one of the company's vehicles"));

        // A note alone is not a "with checks" slip; the unknown registration is.
        var list = await HtmlAsync(owner, "/company/captures");
        Assert.Contains("data-flag=\"note\"", list);
        Assert.Contains("Old slip: dated", list);
        Assert.Contains($"data-row=\"{id}\"", await HtmlAsync(owner, "/company/captures?show=checks"));

        // Checked once: running again finds nothing to do for it.
        var at = c.ChecksAt;
        using (var scope = app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<CaptureReader>().CheckOldAsync(50);
        Assert.Equal(at, (await LoadAsync(id)).ChecksAt);
    }
}

/// <summary>Part 5c1: the check rules without the database.</summary>
public class CheckRuleTests
{
    private static DateTime NoonSa(DateOnly d) => d.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc); // 12:00 in South Africa

    [Fact]
    public void Slip_dates_after_the_photo_or_long_before_it()
    {
        var photo = new DateOnly(2026, 11, 27);
        Assert.Null(CheckRules.DateFlag(null, NoonSa(photo), office: false));
        Assert.Null(CheckRules.DateFlag(photo, NoonSa(photo), office: false));
        Assert.Null(CheckRules.DateFlag(photo.AddDays(-7), NoonSa(photo), office: false));

        var later = CheckRules.DateFlag(photo.AddDays(1), NoonSa(photo), office: false, "slip_date")!;
        Assert.Equal(CheckRules.SlipDate, later.Rule);
        Assert.Equal(CheckLevel.Check, later.Level);
        Assert.Equal("slip_date", later.FieldKey);
        Assert.Equal("The slip date 2026-11-28 is later than the photo date 2026-11-27.", later.Message);
        Assert.Contains("upload date", CheckRules.DateFlag(photo.AddDays(1), NoonSa(photo), office: true)!.Message);

        var old = CheckRules.DateFlag(new DateOnly(2026, 3, 18), NoonSa(photo), office: false)!;
        Assert.Equal(CheckRules.OldSlip, old.Rule);
        Assert.Equal(CheckLevel.Note, old.Level);
        Assert.Equal("Old slip: dated 2026-03-18, photographed 2026-11-27 (254 days later).", old.Message);
        Assert.Null(CheckRules.DateFlag(new DateOnly(2026, 3, 18), NoonSa(photo), office: true)); // office uploads of old slips are normal

        // Late at night in South Africa is still the same South African day.
        Assert.Null(CheckRules.DateFlag(photo.AddDays(1), new DateTime(2026, 11, 27, 22, 30, 0, DateTimeKind.Utc), office: false));
    }

    [Fact]
    public void Registrations_must_be_known_and_one_letter_off_is_a_did_you_mean()
    {
        var known = new List<KnownPlate>
        {
            new(1, "LLT587NW", "LLT587NW"),
            new(1, "TFNPUMP1", "LLT587NW"),
            new(2, "CA123456", "CA123456"),
        };
        Assert.Null(CheckRules.RegistrationFlag(null, known, null, null));
        Assert.Null(CheckRules.RegistrationFlag("llt 587-nw", known, null, null));
        Assert.Null(CheckRules.RegistrationFlag("TFNPUMP1", known, 1, "LLT587NW")); // a name used on slips
        Assert.Equal("The slip shows LLT587NW, but it is linked to CA123456.", CheckRules.RegistrationFlag("LLT587NW", known, 2, "CA123456")!.Message);
        Assert.Equal("Registration LLT587NM is not a known vehicle. Did you mean LLT587NW?", CheckRules.RegistrationFlag("LLT587NM", known, null, null)!.Message);
        Assert.Equal("Registration XYZ1GP is not one of the company's vehicles.", CheckRules.RegistrationFlag("XYZ1GP", known, null, null)!.Message);

        // Close to two different vehicles: no guess.
        var two = new List<KnownPlate> { new(1, "ABC123GP", "ABC123GP"), new(2, "ABC124GP", "ABC124GP") };
        Assert.DoesNotContain("Did you mean", CheckRules.RegistrationFlag("ABC125GP", two, null, null)!.Message);
    }

    [Fact]
    public void One_letter_off()
    {
        Assert.True(CheckRules.OneOff("LLT587NW", "LLT587NM"));
        Assert.True(CheckRules.OneOff("LLT587NW", "LLT587N"));
        Assert.True(CheckRules.OneOff("LLT587NW", "LLT5877NW"));
        Assert.True(CheckRules.OneOff("LLT587NW", "LT587NW"));
        Assert.False(CheckRules.OneOff("LLT587NW", "LLT587NW"));
        Assert.False(CheckRules.OneOff("LLT587NW", "LLT587MM"));
        Assert.False(CheckRules.OneOff("ABC", "ABD"));
    }

    [Fact]
    public void Required_fields_and_slip_numbers()
    {
        var fields = new List<PromptField>
        {
            new() { Key = "litres", Label = "Litres", Type = "number", Required = true },
            new() { Key = "pump", Label = "Pump", Type = "text" },
            new() { Key = "odometer", Label = "Odometer", Type = "number", Required = true },
        };
        var flags = CheckRules.RequiredFlags(fields, new Dictionary<string, string?> { ["litres"] = " ", ["odometer"] = "12" });
        var f = Assert.Single(flags);
        Assert.Equal("litres", f.FieldKey);
        Assert.Equal("Litres was not read.", f.Message);

        Assert.Equal("S0230410", CheckRules.RefKey("s-023 0410"));
        var keys = CheckRules.RefKeys("REF 1", new Dictionary<string, string?> { ["slip_number"] = "S0230410" });
        Assert.True(keys.SetEquals(new[] { "REF1", "S0230410" }));
        Assert.Empty(CheckRules.RefKeys(null, new Dictionary<string, string?>()));
    }

    [Fact]
    public void Flags_are_drawn_with_a_link_and_encoded()
    {
        var link = FlagHtml.Line(new FlagView(CheckLevel.Check, "Same photo as #12.", 12, "/company/captures?slip=12")).ToString()!;
        Assert.Contains("data-flag=\"check\"", link);
        Assert.Contains("Same photo as <a href=\"/company/captures?slip=12\">#12</a>.", link);

        var plain = FlagHtml.Line(new FlagView(CheckLevel.Note, "Old <b> slip #12", 12)).ToString()!;
        Assert.Contains("data-flag=\"note\"", plain);
        Assert.Contains("Old &lt;b&gt; slip #12", plain);
        Assert.DoesNotContain("<a ", plain);

        Assert.Equal(CaptureShow.Checks, CaptureProgress.ParseShow("checks"));
        Assert.Equal("With checks", CaptureProgress.ShowLabel(CaptureShow.Checks));
    }
}
