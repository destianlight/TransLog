using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Notes;

namespace TransLog.Tests;

/// <summary>
/// Part 9e: notes as a workflow. A category's steps ask for a photo, a voice note, a video, the location, a short text
/// or Yes/No, each optionally required (up to 10 steps; at most 1 video and 3 voice steps). A driver's note sent without
/// a required step is kept and flagged for the office ("Steps missing"); office notes are never flagged.
/// </summary>
public class Part9eTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private static readonly (string Name, NoteStepKind Kind, bool Required)[] LoadOut =
    {
        ("Trailer from the back", NoteStepKind.Photo, true),
        ("Seal number", NoteStepKind.Text, true),
        ("Load strapped?", NoteStepKind.YesNo, true),
        ("Where loaded", NoteStepKind.Location, false),
        ("Engine sound", NoteStepKind.Voice, false),
        ("Walk around", NoteStepKind.Video, true),
    };

    private static Task<HttpResponseMessage> SetupAsync(Browser owner, string handler, Dictionary<string, string> fields) =>
        Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=" + handler, fields);

    private static Dictionary<string, string> Step(int categoryId, string name, NoteStepKind kind, bool isRequired, string insight = "") => new()
    {
        ["categoryId"] = categoryId.ToString(CultureInfo.InvariantCulture),
        ["name"] = name,
        ["instruction"] = "",
        ["insight"] = insight,
        ["kind"] = ((int)kind).ToString(CultureInfo.InvariantCulture),
        ["isRequired"] = isRequired ? "true" : "false",
    };

    /// <summary>A company with "Load out" (the six steps above) and "Fuel stop" (one text step); returns the step ids in order.</summary>
    private async Task<(Browser Owner, int LoadOut, List<int> Steps, int FuelStep)> CompanyAsync(string company, string email)
    {
        var owner = await _s.CompanyWithOwnerAsync(company, email);
        foreach (var cat in new[] { "Load out", "Fuel stop" })
            Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "AddCategory", new() { ["name"] = cat })).StatusCode);
        var load = await NoteFlow.CategoryIdAsync(app, company, "Load out");
        var fuel = await NoteFlow.CategoryIdAsync(app, company, "Fuel stop");
        foreach (var (name, kind, mustDo) in LoadOut)
            Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "AddStep", Step(load, name, kind, mustDo, kind == NoteStepKind.Photo ? "The back flap is closed." : "Not for this kind"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "AddStep", Step(fuel, "Pump number", NoteStepKind.Text, true))).StatusCode);
        var steps = await StepIdsAsync(load);
        var fuelStep = Assert.Single(await StepIdsAsync(fuel));
        return (owner, load, steps, fuelStep);
    }

    private Task<List<int>> StepIdsAsync(int categoryId) =>
        NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().Where(s => s.CategoryId == categoryId).OrderBy(s => s.SortOrder).Select(s => s.Id).ToListAsync());

    private Task<Note> NoteAsync(int id) =>
        NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().AsNoTracking().Include(n => n.Attachments).Include(n => n.Answers).SingleAsync(n => n.Id == id));

    public sealed record Media(string Field, byte[] Bytes, string FileName, int? StepId, string? Seconds);

    /// <summary>Posts a note the way page-note-queue.js does: fields, photos (with steps), voice notes and a video (with steps).</summary>
    private static async Task<HttpResponseMessage> SendAsync(Browser b, bool office, Dictionary<string, string> fields, params Media[] media)
    {
        var page = office ? "/company/notes/new" : "/driver/notes/new";
        var token = await NoteFlow.TokenAsync(b, page);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Guid.NewGuid().ToString()), "clientKey");
        foreach (var (name, value) in fields)
            form.Add(new StringContent(value), name);
        var counts = new Dictionary<string, int>();
        foreach (var m in media)
        {
            var i = counts.TryGetValue(m.Field, out var n) ? n : 0;
            counts[m.Field] = i + 1;
            var index = i.ToString(CultureInfo.InvariantCulture);
            var content = new ByteArrayContent(m.Bytes);
            content.Headers.ContentType = new(m.Field == "photo" ? "image/jpeg" : "application/octet-stream");
            form.Add(content, m.Field + "_" + index, m.FileName);
            var stepField = m.Field == "photo" ? "step_" : m.Field + "Step_";
            if (m.StepId is int step)
                form.Add(new StringContent(step.ToString(CultureInfo.InvariantCulture)), stepField + index);
            if (m.Seconds is string secs)
                form.Add(new StringContent(secs), m.Field + "Secs_" + index);
        }
        var request = new HttpRequestMessage(HttpMethod.Post, page + "?handler=Send") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        return await b.Client.SendAsync(request);
    }

    private static async Task<int> SendOkAsync(Browser b, bool office, Dictionary<string, string> fields, params Media[] media)
    {
        var r = await SendAsync(b, office, fields, media);
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task Owners_set_up_steps_of_every_kind_with_required_and_the_limits_hold()
    {
        var (owner, load, steps, _) = await CompanyAsync("Workflow One", "owner@workflow-one.test");

        var setup = await NoteFlow.HtmlAsync(owner, "/company/notes/setup");
        Assert.Contains("data-kind-select", setup);
        Assert.Contains("name=\"isRequired\"", setup);
        Assert.Contains(">Yes / No<", setup);
        Assert.Contains("6 steps", setup);

        var saved = await NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().AsNoTracking().Where(s => s.CategoryId == load).OrderBy(s => s.SortOrder).ToListAsync());
        Assert.Equal(LoadOut.Select(x => x.Kind).ToArray(), saved.Select(s => s.Kind).ToArray());
        Assert.Equal(LoadOut.Select(x => x.Required).ToArray(), saved.Select(s => s.Required).ToArray());
        Assert.Equal("The back flap is closed.", saved[0].Insight);
        Assert.All(saved.Skip(1), s => Assert.Null(s.Insight)); // only photo steps keep an AI insight
        // Test a photo only on photo steps.
        Assert.Contains("data-test-step=\"" + steps[0] + "\"", setup);
        Assert.DoesNotContain("data-test-step=\"" + steps[1] + "\"", setup);

        // One video per note, so one video step.
        var second = await SetupAsync(owner, "AddStep", Step(load, "Second video", NoteStepKind.Video, false));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Contains("only 1 video", await second.Content.ReadAsStringAsync());
        // A step cannot be changed into a second video either.
        var change = await SetupAsync(owner, "SaveStep", new()
        {
            ["categoryId"] = Id(load), ["stepId"] = Id(steps[1]), ["name"] = "Seal number", ["instruction"] = "", ["insight"] = "",
            ["kind"] = ((int)NoteStepKind.Video).ToString(CultureInfo.InvariantCulture),
        });
        Assert.Contains("only 1 video", await change.Content.ReadAsStringAsync());

        // Save changes the kind and the Required switch (unticked = not required).
        Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "SaveStep", new()
        {
            ["categoryId"] = Id(load), ["stepId"] = Id(steps[3]), ["name"] = "Where loaded", ["instruction"] = "Stand at the gate.", ["insight"] = "",
            ["kind"] = ((int)NoteStepKind.Location).ToString(CultureInfo.InvariantCulture), ["isRequired"] = "true",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "SaveStep", new()
        {
            ["categoryId"] = Id(load), ["stepId"] = Id(steps[1]), ["name"] = "Seal number", ["instruction"] = "", ["insight"] = "",
            ["kind"] = ((int)NoteStepKind.Text).ToString(CultureInfo.InvariantCulture),
        })).StatusCode);
        var after = await NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().AsNoTracking().Where(s => s.CategoryId == load).OrderBy(s => s.SortOrder).ToListAsync());
        Assert.True(after[3].Required);
        Assert.Equal("Stand at the gate.", after[3].Instruction);
        Assert.False(after[1].Required);

        // At most 3 voice steps (a note holds 3 voice notes) and 10 steps.
        foreach (var n in new[] { "Voice 2", "Voice 3" })
            Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "AddStep", Step(load, n, NoteStepKind.Voice, false))).StatusCode);
        Assert.Contains("at most 3 voice notes", await (await SetupAsync(owner, "AddStep", Step(load, "Voice 4", NoteStepKind.Voice, false))).Content.ReadAsStringAsync());
        foreach (var n in new[] { "Extra 1", "Extra 2" })
            Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "AddStep", Step(load, n, NoteStepKind.YesNo, false))).StatusCode);
        Assert.Contains("at most 10 steps", await (await SetupAsync(owner, "AddStep", Step(load, "Eleven", NoteStepKind.Text, false))).Content.ReadAsStringAsync());

        // Copy keeps the kinds and Required.
        Assert.Equal(HttpStatusCode.Redirect, (await SetupAsync(owner, "CopyCategory", new() { ["categoryId"] = Id(load) })).StatusCode);
        var copy = await NoteFlow.InDbAsync(app, db => db.NoteCategories.IgnoreQueryFilters().Include(c => c.Steps).SingleAsync(c => c.Name == "Load out (copy)"));
        var copied = copy.Steps.OrderBy(s => s.SortOrder).ToList();
        Assert.Equal(10, copied.Count);
        Assert.Equal(NoteStepKind.Video, copied[5].Kind);
        Assert.True(copied[5].Required);

        // The note form gets each step's kind and Required.
        var form = await NoteFlow.HtmlAsync(owner, "/company/notes/new");
        Assert.Contains("\"kind\":5", form);
        Assert.Contains("\"required\":true", form);
        Assert.Contains("id=\"noteMissing\"", form);
    }

    [Fact]
    public async Task A_driver_fills_every_step_and_the_note_is_complete()
    {
        var (owner, load, steps, _) = await CompanyAsync("Workflow Two", "owner@workflow-two.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Sizwe", "Flowtwo", "0829950001");
        var phone = await _s.LoginAsync("0829950001", "driver1");

        var at = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var id = await SendOkAsync(phone, false, new()
        {
            ["categoryId"] = Id(load),
            ["ans_0"] = Id(steps[1]), ["ansText_0"] = "  SEAL 4471  ",
            ["ans_1"] = Id(steps[2]), ["ansYes_1"] = "true",
            ["ans_2"] = Id(steps[3]), ["ansLat_2"] = "-22.95123456", ["ansLng_2"] = "30.48", ["ansAcc_2"] = "12", ["ansAt_2"] = at,
        },
            new Media("photo", TestJpeg.Make(1200, 900), "photo.jpg", steps[0], null),
            new Media("voice", Part9cTests.Webm(), "voice.webm", steps[4], "12"),
            new Media("video", Part9dTests.Webm(), "video.webm", steps[5], "20"));

        var note = await NoteAsync(id);
        Assert.Equal(0, note.MissingCount);
        Assert.Null(note.MissingSteps);
        Assert.Equal(3, note.Answers.Count);
        var seal = note.Answers.Single(a => a.StepId == steps[1]);
        Assert.Equal("SEAL 4471", seal.Text);
        Assert.Equal("Seal number", seal.StepName);
        Assert.Equal(NoteStepKind.Text, seal.Kind);
        Assert.True(note.Answers.Single(a => a.StepId == steps[2]).YesNo);
        var place = note.Answers.Single(a => a.StepId == steps[3]);
        Assert.Equal(-22.951235m, place.Latitude);
        Assert.Equal(12, place.Accuracy);
        Assert.NotNull(place.LocationTime);
        Assert.Equal(new[] { 1, 2, 3 }, note.Answers.OrderBy(a => a.SortOrder).Select(a => a.SortOrder).ToArray());
        var voice = note.Attachments.Single(a => a.Kind == NoteAttachmentKind.Voice);
        Assert.Equal(steps[4], voice.StepId);
        Assert.Equal("Engine sound", voice.StepName);
        var video = note.Attachments.Single(a => a.Kind == NoteAttachmentKind.Video);
        Assert.Equal(steps[5], video.StepId);
        Assert.Null(video.AiResult);
        Assert.Equal(steps[0], note.Attachments.Single(a => a.Kind == NoteAttachmentKind.Photo).StepId);

        // His page and the office page show the answers and the step names.
        var page = WebUtility.HtmlDecode(await NoteFlow.HtmlAsync(phone, "/driver/notes/" + id));
        Assert.Contains("data-note-answers=\"3\"", page);
        Assert.Contains("SEAL 4471", page);
        Assert.Contains(">Yes<", page);
        Assert.Contains("https://www.google.com/maps?q=-22.951235,30.48", page);
        Assert.Contains("Engine sound · 0:12", page);
        Assert.Contains("Walk around · 0:20", page);
        Assert.DoesNotContain("data-note-missing", page);
        var office = WebUtility.HtmlDecode(await NoteFlow.HtmlAsync(owner, "/company/notes/" + id));
        Assert.Contains("Load strapped?", office);
        Assert.DoesNotContain("data-missing", await NoteFlow.HtmlAsync(owner, "/company/notes"));
    }

    [Fact]
    public async Task A_half_done_driver_note_is_sent_and_flagged_and_answers_that_do_not_fit_are_dropped()
    {
        var (owner, load, steps, fuelStep) = await CompanyAsync("Workflow Three", "owner@workflow-three.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Palesa", "Flowthree", "0829950002");
        var phone = await _s.LoginAsync("0829950002", "driver1");

        // Only the seal number. Dropped: a Yes/No answer on a text step, a text answer on the Yes/No step, an empty text, a
        // step of another category; a voice note "for" the photo step is an extra voice note.
        var id = await SendOkAsync(phone, false, new()
        {
            ["categoryId"] = Id(load),
            ["ans_0"] = Id(steps[1]), ["ansText_0"] = "SEAL 9",
            ["ans_1"] = Id(steps[2]), ["ansText_1"] = "yes",
            ["ans_2"] = Id(fuelStep), ["ansText_2"] = "Pump 4",
            ["ans_3"] = Id(steps[1]), ["ansYes_3"] = "true",
        }, new Media("voice", Part9cTests.Webm(), "voice.webm", steps[0], "5"));

        var note = await NoteAsync(id);
        var answer = Assert.Single(note.Answers);
        Assert.Equal("SEAL 9", answer.Text);
        Assert.Null(Assert.Single(note.Attachments).StepId);
        Assert.Equal(3, note.MissingCount);
        Assert.Equal("Trailer from the back, Load strapped?, Walk around", note.MissingSteps);

        // The office: a badge on the row, the Steps missing chip and filter, and "Not done" on the note.
        var list = WebUtility.HtmlDecode(await NoteFlow.HtmlAsync(owner, "/company/notes"));
        Assert.Contains("data-missing=\"3\"", list);
        Assert.Contains("3 steps missing", list);
        Assert.Contains("Steps missing (1)", list);
        Assert.Contains("data-note=\"" + id + "\"", await NoteFlow.HtmlAsync(owner, "/company/notes?show=missing"));
        var office = WebUtility.HtmlDecode(await NoteFlow.HtmlAsync(owner, "/company/notes/" + id));
        Assert.Contains("data-note-missing=\"3\"", office);
        Assert.Contains("Not done: </strong>Trailer from the back, Load strapped?, Walk around", office);
        // The driver sees it too.
        Assert.Contains("Sent without: ", await NoteFlow.HtmlAsync(phone, "/driver/notes/" + id));

        // A note with only a location answer is a note (and still flagged).
        var onlyPlace = await SendOkAsync(phone, false, new()
        {
            ["categoryId"] = Id(load),
            ["ans_0"] = Id(steps[3]), ["ansLat_0"] = "-23.1", ["ansLng_0"] = "29.9",
        });
        Assert.Equal(4, (await NoteAsync(onlyPlace)).MissingCount);
        // An answer that does not fit is not a note on its own.
        var empty = await SendAsync(phone, false, new() { ["categoryId"] = Id(load), ["ans_0"] = Id(steps[1]), ["ansText_0"] = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        // A complete note in another category is not flagged; removed notes leave the chip.
        var fuel = await NoteFlow.CategoryIdAsync(app, "Workflow Three", "Fuel stop");
        Assert.Equal(0, (await NoteAsync(await SendOkAsync(phone, false, new() { ["categoryId"] = Id(fuel), ["ans_0"] = Id(fuelStep), ["ansText_0"] = "Pump 4" }))).MissingCount);
        await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().Where(n => n.Id == onlyPlace)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.RemovedAt, DateTime.UtcNow)));
        Assert.Contains("Steps missing (1)", await NoteFlow.HtmlAsync(owner, "/company/notes"));
    }

    [Fact]
    public async Task Office_notes_show_the_steps_but_are_never_flagged()
    {
        var (owner, load, steps, _) = await CompanyAsync("Workflow Four", "owner@workflow-four.test");
        var id = await SendOkAsync(owner, true, new() { ["categoryId"] = Id(load), ["ans_0"] = Id(steps[2]), ["ansYes_0"] = "false" },
            new Media("photo", TestJpeg.Make(1200, 900), "photo.jpg", steps[0], null));
        var note = await NoteAsync(id);
        Assert.Equal(0, note.MissingCount);
        Assert.False(Assert.Single(note.Answers).YesNo);
        Assert.Null(Assert.Single(note.Attachments).AiResult); // office photos are not checked
        Assert.Contains(">No<", await NoteFlow.HtmlAsync(owner, "/company/notes/" + id));
        Assert.Contains("Steps missing<", await NoteFlow.HtmlAsync(owner, "/company/notes"));
    }
}

/// <summary>Part 9e: the step rules alone.</summary>
public class NoteStepRuleTests
{
    [Fact]
    public void Kinds_limits_and_missing_text()
    {
        Assert.Equal(NoteStepKind.YesNo, NoteRules.Kind(5));
        Assert.Equal(NoteStepKind.Photo, NoteRules.Kind(99));
        Assert.Equal(NoteStepKind.Photo, NoteRules.Kind(null));
        Assert.Equal("Yes / No", NoteRules.KindLabel(NoteStepKind.YesNo));
        Assert.Equal(6, NoteRules.Kinds.Length);

        Assert.Null(NoteRules.CheckKind(NoteStepKind.Video, new[] { NoteStepKind.Photo, NoteStepKind.Voice }));
        Assert.NotNull(NoteRules.CheckKind(NoteStepKind.Video, new[] { NoteStepKind.Video }));
        Assert.Null(NoteRules.CheckKind(NoteStepKind.Voice, new[] { NoteStepKind.Voice, NoteStepKind.Voice }));
        Assert.NotNull(NoteRules.CheckKind(NoteStepKind.Voice, new[] { NoteStepKind.Voice, NoteStepKind.Voice, NoteStepKind.Voice }));
        Assert.Null(NoteRules.CheckKind(NoteStepKind.Location, Enumerable.Repeat(NoteStepKind.Location, 9)));

        Assert.Null(NoteRules.MissingText(Array.Empty<string>()));
        Assert.Equal("Seal number, Load strapped?", NoteRules.MissingText(new[] { "Seal number", "Load strapped?" }));
        Assert.True(NoteRules.MissingText(Enumerable.Repeat(new string('x', 80), 10))!.Length <= 500);
        Assert.Equal("1 step missing", NoteRules.MissingLabel(1));
        Assert.Equal("2 steps missing", NoteRules.MissingLabel(2));
        Assert.Equal("Yes", NoteRules.YesNo(true));
    }
}
