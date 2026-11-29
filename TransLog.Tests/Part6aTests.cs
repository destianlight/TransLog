using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Ai;
using TransLog.Web.Captures;
using TransLog.Web.Data;
using Capture = TransLog.Web.Data.Capture;

namespace TransLog.Tests;

/// <summary>
/// Part 6a: the office review page (values, confidence, checks explained, vehicle and driver, approve, reject, "and
/// next"), what the driver sees afterwards, Remove and Restore without a page load, and the logo link.
/// </summary>
public class Part6aTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private static readonly Regex Token = new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");

    private static async Task<string> HtmlAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync();
    }

    private Task<Capture> LoadAsync(int id) => AiFlow.LoadAsync(app.Services, id);

    private const string AiRaw =
        "{\"fields\":{\"registration\":{\"value\":\"LLT587NX\",\"confidence\":\"high\"},\"litres\":{\"value\":412.5,\"confidence\":\"low\"}," +
        "\"amount\":{\"value\":8250.75,\"confidence\":\"high\"},\"slip_date\":{\"value\":\"2026-11-27\",\"confidence\":\"high\"}}}";

    /// <summary>Makes an uploaded slip look read by the AI as a fuel slip (as the worker stores it), with the AI's answer.</summary>
    private async Task MakeReadAsync(int id)
    {
        var fuel = await Part5bFlow.InDbAsync(app, db => db.CaptureTypes.Where(t => t.Key == "fuel" && t.Scope == PromptScope.Global).Select(t => t.Id).SingleAsync());
        int? typeId = fuel;
        DateOnly? slipDate = new DateOnly(2026, 11, 27);
        decimal? litres = 412.5m;
        decimal? amount = 8250.75m;
        DateTime? readAt = DateTime.UtcNow;
        const string data = "{\"registration\":\"LLT587NX\",\"litres\":\"412.5\",\"amount\":\"8250.75\",\"slip_date\":\"2026-11-27\"}";
        await Part5bFlow.InDbAsync(app, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Status, CaptureStatus.NeedsReview)
            .SetProperty(c => c.CaptureTypeId, typeId)
            .SetProperty(c => c.TypeConfidence, "high")
            .SetProperty(c => c.EventDate, slipDate)
            .SetProperty(c => c.Quantity, litres)
            .SetProperty(c => c.Amount, amount)
            .SetProperty(c => c.DataJson, data)
            .SetProperty(c => c.AiRawJson, AiRaw)
            .SetProperty(c => c.Category, (string?)"Diesel") // Part 7a
            .SetProperty(c => c.AiReadAt, readAt)));
    }

    private static async Task<int> AddVehicleAsync(Browser owner, string registration)
    {
        var r = await owner.PostFormAsync("/company/vehicles/create", new() { ["Form.RegistrationNo"] = registration });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        return Scenario.IdFromRedirect(r);
    }

    [Fact]
    public async Task The_office_corrects_values_sets_the_vehicle_and_approves()
    {
        var owner = await _s.CompanyWithOwnerAsync("Review Co", "owner@review.test");
        var driverId = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Sipho", "Reviewone", "0826100001");
        var vehicleId = await AddVehicleAsync(owner, "LLT 587 NW");
        var id = await Part5bFlow.OfficeUploadAsync(owner, driverId);
        await MakeReadAsync(id);
        await ChecksFlow.RunAsync(app, id); // registration one letter off: "Did you mean LLT587NW?"
        var url = $"/company/captures/{id}";

        // The list opens the review page and shows the queue.
        var list = await HtmlAsync(owner, "/company/captures");
        Assert.Contains($"href=\"{url}\"", list);
        Assert.Contains("To check: 1", list);
        Assert.Contains("data-ajax=\"remove\"", list);
        var start = await owner.GetAsync("/company/captures?handler=Next");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal(url, start.Headers.Location?.OriginalString);
        Assert.Contains("Check slips (1)", await HtmlAsync(owner, "/company"));

        var page = await HtmlAsync(owner, url);
        Assert.Contains($"/files/capture/", page);
        Assert.Contains("name=\"v.litres\"", page);
        Assert.Contains("value=\"412.5\"", page);
        Assert.Contains("data-confidence=\"low\"", page);
        Assert.Contains("data-confidence=\"high\"", page);
        Assert.Contains("data-explain", page);
        Assert.Contains("names used on slips", page);
        Assert.Contains("checks are still open. Approve anyway?", page); // registration and odometer: Approve asks first
        Assert.Contains("Approve and next", page);
        Assert.Contains("Reject this slip", page);
        Assert.Contains("name=\"vehicleId\"", page);

        // Save: one value and the vehicle; the AI's answer stays as it was.
        var saved = await Scenario.PostToAsync(owner, url, url + "?handler=Save", new()
        {
            ["vehicleId"] = vehicleId.ToString(),
            ["driverId"] = driverId.ToString(),
            ["v.litres"] = "30,5",
            ["v.registration"] = "LLT587NW",
            ["v.amount"] = "8250.75",
            ["v.slip_date"] = "2026-11-27",
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var c = await LoadAsync(id);
        Assert.Equal(30.5m, c.Quantity);
        Assert.Equal(vehicleId, c.VehicleId);
        Assert.Equal(AiRaw, c.AiRawJson);
        Assert.Equal(CaptureStatus.NeedsReview, c.Status);
        var edits = (await Part5bFlow.InDbAsync(app, db => db.CaptureEdits.IgnoreQueryFilters().Where(e => e.CaptureId == id).ToListAsync()))
            .OrderBy(e => e.FieldKey, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { CaptureReview.VehicleKey, "litres", "registration" }, edits.Select(e => e.FieldKey).ToArray());
        Assert.All(edits, e => Assert.False(e.ByDriver));
        Assert.Equal((null, "LLT587NW"), (edits[0].OldValue, edits[0].NewValue));
        // The registration line went with the correction.
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, id), f => f.Rule == CheckRules.Registration);

        var after = await HtmlAsync(owner, url);
        Assert.Contains("changed by Owner of Review Co", after);
        Assert.Contains("AI read: 412.5", after);
        Assert.Contains("Changes (3)", after);

        // Approve: stays on the slip, which is now final.
        var approved = await Scenario.PostToAsync(owner, url, url + "?handler=Approve", new() { ["v.litres"] = "30.5" });
        Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        Assert.Equal(url, approved.Headers.Location?.OriginalString);
        c = await LoadAsync(id);
        Assert.Equal(CaptureStatus.Approved, c.Status);
        Assert.NotNull(c.ReviewedAt);
        Assert.NotNull(c.ReviewedByUserId);
        Assert.Null(c.RejectReason);
        var done = await HtmlAsync(owner, url);
        Assert.Contains("Approved by Owner of Review Co", done);
        Assert.DoesNotContain("name=\"v.litres\"", done);
        Assert.DoesNotContain("To check:", await HtmlAsync(owner, "/company/captures"));

        // A second approve (another tab) is refused with who did it.
        var again = await Scenario.PostToAsync(owner, "/company/capture", url + "?handler=Approve", new());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("Already approved by Owner of Review Co", await again.Content.ReadAsStringAsync());

        // The driver sees it on his phone.
        var phone = await _s.LoginAsync("0826100001", "driver1");
        Assert.Contains("Approved by the office", await HtmlAsync(phone, $"/driver/slips/{id}"));
        Assert.True(await Part5bFlow.InDbAsync(app, db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "CaptureApproved" && a.Details == "#" + id)));
    }

    [Fact]
    public async Task Reject_and_next_moves_on_and_the_driver_sees_why()
    {
        var owner = await _s.CompanyWithOwnerAsync("Reject Co", "owner@reject.test");
        var driverId = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Thandi", "Rejectone", "0826100002");
        var first = await Part5bFlow.OfficeUploadAsync(owner, driverId);
        var second = await Part5bFlow.OfficeUploadAsync(owner, driverId);
        await MakeReadAsync(first);
        await MakeReadAsync(second);
        var url = $"/company/captures/{first}";

        var page = await HtmlAsync(owner, url);
        Assert.Contains("1 more to check", page);
        Assert.Contains($"href=\"/company/captures/{second}\" data-skip", page);

        // No reason: refused, nothing changes.
        var none = await Scenario.PostToAsync(owner, url, url + "?handler=Reject", new());
        Assert.Equal(HttpStatusCode.OK, none.StatusCode);
        Assert.Contains("Choose why", await none.Content.ReadAsStringAsync());
        var other = await Scenario.PostToAsync(owner, url, url + "?handler=Reject", new() { ["reason"] = ((int)RejectReason.Other).ToString() });
        Assert.Contains("Say why", await other.Content.ReadAsStringAsync());
        Assert.Equal(CaptureStatus.NeedsReview, (await LoadAsync(first)).Status);

        // Reject and next: on to the second slip.
        var r = await Scenario.PostToAsync(owner, url, url + "?handler=Reject&next=true", new()
        {
            ["reason"] = ((int)RejectReason.Retake).ToString(),
            ["note"] = "Too dark",
        });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal($"/company/captures/{second}", r.Headers.Location?.OriginalString);
        var c = await LoadAsync(first);
        Assert.Equal(CaptureStatus.Rejected, c.Status);
        Assert.Equal(RejectReason.Retake, c.RejectReason);
        Assert.Equal("Too dark", c.ReviewNote);
        Assert.Contains("Rejected: Cannot be read", await HtmlAsync(owner, "/company/captures?show=all"));

        // Approve and next on the last one: back to the list, all checked.
        var last = await Scenario.PostToAsync(owner, $"/company/captures/{second}", $"/company/captures/{second}?handler=Approve&next=true", new());
        Assert.Equal(HttpStatusCode.Redirect, last.StatusCode);
        Assert.Equal("/company/captures", last.Headers.Location?.OriginalString);
        Assert.Equal(CaptureStatus.Approved, (await LoadAsync(second)).Status);

        // The driver: the reason, a button to photograph it again, the home page line and My slips.
        var phone = await _s.LoginAsync("0826100002", "driver1");
        var slip = await HtmlAsync(phone, $"/driver/slips/{first}");
        Assert.Contains("Rejected by the office", slip);
        Assert.Contains("Cannot be read: please photograph it again: Too dark", slip);
        Assert.Contains("Photograph it again", slip);
        Assert.Contains("1 slip was rejected by the office", await HtmlAsync(phone, "/driver"));
        Assert.Contains("data-rejected", await HtmlAsync(phone, "/driver/slips"));
        Assert.True(await Part5bFlow.InDbAsync(app, db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "CaptureRejected" && a.Details!.StartsWith("#" + first + ":"))));
    }

    [Fact]
    public async Task A_slip_without_a_type_cannot_be_approved_and_viewers_only_look()
    {
        var owner = await _s.CompanyWithOwnerAsync("Look Co", "owner@look.test");
        var viewer = await _s.AddUserAndLoginAsync(owner, "Vusi Viewer", "viewer@look.test", "Viewer");
        var id = await Part5bFlow.OfficeUploadAsync(owner, null);
        const string note = "Type not sure (answered \"other\", high confidence).";
        DateTime? readAt = DateTime.UtcNow;
        await Part5bFlow.InDbAsync(app, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Status, CaptureStatus.NeedsReview)
            .SetProperty(c => c.ErrorMessage, note)
            .SetProperty(c => c.AiReadAt, readAt)));
        var url = $"/company/captures/{id}";

        var page = await HtmlAsync(owner, url);
        Assert.Contains("no type yet", page);
        Assert.DoesNotContain("handler=Approve", page);
        Assert.Contains("Reject this slip", page);
        var refused = await Scenario.PostToAsync(owner, url, url + "?handler=Approve", new());
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("no type yet", await refused.Content.ReadAsStringAsync());
        Assert.Equal(CaptureStatus.NeedsReview, (await LoadAsync(id)).Status);

        // A Viewer sees the slip but no form; another company and a driver do not find it.
        var look = await HtmlAsync(viewer, url);
        Assert.DoesNotContain("reviewForm", look);
        Assert.DoesNotContain("Reject this slip", look);
        Assert.Contains("Owners, Admins and Capturers check slips", look);
        var stranger = await _s.CompanyWithOwnerAsync("Stranger Co", "owner@stranger-look.test");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(url)).StatusCode);
        await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Lerato", "Lookone", "0826100003");
        var phone = await _s.LoginAsync("0826100003", "driver1");
        Assert.Equal(HttpStatusCode.NotFound, (await phone.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Remove_and_restore_answer_without_a_page_load_when_sent_by_script()
    {
        var owner = await _s.CompanyWithOwnerAsync("Ajax Co", "owner@ajax.test");
        var id = await Part5bFlow.OfficeUploadAsync(owner, null);

        async Task<HttpResponseMessage> PostAsync(string handler)
        {
            var list = await HtmlAsync(owner, "/company/capture"); // any page with a token
            var request = new HttpRequestMessage(HttpMethod.Post, $"/company/captures?handler={handler}&id={id}")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Token.Match(list).Groups[1].Value }),
            };
            request.Headers.Add("X-Requested-With", "fetch");
            return await owner.Client.SendAsync(request);
        }

        var removed = await PostAsync("Remove");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Contains("\"ok\":true", await removed.Content.ReadAsStringAsync());
        Assert.Equal(CaptureStatus.Removed, (await LoadAsync(id)).Status);

        var restored = await PostAsync("Restore");
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Contains("\"ok\":true", await restored.Content.ReadAsStringAsync());
        Assert.NotEqual(CaptureStatus.Removed, (await LoadAsync(id)).Status);
    }

    [Fact]
    public async Task Changing_a_vehicle_checks_the_slips_being_checked_again()
    {
        var owner = await _s.CompanyWithOwnerAsync("Plate Co", "owner@plate.test");
        var id = await Part5bFlow.OfficeUploadAsync(owner, null);
        await MakeReadAsync(id); // the slip says LLT587NX
        await ChecksFlow.RunAsync(app, id);
        Assert.Contains(await ChecksFlow.FlagsAsync(app, id), f => f.Rule == CheckRules.Registration);

        // A vehicle with another plate: still no match.
        var vehicleId = await AddVehicleAsync(owner, "ABC 123 GP");
        Assert.Contains(await ChecksFlow.FlagsAsync(app, id), f => f.Rule == CheckRules.Registration);

        // Its registration changed to what the slip prints: the line goes at once.
        var r = await owner.PostFormAsync($"/company/vehicles/edit/{vehicleId}", new()
        {
            ["Form.RegistrationNo"] = "LLT 587 NX",
            ["Form.IsActive"] = "true",
        });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, id), f => f.Rule == CheckRules.Registration);
    }

    [Fact]
    public async Task Captured_slips_open_on_busy_filter_by_type_and_the_menu_has_a_slips_group()
    {
        var owner = await _s.CompanyWithOwnerAsync("Busy Co", "owner@busy.test");
        var viewer = await _s.AddUserAndLoginAsync(owner, "Bea Viewer", "viewer@busy.test", "Viewer");
        var waiting = await Part5bFlow.OfficeUploadAsync(owner, null);
        var fuel = await Part5bFlow.OfficeUploadAsync(owner, null);
        await MakeReadAsync(fuel);
        var done = await Part5bFlow.OfficeUploadAsync(owner, null);
        await MakeReadAsync(done);
        await Part5bFlow.InDbAsync(app, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == done)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaptureStatus.Approved)));
        var notSure = await Part5bFlow.OfficeUploadAsync(owner, null);
        DateTime? readAt = DateTime.UtcNow;
        await Part5bFlow.InDbAsync(app, db => db.Captures.IgnoreQueryFilters().Where(c => c.Id == notSure)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaptureStatus.NeedsReview).SetProperty(c => c.AiReadAt, readAt)));

        // Opens on Busy: the approved slip only under All.
        var list = await HtmlAsync(owner, "/company/captures");
        Assert.Contains("Captured slips", list);
        Assert.Contains("tl-slip-grid", list);
        Assert.Contains($"data-row=\"{waiting}\"", list);
        Assert.Contains($"data-row=\"{fuel}\"", list);
        Assert.DoesNotContain($"data-row=\"{done}\"", list);
        Assert.Contains("href=\"/company/captures?show=all\"", list);
        Assert.Contains($"data-row=\"{done}\"", await HtmlAsync(owner, "/company/captures?show=all"));

        // By type: fuel, or read without a type.
        Assert.Contains("<option value=\"fuel\">Fuel slip</option>", list);
        var fuelOnly = await HtmlAsync(owner, "/company/captures?show=all&type=fuel");
        Assert.Contains($"data-row=\"{fuel}\"", fuelOnly);
        Assert.Contains($"data-row=\"{done}\"", fuelOnly);
        Assert.DoesNotContain($"data-row=\"{waiting}\"", fuelOnly);
        Assert.DoesNotContain($"data-row=\"{notSure}\"", fuelOnly);
        var none = await HtmlAsync(owner, "/company/captures?type=none");
        Assert.Contains($"data-row=\"{notSure}\"", none);
        Assert.DoesNotContain($"data-row=\"{waiting}\"", none);
        Assert.DoesNotContain($"data-row=\"{fuel}\"", none);

        // The menu: Slips group with Capture slip, Captured slips and Check slips; Viewers only Captured slips.
        Assert.Contains("Capture slip</a>", list);
        Assert.Contains("Captured slips</a>", list);
        Assert.Contains("Check slips</a>", list);
        var asViewer = await HtmlAsync(viewer, "/company/captures");
        Assert.Contains("Captured slips</a>", asViewer);
        Assert.DoesNotContain("Capture slip</a>", asViewer);
        Assert.DoesNotContain("Check slips</a>", asViewer);

        // No costs on company pages.
        Assert.DoesNotContain("R0.0", await HtmlAsync(owner, $"/company/captures/{fuel}"));
    }

    [Fact]
    public async Task The_logo_goes_home_to_your_own_area()
    {
        var anonymous = app.NewBrowser();
        Assert.Contains("class=\"navbar-brand tl-brand\" href=\"/\"", await HtmlAsync(anonymous, "/"));

        var owner = await _s.CompanyWithOwnerAsync("Logo Co", "owner@logo.test");
        Assert.Contains("class=\"navbar-brand tl-brand\" href=\"/go\"", await HtmlAsync(owner, "/company/captures"));
        var go = await owner.GetAsync("/go");
        Assert.Equal(HttpStatusCode.Redirect, go.StatusCode);
        Assert.Equal("/company", go.Headers.Location?.OriginalString);
    }
}

/// <summary>Part 6a: reject reasons, explanations and the review rules without a database.</summary>
public class ReviewRuleTests
{
    [Fact]
    public void Reasons_read_well_for_the_driver()
    {
        Assert.Equal("Sent twice", CaptureReview.ReasonText(RejectReason.Duplicate, null));
        Assert.Equal("Not a slip: a photo of a wheel", CaptureReview.ReasonText(RejectReason.NotASlip, " a photo of a wheel "));
        Assert.Equal("Wrong company", CaptureReview.ReasonText(RejectReason.Other, "Wrong company"));
        Assert.Equal("No reason given", CaptureReview.ReasonText(null, null));
    }

    [Fact]
    public void Every_check_rule_has_an_explanation()
    {
        foreach (var rule in new[]
                 {
                     CheckRules.SamePhoto, CheckRules.SameSlip, CheckRules.SlipDate, CheckRules.OldSlip, CheckRules.Registration,
                     CheckRules.Required, CheckRules.Sum, CheckRules.Vat, CheckRules.Weight, CheckRules.OdometerRule, CheckRules.Tank, CheckRules.Price,
                 })
            Assert.NotEqual("", CaptureReview.Explain(rule));
    }

    [Fact]
    public void Only_slips_being_checked_with_a_type_can_be_approved()
    {
        Assert.True(CaptureReview.MayApprove(new Capture { Status = CaptureStatus.NeedsReview, CaptureTypeId = 1 }));
        Assert.False(CaptureReview.MayApprove(new Capture { Status = CaptureStatus.NeedsReview }));
        Assert.False(CaptureReview.MayApprove(new Capture { Status = CaptureStatus.Approved, CaptureTypeId = 1 }));
        Assert.False(CaptureReview.Reviewable(new Capture { Status = CaptureStatus.Processing }));
    }

    [Fact]
    public void The_ai_confidence_is_read_from_the_raw_answer()
    {
        var fields = new List<PromptField>
        {
            new() { Key = "litres", Label = "Litres", Type = "number" },
            new() { Key = "vendor", Label = "Vendor", Type = "text" },
        };
        var ai = TransLog.Web.Areas.CompanyArea.Pages.Captures.ReviewModel.AiValues(fields,
            "{\"fields\":{\"litres\":{\"value\":412.5,\"confidence\":\"Low\"},\"vendor\":{\"value\":null,\"confidence\":\"high\"}}}");
        Assert.Equal("low", ai["litres"].Confidence);
        Assert.Null(ai["vendor"].Confidence); // no confidence on an empty value
        Assert.Empty(TransLog.Web.Areas.CompanyArea.Pages.Captures.ReviewModel.AiValues(fields, "not json"));
    }
}
