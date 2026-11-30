using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TransLog.Web.Areas.SysAdmin.Pages;
using TransLog.Web.Data;
using TransLog.Web.Places;

namespace TransLog.Tests;

/// <summary>
/// Part 9g: addresses. A saved address within 50 m and under 6 months old is used; else TransLog Geo, then Nominatim,
/// then Geoapify; the answer is saved and copied onto the slip photo, note or location step, and shown with
/// "© OpenStreetMap contributors". No network calls: the services are fakes.
/// </summary>
public class Part9gTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    /// <summary>A pretend address service: answers what it is told and counts its calls.</summary>
    private sealed class FakeLookup(AddressSource source, Func<decimal, decimal, AddressAnswer> answer, bool isOn = true) : IAddressLookup
    {
        public int Calls { get; private set; }

        public AddressSource Source => source;

        public string Name => source.ToString();

        public bool IsOn => isOn;

        public Task<AddressAnswer> FindAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(answer(latitude, longitude));
        }
    }

    private static AddressAnswer Found(string text, bool approximate = false) => new(LookupStatus.Found, text, approximate);

    private static readonly AddressAnswer Failed = AddressAnswer.Fail("no answer within 3 s");

    private async Task<T> WithAsync<T>(IAddressLookup[] lookups, Func<AppDbContext, AddressResolver, AddressFiller, Task<T>> run)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var resolver = new AddressResolver(db, lookups, scope.ServiceProvider.GetRequiredService<IOptionsMonitor<AddressOptions>>(), new AddressSkipper());
        return await run(db, resolver, new AddressFiller(db, resolver));
    }

    /// <summary>About 30 m north of a point (1 degree of latitude is about 111 km).</summary>
    private const decimal ThirtyMetres = 0.00027m;

    [Fact]
    public async Task A_saved_address_within_50_m_is_used_and_further_away_Geo_is_asked()
    {
        var geo = new FakeLookup(AddressSource.Geo, (_, _) => Found("P277/1, near Vondwe, Thulamela, Limpopo"));
        var nominatim = new FakeLookup(AddressSource.Nominatim, (_, _) => Found("never asked"));
        var lookups = new IAddressLookup[] { geo, nominatim };

        var first = await WithAsync(lookups, (_, r, _) => r.ResolveAsync(-22.894700m, 30.530412m));
        Assert.Equal(LookupStatus.Found, first.Status);
        Assert.Equal(AddressSource.Geo, first.Source);
        Assert.False(first.FromSaved);
        Assert.Equal(1, geo.Calls);

        // 30 m away: the saved address, no call.
        var near = await WithAsync(lookups, (_, r, _) => r.ResolveAsync(-22.894700m + ThirtyMetres, 30.530412m));
        Assert.True(near.FromSaved);
        Assert.Equal("P277/1, near Vondwe, Thulamela, Limpopo", near.Address);
        Assert.Equal(1, geo.Calls);

        // About 90 m away: asked again.
        var far = await WithAsync(lookups, (_, r, _) => r.ResolveAsync(-22.894700m + 3 * ThirtyMetres, 30.530412m));
        Assert.False(far.FromSaved);
        Assert.Equal(2, geo.Calls);
        Assert.Equal(0, nominatim.Calls);

        var saved = await NoteFlow.InDbAsync(app, db => db.KnownPlaces.CountAsync(p => p.Address == "P277/1, near Vondwe, Thulamela, Limpopo"));
        Assert.Equal(2, saved);
    }

    [Fact]
    public async Task A_failed_service_is_skipped_for_the_next_5_lookups_then_asked_again()
    {
        var geo = new FakeLookup(AddressSource.Geo, (_, _) => Failed);
        var nominatim = new FakeLookup(AddressSource.Nominatim, (_, _) => Found("N1, Midrand, Gauteng"));
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var resolver = new AddressResolver(db, new IAddressLookup[] { geo, nominatim },
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<AddressOptions>>(), new AddressSkipper());

        // Points about 1 km apart, so a saved address is never reused.
        for (var i = 0; i < 6; i++)
        {
            var r = await resolver.ResolveAsync(-26.100000m - i * 0.01m, 28.100000m);
            Assert.Equal(LookupStatus.Found, r.Status);
            Assert.Equal(AddressSource.Nominatim, r.Source);
        }
        // Asked once, then skipped for 5 lookups.
        Assert.Equal(1, geo.Calls);
        Assert.Equal(6, nominatim.Calls);

        // The 7th lookup asks Geo again.
        await resolver.ResolveAsync(-26.200000m, 28.100000m);
        Assert.Equal(2, geo.Calls);
    }

    [Fact]
    public async Task A_skipped_service_means_no_address_from_the_next_one_is_not_final()
    {
        var geo = new FakeLookup(AddressSource.Geo, (_, _) => Failed);
        var nominatim = new FakeLookup(AddressSource.Nominatim, (_, _) => AddressAnswer.Nothing);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var resolver = new AddressResolver(db, new IAddressLookup[] { geo, nominatim },
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<AddressOptions>>(), new AddressSkipper());

        await resolver.ResolveAsync(-26.300000m, 28.200000m);
        var second = await resolver.ResolveAsync(-26.310000m, 28.200000m);
        Assert.Equal(1, geo.Calls);
        Assert.Equal(LookupStatus.Failed, second.Status);
        Assert.Contains("skipped (failed recently)", second.Trail);
    }

    [Fact]
    public async Task A_saved_address_older_than_6_months_is_not_used()
    {
        await NoteFlow.InDbAsync(app, async db =>
        {
            db.KnownPlaces.Add(new KnownPlace
            {
                Latitude = -23.904500m, Longitude = 29.468800m, Address = "Old road name, Polokwane, Limpopo",
                Source = AddressSource.Geo, FoundAt = DateTime.UtcNow.AddDays(-200),
            });
            return await db.SaveChangesAsync();
        });
        var geo = new FakeLookup(AddressSource.Geo, (_, _) => Found("Thabo Mbeki Street, Polokwane, Limpopo"));
        var r = await WithAsync(new IAddressLookup[] { geo }, (_, res, _) => res.ResolveAsync(-23.904500m, 29.468800m));
        Assert.Equal("Thabo Mbeki Street, Polokwane, Limpopo", r.Address);
        Assert.Equal(1, geo.Calls);
    }

    [Fact]
    public async Task When_Geo_fails_Nominatim_then_Geoapify_are_asked()
    {
        var geo = new FakeLookup(AddressSource.Geo, (_, _) => Failed);
        var nominatim = new FakeLookup(AddressSource.Nominatim, (_, _) => Found("N1, Midrand, Gauteng"));
        var geoapify = new FakeLookup(AddressSource.Geoapify, (_, _) => Found("never asked"));
        var one = await WithAsync(new IAddressLookup[] { geo, nominatim, geoapify }, (_, r, _) => r.ResolveAsync(-25.990000m, 28.120000m));
        Assert.Equal(AddressSource.Nominatim, one.Source);
        Assert.Equal("N1, Midrand, Gauteng", one.Address);
        Assert.Equal(0, geoapify.Calls);

        // Geo has nothing there (outside its data), Nominatim times out: Geoapify.
        var geo2 = new FakeLookup(AddressSource.Geo, (_, _) => AddressAnswer.Nothing);
        var nom2 = new FakeLookup(AddressSource.Nominatim, (_, _) => Failed);
        var gfy2 = new FakeLookup(AddressSource.Geoapify, (_, _) => Found("A1, Gaborone, Botswana"));
        var two = await WithAsync(new IAddressLookup[] { geo2, nom2, gfy2 }, (_, r, _) => r.ResolveAsync(-24.650000m, 25.910000m));
        Assert.Equal(AddressSource.Geoapify, two.Source);

        // Everyone fails: Failed (tried again later). Everyone answers "nothing here": NothingHere. Nothing set up: Off.
        var allFail = await WithAsync(new IAddressLookup[] { new FakeLookup(AddressSource.Geo, (_, _) => Failed), new FakeLookup(AddressSource.Nominatim, (_, _) => AddressAnswer.Nothing) },
            (_, r, _) => r.ResolveAsync(-34.500000m, 18.000000m));
        Assert.Equal(LookupStatus.Failed, allFail.Status);
        var sea = await WithAsync(new IAddressLookup[] { new FakeLookup(AddressSource.Geo, (_, _) => AddressAnswer.Nothing) },
            (_, r, _) => r.ResolveAsync(-34.600000m, 18.100000m));
        Assert.Equal(LookupStatus.NothingHere, sea.Status);
        var off = new FakeLookup(AddressSource.Geo, (_, _) => Found("x"), isOn: false);
        var none = await WithAsync(new IAddressLookup[] { off }, (_, r, _) => r.ResolveAsync(-34.700000m, 18.200000m));
        Assert.Equal(LookupStatus.Off, none.Status);
        Assert.Equal(0, off.Calls);
    }

    [Fact]
    public async Task Slips_and_notes_get_their_address_in_the_background_and_show_it()
    {
        var owner = await _s.CompanyWithOwnerAsync("Address Test One", "owner@address-one.test");
        var vehicle = await NoteFlow.AddVehicleAsync(owner, "AD 100 LP");
        var driver = await NoteFlow.AddDriverWithLoginAsync(app, owner, "Thabo", "Addressone", "0829710001");
        await NoteFlow.LinkAsync(owner, driver, vehicle);
        var phone = await _s.LoginAsync("0829710001", "driver1");

        var slip = await SlipWithLocationAsync(phone, "-22.951235", "30.484600");
        var noteId = await NoteFlow.SendOkAsync(phone, false, new()
        {
            ["createdAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
            ["text"] = "Tyre burst",
            ["vehicleId"] = vehicle.ToString(),
            ["lat"] = "-22.951300",
            ["lng"] = "30.484650",
            ["acc"] = "10",
            ["locAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
        });

        // Nothing yet: the slip page shows no address and no credit.
        var before = await NoteFlow.HtmlAsync(phone, "/driver/slips/" + slip);
        Assert.DoesNotContain("data-address", before);

        var geo = new FakeLookup(AddressSource.Geo, (_, _) => Found("R524, near Thohoyandou, Thulamela, Limpopo"));
        await WithAsync(new IAddressLookup[] { geo }, (_, _, f) => f.FillAsync(50));
        Assert.Equal(1, geo.Calls); // the note is 8 m from the slip: the saved address

        var image = await NoteFlow.InDbAsync(app, db => db.CaptureImages.IgnoreQueryFilters().SingleAsync(i => i.CaptureId == slip));
        Assert.Equal("R524, near Thohoyandou, Thulamela, Limpopo", image.Address);
        Assert.Equal(AddressSource.Geo, image.AddressSource);
        Assert.NotNull(image.AddressAt);
        var note = await NoteFlow.InDbAsync(app, db => db.Notes.IgnoreQueryFilters().SingleAsync(n => n.Id == noteId));
        Assert.Equal("R524, near Thohoyandou, Thulamela, Limpopo", note.Address);

        // Fix 1: the SysAdmin log says what happened: the slip went to Geo, the note reused the saved address.
        var log = await NoteFlow.InDbAsync(app, db => db.AddressLogs.AsNoTracking().Where(l => l.RowId == slip && l.Kind == AddressKind.SlipPhoto
            || l.RowId == noteId && l.Kind == AddressKind.Note).OrderBy(l => l.Id).ToListAsync());
        Assert.Equal(2, log.Count);
        Assert.Equal(AddressOutcome.Geo, log[0].Outcome);
        Assert.StartsWith("Geo: found", log[0].Trail);
        Assert.Equal("R524, near Thohoyandou, Thulamela, Limpopo", log[0].Address);
        Assert.Equal(AddressOutcome.SavedReused, log[1].Outcome);
        Assert.StartsWith("Saved address within 50 m", log[1].Trail);
        Assert.Equal(image.CompanyId, log[0].CompanyId);

        // Driver: slip page, My slips, note page, My notes.
        var slipPage = Decode(await NoteFlow.HtmlAsync(phone, "/driver/slips/" + slip));
        Assert.Contains("R524, near Thohoyandou, Thulamela, Limpopo", slipPage);
        Assert.Contains("© OpenStreetMap contributors", slipPage);
        Assert.Contains("R524, near Thohoyandou", Decode(await NoteFlow.HtmlAsync(phone, "/driver/slips")));
        var notePage = Decode(await NoteFlow.HtmlAsync(phone, "/driver/notes/" + noteId));
        Assert.Contains("R524, near Thohoyandou, Thulamela, Limpopo", notePage);
        Assert.Contains("data-osm", notePage);
        Assert.Contains("R524, near Thohoyandou", Decode(await NoteFlow.HtmlAsync(phone, "/driver/notes")));

        // Office: review page and the note page; every page has the credit in the footer.
        var review = Decode(await NoteFlow.HtmlAsync(owner, "/company/captures/" + slip));
        Assert.Contains("R524, near Thohoyandou, Thulamela, Limpopo", review);
        Assert.Contains("© OpenStreetMap contributors", review);
        var officeNote = Decode(await NoteFlow.HtmlAsync(owner, "/company/notes/" + noteId));
        Assert.Contains("R524, near Thohoyandou", officeNote);
        Assert.Contains("Addresses © OpenStreetMap contributors", officeNote);
    }

    [Fact]
    public async Task When_every_service_fails_the_row_waits_and_counts_a_try()
    {
        var owner = await _s.CompanyWithOwnerAsync("Address Test Two", "owner@address-two.test");
        var vehicle = await NoteFlow.AddVehicleAsync(owner, "AD 200 LP");
        var driver = await NoteFlow.AddDriverWithLoginAsync(app, owner, "Lerato", "Addresstwo", "0829710002");
        await NoteFlow.LinkAsync(owner, driver, vehicle);
        var phone = await _s.LoginAsync("0829710002", "driver1");
        var slip = await SlipWithLocationAsync(phone, "-28.000111", "26.000222");

        var down = new FakeLookup(AddressSource.Geo, (_, _) => Failed);
        await WithAsync(new IAddressLookup[] { down }, (_, _, f) => f.FillAsync(50));
        var image = await NoteFlow.InDbAsync(app, db => db.CaptureImages.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.CaptureId == slip));
        Assert.Null(image.Address);
        Assert.Equal(1, image.AddressTries);
        Assert.True(image.AddressAt > DateTime.UtcNow.AddMinutes(4)); // the first wait is 5 minutes
        var failedLog = await NoteFlow.InDbAsync(app, db => db.AddressLogs.AsNoTracking().SingleAsync(l => l.RowId == slip && l.Kind == AddressKind.SlipPhoto));
        Assert.Equal(AddressOutcome.Failed, failedLog.Outcome);
        Assert.Contains("Geo: failed (no answer within 3 s)", failedLog.Trail);
        Assert.Equal(1, failedLog.Attempt);

        // Not looked at again before its time.
        var callsBefore = down.Calls;
        await WithAsync(new IAddressLookup[] { down }, (_, _, f) => f.FillAsync(50));
        Assert.Equal(callsBefore, down.Calls);

        // SysAdmin "Try again" clears the wait; the next look fills it.
        await WithAsync(new IAddressLookup[] { down }, (_, _, f) => f.RetryAllAsync());
        var up = new FakeLookup(AddressSource.Geo, (_, _) => Found("N8, Bloemfontein, Free State"));
        await WithAsync(new IAddressLookup[] { up }, (_, _, f) => f.FillAsync(50));
        image = await NoteFlow.InDbAsync(app, db => db.CaptureImages.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.CaptureId == slip));
        Assert.Equal("N8, Bloemfontein, Free State", image.Address);
        var tries = await NoteFlow.InDbAsync(app, db => db.AddressLogs.AsNoTracking().Where(l => l.RowId == slip && l.Kind == AddressKind.SlipPhoto)
            .OrderBy(l => l.Id).Select(l => l.Outcome).ToListAsync());
        Assert.Equal(new[] { AddressOutcome.Failed, AddressOutcome.Geo }, tries.ToArray());
    }

    [Fact]
    public async Task A_new_slip_wakes_the_address_worker_and_the_log_page_shows_the_last_lookups()
    {
        // The queue completes its Signal when woken, and each wake gives a fresh Signal.
        var queue = new AddressQueue();
        var first = queue.Signal;
        Assert.False(first.IsCompleted);
        queue.Wake();
        Assert.True(first.IsCompleted);
        Assert.False(queue.Signal.IsCompleted);

        // Saving a slip wakes the real queue (the worker itself is off in tests).
        var owner = await _s.CompanyWithOwnerAsync("Address Test Four", "owner@address-four.test");
        var vehicle = await NoteFlow.AddVehicleAsync(owner, "AD 400 LP");
        var driver = await NoteFlow.AddDriverWithLoginAsync(app, owner, "Naledi", "Addressfour", "0829710004");
        await NoteFlow.LinkAsync(owner, driver, vehicle);
        var phone = await _s.LoginAsync("0829710004", "driver1");
        var real = app.Services.GetRequiredService<AddressQueue>();
        var waiting = real.Signal;
        await SlipWithLocationAsync(phone, "-26.200000", "28.040000");
        Assert.True(waiting.IsCompleted);

        // The log page: empty message for a company user (404), lines and counts for a SysAdmin.
        var geo = new FakeLookup(AddressSource.Geo, (_, _) => Found("M1, Johannesburg, Gauteng"));
        await WithAsync(new IAddressLookup[] { geo }, (_, _, f) => f.FillAsync(50));
        var admin = await _s.AdminAsync();
        var page = Decode(await NoteFlow.HtmlAsync(admin, "/sysadmin/addresslog"));
        Assert.Contains("data-log-line", page);
        Assert.Contains("M1, Johannesburg, Gauteng", page);
        Assert.Contains("Address Test Four", page);
        Assert.Contains("Geo: found", page);
        Assert.Contains("data-log-counts", page);
        Assert.Contains("data-address-log-link", Decode(await NoteFlow.HtmlAsync(admin, "/sysadmin/addresses")));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/sysadmin/addresslog")).StatusCode);
    }

    [Fact]
    public async Task The_SysAdmin_Addresses_page_shows_the_services_and_tries_a_point()
    {
        var admin = await _s.AdminAsync();
        var page = Decode(await NoteFlow.HtmlAsync(admin, "/sysadmin/addresses"));
        Assert.Contains("TransLog Geo", page);
        Assert.Contains("GEO_API_KEY", page);
        Assert.Contains("data-try-point", page);

        var bad = await Scenario.PostToAsync(admin, "/sysadmin/addresses", "/sysadmin/addresses?handler=Try", new() { ["Point"] = "somewhere" });
        Assert.Equal(HttpStatusCode.OK, bad.StatusCode);
        Assert.Contains("data-point-error", await bad.Content.ReadAsStringAsync());

        // In tests no service is set up: each says so, and nothing is called.
        var tried = await Scenario.PostToAsync(admin, "/sysadmin/addresses", "/sysadmin/addresses?handler=Try",
            new() { ["Point"] = "https://www.google.com/maps/@-22.8947,30.5304,15z" });
        Assert.Equal(HttpStatusCode.OK, tried.StatusCode);
        var html = Decode(await tried.Content.ReadAsStringAsync());
        Assert.Contains("data-tried=\"TransLog Geo\"", html);
        Assert.Contains("Not set up", html);
        Assert.Contains("-22.8947, 30.5304", html);

        // Drivers and companies cannot open it.
        var owner = await _s.CompanyWithOwnerAsync("Address Test Three", "owner@address-three.test");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/sysadmin/addresses")).StatusCode);
    }

    [Fact]
    public void Points_and_service_answers_are_read()
    {
        Assert.True(AddressesModel.TryParse("-22.894700, 30.530412", out var lat, out var lon));
        Assert.Equal(-22.894700m, lat);
        Assert.Equal(30.530412m, lon);
        Assert.True(AddressesModel.TryParse("https://maps.google.com/?q=-26.2041,28.0473", out lat, out _));
        Assert.Equal(-26.2041m, lat);
        Assert.False(AddressesModel.TryParse("-122.5, 30.1", out _, out _));

        using var nominatim = JsonDocument.Parse("""
            {"display_name":"R71, Tzaneen, Limpopo, South Africa","address":{"road":"R71","town":"Tzaneen","municipality":"Greater Tzaneen","state":"Limpopo","country":"South Africa","country_code":"za"}}
            """);
        var n = NominatimLookup.Read(nominatim.RootElement);
        Assert.Equal(LookupStatus.Found, n.Status);
        Assert.Equal("R71, Tzaneen, Limpopo", n.Address);
        using var none = JsonDocument.Parse("""{"error":"Unable to geocode"}""");
        Assert.Equal(LookupStatus.NothingHere, NominatimLookup.Read(none.RootElement).Status);

        using var geoapify = JsonDocument.Parse("""
            {"results":[{"street":"Main Street","housenumber":"12","suburb":"Beitbridge","state":"Matabeleland South","country":"Zimbabwe","country_code":"zw","formatted":"12 Main Street, Beitbridge"}]}
            """);
        Assert.Equal("12 Main Street, Beitbridge, Matabeleland South, Zimbabwe", GeoapifyLookup.Read(geoapify.RootElement).Address);
        using var empty = JsonDocument.Parse("""{"results":[]}""");
        Assert.Equal(LookupStatus.NothingHere, GeoapifyLookup.Read(empty.RootElement).Status);

        Assert.Equal("© OpenStreetMap contributors · Powered by Geoapify", AddressText.Credit(AddressSource.Geoapify));
        Assert.InRange(AddressResolver.Metres(-22.894700m, 30.530412m, -22.894700m + ThirtyMetres, 30.530412m), 29, 31);
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    /// <summary>A driver sends a slip photo with a location; returns the capture id.</summary>
    private static async Task<int> SlipWithLocationAsync(Browser phone, string lat, string lng)
    {
        var token = await NoteFlow.TokenAsync(phone, "/driver/capture");
        using var form = new MultipartFormDataContent();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        form.Add(new StringContent(Guid.NewGuid().ToString()), "clientKey");
        form.Add(new StringContent(now), "capturedAt");
        form.Add(new StringContent("camera"), "source");
        form.Add(new StringContent(lat), "lat");
        form.Add(new StringContent(lng), "lng");
        form.Add(new StringContent("8"), "acc");
        form.Add(new StringContent(now), "locAt");
        var p = new ByteArrayContent(TestJpeg.Make(800, 1200));
        p.Headers.ContentType = new("image/jpeg");
        form.Add(p, "photo", "photo.jpg");
        var request = new HttpRequestMessage(HttpMethod.Post, "/driver/capture?handler=Upload") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        var r = await phone.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
    }
}
