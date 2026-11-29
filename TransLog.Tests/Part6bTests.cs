using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web.Ai;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using Capture = TransLog.Web.Data.Capture;

namespace TransLog.Tests;

/// <summary>
/// Part 6b: read again from the review page: as a type the office chooses (step 1 skipped), from the start, and after
/// turning the photo in the browser (the original photo is kept). Each read again replaces the AI's answers and adds
/// its cost to the slip's. The fake AI answers (no paid calls); reads are run by calling the worker's job directly.
/// </summary>
public class Part6bTests(FakeAiApp f) : IClassFixture<FakeAiApp>
{
    private readonly Scenario _s = new(f.App);

    private static readonly Regex Token = new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");

    private static async Task<string> HtmlAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync();
    }

    private Task<Capture> LoadAsync(int id) => AiFlow.LoadAsync(f.App.Services, id);

    private Task<int> FuelIdAsync() =>
        Part5bFlow.InDbAsync(f.App, db => db.CaptureTypes.Where(t => t.Key == "fuel" && t.Scope == PromptScope.Global).Select(t => t.Id).SingleAsync());

    /// <summary>Reads one waiting slip with the fake AI, as the background worker does.</summary>
    private async Task<ReadOutcome?> ProcessAsync(int id)
    {
        using var scope = f.Ai.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CaptureReader>().ProcessAsync(id);
    }

    /// <summary>Makes a slip look read earlier: being checked, with tokens and a cost, and a type (or none).</summary>
    private async Task MakeReadAsync(int id, int? typeId, string? note)
    {
        DateTime? readAt = DateTime.UtcNow.AddMinutes(-5);
        int? tokens = 1000, cached = 0, output = 100;
        decimal? usd = 0.001m;
        decimal? zar = 0.02m;
        const string detect = "{\"type\": \"other\", \"confidence\": \"high\"}";
        string? data = typeId is null ? null : "{\"litres\":\"1\"}";
        string? category = typeId is null ? null : "Diesel"; // Part 7a
        await Part5bFlow.InDbAsync(f.App, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Status, CaptureStatus.NeedsReview)
            .SetProperty(c => c.CaptureTypeId, typeId)
            .SetProperty(c => c.ErrorMessage, note)
            .SetProperty(c => c.DetectRawJson, detect)
            .SetProperty(c => c.DataJson, data)
            .SetProperty(c => c.Category, category)
            .SetProperty(c => c.AiInputTokens, tokens)
            .SetProperty(c => c.AiCachedTokens, cached)
            .SetProperty(c => c.AiOutputTokens, output)
            .SetProperty(c => c.AiCostUsd, usd)
            .SetProperty(c => c.AiCostZar, zar)
            .SetProperty(c => c.AiReadAt, readAt)));
    }

    [Fact]
    public async Task Choosing_the_type_reads_again_without_step_1_and_adds_the_cost()
    {
        f.Fake.Reset();
        var owner = await _s.CompanyWithOwnerAsync("Choose Type Co", "owner@choose-type.test");
        var id = await Part5bFlow.OfficeUploadAsync(owner, null);
        await MakeReadAsync(id, null, "Type not sure (answered \"other\", high confidence).");
        var fuel = await FuelIdAsync();
        var url = $"/company/captures/{id}";

        var page = await HtmlAsync(owner, url);
        Assert.Contains("Choose the type and read it", page);
        Assert.Contains("Read as this type", page);
        Assert.Contains($"<option value=\"{fuel}\">Fuel slip</option>", page);

        // No type chosen: refused.
        var none = await Scenario.PostToAsync(owner, url, url + "?handler=Type", new());
        Assert.Contains("Choose the type of this slip", await none.Content.ReadAsStringAsync());
        Assert.Equal(CaptureStatus.NeedsReview, (await LoadAsync(id)).Status);

        var r = await Scenario.PostToAsync(owner, url, url + "?handler=Type", new() { ["typeId"] = fuel.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var c = await LoadAsync(id);
        Assert.Equal(CaptureStatus.Processing, c.Status);
        Assert.Equal(fuel, c.CaptureTypeId);
        Assert.NotNull(c.TypeChosenByUserId);
        Assert.Null(c.ErrorMessage);
        var edit = await Part5bFlow.InDbAsync(f.App, db => db.CaptureEdits.IgnoreQueryFilters().SingleAsync(e => e.CaptureId == id));
        Assert.Equal((CaptureReview.ReadKey, "Type not sure", "Read again as Fuel slip"), (edit.FieldKey, edit.OldValue, edit.NewValue));
        Assert.Contains("Being read by the AI", await HtmlAsync(owner, url));

        // The worker reads it as fuel without step 1; the cost of both reads is kept.
        f.Fake.FuelSlip();
        Assert.Equal(ReadOutcome.Read, await ProcessAsync(id));
        Assert.Single(f.Fake.Asked);
        Assert.DoesNotContain(f.Fake.Asked, a => FakeVisionClient.IsDetect(a.Prompt));
        c = await LoadAsync(id);
        Assert.Equal(CaptureStatus.NeedsReview, c.Status);
        Assert.Equal(SlipReader.ChosenConfidence, c.TypeConfidence);
        Assert.Equal(412.5m, c.Quantity);
        Assert.Null(c.DetectRawJson);
        Assert.Equal(1000 + 1400, c.AiInputTokens);
        Assert.Equal(100 + 220, c.AiOutputTokens);
        Assert.True(c.AiCostZar > 0.02m, $"cost {c.AiCostZar}");

        var after = await HtmlAsync(owner, url);
        Assert.Contains("type: chosen", after);
        Assert.Contains("Read again: Type not sure", after);
        Assert.True(await Part5bFlow.InDbAsync(f.App, db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "CaptureReadAgain" && a.Details!.StartsWith("#" + id + ":"))));
    }

    [Fact]
    public async Task Turning_the_photo_only_saves_it_and_asks_to_read_again_when_the_read_was_weak()
    {
        f.Fake.Reset();
        var owner = await _s.CompanyWithOwnerAsync("Turn Co", "owner@turn.test");
        var id = await Part5bFlow.OfficeUploadAsync(owner, null);
        var fuel = await FuelIdAsync();
        await MakeReadAsync(id, fuel, "Could not be read: the answer was cut off.");
        var url = $"/company/captures/{id}";
        var original = await Part5bFlow.InDbAsync(f.App, db => db.CaptureImages.IgnoreQueryFilters().SingleAsync(i => i.CaptureId == id));

        var page = await HtmlAsync(owner, url);
        Assert.Contains("data-turn-form", page);
        Assert.Contains("Save turned photo", page);
        Assert.DoesNotContain("askReadAgain", page);
        var token = Token.Match(page).Groups[1].Value;

        async Task<HttpResponseMessage> TurnAsync(int turn)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(token), "__RequestVerificationToken");
            form.Add(new StringContent(turn.ToString()), "turn");
            var photo = new ByteArrayContent(TestJpeg.Make(1600, 1200));
            photo.Headers.ContentType = new("image/jpeg");
            form.Add(photo, "photo", "photo.jpg");
            var thumb = new ByteArrayContent(TestJpeg.Make(320, 240));
            thumb.Headers.ContentType = new("image/jpeg");
            form.Add(thumb, "thumb", "thumb.jpg");
            var request = new HttpRequestMessage(HttpMethod.Post, url + "?handler=Turn") { Content = form };
            request.Headers.Add("X-Requested-With", "fetch");
            return await owner.Client.SendAsync(request);
        }

        // Not a quarter turn: refused, nothing changes.
        var bad = await TurnAsync(45);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Turn the photo first", await bad.Content.ReadAsStringAsync());

        var ok = await TurnAsync(90);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("\"ok\":true", await ok.Content.ReadAsStringAsync());

        var images = await Part5bFlow.InDbAsync(f.App, db => db.CaptureImages.IgnoreQueryFilters().Where(i => i.CaptureId == id).OrderBy(i => i.SortOrder).ToListAsync());
        Assert.Equal(2, images.Count);
        var turned = images[0];
        Assert.NotEqual(original.Id, turned.Id);
        Assert.Equal(0, turned.SortOrder);
        Assert.Equal((original.Rotation + 90) % 360, turned.Rotation);
        Assert.Equal(RotatedBy.Reviewer, turned.RotatedBy);
        Assert.Equal((1600, 1200), (turned.Width, turned.Height));
        Assert.Equal(original.Source, turned.Source);
        Assert.Equal(original.Id, images[1].Id);
        Assert.Equal(CaptureReview.ReplacedSortOrder, images[1].SortOrder);
        Assert.True(File.Exists(Path.Combine(f.App.FilesRoot, original.FilePath))); // the original is kept
        Assert.True(File.Exists(Path.Combine(f.App.FilesRoot, turned.FilePath)));

        // Saved only: still being checked, nothing read; the page asks once because the read was weak.
        var c = await LoadAsync(id);
        Assert.Equal(CaptureStatus.NeedsReview, c.Status);
        Assert.Equal(fuel, c.CaptureTypeId);
        Assert.Empty(f.Fake.Asked);
        var asked = await HtmlAsync(owner, url);
        Assert.Contains("Photo turned and saved", asked);
        Assert.Contains("id=\"askReadAgain\"", asked);
        Assert.Contains("could not read it well", asked);
        Assert.Contains("?handler=Again", asked);
        Assert.Contains($"/files/capture/{turned.Id}", asked);
        Assert.DoesNotContain("askReadAgain", await HtmlAsync(owner, url)); // only once
        Assert.Contains($"/files/capture/{turned.Id}/thumb", await HtmlAsync(owner, "/company/captures"));
        var edit = await Part5bFlow.InDbAsync(f.App, db => db.CaptureEdits.IgnoreQueryFilters().SingleAsync(e => e.CaptureId == id));
        Assert.Equal((CaptureReview.PhotoKey, "Turned right"), (edit.FieldKey, edit.NewValue));

        // Read again: with its own type (no step 1).
        f.Fake.FuelSlip();
        var again = await Scenario.PostToAsync(owner, url, url + "?handler=Again", new());
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        c = await LoadAsync(id);
        Assert.Equal(CaptureStatus.Processing, c.Status);
        Assert.Equal(fuel, c.CaptureTypeId);
        Assert.Null(c.TypeChosenByUserId);
        Assert.Equal(ReadOutcome.Read, await ProcessAsync(id));
        Assert.DoesNotContain(f.Fake.Asked, a => FakeVisionClient.IsDetect(a.Prompt));
        Assert.Equal(412.5m, (await LoadAsync(id)).Quantity);

        // Read again from the start: step 1 runs again.
        f.Fake.Reset();
        f.Fake.FuelSlip();
        var start = await Scenario.PostToAsync(owner, url, url + "?handler=Read", new());
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        c = await LoadAsync(id);
        Assert.Equal(CaptureStatus.Processing, c.Status);
        Assert.Null(c.CaptureTypeId);
        Assert.Equal(ReadOutcome.Read, await ProcessAsync(id));
        Assert.Contains(f.Fake.Asked, a => FakeVisionClient.IsDetect(a.Prompt));
        Assert.Equal(fuel, (await LoadAsync(id)).CaptureTypeId);
    }

    [Fact]
    public void A_read_looks_weak_without_a_type_with_a_note_open_checks_or_low_values()
    {
        Assert.Empty(CaptureReview.WeakRead(new Capture { CaptureTypeId = 1 }, 0, 0));
        Assert.Equal(new[] { "the AI was not sure of the type" }, CaptureReview.WeakRead(new Capture(), 0, 0));
        Assert.Equal(new[] { "the AI could not read it well", "2 checks are open", "1 value was read with low confidence" },
            CaptureReview.WeakRead(new Capture { CaptureTypeId = 1, ErrorMessage = "Could not be read: x" }, 2, 1));
    }

    [Fact]
    public async Task Approved_slips_and_viewers_cannot_read_again()
    {
        var owner = await _s.CompanyWithOwnerAsync("No Again Co", "owner@no-again.test");
        var viewer = await _s.AddUserAndLoginAsync(owner, "Vuyo Viewer", "viewer@no-again.test", "Viewer");
        var id = await Part5bFlow.OfficeUploadAsync(owner, null);
        await MakeReadAsync(id, await FuelIdAsync(), null);
        var url = $"/company/captures/{id}";

        Assert.DoesNotContain("data-read-again", await HtmlAsync(viewer, url));
        Assert.DoesNotContain("data-turn-form", await HtmlAsync(viewer, url));

        await Part5bFlow.InDbAsync(f.App, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaptureStatus.Approved)));
        Assert.DoesNotContain("data-read-again", await HtmlAsync(owner, url));
        var r = await Scenario.PostToAsync(owner, "/company/capture", url + "?handler=Read", new());
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Already approved", await r.Content.ReadAsStringAsync());
        Assert.Equal(CaptureStatus.Approved, (await LoadAsync(id)).Status);
    }
}

/// <summary>Part 6b: costs of several reads add up.</summary>
public class ReadAgainRuleTests
{
    [Fact]
    public void Earlier_reads_are_added_to_the_new_one()
    {
        var c = new Capture { AiInputTokens = 1400, AiCachedTokens = 1024, AiOutputTokens = 220, AiCostUsd = 0.0005m, AiCostZar = 0.009m };
        CaptureReader.AddEarlier(c, new CaptureReader.Spent(1000, null, 100, 0.001m, 0.02m));
        Assert.Equal(2400, c.AiInputTokens);
        Assert.Equal(1024, c.AiCachedTokens);
        Assert.Equal(320, c.AiOutputTokens);
        Assert.Equal(0.0015m, c.AiCostUsd);
        Assert.Equal(0.029m, c.AiCostZar);

        Assert.Equal("Turned right", CaptureReview.TurnText(90));
        Assert.Equal("Turned left", CaptureReview.TurnText(270));
    }
}
