using System.Globalization;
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
/// Part 7a without AI calls: Admins on Users and Activity (never Owners), the company's photo check list (company and
/// SysAdmin pages), categories on the built-in types and on the review page, and Category suggestions.
/// Driver cells 082880xxxx.
/// </summary>
public class Part7aTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private static async Task<string> HtmlAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync();
    }

    private Task<T> InDbAsync<T>(Func<AppDbContext, Task<T>> query) => Part5bFlow.InDbAsync(app, query);

    private Task<CaptureType> GlobalAsync(string key) =>
        InDbAsync(db => db.CaptureTypes.AsNoTracking().SingleAsync(t => t.Key == key && t.Scope == PromptScope.Global));

    private static Task<HttpResponseMessage> AddCheckAsync(Browser b, string page, string typeKey, string question, bool retake) =>
        Scenario.PostToAsync(b, page, page + "?handler=Add", new()
        {
            ["typeKey"] = typeKey,
            ["question"] = question,
            ["askRetake"] = retake ? "true" : "false",
        });

    [Fact]
    public async Task Admins_manage_users_and_see_activity_but_never_owners_or_settings()
    {
        var owner = await _s.CompanyWithOwnerAsync("Admin Users Co", "owner@admin-users.test");
        var admin = await _s.AddUserAndLoginAsync(owner, "Ayanda Admin", "ayanda@admin-users.test", "Admin");

        var home = await HtmlAsync(admin, "/company");
        Assert.Contains("href=\"/company/users\"", home);
        Assert.Contains("href=\"/company/activity\"", home);
        Assert.Contains("href=\"/company/photochecks\"", home);
        Assert.DoesNotContain("href=\"/company/settings\"", home);

        // An Admin adds another Admin.
        var r = await admin.PostFormAsync("/company/users/create", new()
        {
            ["Form.FullName"] = "Second Admin",
            ["Form.Email"] = "second@admin-users.test",
            ["Form.Cell"] = Cells.Next(),
            ["Form.Password"] = "user11",
            ["Form.Role"] = "Admin",
        });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);

        // But never an Owner, and the Owner's own account is not found.
        r = await admin.PostFormAsync("/company/users/create", new()
        {
            ["Form.FullName"] = "Sneaky Owner",
            ["Form.Email"] = "sneaky@admin-users.test",
            ["Form.Cell"] = Cells.Next(),
            ["Form.Password"] = "user11",
            ["Form.Role"] = "Owner",
        });
        Assert.Contains("Choose a role", await r.Content.ReadAsStringAsync());
        var ownerId = await InDbAsync(db => db.Users.Where(u => u.Email == "owner@admin-users.test").Select(u => u.Id).SingleAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/company/users/edit/{ownerId}")).StatusCode);
        Assert.Contains("UserCreated", await HtmlAsync(admin, "/company/activity"));
    }

    [Fact]
    public async Task The_company_and_SysAdmins_manage_the_photo_check_list_per_type()
    {
        var owner = await _s.CompanyWithOwnerAsync("Checks List Co", "owner@checks-list.test");
        var admin = await _s.AddUserAndLoginAsync(owner, "Alu Admin", "alu@checks-list.test", "Admin");
        var capturer = await _s.AddUserAndLoginAsync(owner, "Cara Capturer", "cara@checks-list.test", "Capturer");
        var other = await _s.CompanyWithOwnerAsync("Checks Other Co", "owner@checks-other.test");

        var page = await HtmlAsync(owner, "/company/photochecks");
        Assert.Contains("Fuel slip", page);
        Assert.Contains("Weighbridge ticket", page);
        Assert.Equal(HttpStatusCode.NotFound, (await capturer.GetAsync("/company/photochecks")).StatusCode);

        var r = await AddCheckAsync(admin, "/company/photochecks", "fuel", "  Is an open   diesel cap visible? ", true);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var check = await InDbAsync(db => db.PhotoChecks.IgnoreQueryFilters().SingleAsync(c => c.Question == "Is an open diesel cap visible?"));
        Assert.True(check.AskRetake);
        Assert.Equal("fuel", check.TypeKey);
        Assert.Contains("Is an open diesel cap visible?", await HtmlAsync(owner, "/company/photochecks"));
        Assert.DoesNotContain("Is an open diesel cap visible?", await HtmlAsync(other, "/company/photochecks"));

        // The same question twice, an empty one, and an unknown type are refused.
        Assert.Contains("already in the list", await (await AddCheckAsync(owner, "/company/photochecks", "fuel", "is an open diesel cap visible?", false)).Content.ReadAsStringAsync());
        Assert.Contains("Type the question", await (await AddCheckAsync(owner, "/company/photochecks", "fuel", " ", false)).Content.ReadAsStringAsync());
        Assert.Contains("Choose one of the company", await (await AddCheckAsync(owner, "/company/photochecks", "nope", "A question?", false)).Content.ReadAsStringAsync());

        // At most 5 that are on per type.
        for (var i = 2; i <= 5; i++)
            Assert.Equal(HttpStatusCode.Redirect, (await AddCheckAsync(owner, "/company/photochecks", "fuel", $"Question {i}?", false)).StatusCode);
        Assert.Contains("already has 5 checks", await (await AddCheckAsync(owner, "/company/photochecks", "fuel", "Question 6?", false)).Content.ReadAsStringAsync());

        // Switch one off, then remove it; another company's check is not found.
        var q5 = await InDbAsync(db => db.PhotoChecks.IgnoreQueryFilters().SingleAsync(c => c.Question == "Question 5?"));
        r = await Scenario.PostToAsync(owner, "/company/photochecks", "/company/photochecks?handler=Save", new()
        {
            ["checkId"] = q5.Id.ToString(CultureInfo.InvariantCulture),
            ["question"] = "Question five?",
        });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var saved = await InDbAsync(db => db.PhotoChecks.IgnoreQueryFilters().SingleAsync(c => c.Id == q5.Id));
        Assert.False(saved.IsActive);
        Assert.Equal("Question five?", saved.Question);
        Assert.Equal(HttpStatusCode.NotFound, (await Scenario.PostToAsync(other, "/company/photochecks", "/company/photochecks?handler=Remove",
            new() { ["checkId"] = q5.Id.ToString(CultureInfo.InvariantCulture) })).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/photochecks", "/company/photochecks?handler=Remove",
            new() { ["checkId"] = q5.Id.ToString(CultureInfo.InvariantCulture) })).StatusCode);
        Assert.False(await InDbAsync(db => db.PhotoChecks.IgnoreQueryFilters().AnyAsync(c => c.Id == q5.Id)));

        var activity = await HtmlAsync(owner, "/company/activity");
        Assert.Contains("PhotoCheckAdded", activity);
        Assert.Contains("PhotoCheckChanged", activity);
        Assert.Contains("PhotoCheckRemoved", activity);

        // A SysAdmin manages the same list; an Owner cannot open the SysAdmin page.
        var companyId = await ChecksFlow.CompanyIdAsync(app, "Checks List Co");
        var sysUrl = $"/sysadmin/companies/photochecks/{companyId}";
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(sysUrl)).StatusCode);
        var sys = await _s.AdminAsync();
        Assert.Contains($"href=\"{sysUrl}\"", await HtmlAsync(sys, $"/sysadmin/companies/edit/{companyId}"));
        Assert.Contains("Is an open diesel cap visible?", await HtmlAsync(sys, sysUrl));
        Assert.Equal(HttpStatusCode.Redirect, (await AddCheckAsync(sys, sysUrl, "odometer", "Is the whole dashboard visible?", false)).StatusCode);
        Assert.Contains("Is the whole dashboard visible?", await HtmlAsync(owner, "/company/photochecks"));
        Assert.Contains("PhotoCheckAdded", await HtmlAsync(owner, "/company/activity"));
    }

    [Fact]
    public async Task The_built_in_types_have_categories_and_fuel_bought_counts_as_fuel()
    {
        // (Another test in this class may have added a category from the suggestions, so only the start is compared.)
        var fuel = await GlobalAsync("fuel");
        Assert.Equal(PromptSeeds.FuelCategories, PromptRules.CategoriesFromJson(fuel.CategoriesJson).Take(4));
        Assert.Contains("till slip", fuel.Description);
        var receipt = await GlobalAsync("receipt");
        Assert.Equal(PromptSeeds.ReceiptCategories, PromptRules.CategoriesFromJson(receipt.CategoriesJson));
        Assert.DoesNotContain(PromptRules.FieldsFromJson(receipt.FieldsJson), f => f.Key == "category");
        Assert.Contains("fuel bought", receipt.Description);

        // Step 2 asks for a category from the list.
        var text = PromptSet.TypeText(fuel);
        Assert.Contains("- Diesel", text);
        Assert.Contains("\"category\":\"Diesel\"", text);
        Assert.Contains("new_category", text);

        // The edit page shows the categories box, and History the list.
        var sys = await _s.AdminAsync();
        // Razor encodes the line breaks (&#xA;), so the page is decoded first.
        Assert.Contains("data-tl-categories>Diesel\nPetrol\nAdBlue\nOil",
            System.Net.WebUtility.HtmlDecode(await HtmlAsync(sys, $"/sysadmin/prompts/edit/{fuel.Id}")));
        Assert.Contains("Diesel, Petrol, AdBlue, Oil", await HtmlAsync(sys, $"/sysadmin/prompts/history/{fuel.Id}"));
    }

    [Fact]
    public async Task Entries_from_before_7a_get_their_categories_once()
    {
        // As the live site was before 7a: the Global fuel entry without categories and with its old description.
        var fuel = await GlobalAsync("fuel");
        const string oldDescription = "A fuel or diesel slip from a filling station.";
        await InDbAsync(async db =>
        {
            await db.CaptureTypes.Where(t => t.Id == fuel.Id).ExecuteUpdateAsync(s => s
                .SetProperty(t => t.CategoriesJson, "[]")
                .SetProperty(t => t.Description, oldDescription));
            return await db.PlatformSettings.Where(x => x.Key == PromptSeeds.Part7aKey).ExecuteDeleteAsync();
        });

        Assert.Equal(1, await InDbAsync(db => PromptSeeds.UpgradePart7aAsync(db)));
        var after = await GlobalAsync("fuel");
        Assert.Equal(fuel.CurrentVersion + 1, after.CurrentVersion);
        Assert.Equal(PromptSeeds.FuelCategories, PromptRules.CategoriesFromJson(after.CategoriesJson));
        Assert.Equal(oldDescription + PromptSeeds.FuelTillNote, after.Description);
        Assert.True(await InDbAsync(db => db.CaptureTypeVersions.AnyAsync(v => v.CaptureTypeId == fuel.Id && v.Version == after.CurrentVersion
            && v.CategoriesJson.Contains("AdBlue"))));
        Assert.Equal(0, await InDbAsync(db => PromptSeeds.UpgradePart7aAsync(db))); // once only
    }

    [Fact]
    public async Task The_office_and_the_driver_choose_the_category_with_history()
    {
        var owner = await _s.CompanyWithOwnerAsync("Category Pick Co", "owner@category-pick.test");
        var driverId = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Pieter", "Categoryone", "0828800001");
        var id = await Part5bFlow.OfficeUploadAsync(owner, driverId);
        await ChecksFlow.MakeFuelAsync(app, id, new() { ["litres"] = "100" }, ChecksFlow.TodaySa, null, null);

        var review = await HtmlAsync(owner, $"/company/captures/{id}");
        Assert.Contains("Fuel slip · Diesel", System.Net.WebUtility.HtmlDecode(review));
        Assert.Contains("name=\"category\"", review);

        var r = await Scenario.PostToAsync(owner, $"/company/captures/{id}", $"/company/captures/{id}?handler=Save", new() { ["category"] = "petrol" });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("Petrol", (await AiFlow.LoadAsync(app.Services, id)).Category);
        var edit = await InDbAsync(db => db.CaptureEdits.IgnoreQueryFilters().SingleAsync(e => e.CaptureId == id && e.FieldKey == CaptureReview.CategoryKey));
        Assert.Equal("Diesel", edit.OldValue);
        Assert.Equal("Petrol", edit.NewValue);

        // A name that is not on the list is refused; nothing changes.
        r = await Scenario.PostToAsync(owner, $"/company/captures/{id}", $"/company/captures/{id}?handler=Save", new() { ["category"] = "Gas" });
        Assert.Contains("Category: choose one from the list.", await r.Content.ReadAsStringAsync());
        Assert.Equal("Petrol", (await AiFlow.LoadAsync(app.Services, id)).Category);

        // The driver picks it on his slip page; the lists show it.
        var phone = await _s.LoginAsync("0828800001", "driver1");
        Assert.Contains("name=\"category\"", await HtmlAsync(phone, $"/driver/slips/{id}"));
        r = await Scenario.PostToAsync(phone, $"/driver/slips/{id}", $"/driver/slips/{id}?handler=Save", new() { ["category"] = "AdBlue" });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("AdBlue", (await AiFlow.LoadAsync(app.Services, id)).Category);
        Assert.Contains("Fuel slip · AdBlue", System.Net.WebUtility.HtmlDecode(await HtmlAsync(phone, "/driver/slips")));
        Assert.Contains("Fuel slip · AdBlue", System.Net.WebUtility.HtmlDecode(await HtmlAsync(owner, "/company/captures?show=all")));
    }

    [Fact]
    public async Task Category_suggestions_are_added_to_the_list_or_ignored_never_by_themselves()
    {
        var owner = await _s.CompanyWithOwnerAsync("Suggest Co", "owner@suggest.test");
        var gas = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600));
        var paraffin = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600));
        foreach (var (id, name) in new[] { (gas, "Gas"), (paraffin, "Paraffin") })
        {
            await ChecksFlow.MakeFuelAsync(app, id, new() { ["litres"] = "100" }, ChecksFlow.TodaySa, null, null);
            string? none = null;
            string? suggestion = name;
            await InDbAsync(db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Category, none).SetProperty(c => c.CategorySuggestion, suggestion)));
            await ChecksFlow.RunAsync(app, id);
        }
        var note = Assert.Single(await ChecksFlow.FlagsAsync(app, gas), f => f.Rule == CheckRules.CategoryRule);
        Assert.Equal(CheckLevel.Note, note.Level);
        Assert.Contains("the AI suggests \"Gas\"", note.Message);

        var sys = await _s.AdminAsync();
        Assert.Contains("href=\"/sysadmin/categories\"", await HtmlAsync(sys, "/sysadmin"));
        var page = await HtmlAsync(sys, "/sysadmin/categories");
        Assert.Contains("data-suggestion=\"fuel:Gas\"", page);
        Assert.Contains("data-suggestion=\"fuel:Paraffin\"", page);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/sysadmin/categories")).StatusCode);

        var fuel = await GlobalAsync("fuel");
        var r = await Scenario.PostToAsync(sys, "/sysadmin/categories", "/sysadmin/categories?handler=Add",
            new() { ["typeId"] = fuel.Id.ToString(CultureInfo.InvariantCulture), ["name"] = "Gas" });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var after = await GlobalAsync("fuel");
        Assert.Contains("Gas", PromptRules.CategoriesFromJson(after.CategoriesJson));
        Assert.Equal(fuel.CurrentVersion + 1, after.CurrentVersion);
        var slip = await AiFlow.LoadAsync(app.Services, gas);
        Assert.Equal("Gas", slip.Category);
        Assert.Null(slip.CategorySuggestion);
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, gas), f => f.Rule == CheckRules.CategoryRule);

        r = await Scenario.PostToAsync(sys, "/sysadmin/categories", "/sysadmin/categories?handler=Ignore",
            new() { ["typeId"] = fuel.Id.ToString(CultureInfo.InvariantCulture), ["name"] = "paraffin" });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Null((await AiFlow.LoadAsync(app.Services, paraffin)).CategorySuggestion);
        Assert.DoesNotContain("Paraffin", PromptRules.CategoriesFromJson((await GlobalAsync("fuel")).CategoriesJson));
        var check = Assert.Single(await ChecksFlow.FlagsAsync(app, paraffin), f => f.Rule == CheckRules.CategoryRule);
        Assert.Equal(CheckLevel.Check, check.Level);
        Assert.Contains("data-no-suggestions", await HtmlAsync(sys, "/sysadmin/categories"));
    }
}

/// <summary>
/// Part 7a with the fake AI (no paid calls): photo checks asked in step 2, the check line, the driver asked once to
/// retake, the retake replacing the old slip, office uploads never asked, and a category outside the list.
/// Reads are run by calling the worker's job directly. Driver cells 082881xxxx.
/// </summary>
public class Part7aAiTests(FakeAiApp f) : IClassFixture<FakeAiApp>
{
    private readonly Scenario _s = new(f.App);

    private static readonly Regex Token = new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");

    private const string Question = "Is an open diesel cap visible?";

    private static string ReadAnswer(string checkAnswer, string category = "Diesel") =>
        "{\"fields\":{\"litres\":{\"value\":412.5,\"confidence\":\"high\"},\"slip_date\":{\"value\":\"2026-11-27\",\"confidence\":\"high\"}}," +
        "\"category\":\"" + category + "\",\"new_category\":null," +
        "\"checks\":{\"check_1\":{\"answer\":\"" + checkAnswer + "\",\"reason\":\"only the slip in the photo\"}}}";

    private void AnswerWith(string read) =>
        f.Fake.Answer = (_, prompt) => FakeVisionClient.IsDetect(prompt) ? FakeVisionClient.Ok(FakeVisionClient.FuelDetect) : FakeVisionClient.Ok(read);

    private static async Task<string> HtmlAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync();
    }

    private Task<Capture> LoadAsync(int id) => AiFlow.LoadAsync(f.App.Services, id);

    private async Task<ReadOutcome?> ProcessAsync(int id)
    {
        using var scope = f.Ai.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CaptureReader>().ProcessAsync(id);
    }

    private static async Task AddCheckAsync(Browser owner, bool retake)
    {
        var r = await Scenario.PostToAsync(owner, "/company/photochecks", "/company/photochecks?handler=Add", new()
        {
            ["typeKey"] = "fuel",
            ["question"] = Question,
            ["askRetake"] = retake ? "true" : "false",
        });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
    }

    /// <summary>A photo from the driver's camera page, as page-capture-queue.js sends it; returns the capture id.</summary>
    private static async Task<int> DriverUploadAsync(Browser phone, int? retakeOf = null)
    {
        var page = await HtmlAsync(phone, "/driver/capture");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Guid.NewGuid().ToString()), "clientKey");
        var photo = new ByteArrayContent(TestJpeg.Make(1200, 1600));
        photo.Headers.ContentType = new("image/jpeg");
        form.Add(photo, "photo", "photo.jpg");
        form.Add(new StringContent("camera"), "source");
        if (retakeOf is int r)
            form.Add(new StringContent(r.ToString(CultureInfo.InvariantCulture)), "retakeOf");
        var request = new HttpRequestMessage(HttpMethod.Post, "/driver/capture?handler=Upload") { Content = form };
        request.Headers.Add("RequestVerificationToken", Token.Match(page).Groups[1].Value);
        var answer = await phone.Client.SendAsync(request);
        var body = await answer.Content.ReadAsStringAsync();
        Assert.True(answer.StatusCode == HttpStatusCode.OK, body);
        return int.Parse(Regex.Match(body, "\"id\"\\s*:\\s*(\\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_failed_photo_check_asks_the_driver_once_and_the_retake_replaces_the_slip()
    {
        f.Fake.Reset();
        var owner = await _s.CompanyWithOwnerAsync("Retake Co", "owner@retake.test");
        await AddCheckAsync(owner, retake: true);
        await Part5bFlow.AddDriverWithLoginAsync(f.App, owner, "Thabo", "Retakeone", "0828810001");
        var phone = await _s.LoginAsync("0828810001", "driver1");
        AnswerWith(ReadAnswer("No."));

        var first = await DriverUploadAsync(phone);
        Assert.Equal(ReadOutcome.Read, await ProcessAsync(first));

        // Step 2 asked the check and the categories in the same call.
        var asked = f.Fake.Asked.Last().Prompt;
        Assert.Contains("- check_1: " + Question, asked);
        Assert.Contains("- Diesel", asked);
        Assert.Equal(2, f.Fake.Asked.Count); // detect + read: no extra call

        var slip = await LoadAsync(first);
        Assert.Equal("Diesel", slip.Category);
        var answer = Assert.Single(PhotoCheckRules.FromJson(slip.PhotoChecksJson));
        Assert.Equal(Question, answer.Question);
        Assert.Equal(PhotoCheckRules.No, answer.Answer);
        Assert.Equal("only the slip in the photo", answer.Reason);
        var line = Assert.Single(await ChecksFlow.FlagsAsync(f.App, first), x => x.Rule == CheckRules.PhotoCheckRule);
        Assert.Equal(CheckLevel.Check, line.Level);
        Assert.Contains(Question, line.Message);

        // The driver is asked to photograph it again (My slips and the slip page).
        Assert.Contains("data-retake", await HtmlAsync(phone, "/driver/slips"));
        var page = System.Net.WebUtility.HtmlDecode(await HtmlAsync(phone, $"/driver/slips/{first}"));
        Assert.Contains("data-retake-ask", page);
        Assert.Contains("Please photograph it again: " + Question, page);
        Assert.Contains($"href=\"/driver/capture?retake={first}\"", page);

        // The retake is a new slip; the old one is removed and points at it.
        var second = await DriverUploadAsync(phone, first);
        var old = await LoadAsync(first);
        Assert.Equal(CaptureStatus.Removed, old.Status);
        Assert.Equal(second, old.ReplacedByCaptureId);
        Assert.Equal(first, (await LoadAsync(second)).RetakeOfCaptureId);
        Assert.Contains("data-replaced-by", await HtmlAsync(phone, $"/driver/slips/{first}"));

        // It fails again: only the line, the driver is not asked again (the button stays).
        Assert.Equal(ReadOutcome.Read, await ProcessAsync(second));
        Assert.Contains(await ChecksFlow.FlagsAsync(f.App, second), x => x.Rule == CheckRules.PhotoCheckRule);
        var again = await HtmlAsync(phone, $"/driver/slips/{second}");
        Assert.DoesNotContain("data-retake-ask", again);
        Assert.Contains("data-retake-button", again);
        Assert.Contains("data-retake-of", await HtmlAsync(owner, $"/company/captures/{second}"));
        Assert.Contains("data-replaced-by", await HtmlAsync(owner, "/company/captures?show=removed"));
    }

    [Fact]
    public async Task Office_uploads_never_ask_for_a_retake_and_a_yes_gives_no_line()
    {
        f.Fake.Reset();
        var owner = await _s.CompanyWithOwnerAsync("Office Check Co", "owner@office-check.test");
        await AddCheckAsync(owner, retake: true);
        var driverId = await Part5bFlow.AddDriverWithLoginAsync(f.App, owner, "Lerato", "Officecheck", "0828810002");
        var phone = await _s.LoginAsync("0828810002", "driver1");

        AnswerWith(ReadAnswer("unsure"));
        var office = await Part5bFlow.OfficeUploadAsync(owner, driverId);
        await ProcessAsync(office);
        Assert.Contains(await ChecksFlow.FlagsAsync(f.App, office), x => x.Rule == CheckRules.PhotoCheckRule);
        Assert.DoesNotContain("data-retake-ask", await HtmlAsync(phone, $"/driver/slips/{office}"));

        AnswerWith(ReadAnswer("yes"));
        var good = await DriverUploadAsync(phone);
        await ProcessAsync(good);
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(f.App, good), x => x.Rule == CheckRules.PhotoCheckRule);
        Assert.DoesNotContain("data-retake-ask", await HtmlAsync(phone, $"/driver/slips/{good}"));

        // A company without checks is not asked about them.
        f.Fake.Reset();
        AnswerWith(ReadAnswer("no"));
        var other = await _s.CompanyWithOwnerAsync("No Checks Co", "owner@no-checks.test");
        var plain = await Part5bFlow.OfficeUploadAsync(other, null);
        await ProcessAsync(plain);
        Assert.DoesNotContain("check_1", f.Fake.Asked.Last().Prompt);
        Assert.Null((await LoadAsync(plain)).PhotoChecksJson);
    }

    [Fact]
    public async Task A_category_outside_the_list_becomes_a_suggestion()
    {
        f.Fake.Reset();
        var owner = await _s.CompanyWithOwnerAsync("Gas Co", "owner@gas.test");
        AnswerWith("{\"fields\":{\"litres\":{\"value\":40,\"confidence\":\"high\"}},\"category\":null,\"new_category\":\"LPG gas\"}");
        var id = await Part5bFlow.OfficeUploadAsync(owner, null);
        await ProcessAsync(id);
        var slip = await LoadAsync(id);
        Assert.Null(slip.Category);
        Assert.Equal("LPG gas", slip.CategorySuggestion);
        Assert.Contains(await ChecksFlow.FlagsAsync(f.App, id), x => x.Rule == CheckRules.CategoryRule && x.Level == CheckLevel.Note);

        // The AI's own spelling of a listed name counts as that name.
        AnswerWith("{\"fields\":{\"litres\":{\"value\":40,\"confidence\":\"high\"}},\"category\":\"diesel \"}");
        var listed = await Part5bFlow.OfficeUploadAsync(owner, null);
        await ProcessAsync(listed);
        Assert.Equal("Diesel", (await LoadAsync(listed)).Category);
    }
}

/// <summary>Part 7a rules without the database.</summary>
public class Part7aRuleTests
{
    [Fact]
    public void Categories_are_tidied_matched_and_checked()
    {
        Assert.Equal(new[] { "Repairs and parts", "Tolls" }, PromptRules.CategoriesFromLines("  Repairs   and parts \n\nTolls\r\n"));
        Assert.Equal("AdBlue", PromptRules.MatchCategory(PromptSeeds.FuelCategories, " adblue "));
        Assert.Null(PromptRules.MatchCategory(PromptSeeds.FuelCategories, "Gas"));

        var input = new PromptInput { Name = "T", Description = "D", Prompt = "P", Fields = [new() { Key = "a", Label = "A" }], Categories = ["Tolls", "tolls", " Meals "] };
        PromptRules.Tidy(input);
        Assert.Equal(new[] { "Tolls", "Meals" }, input.Categories);
        Assert.Empty(PromptRules.Check(PromptKind.Type, "t_1", input, false));

        input.Categories = [new string('x', 51)];
        Assert.Contains(PromptRules.Check(PromptKind.Type, "t_1", input, false), e => e.Field == "Categories");
        var system = new PromptInput { Name = "S", Prompt = "P", Categories = ["X"] };
        Assert.Contains(PromptRules.Check(PromptKind.System, PromptRules.SystemKey, system, true), e => e.Field == "Categories");
    }

    [Fact]
    public void A_block_carries_the_categories()
    {
        var e = new CaptureType { Kind = PromptKind.Type, Key = "loads", Name = "Loads", Description = "d", Prompt = "p", FieldsJson = "[]", CategoriesJson = "[\"Coal\",\"Maize\"]" };
        var block = PromptBlock.Read(PromptBlock.Write(e))!;
        Assert.Equal(new[] { "Coal", "Maize" }, block.Categories);
        var input = new PromptInput();
        Assert.Contains("2 categories", PromptBlock.Apply(block, input, PromptKind.Type));
        Assert.Equal(new[] { "Coal", "Maize" }, input.Categories);
    }

    [Fact]
    public void Step_2_answers_give_the_category_suggestion_and_check_answers()
    {
        var checks = new List<PhotoCheckAsk> { new(7, "Cap visible?", true), new(8, "Signed?", false) };
        var r = new SlipRead();
        SlipReader.ReadExtras(r, PromptSeeds.FuelCategories, checks,
            "{\"fields\":{},\"category\":\"Gas\",\"checks\":{\"check_1\":{\"answer\":\"No\",\"reason\":\"cap closed\"},\"check_2\":\"YES\"}}");
        Assert.Null(r.Category);
        Assert.Equal("Gas", r.CategorySuggestion); // an answer outside the list is the suggestion
        Assert.Equal(PhotoCheckRules.No, r.PhotoChecks[0].Answer);
        Assert.Equal("cap closed", r.PhotoChecks[0].Reason);
        Assert.Equal(PhotoCheckRules.Yes, r.PhotoChecks[1].Answer);

        r = new SlipRead();
        SlipReader.ReadExtras(r, PromptSeeds.FuelCategories, checks, "{\"fields\":{},\"category\":\"petrol\"}");
        Assert.Equal("Petrol", r.Category);
        Assert.All(r.PhotoChecks, a => Assert.Equal(PhotoCheckRules.Unsure, a.Answer)); // missing answers are unsure

        var text = PromptSet.FieldsText(new List<PromptField> { new() { Key = "litres", Label = "Litres", Type = "number" } }, new[] { "Diesel" }, checks);
        Assert.Contains("- check_1: Cap visible?", text);
        Assert.Contains("- check_2: Signed?", text);
        Assert.Contains("\"checks\":{\"check_1\":{\"answer\":\"yes\"", text);
    }

    [Fact]
    public void The_driver_is_asked_to_retake_only_once_and_never_for_office_uploads()
    {
        var answers = new List<PhotoCheckAnswer>
        {
            new() { Question = "Cap visible?", AskRetake = true, Answer = "no" },
            new() { Question = "Signed", AskRetake = false, Answer = "no" },
            new() { Question = "Stamped?", AskRetake = true, Answer = "yes" },
        };
        var ask = PhotoCheckRules.RetakeFor(answers, isRetake: false, office: false);
        Assert.Equal("Cap visible?", Assert.Single(ask).Question);
        Assert.Empty(PhotoCheckRules.RetakeFor(answers, isRetake: true, office: false));
        Assert.Empty(PhotoCheckRules.RetakeFor(answers, isRetake: false, office: true));
        Assert.Equal("Please photograph it again: Cap visible?", PhotoCheckRules.RetakeText(ask));
        Assert.Equal("Photo check \"Signed\": no.", PhotoCheckRules.Line(answers[1]));
        Assert.Equal(2, CheckRules.PhotoCheckFlags(answers).Count);
        Assert.Equal(PhotoCheckRules.Unsure, PhotoCheckRules.Answer("maybe"));
        Assert.Equal(PhotoCheckRules.Yes, PhotoCheckRules.Answer("Yes."));
    }

    [Fact]
    public void A_type_with_categories_needs_one_while_being_checked()
    {
        Assert.Null(CheckRules.CategoryFlag(false, null, null, true));
        Assert.Null(CheckRules.CategoryFlag(true, "Diesel", null, true));
        Assert.Null(CheckRules.CategoryFlag(true, null, null, false));
        Assert.Equal(CheckLevel.Check, CheckRules.CategoryFlag(true, null, null, true)!.Level);
        Assert.Equal(CheckLevel.Note, CheckRules.CategoryFlag(true, null, "Gas", true)!.Level);
    }
}
