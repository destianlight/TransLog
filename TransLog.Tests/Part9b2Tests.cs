using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web.Data;
using TransLog.Web.Notes;

namespace TransLog.Tests;

/// <summary>
/// Part 9b2: the driver answers "This looks like &lt;step&gt;. Is it?" (Yes: the photo takes the step; No: a plain extra
/// photo) and is offered "Take it again?" once for a Not confirmed or Unsure photo in a step; the retake is added as
/// another photo and checked against the same step. The office sees the answer and the retake. No plan, no AI.
/// </summary>
public class Part9b2Tests(FakeAiApp f) : IClassFixture<FakeAiApp>
{
    private readonly Scenario _s = new(f.App);

    private static bool IsPlan(string prompt) => prompt.Contains("was taken for this step", StringComparison.Ordinal);

    private static string Answer(string result, string reason) =>
        "{\"step\": \"s1\", \"match\": \"high\", \"result\": \"" + result + "\", \"reason\": \"" + reason + "\"}";

    private static async Task<NoteCheckResult?> CheckAsync(IServiceProvider services, int photoId)
    {
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NotePhotoReader>().ProcessAsync(photoId);
    }

    private Task<List<NoteAttachment>> PhotosAsync(int noteId) =>
        NoteFlow.InDbAsync(f.App, db => db.NoteAttachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.NoteId == noteId).OrderBy(a => a.SortOrder).ToListAsync());

    /// <summary>A company with "Load covered" (side and back with insights) and its owner.</summary>
    private async Task<(Browser Owner, int Category, List<int> Steps)> CompanyAsync(string name, string email)
    {
        var owner = await _s.CompanyWithOwnerAsync(name, email);
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddCategory",
            new() { ["name"] = "Load covered" })).StatusCode);
        var load = await NoteFlow.CategoryIdAsync(f.App, name, "Load covered");
        foreach (var (step, insight) in new[] { ("Trailer from the side", "The side curtain is closed."), ("Trailer from the back", "The back flap is closed and strapped.") })
            Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddStep",
                new() { ["categoryId"] = load.ToString(), ["name"] = step, ["instruction"] = "", ["insight"] = insight })).StatusCode);
        var steps = await NoteFlow.InDbAsync(f.App, db => db.NoteSteps.IgnoreQueryFilters().Where(s => s.CategoryId == load).OrderBy(s => s.SortOrder).Select(s => s.Id).ToListAsync());
        return (owner, load, steps);
    }

    /// <summary>Yes / No the way page-note-answer.js sends it.</summary>
    private static async Task<JsonElement> AnswerAsync(Browser phone, int noteId, int photoId, bool yes)
    {
        var token = await NoteFlow.TokenAsync(phone, "/driver/notes/" + noteId);
        var request = new HttpRequestMessage(HttpMethod.Post, "/driver/notes/" + noteId + "?handler=Answer")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["photoId"] = photoId.ToString(),
                ["yes"] = yes ? "true" : "false",
            }),
        };
        request.Headers.Add("X-Requested-With", "fetch");
        var r = await phone.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
    }

    /// <summary>Take it again, the way page-note-answer.js sends it.</summary>
    private static async Task<HttpResponseMessage> RetakeAsync(Browser phone, int noteId, int photoId)
    {
        var token = await NoteFlow.TokenAsync(phone, "/driver/notes/" + noteId);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(photoId.ToString()), "photoId");
        var p = new ByteArrayContent(TestJpeg.Make(1200, 900));
        p.Headers.ContentType = new("image/jpeg");
        form.Add(p, "photo", "photo.jpg");
        var t = new ByteArrayContent(TestJpeg.Make(320, 240));
        t.Headers.ContentType = new("image/jpeg");
        form.Add(t, "thumb", "thumb.jpg");
        var request = new HttpRequestMessage(HttpMethod.Post, "/driver/notes/" + noteId + "?handler=Retake") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        request.Headers.Add("X-Requested-With", "fetch");
        return await phone.Client.SendAsync(request);
    }

    [Fact]
    public async Task Yes_gives_the_photo_its_step_and_a_retake_is_checked_against_that_step()
    {
        f.Fake.Reset();
        f.Fake.Answer = (_, prompt) => FakeVisionClient.Ok(IsPlan(prompt) ? Answer("confirmed", "Closed.") : Answer("not_confirmed", "The back flap is open."));
        var (owner, load, steps) = await CompanyAsync("Note Answer One", "owner@noteanswer-one.test");
        await NoteFlow.AddDriverWithLoginAsync(f.App, owner, "Thabo", "Answerone", "0829920001");
        var phone = await _s.LoginAsync("0829920001", "driver1");

        // A free photo first, then the side photo in its step.
        var noteId = await NoteFlow.SendOkAsync(phone, false, new() { ["categoryId"] = load.ToString() },
            new NoteFlow.Photo(TestJpeg.Make(900, 1200)),
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]));
        var photos = await PhotosAsync(noteId);
        var side = photos.Single(p => p.StepId == steps[0]);
        var free = photos.Single(p => p.StepId is null);
        Assert.Equal(NoteCheckResult.Confirmed, await CheckAsync(f.Ai.Services, side.Id));
        Assert.Equal(NoteCheckResult.NotConfirmed, await CheckAsync(f.Ai.Services, free.Id));

        // The driver is asked; Take it again waits for his Yes.
        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId);
        Assert.Contains("data-note-ask=\"" + free.Id + "\"", page);
        Assert.Contains("This looks like <strong>Trailer from the back</strong>. Is it?", page);
        Assert.Contains("data-note-retake=\"" + free.Id + "\" hidden", page);
        Assert.DoesNotContain("data-note-retake=\"" + side.Id + "\"", page); // confirmed: nothing to take again
        Assert.Contains("/resources/page-note-answer", page);
        // The office sees no question; the photo is still a remark.
        var office = await NoteFlow.HtmlAsync(owner, "/company/notes/" + noteId);
        Assert.DoesNotContain("data-note-ask", office);
        Assert.Contains("data-note-follow=\"" + noteId + "\"", office);
        Assert.Contains("data-ai-remarks=\"1\"", await NoteFlow.HtmlAsync(owner, "/company/notes"));

        var yes = await AnswerAsync(phone, noteId, free.Id, true);
        Assert.True(yes.GetProperty("ok").GetBoolean());
        Assert.Equal("Trailer from the back", yes.GetProperty("step").GetString());
        Assert.True(yes.GetProperty("retake").GetBoolean());
        free = (await PhotosAsync(noteId)).Single(p => p.Id == free.Id);
        Assert.Equal(steps[1], free.StepId);
        Assert.Equal("Trailer from the back", free.StepName);
        Assert.Equal(NoteStepSource.Driver, free.StepSource);
        Assert.Equal(NoteDriverAnswer.Yes, free.DriverAnswer);
        Assert.NotNull(free.DriverAnsweredAt);
        Assert.Equal(1, free.SortOrder); // now in the plan's order: side, back
        Assert.Equal(2, f.Fake.Asked.Count); // a Yes costs nothing

        // Asked once.
        Assert.False((await AnswerAsync(phone, noteId, free.Id, false)).GetProperty("ok").GetBoolean());
        page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId);
        Assert.DoesNotContain("data-note-ask", page);
        Assert.Contains("data-note-retake=\"" + free.Id + "\">", page);
        Assert.Contains("The driver chose this photo for this step.", await NoteFlow.HtmlAsync(owner, "/company/notes/" + noteId));

        // Take it again: a new photo, checked against the back step; the old one keeps its step.
        f.Fake.Answer = (_, _) => FakeVisionClient.Ok(Answer("confirmed", "Strapped now."));
        var r = await RetakeAsync(phone, noteId, free.Id);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        photos = await PhotosAsync(noteId);
        Assert.Equal(3, photos.Count);
        var again = photos.Single(p => p.RetakeOfId == free.Id);
        Assert.Null(again.StepId);
        Assert.Equal(NoteCheckResult.Waiting, again.AiResult);
        Assert.Equal(steps[1], again.AiStepId);
        Assert.Equal(2, again.SortOrder);
        Assert.Equal(steps[1], photos.Single(p => p.Id == free.Id).StepId);
        Assert.Contains("data-note-live=\"" + noteId + "\"", await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId));

        Assert.Equal(NoteCheckResult.Confirmed, await CheckAsync(f.Ai.Services, again.Id));
        var asked = f.Fake.Asked.Last().Prompt;
        Assert.True(IsPlan(asked));
        Assert.Contains("Trailer from the back. It must show: The back flap is closed and strapped.", asked);

        // Offered once.
        Assert.Equal(HttpStatusCode.BadRequest, (await RetakeAsync(phone, noteId, free.Id)).StatusCode);
        page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId);
        Assert.DoesNotContain("data-note-retake=", page);
        Assert.DoesNotContain("/resources/page-note-answer", page);
        Assert.Contains("Again: Trailer from the back", page);

        // The office: the retake beside the old photo, and the remark is settled.
        office = await NoteFlow.HtmlAsync(owner, "/company/notes/" + noteId);
        Assert.Contains("data-retaken=\"confirmed\"", office);
        Assert.Contains("Again: Trailer from the back", office);
        Assert.Contains("Strapped now.", office);
        var list = await NoteFlow.HtmlAsync(owner, "/company/notes");
        Assert.DoesNotContain("data-ai-remarks", list);
        Assert.DoesNotContain("data-note=\"" + noteId + "\"", await NoteFlow.HtmlAsync(owner, "/company/notes?show=ai"));
    }

    [Fact]
    public async Task No_keeps_a_plain_extra_photo_and_an_unsure_plan_photo_is_offered_a_retake()
    {
        f.Fake.Reset();
        f.Fake.Answer = (_, prompt) => FakeVisionClient.Ok(IsPlan(prompt) ? Answer("unsure", "Too dark.") : Answer("not_confirmed", "Open."));
        var (owner, load, steps) = await CompanyAsync("Note Answer Two", "owner@noteanswer-two.test");
        await NoteFlow.AddDriverWithLoginAsync(f.App, owner, "Ayanda", "Answertwo", "0829920002");
        await NoteFlow.AddDriverWithLoginAsync(f.App, owner, "Other", "Answertwoother", "0829920003");
        var phone = await _s.LoginAsync("0829920002", "driver1");

        var noteId = await NoteFlow.SendOkAsync(phone, false, new() { ["categoryId"] = load.ToString() },
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]),
            new NoteFlow.Photo(TestJpeg.Make(900, 1200)));
        var photos = await PhotosAsync(noteId);
        var side = photos.Single(p => p.StepId == steps[0]);
        var free = photos.Single(p => p.StepId is null);
        Assert.Equal(NoteCheckResult.Unsure, await CheckAsync(f.Ai.Services, side.Id));
        Assert.Equal(NoteCheckResult.NotConfirmed, await CheckAsync(f.Ai.Services, free.Id));
        Assert.Contains("data-ai-remarks=\"2\"", await NoteFlow.HtmlAsync(owner, "/company/notes"));

        // Unsure in a step: Take it again at once.
        Assert.Contains("data-note-retake=\"" + side.Id + "\">", await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId));

        // Another driver cannot answer it.
        var other = await _s.LoginAsync("0829920003", "driver1");
        var otherNote = await NoteFlow.SendOkAsync(other, false, new() { ["text"] = "Mine" });
        var token = await NoteFlow.TokenAsync(other, "/driver/notes/" + otherNote);
        var foreign = new HttpRequestMessage(HttpMethod.Post, "/driver/notes/" + noteId + "?handler=Answer")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["photoId"] = free.Id.ToString(), ["yes"] = "true" }),
        };
        foreign.Headers.Add("X-Requested-With", "fetch");
        var fr = JsonDocument.Parse(await (await other.Client.SendAsync(foreign)).Content.ReadAsStringAsync()).RootElement;
        Assert.False(fr.GetProperty("ok").GetBoolean());
        Assert.Null((await PhotosAsync(noteId)).Single(p => p.Id == free.Id).DriverAnswer);

        // No: a plain extra photo; the badge and the remark go.
        Assert.True((await AnswerAsync(phone, noteId, free.Id, false)).GetProperty("ok").GetBoolean());
        free = (await PhotosAsync(noteId)).Single(p => p.Id == free.Id);
        Assert.Equal(NoteDriverAnswer.No, free.DriverAnswer);
        Assert.Null(free.StepId);
        var office = await NoteFlow.HtmlAsync(owner, "/company/notes/" + noteId);
        Assert.Contains("the driver said no.", office);
        Assert.DoesNotContain("data-note-check=\"" + free.Id + "\"", office);
        Assert.Contains("data-note-check=\"" + side.Id + "\"", office);
        Assert.Contains("data-ai-remarks=\"1\"", await NoteFlow.HtmlAsync(owner, "/company/notes"));
        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId);
        Assert.Contains("You said it is not", page);
        Assert.DoesNotContain("data-note-retake=\"" + free.Id + "\"", page);
    }

    [Fact]
    public async Task No_plan_no_AI()
    {
        f.Fake.Reset();
        f.Fake.Answer = (_, _) => FakeVisionClient.Ok(Answer("confirmed", "Fine."));
        var (owner, _, _) = await CompanyAsync("Note Answer Three", "owner@noteanswer-three.test");
        var general = await NoteFlow.CategoryIdAsync(f.App, "Note Answer Three", "General");
        await NoteFlow.AddDriverWithLoginAsync(f.App, owner, "Neo", "Answerthree", "0829920004");
        var phone = await _s.LoginAsync("0829920004", "driver1");

        // General has no plan, and a note without a category has none either: the photos are not sent to the AI.
        var a = await NoteFlow.SendOkAsync(phone, false, new() { ["categoryId"] = general.ToString() }, new NoteFlow.Photo(TestJpeg.Make(900, 1200)));
        var b = await NoteFlow.SendOkAsync(phone, false, new() { ["text"] = "Something" }, new NoteFlow.Photo(TestJpeg.Make(900, 1200)));
        Assert.Null(Assert.Single(await PhotosAsync(a)).AiResult);
        Assert.Null(Assert.Single(await PhotosAsync(b)).AiResult);
        Assert.Empty(f.Fake.Asked);
        Assert.DoesNotContain("data-note-check=", await NoteFlow.HtmlAsync(phone, "/driver/notes/" + a));
    }
}

/// <summary>Part 9b2: the rules for the driver's question, Take it again and remarks (no database).</summary>
public class NoteAnswerRuleTests
{
    [Fact]
    public void The_question_retake_and_remark_rules()
    {
        var free = new NoteAttachment { Id = 5, AiStepId = 12, AiCategoryId = 1, AiResult = NoteCheckResult.NotConfirmed };
        Assert.True(NoteCheckRules.AsksIsIt(free, 1, new HashSet<int>()));
        Assert.False(NoteCheckRules.AsksIsIt(free, 2, new HashSet<int>())); // another category's step
        Assert.False(NoteCheckRules.AsksIsIt(free, 1, new HashSet<int> { 12 })); // the step has a photo meanwhile
        Assert.False(NoteCheckRules.AsksIsIt(new NoteAttachment { AiStepId = 12, AiCategoryId = 1, AiResult = NoteCheckResult.NoMatch }, 1, new HashSet<int>()));
        Assert.False(NoteCheckRules.AsksIsIt(new NoteAttachment { AiStepId = 12, AiCategoryId = 1, AiResult = NoteCheckResult.Confirmed, DriverAnswer = NoteDriverAnswer.No }, 1, new HashSet<int>()));
        Assert.False(NoteCheckRules.AsksIsIt(new NoteAttachment { AiStepId = 12, AiCategoryId = 1, AiResult = NoteCheckResult.Confirmed, RetakeOfId = 3 }, 1, new HashSet<int>()));

        Assert.False(NoteCheckRules.OffersRetake(free, false)); // no step until the driver says Yes
        var plan = new NoteAttachment { StepId = 12, AiStepId = 12, AiResult = NoteCheckResult.Unsure };
        Assert.True(NoteCheckRules.OffersRetake(plan, false));
        Assert.False(NoteCheckRules.OffersRetake(plan, true));
        Assert.False(NoteCheckRules.OffersRetake(new NoteAttachment { StepId = 12, AiStepId = 12, AiResult = NoteCheckResult.Confirmed }, false));
        Assert.False(NoteCheckRules.OffersRetake(new NoteAttachment { StepId = 12, AiStepId = 12, AiResult = NoteCheckResult.NotChecked }, false));

        Assert.True(NoteCheckRules.CountsAsRemark(NoteCheckResult.NotConfirmed, null, null));
        Assert.True(NoteCheckRules.CountsAsRemark(NoteCheckResult.Unsure, NoteDriverAnswer.Yes, NoteCheckResult.NotConfirmed));
        Assert.False(NoteCheckRules.CountsAsRemark(NoteCheckResult.NotConfirmed, NoteDriverAnswer.No, null));
        Assert.False(NoteCheckRules.CountsAsRemark(NoteCheckResult.NotConfirmed, null, NoteCheckResult.Confirmed));
        Assert.False(NoteCheckRules.CountsAsRemark(NoteCheckResult.Confirmed, null, null));
    }
}
