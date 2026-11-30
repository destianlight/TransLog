using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Notes;

namespace TransLog.Tests;

/// <summary>
/// Part 9f: Note categories save without a page load (a post with X-Requested-With: fetch gets the category box back as
/// HTML, or {ok: false, error}); steps are folded lines; videos up to 5 minutes at about 360p; My notes shows how far a
/// waiting note's sending is.
/// </summary>
public class Part9fTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Posts like page-note-setup.js does (the form's fields, its token, X-Requested-With: fetch).</summary>
    private static async Task<HttpResponseMessage> FetchAsync(Browser b, string handler, Dictionary<string, string> fields)
    {
        var token = await NoteFlow.TokenAsync(b, "/company/notes/setup");
        var all = new Dictionary<string, string>(fields) { ["__RequestVerificationToken"] = token };
        var request = new HttpRequestMessage(HttpMethod.Post, "/company/notes/setup?handler=" + handler) { Content = new FormUrlEncodedContent(all) };
        request.Headers.Add("X-Requested-With", "fetch");
        return await b.Client.SendAsync(request);
    }

    private static Dictionary<string, string> Step(int categoryId, string name, NoteStepKind kind, bool isRequired) => new()
    {
        ["categoryId"] = Id(categoryId),
        ["name"] = name,
        ["instruction"] = "",
        ["insight"] = kind == NoteStepKind.Photo ? "The back flap is closed." : "",
        ["kind"] = ((int)kind).ToString(CultureInfo.InvariantCulture),
        ["isRequired"] = isRequired ? "true" : "false",
    };

    private Task<List<NoteStep>> StepsAsync(int categoryId) =>
        NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().AsNoTracking().Where(s => s.CategoryId == categoryId).OrderBy(s => s.SortOrder).ToListAsync());

    [Fact]
    public async Task Steps_are_added_saved_moved_and_removed_without_a_page_load()
    {
        var owner = await _s.CompanyWithOwnerAsync("Setup Fast One", "owner@setup-fast-one.test");
        var added = await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddCategory", new() { ["name"] = "Load out" });
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        var load = await NoteFlow.CategoryIdAsync(app, "Setup Fast One", "Load out");

        // Add: the category comes back as a box, open, with the new step folded.
        var first = await FetchAsync(owner, "AddStep", Step(load, "Trailer from the back", NoteStepKind.Photo, true));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("Step added.", first.Headers.GetValues("X-Done").Single());
        var box = await first.Content.ReadAsStringAsync();
        Assert.Contains("data-category=\"" + load + "\"", box);
        Assert.Contains("id=\"cat" + load + "\"", box);
        Assert.Contains("tl-setup-step", box);
        Assert.Contains(">Trailer from the back<", box);
        Assert.Contains(">Required<", box);
        Assert.Contains(">AI<", box);
        Assert.Contains("data-setup-ajax", box);
        Assert.Contains("1 step", box);
        Assert.Contains("__RequestVerificationToken", box);

        Assert.Equal(HttpStatusCode.OK, (await FetchAsync(owner, "AddStep", Step(load, "Walk around", NoteStepKind.Video, false))).StatusCode);
        var steps = await StepsAsync(load);
        Assert.Equal(new[] { "Trailer from the back", "Walk around" }, steps.Select(s => s.Name).ToArray());

        // A refused change answers {ok: false, error}; nothing is saved and the page keeps what was typed.
        var refused = await FetchAsync(owner, "AddStep", Step(load, "Second video", NoteStepKind.Video, false));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        using (var json = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()))
        {
            Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
            Assert.Contains("only 1 video", json.RootElement.GetProperty("error").GetString());
        }
        Assert.Equal(2, (await StepsAsync(load)).Count);

        // Save: the folded line shows the new name.
        var saveFields = Step(load, "Back of the trailer", NoteStepKind.Photo, false);
        saveFields["stepId"] = Id(steps[0].Id);
        var saved = await FetchAsync(owner, "SaveStep", saveFields);
        Assert.Equal("Saved.", saved.Headers.GetValues("X-Done").Single());
        Assert.Contains(">Back of the trailer<", await saved.Content.ReadAsStringAsync());
        Assert.False((await StepsAsync(load))[0].Required);

        // Move and remove.
        var moved = await FetchAsync(owner, "MoveStep&by=-1", new() { ["categoryId"] = Id(load), ["stepId"] = Id(steps[1].Id) });
        Assert.Equal("Moved.", moved.Headers.GetValues("X-Done").Single());
        Assert.Equal(new[] { "Walk around", "Back of the trailer" }, (await StepsAsync(load)).Select(s => s.Name).ToArray());
        var removed = await FetchAsync(owner, "RemoveStep", new() { ["categoryId"] = Id(load), ["stepId"] = Id(steps[1].Id) });
        Assert.Equal("Step removed.", removed.Headers.GetValues("X-Done").Single());
        Assert.DoesNotContain(">Walk around<", await removed.Content.ReadAsStringAsync());

        // Category name and switch, without a page load too.
        var renamed = await FetchAsync(owner, "SaveCategory", new() { ["categoryId"] = Id(load), ["name"] = "Loading", ["isActive"] = "true" });
        Assert.Contains(">Loading<", await renamed.Content.ReadAsStringAsync());

        // Another company's category: not found.
        var other = await _s.CompanyWithOwnerAsync("Setup Fast Two", "owner@setup-fast-two.test");
        Assert.Equal(HttpStatusCode.NotFound, (await FetchAsync(other, "AddStep", Step(load, "Sneaky", NoteStepKind.Text, false))).StatusCode);
    }

    [Fact]
    public async Task Without_fetch_the_page_still_posts_and_jumps_back_to_the_category()
    {
        var owner = await _s.CompanyWithOwnerAsync("Setup Fast Three", "owner@setup-fast-three.test");
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddCategory", new() { ["name"] = "Fuel stop" })).StatusCode);
        var fuel = await NoteFlow.CategoryIdAsync(app, "Setup Fast Three", "Fuel stop");
        var r = await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddStep", Step(fuel, "Pump number", NoteStepKind.Text, true));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.EndsWith("#cat" + fuel, r.Headers.Location?.OriginalString);

        var page = await NoteFlow.HtmlAsync(owner, "/company/notes/setup?open=" + fuel);
        Assert.Contains("tl-setup-step", page);
        Assert.Contains("data-add-step", page);
        Assert.Contains("(tap a step to change it)", page);
    }

    [Fact]
    public async Task Videos_go_up_to_5_minutes_and_my_notes_shows_the_sending()
    {
        var owner = await _s.CompanyWithOwnerAsync("Long Video One", "owner@long-video-one.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Musa", "Longvideo", "0829960001");
        var phone = await _s.LoginAsync("0829960001", "driver1");

        var form = await NoteFlow.HtmlAsync(phone, "/driver/notes/new");
        Assert.Contains("data-max-video-seconds=\"300\"", form);
        Assert.Contains("data-max-video-bytes=\"" + NoteRules.MaxVideoBytes.ToString(CultureInfo.InvariantCulture) + "\"", form);
        Assert.Contains("Up to 5 minutes, with sound.", form);

        var list = await NoteFlow.HtmlAsync(phone, "/driver/notes");
        Assert.Contains("data-send-status", list);
        Assert.Contains("Keep this page open until it says Sent.", list);
        Assert.Contains("TLNotes.watch", list);

        // A 20 MB video (5 minutes) is kept.
        var id = await Part9dTests.SendOkAsync(phone, false, new() { ["text"] = "Long walk around" },
            new[] { new Part9dTests.Film(Part9dTests.Webm(20 * 1024 * 1024), "300") });
        var film = await NoteFlow.InDbAsync(app, db => db.NoteAttachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.NoteId == id));
        Assert.Equal(NoteAttachmentKind.Video, film.Kind);
        Assert.Equal(300, film.DurationSeconds);
    }
}
