using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web.Data;
using TransLog.Web.Notes;

namespace TransLog.Tests;

/// <summary>Shared steps for the Part 9a tests: vehicles, drivers, slips and notes sent the way the pages send them.</summary>
public static class NoteFlow
{
    private static readonly Regex Token = new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");

    public static async Task<T> InDbAsync<T>(TestApp app, Func<AppDbContext, Task<T>> query)
    {
        using var scope = app.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public static async Task<int> AddVehicleAsync(Browser owner, string registration)
    {
        var r = await owner.PostFormAsync("/company/vehicles/create", new() { ["Form.RegistrationNo"] = registration });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        return Scenario.IdFromRedirect(r);
    }

    /// <summary>The Owner adds a driver with a login (password "driver1"); returns the driver id.</summary>
    public static async Task<int> AddDriverWithLoginAsync(TestApp app, Browser owner, string first, string surname, string cell)
    {
        var fields = new Dictionary<string, string> { ["Form.FirstName"] = first, ["Form.Surname"] = surname, ["Form.Cell"] = cell };
        Assert.Equal(HttpStatusCode.Redirect, (await owner.PostFormAsync("/company/drivers/create", fields)).StatusCode);
        var id = await InDbAsync(app, db => db.Drivers.IgnoreQueryFilters().Where(d => d.Surname == surname).Select(d => d.Id).SingleAsync());
        var give = await Scenario.PostToAsync(owner, $"/company/drivers/edit/{id}", $"/company/drivers/edit/{id}?handler=GiveLogin",
            new() { ["password"] = "driver1" });
        Assert.Equal(HttpStatusCode.Redirect, give.StatusCode);
        return id;
    }

    public static async Task LinkAsync(Browser owner, int driverId, int vehicleId)
    {
        var r = await Scenario.PostToAsync(owner, $"/company/drivers/edit/{driverId}", $"/company/drivers/edit/{driverId}?handler=Link",
            new() { ["vehicleId"] = vehicleId.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
    }

    /// <summary>A driver sends a slip photo; returns the capture id.</summary>
    public static async Task<int> SlipAsync(Browser phone)
    {
        var token = await TokenAsync(phone, "/driver/capture");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Guid.NewGuid().ToString()), "clientKey");
        var p = new ByteArrayContent(TestJpeg.Make(800, 1200));
        p.Headers.ContentType = new("image/jpeg");
        form.Add(p, "photo", "photo.jpg");
        var request = new HttpRequestMessage(HttpMethod.Post, "/driver/capture?handler=Upload") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        var r = await phone.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
    }

    public static async Task<string> TokenAsync(Browser b, string page)
    {
        var r = await b.GetAsync(page);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var m = Token.Match(await r.Content.ReadAsStringAsync());
        Assert.True(m.Success, "No anti-forgery token on " + page);
        return m.Groups[1].Value;
    }

    /// <summary>One photo of a note: its bytes and the plan step it was taken for (null = extra).</summary>
    public sealed record Photo(byte[] Bytes, int? StepId = null);

    /// <summary>Posts a note the way page-note-queue.js does (driver) or page-note-form.js (office).</summary>
    public static async Task<HttpResponseMessage> SendAsync(Browser b, bool office, Guid key, Dictionary<string, string> fields, params Photo[] photos)
    {
        var page = office ? "/company/notes/new" : "/driver/notes/new";
        var token = await TokenAsync(b, page);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(key.ToString()), "clientKey");
        foreach (var (name, value) in fields)
            form.Add(new StringContent(value), name);
        for (var i = 0; i < photos.Length; i++)
        {
            var p = new ByteArrayContent(photos[i].Bytes);
            p.Headers.ContentType = new("image/jpeg");
            form.Add(p, "photo_" + i, "photo.jpg");
            var t = new ByteArrayContent(TestJpeg.Make(240, 320));
            t.Headers.ContentType = new("image/jpeg");
            form.Add(t, "thumb_" + i, "thumb.jpg");
            if (photos[i].StepId is int s)
                form.Add(new StringContent(s.ToString()), "step_" + i);
        }
        var request = new HttpRequestMessage(HttpMethod.Post, page + "?handler=Send") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        return await b.Client.SendAsync(request);
    }

    public static async Task<int> SendOkAsync(Browser b, bool office, Dictionary<string, string> fields, params Photo[] photos)
    {
        var r = await SendAsync(b, office, Guid.NewGuid(), fields, photos);
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    /// <summary>The id of a company's note category by name.</summary>
    public static Task<int> CategoryIdAsync(TestApp app, string company, string name) =>
        InDbAsync(app, db => db.NoteCategories.IgnoreQueryFilters()
            .Where(c => c.Name == name && db.Companies.Any(x => x.Id == c.CompanyId && x.Name == company))
            .Select(c => c.Id).SingleAsync());

    public static async Task<string> HtmlAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"GET {url} returned {(int)r.StatusCode}");
        return await r.Content.ReadAsStringAsync();
    }
}

/// <summary>Part 9a: notes with text, photos and location; categories with photo plans; viewed and unviewed; who sees what.</summary>
public class Part9aTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    [Fact]
    public async Task A_driver_sends_a_note_with_plan_photos_location_and_his_truck()
    {
        var owner = await _s.CompanyWithOwnerAsync("Notes Test One", "owner@notes-one.test");
        var vehicle = await NoteFlow.AddVehicleAsync(owner, "NT 100 GP");
        var driver = await NoteFlow.AddDriverWithLoginAsync(app, owner, "Thabo", "Noteone", "0829900001");
        await NoteFlow.LinkAsync(owner, driver, vehicle);

        // A category with a plan of two photos.
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddCategory",
            new() { ["name"] = "Load covered" })).StatusCode);
        var categoryId = await NoteFlow.CategoryIdAsync(app, "Notes Test One", "Load covered");
        foreach (var name in new[] { "Trailer from the side", "Trailer from the back" })
        {
            Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddStep",
                new() { ["categoryId"] = categoryId.ToString(), ["name"] = name, ["instruction"] = "Stand back so all of it is in the photo.", ["insight"] = "The cover is closed." })).StatusCode);
        }
        var steps = await NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().Where(s => s.CategoryId == categoryId).OrderBy(s => s.SortOrder).Select(s => s.Id).ToListAsync());
        Assert.Equal(2, steps.Count);

        var phone = await _s.LoginAsync("0829900001", "driver1");
        // The form starts on his truck and lists the plan.
        var form = await NoteFlow.HtmlAsync(phone, "/driver/notes/new");
        Assert.Matches("<option[^>]*selected=\"selected\"[^>]*value=\"" + vehicle + "\"|<option[^>]*value=\"" + vehicle + "\"[^>]*selected", form);
        Assert.Contains("Trailer from the back", form);
        Assert.Contains("id=\"noteForm\"", form);

        var made = DateTimeOffset.UtcNow.AddMinutes(-3);
        var key = Guid.NewGuid();
        var fields = new Dictionary<string, string>
        {
            ["createdAt"] = made.ToUnixTimeMilliseconds().ToString(),
            ["categoryId"] = categoryId.ToString(),
            ["text"] = "  Tarp torn at the back left corner.\r\nTied it down.  ",
            ["vehicleId"] = vehicle.ToString(),
            ["lat"] = "-25.7479",
            ["lng"] = "28.2293",
            ["acc"] = "15",
            ["locAt"] = made.ToUnixTimeMilliseconds().ToString(),
        };
        // Taken out of order: the back first, then an extra photo, then the side.
        var r = await NoteFlow.SendAsync(phone, false, key, fields,
            new NoteFlow.Photo(TestJpeg.Make(1200, 1600), steps[1]),
            new NoteFlow.Photo(TestJpeg.Make(1600, 1200)),
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        var note = await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().Include(n => n.Attachments).SingleAsync(n => n.ClientKey == key));
        Assert.True(note.ByDriver);
        Assert.Equal(driver, note.DriverId);
        Assert.Equal(vehicle, note.VehicleId);
        Assert.Equal(categoryId, note.CategoryId);
        Assert.Equal("Tarp torn at the back left corner.\nTied it down.", note.Text);
        Assert.Equal(-25.7479m, note.Latitude);
        Assert.Equal(15, note.Accuracy);
        Assert.InRange(note.CreatedAt, made.UtcDateTime.AddSeconds(-1), made.UtcDateTime.AddSeconds(1));
        Assert.Null(note.ViewedAt);

        // Plan photos first in the plan's order, then the extra.
        var photos = note.Attachments.OrderBy(a => a.SortOrder).ToList();
        Assert.Equal(3, photos.Count);
        Assert.Equal(new[] { "Trailer from the side", "Trailer from the back", null }, photos.Select(p => p.StepName).ToArray());
        Assert.Equal(NoteStepSource.Plan, photos[0].StepSource);
        Assert.Null(photos[2].StepId);
        Assert.All(photos, p => Assert.StartsWith($"notes/{note.CompanyId}/", p.FilePath));
        Assert.All(photos, p => Assert.True(File.Exists(Path.Combine(app.FilesRoot, p.FilePath))));
        Assert.All(photos, p => Assert.Equal(64, p.Sha256!.Length));

        // The same note again (the phone retried) is stored once.
        var again = await NoteFlow.SendAsync(phone, false, key, fields, new NoteFlow.Photo(TestJpeg.Make(800, 600)));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(JsonDocument.Parse(await again.Content.ReadAsStringAsync()).RootElement.GetProperty("duplicate").GetBoolean());
        Assert.Equal(1, await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().CountAsync(n => n.ClientKey == key)));

        // His note shows on My notes and opens with the photos and the place.
        var list = await NoteFlow.HtmlAsync(phone, "/driver/notes");
        Assert.Contains("Tarp torn at the back left corner.", list);
        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + note.Id);
        Assert.Contains("data-note-place", page);
        Assert.Contains("/files/note/" + photos[0].Id, page);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("/files/note/" + photos[0].Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("/files/note/" + photos[0].Id + "/thumb")).StatusCode);
    }

    [Fact]
    public async Task Nothing_but_an_empty_note_is_refused()
    {
        var owner = await _s.CompanyWithOwnerAsync("Notes Test Two", "owner@notes-two.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Lindiwe", "Notetwo", "0829900002");
        var other = await _s.CompanyWithOwnerAsync("Notes Test Two Other", "owner@notes-two-other.test");
        var otherVehicle = await NoteFlow.AddVehicleAsync(other, "OT 222 GP");
        var phone = await _s.LoginAsync("0829900002", "driver1");

        var empty = await NoteFlow.SendAsync(phone, false, Guid.NewGuid(), new() { ["text"] = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("Write something or add a photo", await empty.Content.ReadAsStringAsync());

        // A vehicle, category or slip that does not fit is left off; a photo that is not a JPEG is skipped; the note is kept.
        var id = await NoteFlow.SendOkAsync(phone, false, new()
        {
            ["text"] = "Flat tyre near Polokwane",
            ["vehicleId"] = otherVehicle.ToString(),
            ["categoryId"] = "999999",
            ["captureId"] = "999999",
        }, new NoteFlow.Photo(new byte[] { 1, 2, 3, 4 }), new NoteFlow.Photo(TestJpeg.Make(640, 480), 12345));
        var note = await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().Include(n => n.Attachments).SingleAsync(n => n.Id == id));
        Assert.Null(note.VehicleId);
        Assert.Null(note.CategoryId);
        Assert.Null(note.CaptureId);
        var photo = Assert.Single(note.Attachments);
        Assert.Null(photo.StepId);

        // Photos only: no text needed.
        await NoteFlow.SendOkAsync(phone, false, new(), new NoteFlow.Photo(TestJpeg.Make(640, 480)));
    }

    [Fact]
    public async Task The_office_sees_new_notes_and_opening_one_marks_it_viewed_until_set_back()
    {
        var owner = await _s.CompanyWithOwnerAsync("Notes Test Three", "owner@notes-three.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Sizwe", "Notethree", "0829900003");
        var phone = await _s.LoginAsync("0829900003", "driver1");
        var id = await NoteFlow.SendOkAsync(phone, false, new() { ["text"] = "Brakes pulling to the left" });

        var home = await NoteFlow.HtmlAsync(owner, "/company");
        Assert.Contains("Notes (1 new)", home);
        Assert.Contains("href=\"/company/notes\"", home);
        var list = await NoteFlow.HtmlAsync(owner, "/company/notes");
        Assert.Contains("data-new", list);
        Assert.Contains("Brakes pulling to the left", list);
        Assert.Contains("(driver)", list);

        var page = await NoteFlow.HtmlAsync(owner, "/company/notes/" + id);
        Assert.Contains("Brakes pulling to the left", page);
        var viewed = await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().SingleAsync(n => n.Id == id));
        Assert.NotNull(viewed.ViewedAt);
        Assert.NotNull(viewed.ViewedByUserId);
        Assert.DoesNotContain("data-new", await NoteFlow.HtmlAsync(owner, "/company/notes"));
        Assert.Contains("Seen by the office", await NoteFlow.HtmlAsync(phone, "/driver/notes"));

        var back = await Scenario.PostToAsync(owner, "/company/notes/" + id, "/company/notes/" + id + "?handler=Unviewed", new());
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Null(await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().Where(n => n.Id == id).Select(n => n.ViewedAt).SingleAsync()));
        Assert.Contains("data-new", await NoteFlow.HtmlAsync(owner, "/company/notes?show=new"));
    }

    [Fact]
    public async Task Drivers_see_only_their_own_notes_and_only_office_roles_that_may_change_remove_them()
    {
        var owner = await _s.CompanyWithOwnerAsync("Notes Test Four", "owner@notes-four.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Anna", "Notefour", "0829900004");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Ben", "Notefourb", "0829900005");
        var viewer = await _s.AddUserAndLoginAsync(owner, "Vera Viewer", "viewer@notes-four.test", "Viewer");
        var capturer = await _s.AddUserAndLoginAsync(owner, "Carl Capturer", "capturer@notes-four.test", "Capturer");
        var stranger = await _s.CompanyWithOwnerAsync("Notes Test Four Other", "owner@notes-four-other.test");
        var anna = await _s.LoginAsync("0829900004", "driver1");
        var ben = await _s.LoginAsync("0829900005", "driver1");

        var id = await NoteFlow.SendOkAsync(anna, false, new() { ["text"] = "Mirror cracked" }, new NoteFlow.Photo(TestJpeg.Make(800, 600)));
        var photoId = await NoteFlow.InDbAsync(app, db => db.NoteAttachments.IgnoreQueryFilters().Where(a => a.NoteId == id).Select(a => a.Id).SingleAsync());

        // Ben sees nothing of Anna's note; another company neither.
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync("/driver/notes/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync("/files/note/" + photoId)).StatusCode);
        Assert.DoesNotContain("Mirror cracked", await NoteFlow.HtmlAsync(ben, "/driver/notes"));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/company/notes/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/files/note/" + photoId)).StatusCode);
        Assert.DoesNotContain("Mirror cracked", await NoteFlow.HtmlAsync(stranger, "/company/notes"));
        // Drivers do not open the office pages; the office does not open the driver's.
        Assert.Equal(HttpStatusCode.NotFound, (await anna.GetAsync("/company/notes")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/driver/notes")).StatusCode);

        // A Viewer reads, but does not add, remove or set up.
        var viewerPage = await NoteFlow.HtmlAsync(viewer, "/company/notes/" + id);
        Assert.Contains("Mirror cracked", viewerPage);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/files/note/" + photoId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/company/notes/new")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/company/notes/setup")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Scenario.PostToAsync(viewer, "/company/notes/" + id, "/company/notes/" + id + "?handler=Remove", new())).StatusCode);

        // A Capturer removes it; it moves to Removed and can be restored.
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(capturer, "/company/notes/" + id, "/company/notes/" + id + "?handler=Remove", new())).StatusCode);
        Assert.DoesNotContain("Mirror cracked", await NoteFlow.HtmlAsync(owner, "/company/notes"));
        Assert.Contains("Mirror cracked", await NoteFlow.HtmlAsync(owner, "/company/notes?show=removed"));
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(capturer, "/company/notes/" + id, "/company/notes/" + id + "?handler=Restore", new())).StatusCode);
        Assert.Contains("Mirror cracked", await NoteFlow.HtmlAsync(owner, "/company/notes"));
        Assert.Equal(HttpStatusCode.NotFound, (await capturer.GetAsync("/company/notes/setup")).StatusCode);

        // The driver removes his own note.
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(anna, "/driver/notes/" + id, "/driver/notes/" + id + "?handler=Remove", new())).StatusCode);
        Assert.DoesNotContain("Mirror cracked", await NoteFlow.HtmlAsync(anna, "/driver/notes"));
        var audits = await NoteFlow.InDbAsync(app, db => db.AuditLogs.IgnoreQueryFilters().Where(a => a.Action == "NoteRemoved" || a.Action == "NoteRestored").Select(a => a.Details).ToListAsync());
        Assert.Contains("#" + id + " by the driver", audits);
    }

    [Fact]
    public async Task Owners_and_admins_set_up_categories_with_photo_plans_and_copy_them()
    {
        var owner = await _s.CompanyWithOwnerAsync("Notes Test Five", "owner@notes-five.test");
        var admin = await _s.AddUserAndLoginAsync(owner, "Adam Admin", "admin@notes-five.test", "Admin");

        var page = await NoteFlow.HtmlAsync(admin, "/company/notes/setup");
        foreach (var name in NoteRules.Defaults)
            Assert.Contains(">" + name + "<", page);
        Assert.Contains("href=\"/company/notes/setup\"", page); // Company ▾ › Note categories

        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(admin, "/company/notes/setup", "/company/notes/setup?handler=AddCategory", new() { ["name"] = "Load  covered" })).StatusCode);
        var refused = await Scenario.PostToAsync(admin, "/company/notes/setup", "/company/notes/setup?handler=AddCategory", new() { ["name"] = "load covered" });
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("data-error", await refused.Content.ReadAsStringAsync());

        var categoryId = await NoteFlow.CategoryIdAsync(app, "Notes Test Five", "Load covered");
        for (var i = 1; i <= NoteRules.MaxSteps; i++)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(admin, "/company/notes/setup", "/company/notes/setup?handler=AddStep",
                new() { ["categoryId"] = categoryId.ToString(), ["name"] = "Photo " + i, ["insight"] = "Shows part " + i })).StatusCode);
        }
        var tooMany = await Scenario.PostToAsync(admin, "/company/notes/setup", "/company/notes/setup?handler=AddStep",
            new() { ["categoryId"] = categoryId.ToString(), ["name"] = "One more" });
        Assert.Contains("at most " + NoteRules.MaxSteps + " steps", await tooMany.Content.ReadAsStringAsync());

        // Move the last photo up, then copy the category.
        var last = await NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().Where(s => s.CategoryId == categoryId && s.Name == "Photo 5").Select(s => s.Id).SingleAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(admin, "/company/notes/setup", "/company/notes/setup?handler=MoveStep&by=-1",
            new() { ["categoryId"] = categoryId.ToString(), ["stepId"] = last.ToString() })).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(admin, "/company/notes/setup", "/company/notes/setup?handler=CopyCategory",
            new() { ["categoryId"] = categoryId.ToString() })).StatusCode);
        var copy = await NoteFlow.InDbAsync(app, db => db.NoteCategories.IgnoreQueryFilters().Include(c => c.Steps).SingleAsync(c => c.Name == "Load covered (copy)"));
        Assert.Equal(new[] { "Photo 1", "Photo 2", "Photo 3", "Photo 5", "Photo 4", "Photo 6", "Photo 7", "Photo 8", "Photo 9", "Photo 10" },
            copy.Steps.OrderBy(s => s.SortOrder).Select(s => s.Name).ToArray());
        Assert.Equal("Shows part 5", copy.Steps.OrderBy(s => s.SortOrder).ElementAt(3).Insight);

        // Switched off: not offered on the note form any more.
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(admin, "/company/notes/setup", "/company/notes/setup?handler=SaveCategory",
            new() { ["categoryId"] = copy.Id.ToString(), ["name"] = "Load covered (copy)" })).StatusCode);
        var form = await NoteFlow.HtmlAsync(admin, "/company/notes/new");
        Assert.DoesNotContain("Load covered (copy)", form);
        Assert.Contains("Load covered", form);

        var actions = await NoteFlow.InDbAsync(app, db => db.AuditLogs.IgnoreQueryFilters().Where(a => a.CompanyId == copy.CompanyId).Select(a => a.Action).ToListAsync());
        Assert.Contains("NoteCategoryAdded", actions);
        Assert.Contains("NoteStepAdded", actions);
        Assert.Contains("NoteCategoryCopied", actions);
        Assert.Contains("NoteCategoryChanged", actions);
    }

    [Fact]
    public async Task Notes_show_on_the_vehicle_driver_and_slip_pages_and_a_slip_must_be_the_drivers_own()
    {
        var owner = await _s.CompanyWithOwnerAsync("Notes Test Six", "owner@notes-six.test");
        var vehicle = await NoteFlow.AddVehicleAsync(owner, "NS 600 GP");
        var driver = await NoteFlow.AddDriverWithLoginAsync(app, owner, "Mpho", "Notesix", "0829900006");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Kea", "Notesixb", "0829900007");
        var mpho = await _s.LoginAsync("0829900006", "driver1");
        var kea = await _s.LoginAsync("0829900007", "driver1");
        var mphoSlip = await NoteFlow.SlipAsync(mpho);
        var keaSlip = await NoteFlow.SlipAsync(kea);

        // An office note about the vehicle and the driver.
        var officeNote = await NoteFlow.SendOkAsync(owner, true, new()
        {
            ["text"] = "Service booked for Friday",
            ["vehicleId"] = vehicle.ToString(),
            ["driverId"] = driver.ToString(),
            ["lat"] = "-26.1",
            ["lng"] = "28.0",
        });
        var stored = await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().SingleAsync(n => n.Id == officeNote));
        Assert.False(stored.ByDriver);
        Assert.Null(stored.Latitude); // the office sends no location
        Assert.Contains("Service booked for Friday", await NoteFlow.HtmlAsync(owner, "/company/vehicles/edit/" + vehicle));
        Assert.Contains("Service booked for Friday", await NoteFlow.HtmlAsync(owner, "/company/drivers/edit/" + driver));
        Assert.Contains("data-notes-box", await NoteFlow.HtmlAsync(owner, "/company/vehicles/edit/" + vehicle));

        // A driver's note about his own slip keeps the slip; another driver's slip is left off.
        var own = await NoteFlow.SendOkAsync(mpho, false, new() { ["text"] = "Pump showed the wrong total", ["captureId"] = mphoSlip.ToString() });
        var notOwn = await NoteFlow.SendOkAsync(mpho, false, new() { ["text"] = "Not my slip", ["captureId"] = keaSlip.ToString() });
        Assert.Equal(mphoSlip, await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().Where(n => n.Id == own).Select(n => n.CaptureId).SingleAsync()));
        Assert.Null(await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().Where(n => n.Id == notOwn).Select(n => n.CaptureId).SingleAsync()));

        Assert.Contains("Pump showed the wrong total", await NoteFlow.HtmlAsync(owner, "/company/captures/" + mphoSlip));
        Assert.Contains("Pump showed the wrong total", await NoteFlow.HtmlAsync(mpho, "/driver/slips/" + mphoSlip));
        Assert.Contains("/driver/notes/new?captureId=" + mphoSlip, await NoteFlow.HtmlAsync(mpho, "/driver/slips/" + mphoSlip));
        Assert.Contains("data-note-slip=\"" + mphoSlip + "\"", await NoteFlow.HtmlAsync(mpho, "/driver/notes/new?captureId=" + mphoSlip));
        // Kea's slip page shows none of Mpho's notes.
        Assert.DoesNotContain("Pump showed the wrong total", await NoteFlow.HtmlAsync(kea, "/driver/slips/" + keaSlip));

        // The office list filters by vehicle and by slip.
        var byVehicle = await NoteFlow.HtmlAsync(owner, "/company/notes?vehicleId=" + vehicle);
        Assert.Contains("Service booked for Friday", byVehicle);
        Assert.DoesNotContain("Pump showed the wrong total", byVehicle);
        Assert.Contains("Pump showed the wrong total", await NoteFlow.HtmlAsync(owner, "/company/notes?slip=" + mphoSlip));
    }
}

public class NoteRuleTests
{
    [Fact]
    public void Text_is_tidied_and_cut_but_never_refused_for_its_length()
    {
        Assert.Null(NoteRules.Text("   \r\n "));
        Assert.Equal("a\nb", NoteRules.Text(" a\r\nb "));
        Assert.Equal(NoteRules.MaxText, NoteRules.Text(new string('x', NoteRules.MaxText + 50))!.Length);
        Assert.Equal("one two", NoteRules.Preview("one\ntwo"));
        Assert.EndsWith("…", NoteRules.Preview(new string('y', 200), 20));
        Assert.Equal("Load covered", NoteRules.Line("  Load   covered ", 50));
    }

    [Fact]
    public void Category_names_are_unique_without_case_or_spaces_and_copies_get_a_free_name()
    {
        var names = new[] { "General", "Load covered", "Load covered (copy)" };
        Assert.NotNull(NoteRules.CheckCategoryName("load  COVERED", names));
        Assert.NotNull(NoteRules.CheckCategoryName(null, names));
        Assert.Null(NoteRules.CheckCategoryName("Delivery", names));
        Assert.Equal("Load covered (copy 2)", NoteRules.CopyName("Load covered", names));
        Assert.Equal("General (copy)", NoteRules.CopyName("General", names));
        var longName = new string('n', NoteRules.MaxCategoryName);
        Assert.True(NoteRules.CopyName(longName, new[] { longName }).Length <= NoteRules.MaxCategoryName);
    }

    [Fact]
    public void Steps_need_a_name_and_a_plan_holds_at_most_ten()
    {
        Assert.NotNull(NoteRules.CheckStep(null, 0, adding: true));
        Assert.Null(NoteRules.CheckStep("Back", 9, adding: true));
        Assert.NotNull(NoteRules.CheckStep("Back", 10, adding: true));
        Assert.Null(NoteRules.CheckStep("Back", 10, adding: false));
        Assert.Equal("Anna (driver)", NoteRules.By("Anna", true));
        Assert.Equal("Someone (office)", NoteRules.By(null, false));
    }
}
