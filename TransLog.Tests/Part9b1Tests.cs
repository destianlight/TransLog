using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web.Ai;
using TransLog.Web.Data;
using TransLog.Web.Notes;

namespace TransLog.Tests;

/// <summary>
/// Part 9b1: the AI checks drivers' note photos in the background (a plan photo against its step's insight; a free photo
/// is matched to a step first), the office and the driver see the answer, AI reads shows the cost, and Test a photo on
/// Note categories answers without storing anything. The fake AI answers (no paid calls); checks are run by calling the
/// worker's job directly.
/// </summary>
public class Part9b1Tests(FakeAiApp f) : IClassFixture<FakeAiApp>
{
    private readonly Scenario _s = new(f.App);

    private const string PlanAnswer = "{\"step\": \"s1\", \"match\": \"high\", \"result\": \"confirmed\", \"reason\": \"The side curtain is closed.\"}";

    private const string FreeAnswer = "{\"step\": \"s1\", \"match\": \"high\", \"result\": \"not_confirmed\", \"reason\": \"The back flap is open.\"}";

    private static bool IsPlan(string prompt) => prompt.Contains("was taken for this step", StringComparison.Ordinal);

    /// <summary>Checks one waiting photo with the fake AI (Ai app) or with no key (plain app), as the background worker does.</summary>
    private static async Task<NoteCheckResult?> CheckAsync(IServiceProvider services, int photoId)
    {
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NotePhotoReader>().ProcessAsync(photoId);
    }

    private Task<List<NoteAttachment>> PhotosAsync(int noteId) =>
        NoteFlow.InDbAsync(f.App, db => db.NoteAttachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.NoteId == noteId).OrderBy(a => a.SortOrder).ToListAsync());

    /// <summary>A company with "Load covered" (side and back with insights, seat without) and "Tyres" (one step with an insight).</summary>
    private async Task<(Browser Owner, int Category, List<int> Steps)> CompanyAsync(string name, string email)
    {
        var owner = await _s.CompanyWithOwnerAsync(name, email);
        foreach (var cat in new[] { "Load covered", "Tyres" })
            Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddCategory",
                new() { ["name"] = cat })).StatusCode);
        var load = await NoteFlow.CategoryIdAsync(f.App, name, "Load covered");
        var tyres = await NoteFlow.CategoryIdAsync(f.App, name, "Tyres");
        foreach (var (catId, step, insight) in new[]
        {
            (load, "Trailer from the side", "The side curtain is closed."),
            (load, "Trailer from the back", "The back flap is closed and strapped."),
            (load, "Driver's seat", ""),
            (tyres, "Front left tyre", "The tread is visible."),
        })
        {
            Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddStep",
                new() { ["categoryId"] = catId.ToString(), ["name"] = step, ["instruction"] = "", ["insight"] = insight })).StatusCode);
        }
        var steps = await NoteFlow.InDbAsync(f.App, db => db.NoteSteps.IgnoreQueryFilters().Where(s => s.CategoryId == load).OrderBy(s => s.SortOrder).Select(s => s.Id).ToListAsync());
        return (owner, load, steps);
    }

    [Fact]
    public async Task A_plan_photo_is_checked_against_its_insight_and_a_free_photo_is_matched_to_a_step_first()
    {
        f.Fake.Reset();
        f.Fake.Answer = (_, prompt) => FakeVisionClient.Ok(IsPlan(prompt) ? PlanAnswer : FreeAnswer, 900, 0, 40);
        var (owner, load, steps) = await CompanyAsync("Note Check One", "owner@notecheck-one.test");
        await NoteFlow.AddDriverWithLoginAsync(f.App, owner, "Sipho", "Checkone", "0829910001");
        var phone = await _s.LoginAsync("0829910001", "driver1");

        // The side (insight), the seat (no insight) and a free photo.
        var noteId = await NoteFlow.SendOkAsync(phone, false, new() { ["categoryId"] = load.ToString(), ["text"] = "Load checked" },
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]),
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[2]),
            new NoteFlow.Photo(TestJpeg.Make(900, 1200)));
        var photos = await PhotosAsync(noteId);
        Assert.Equal(NoteCheckResult.Waiting, photos[0].AiResult);
        Assert.Equal("Trailer from the side", photos[0].AiStepName);
        Assert.Equal("The side curtain is closed.", photos[0].AiInsight);
        Assert.Null(photos[1].AiResult); // no insight: nothing to check, no cost
        Assert.Equal(NoteCheckResult.Waiting, photos[2].AiResult);

        // The waiting box on the page while the AI works.
        Assert.Contains("data-note-live=\"" + noteId + "\"", await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId));

        Assert.Equal(NoteCheckResult.Confirmed, await CheckAsync(f.Ai.Services, photos[0].Id));
        Assert.Equal(NoteCheckResult.NotConfirmed, await CheckAsync(f.Ai.Services, photos[2].Id));
        Assert.Null(await CheckAsync(f.Ai.Services, photos[1].Id)); // never waiting

        // One upload and one call per photo; the note_check prompt is the system message.
        Assert.Equal(2, f.Fake.Uploaded.Count);
        Assert.Equal(2, f.Fake.Deleted.Count);
        var seed = PromptSeeds.All().Single(s => s.Key == PromptRules.NoteCheckKey).Prompt;
        Assert.All(f.Fake.Asked, a => Assert.Equal(seed, a.System));
        var plan = f.Fake.Asked.Single(a => IsPlan(a.Prompt)).Prompt;
        Assert.Contains("Trailer from the side. It must show: The side curtain is closed.", plan);
        // The free photo is matched only to the plan's steps that have an insight and are not taken yet.
        var free = f.Fake.Asked.Single(a => !IsPlan(a.Prompt)).Prompt;
        Assert.Contains("- s1: Load covered › Trailer from the back. It must show: The back flap is closed and strapped.", free);
        Assert.DoesNotContain("Trailer from the side", free);
        Assert.DoesNotContain("Driver's seat", free);
        Assert.DoesNotContain("Front left tyre", free);

        photos = await PhotosAsync(noteId);
        Assert.Equal("The side curtain is closed.", photos[0].AiReason);
        Assert.Equal(900, photos[0].AiInputTokens);
        Assert.Equal(40, photos[0].AiOutputTokens);
        Assert.NotNull(photos[0].AiCostZar);
        Assert.NotNull(photos[0].AiReadAt);
        Assert.Equal(1, photos[0].AiPromptVersion);
        Assert.Null(photos[0].AiLockedUntil);
        Assert.Equal(steps[1], photos[2].AiStepId);
        Assert.Equal(load, photos[2].AiCategoryId);
        Assert.Equal("Load covered › Trailer from the back", photos[2].AiStepName);
        Assert.Null(photos[2].StepId); // 9b2 asks the driver before the photo takes the step
        Assert.Equal("The back flap is open.", photos[2].AiReason);

        // The office sees the answers under the photos, and no cost.
        var office = await NoteFlow.HtmlAsync(owner, "/company/notes/" + noteId);
        Assert.Contains("data-result=\"confirmed\"", office);
        Assert.Contains("data-result=\"notconfirmed\"", office);
        Assert.Contains("Not confirmed", office);
        Assert.Contains("The back flap is open.", office);
        Assert.Contains("Looks like Load covered", office);
        Assert.DoesNotContain("data-note-live", office);
        Assert.DoesNotContain("R0.0", office);
        Assert.Equal(2, Regex.Matches(office, "data-note-check=").Count); // the seat photo shows nothing

        // The list marks it and the AI remarks chip finds it.
        var list = await NoteFlow.HtmlAsync(owner, "/company/notes");
        Assert.Contains("data-ai-remarks=\"1\"", list);
        Assert.Contains("AI remarks (1)", list);
        Assert.Contains("data-note=\"" + noteId + "\"", await NoteFlow.HtmlAsync(owner, "/company/notes?show=ai"));

        // The driver sees the answers on his own note.
        var mine = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId);
        Assert.Contains("Not confirmed", mine);
        Assert.Contains("The back flap is open.", mine);
        Assert.DoesNotContain("R0.0", mine);

        // AI reads (SysAdmin) shows both checks with cost and the answer; the Owner cannot open it.
        var admin = await _s.AdminAsync();
        var reads = await NoteFlow.HtmlAsync(admin, "/sysadmin/aireads");
        Assert.Contains("data-note-photo-check=\"" + photos[0].Id + "\"", reads);
        Assert.Contains("data-note-photo-check=\"" + photos[2].Id + "\"", reads);
        Assert.Contains("The back flap is open.", reads);
        Assert.Contains("note_check v1", reads);
        Assert.DoesNotContain("/files/note/", reads);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/sysadmin/aireads")).StatusCode);
    }

    [Fact]
    public async Task A_free_photo_on_a_note_without_a_plan_is_matched_against_every_active_category()
    {
        f.Fake.Reset();
        f.Fake.Answer = (_, _) => FakeVisionClient.Ok("{\"step\": null, \"match\": null, \"result\": null, \"reason\": null}");
        var (owner, _, _) = await CompanyAsync("Note Check Two", "owner@notecheck-two.test");
        await NoteFlow.AddDriverWithLoginAsync(f.App, owner, "Lerato", "Checktwo", "0829910002");
        var phone = await _s.LoginAsync("0829910002", "driver1");

        var noteId = await NoteFlow.SendOkAsync(phone, false, new() { ["text"] = "Something on the road" }, new NoteFlow.Photo(TestJpeg.Make(900, 1200)));
        var photo = Assert.Single(await PhotosAsync(noteId));
        Assert.Equal(NoteCheckResult.Waiting, photo.AiResult);
        Assert.Equal(NoteCheckResult.NoMatch, await CheckAsync(f.Ai.Services, photo.Id));
        var asked = Assert.Single(f.Fake.Asked).Prompt;
        Assert.Contains("Load covered › Trailer from the side", asked);
        Assert.Contains("Load covered › Trailer from the back", asked);
        Assert.Contains("Tyres › Front left tyre", asked);

        // No match: just an extra photo, nothing shown.
        Assert.DoesNotContain("data-note-check=", await NoteFlow.HtmlAsync(owner, "/company/notes/" + noteId));
        Assert.DoesNotContain("data-ai-remarks", await NoteFlow.HtmlAsync(owner, "/company/notes"));
    }

    [Fact]
    public async Task Office_notes_are_not_checked_and_no_key_or_a_provider_problem_never_blocks_a_note()
    {
        f.Fake.Reset();
        var (owner, load, steps) = await CompanyAsync("Note Check Three", "owner@notecheck-three.test");
        var driver = await NoteFlow.AddDriverWithLoginAsync(f.App, owner, "Pieter", "Checkthree", "0829910003");

        // Office note: never sent to the AI.
        var officeNote = await NoteFlow.SendOkAsync(owner, true, new() { ["categoryId"] = load.ToString(), ["driverId"] = driver.ToString() },
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]), new NoteFlow.Photo(TestJpeg.Make(900, 1200)));
        Assert.All(await PhotosAsync(officeNote), p => Assert.Null(p.AiResult));

        var phone = await _s.LoginAsync("0829910003", "driver1");
        Dictionary<string, string> Fields() => new() { ["categoryId"] = load.ToString() };

        // No key (the plain app): Not checked at once; the note is complete.
        var a = await NoteFlow.SendOkAsync(phone, false, Fields(), new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]));
        var pa = Assert.Single(await PhotosAsync(a));
        Assert.Equal(NoteCheckResult.NotChecked, await CheckAsync(f.App.Services, pa.Id));
        pa = Assert.Single(await PhotosAsync(a));
        Assert.Equal("The AI was not available.", pa.AiReason);
        Assert.Null(pa.AiReadAt);
        Assert.Empty(f.Fake.Asked);
        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + a);
        Assert.Contains("Not checked", page);
        Assert.Contains("data-note-body=\"" + a + "\"", page); // the note itself shows as usual

        // A provider problem waits 2, 10 and 30 minutes, then Not checked.
        f.Fake.Answer = (_, _) => FakeVisionClient.Down();
        var b = await NoteFlow.SendOkAsync(phone, false, Fields(), new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]));
        var pb = Assert.Single(await PhotosAsync(b));
        Assert.Equal(NoteCheckResult.Waiting, await CheckAsync(f.Ai.Services, pb.Id));
        pb = Assert.Single(await PhotosAsync(b));
        Assert.Equal(1, pb.AiAttempts);
        Assert.InRange(pb.AiNextTryAt!.Value, DateTime.UtcNow.AddMinutes(1.5), DateTime.UtcNow.AddMinutes(2.5));
        using (var scope = f.Ai.Services.CreateScope())
            Assert.Null(await scope.ServiceProvider.GetRequiredService<NotePhotoReader>().ClaimAsync()); // not before its time
        await NoteFlow.InDbAsync(f.App, db => db.NoteAttachments.IgnoreQueryFilters().Where(x => x.Id == pb.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AiAttempts, 3).SetProperty(x => x.AiNextTryAt, (DateTime?)null)));
        Assert.Equal(NoteCheckResult.NotChecked, await CheckAsync(f.Ai.Services, pb.Id));
        Assert.Contains("did not answer", Assert.Single(await PhotosAsync(b)).AiReason);

        // A photo of a removed note is not checked (no call).
        f.Fake.Reset();
        f.Fake.Answer = (_, _) => FakeVisionClient.Ok(PlanAnswer);
        var c = await NoteFlow.SendOkAsync(phone, false, Fields(), new NoteFlow.Photo(TestJpeg.Make(1200, 900), steps[0]));
        await NoteFlow.InDbAsync(f.App, db => db.Notes.IgnoreQueryFilters().Where(n => n.Id == c)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.RemovedAt, DateTime.UtcNow)));
        Assert.Null(await CheckAsync(f.Ai.Services, Assert.Single(await PhotosAsync(c)).Id));
        Assert.Empty(f.Fake.Asked);
    }

    [Fact]
    public async Task Test_a_photo_answers_without_storing_anything_and_is_limited_per_day()
    {
        f.Fake.Reset();
        f.Fake.Answer = (_, prompt) => FakeVisionClient.Ok(IsPlan(prompt) ? PlanAnswer : FreeAnswer);
        var (_, load, steps) = await CompanyAsync("Note Check Four", "owner@notecheck-four.test");
        var owner = f.NewAiBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await owner.LoginAsync("owner@notecheck-four.test", "owner1")).StatusCode);
        var companyId = await NoteFlow.InDbAsync(f.App, db => db.Companies.Where(c => c.Name == "Note Check Four").Select(c => c.Id).SingleAsync());

        var setup = await NoteFlow.HtmlAsync(owner, "/company/notes/setup");
        Assert.Contains("data-test-step=\"" + steps[0] + "\"", setup);
        Assert.Contains("data-test-free=\"" + load + "\"", setup);
        Assert.Contains("/resources/page-note-setup", setup);

        async Task<string> TestAsync(Dictionary<string, string> fields, bool withPhoto = true)
        {
            var token = await NoteFlow.TokenAsync(owner, "/company/notes/setup");
            using var form = new MultipartFormDataContent();
            foreach (var (k, v) in fields)
                form.Add(new StringContent(v), k);
            if (withPhoto)
            {
                var p = new ByteArrayContent(TestJpeg.Make(1200, 900));
                p.Headers.ContentType = new("image/jpeg");
                form.Add(p, "photo", "test.jpg");
            }
            var request = new HttpRequestMessage(HttpMethod.Post, "/company/notes/setup?handler=Test") { Content = form };
            request.Headers.Add("RequestVerificationToken", token);
            var r = await owner.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            return await r.Content.ReadAsStringAsync();
        }

        // A step with the insight as typed (not saved yet).
        var answer = await TestAsync(new() { ["categoryId"] = load.ToString(), ["stepId"] = steps[0].ToString(), ["name"] = "Side", ["insight"] = "The tarp is tied down." });
        Assert.Contains("data-test-answer=\"confirmed\"", answer);
        Assert.Contains("The side curtain is closed.", answer);
        Assert.Contains("Tests left today: 29", answer);
        Assert.Contains("Side. It must show: The tarp is tied down.", Assert.Single(f.Fake.Asked).Prompt);

        // A free photo: the AI picks the step.
        answer = await TestAsync(new() { ["categoryId"] = load.ToString() });
        Assert.Contains("data-test-answer=\"notconfirmed\"", answer);
        Assert.Contains("Looks like: Trailer from the side", answer);

        // No insight typed: no call.
        answer = await TestAsync(new() { ["categoryId"] = load.ToString(), ["stepId"] = steps[2].ToString(), ["insight"] = " " });
        Assert.Contains("Write the AI insight first", answer);
        Assert.Equal(2, f.Fake.Asked.Count);

        // Nothing was stored: no notes, no photos; two tests in the company's Activity.
        Assert.Equal(0, await NoteFlow.InDbAsync(f.App, db => db.Notes.IgnoreQueryFilters().CountAsync(n => n.CompanyId == companyId)));
        Assert.Equal(2, await NoteFlow.InDbAsync(f.App, db => db.AuditLogs.IgnoreQueryFilters().CountAsync(a => a.CompanyId == companyId && a.Action == NoteCheckRules.TestAction)));
        Assert.DoesNotContain("R0.0", answer);

        // Once the day's tests are used up, no more calls.
        await NoteFlow.InDbAsync(f.App, async db =>
        {
            for (var i = 0; i < NoteCheckRules.TestsPerDay; i++)
                db.AuditLogs.Add(new AuditLog { CreatedAt = DateTime.UtcNow, CompanyId = companyId, Action = NoteCheckRules.TestAction });
            return await db.SaveChangesAsync();
        });
        answer = await TestAsync(new() { ["categoryId"] = load.ToString(), ["stepId"] = steps[0].ToString(), ["insight"] = "The tarp is tied down." });
        Assert.Contains("used up", answer);
        Assert.Equal(2, f.Fake.Asked.Count);
    }
}

/// <summary>Part 9b1: the rules of a note photo check (no database).</summary>
public class NoteCheckRuleTests
{
    private static NoteCategory Cat(int id, string name, bool on, params (int Id, string Name, string? Insight)[] steps) => new()
    {
        Id = id,
        Name = name,
        IsActive = on,
        SortOrder = id,
        Steps = steps.Select((s, i) => new NoteStep { Id = s.Id, CategoryId = id, Name = s.Name, Insight = s.Insight, SortOrder = i }).ToList(),
    };

    [Fact]
    public void Candidates_come_from_the_notes_plan_or_else_from_every_active_category()
    {
        var load = Cat(1, "Load", true, (11, "Side", "Closed."), (12, "Back", "Strapped."), (13, "Seat", null));
        var tyres = Cat(2, "Tyres", true, (21, "Front", "Tread visible."));
        var old = Cat(3, "Old", false, (31, "Gone", "Anything."));
        var general = Cat(4, "General", true);
        var all = new List<NoteCategory> { load, tyres, old, general };

        var fromPlan = NoteCheckRules.Candidates(load, all, new HashSet<int> { 11 });
        Assert.Equal(new[] { 12 }, fromPlan.Select(c => c.StepId).ToArray());
        Assert.Equal("Load › Back", fromPlan[0].Label);

        var fromAll = NoteCheckRules.Candidates(general, all, new HashSet<int>());
        Assert.Equal(new[] { 11, 12, 21 }, fromAll.Select(c => c.StepId).ToArray());
        Assert.Equal(fromAll.Select(c => c.StepId), NoteCheckRules.Candidates(null, all, new HashSet<int>()).Select(c => c.StepId));
        Assert.Empty(NoteCheckRules.Candidates(null, new List<NoteCategory> { general, old }, new HashSet<int>()));
    }

    [Fact]
    public void Answers_are_read_safely()
    {
        var c = new List<NoteCandidate> { new(11, 1, "Load", "Side", "Closed."), new(12, 1, "Load", "Back", "Strapped.") };
        var plan = c[0];

        var (r, reason, step) = NoteCheckRules.Read("{\"step\":\"s1\",\"match\":\"high\",\"result\":\"confirmed\",\"reason\":\"  All   closed. \"}", plan, new List<NoteCandidate>());
        Assert.Equal(NoteCheckResult.Confirmed, r);
        Assert.Equal("All closed.", reason);
        Assert.Same(plan, step);

        // A plan photo keeps its step whatever the AI says about steps.
        Assert.Same(plan, NoteCheckRules.Read("{\"step\":null,\"result\":\"not_confirmed\"}", plan, new List<NoteCandidate>()).Step);

        Assert.Equal(12, NoteCheckRules.Read("{\"step\":\"S2\",\"match\":\"medium\",\"result\":\"unsure\"}", null, c).Step!.StepId);
        Assert.Equal(NoteCheckResult.NoMatch, NoteCheckRules.Read("{\"step\":\"s2\",\"match\":\"low\",\"result\":\"confirmed\"}", null, c).Result);
        Assert.Equal(NoteCheckResult.NoMatch, NoteCheckRules.Read("{\"step\":null,\"result\":null}", null, c).Result);
        Assert.Equal(NoteCheckResult.NoMatch, NoteCheckRules.Read("{\"step\":\"s9\",\"result\":\"confirmed\"}", null, c).Result);
        Assert.Equal(NoteCheckResult.Unsure, NoteCheckRules.Read("{\"step\":\"s1\"}", null, c).Result);

        Assert.Equal(NoteCheckResult.NotConfirmed, NoteCheckRules.Result("Not confirmed"));
        Assert.Equal(NoteCheckResult.NotConfirmed, NoteCheckRules.Result("no"));
        Assert.Equal(NoteCheckResult.Confirmed, NoteCheckRules.Result("YES"));
        Assert.Equal(NoteCheckResult.Unsure, NoteCheckRules.Result("maybe"));
        Assert.True(NoteCheckRules.IsRemark(NoteCheckResult.Unsure));
        Assert.False(NoteCheckRules.IsRemark(NoteCheckResult.NotChecked));

        var free = NoteCheckRules.FreeText(c);
        Assert.Contains("- s1: Load › Side. It must show: Closed.", free);
        Assert.Contains("- s2: Load › Back. It must show: Strapped.", free);
        Assert.Contains("- s1: Side. It must show: Closed.", NoteCheckRules.PlanText(plan));
    }

    [Fact]
    public void A_provider_problem_waits_then_the_photo_is_not_checked_and_a_read_stores_the_cost()
    {
        var a = new NoteAttachment { AiResult = NoteCheckResult.Waiting, AiLockedUntil = DateTime.UtcNow.AddMinutes(5) };
        var now = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
        var down = new NoteCheckRead { Outcome = ReadOutcome.ProviderProblem, Message = "429" };
        foreach (var minutes in new[] { 2, 10, 30 })
        {
            NoteCheckRules.Apply(a, down, now);
            Assert.Equal(NoteCheckResult.Waiting, a.AiResult);
            Assert.Equal(now.AddMinutes(minutes), a.AiNextTryAt);
            Assert.Null(a.AiLockedUntil);
        }
        NoteCheckRules.Apply(a, down, now);
        Assert.Equal(NoteCheckResult.NotChecked, a.AiResult);
        Assert.Null(a.AiNextTryAt);

        var b = new NoteAttachment { AiResult = NoteCheckResult.Waiting };
        NoteCheckRules.Apply(b, new NoteCheckRead { Outcome = ReadOutcome.NoProvider }, now);
        Assert.Equal(NoteCheckResult.NotChecked, b.AiResult);
        Assert.Equal("The AI was not available.", b.AiReason);

        var c = new NoteAttachment { AiResult = NoteCheckResult.Waiting };
        NoteCheckRules.Apply(c, new NoteCheckRead
        {
            Outcome = ReadOutcome.Read,
            Called = true,
            Result = NoteCheckResult.Unsure,
            Reason = "Too dark.",
            Step = new NoteCandidate(12, 1, "Load", "Back", "Strapped."),
            Model = "deepseek-flash",
            Tokens = new AiTokens(800, 0, 30),
            Cost = new AiCost(3, false, 0.0002m, 18m, 0.0036m),
            Json = "{}",
            PromptVersion = 2,
        }, now);
        Assert.Equal(NoteCheckResult.Unsure, c.AiResult);
        Assert.Equal("Too dark.", c.AiReason);
        Assert.Equal("Load › Back", c.AiStepName);
        Assert.Equal(12, c.AiStepId);
        Assert.Equal(0.0036m, c.AiCostZar);
        Assert.Equal(now, c.AiReadAt);
        Assert.Equal(2, c.AiPromptVersion);
    }

    [Fact]
    public void The_note_check_prompt_is_a_platform_task()
    {
        Assert.Equal(PromptKind.Task, PromptRules.KindForKey(PromptRules.NoteCheckKey));
        var seed = PromptSeeds.All().Single(s => s.Key == PromptRules.NoteCheckKey);
        Assert.Contains("json", seed.Prompt);
        seed.Scope = PromptScope.SelectedCompanies;
        Assert.Contains(PromptRules.Check(seed.Kind, seed.Key, PromptService.InputFrom(seed), false), e => e.Field == "Scope");
    }
}
