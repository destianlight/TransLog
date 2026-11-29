using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TransLog.Web;
using TransLog.Web.Data;
using TransLog.Web.Reporting;
using Capture = TransLog.Web.Data.Capture;

namespace TransLog.Tests;

/// <summary>Part 8a helpers: fuel slips written straight to the database as the worker and the review leave them.</summary>
public static class FuelFlow
{
    public static DateOnly Today => DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow));

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static async Task<string> HtmlAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"GET {url} returned {(int)r.StatusCode}");
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
    }

    public static Task<int> UserIdAsync(TestApp app, string email) =>
        Part5bFlow.InDbAsync(app, db => db.Users.IgnoreQueryFilters().Where(u => u.Email == email).Select(u => u.Id).SingleAsync());

    public static async Task<int> DriverUserIdAsync(TestApp app, int driverId) =>
        await Part5bFlow.InDbAsync(app, db => db.Drivers.IgnoreQueryFilters().Where(d => d.Id == driverId).Select(d => d.UserId).SingleAsync()) ?? 0;

    public static Task<int> AddVehicleAsync(TestApp app, int companyId, string plate) =>
        Part5bFlow.InDbAsync(app, async db =>
        {
            var v = new Vehicle { CompanyId = companyId, RegistrationNo = plate, CreatedAt = DateTime.UtcNow };
            db.Vehicles.Add(v);
            await db.SaveChangesAsync();
            return v.Id;
        });

    /// <summary>One read fuel slip of <paramref name="daysAgo"/> days ago (slip date), with the values as stored in the core columns.</summary>
    public static Task<int> AddFillAsync(TestApp app, int companyId, int vehicleId, int? driverId, int userId, int daysAgo,
        decimal? odometer, decimal? litres, decimal? amount, CaptureStatus status = CaptureStatus.Approved, string? category = "Diesel")
    {
        return Part5bFlow.InDbAsync(app, async db =>
        {
            var typeId = await db.CaptureTypes.Where(t => t.Key == "fuel" && t.Scope == PromptScope.Global).Select(t => t.Id).SingleAsync();
            var day = Today.AddDays(-daysAgo);
            // 08:00 UTC is 10:00 in South Africa: the same day.
            var photo = DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(8, 0)), DateTimeKind.Utc);
            var c = new Capture
            {
                CompanyId = companyId,
                ClientKey = Guid.NewGuid(),
                VehicleId = vehicleId,
                DriverId = driverId,
                CapturedByUserId = userId,
                CapturedAt = photo,
                ReceivedAt = photo,
                Status = status,
                CaptureTypeId = typeId,
                EventDate = day,
                Quantity = litres,
                Odometer = odometer,
                Amount = amount,
                Category = category,
                AiReadAt = photo,
            };
            db.Captures.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
    }
}

/// <summary>Part 8a: the fuel report for the office and My fuel for the driver.</summary>
public class Part8aTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    [Fact]
    public async Task Company_report_counts_slips_being_checked_and_approved_only_and_shows_the_figures()
    {
        const string company = "Fuel Report Co";
        const string other = "Fuel Other Co";
        var otherOwner = await _s.CompanyWithOwnerAsync(other, "owner@fuel-other8a.test");
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@fuel-report8a.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var otherId = await ChecksFlow.CompanyIdAsync(app, other);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@fuel-report8a.test");
        var otherUser = await FuelFlow.UserIdAsync(app, "owner@fuel-other8a.test");

        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "KKK111NW");
        var anna = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Anna", "Eighta", "0829000001");
        var ben = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Ben", "Eightb", "0829000002");

        // Counted: 100 000 start, then 500 km on 200 l (2.50) and 800 km on 400 l (2.00, still being checked).
        var f1 = await FuelFlow.AddFillAsync(app, companyId, truck, anna, ownerId, 20, 100000, 400, 8000);
        var f2 = await FuelFlow.AddFillAsync(app, companyId, truck, anna, ownerId, 15, 100500, 200, 4000);
        var f3 = await FuelFlow.AddFillAsync(app, companyId, truck, ben, ownerId, 10, 101300, 400, 8000, CaptureStatus.NeedsReview);
        // Never counted: AdBlue, rejected, removed, not read yet.
        await FuelFlow.AddFillAsync(app, companyId, truck, ben, ownerId, 12, 100900, 20, 300, category: "AdBlue");
        var rejected = await FuelFlow.AddFillAsync(app, companyId, truck, ben, ownerId, 5, 102000, 100, 2000, CaptureStatus.Rejected);
        await FuelFlow.AddFillAsync(app, companyId, truck, ben, ownerId, 4, 103000, 100, 2000, CaptureStatus.Removed);
        await FuelFlow.AddFillAsync(app, companyId, truck, ben, ownerId, 3, 104000, 100, 2000, CaptureStatus.Processing);
        // Another company's truck never shows.
        var otherTruck = await FuelFlow.AddVehicleAsync(app, otherId, "ZZZ999GP");
        await FuelFlow.AddFillAsync(app, otherId, otherTruck, null, otherUser, 20, 10000, 100, 2000);
        await FuelFlow.AddFillAsync(app, otherId, otherTruck, null, otherUser, 10, 10300, 100, 2000);

        // By vehicle: 1 300 km on 600 l = 2.17 km/l, 46.2 l/100 km, R12 000 / 1 300 km = R9.23.
        var page = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel");
        Assert.Contains("data-kpl>2.17<", page);
        Assert.Contains("data-rpk>R9.23<", page);
        Assert.Contains("KKK111NW", page);
        Assert.DoesNotContain("ZZZ999GP", page);
        Assert.Contains("data-checking", page); // one slip is still being checked
        Assert.Contains("fuelChartData", page);
        Assert.Contains("/resources/lib-chart", page);
        Assert.Contains("/resources/page-reports", page);

        // A range that starts later still pairs its first fill with the last reading before it (f2 at 100 500): 800 km on 400 l.
        var late = await FuelFlow.HtmlAsync(owner, $"/company/reports/fuel?from={FuelFlow.Day(FuelFlow.Today.AddDays(-12))}&to={FuelFlow.Day(FuelFlow.Today)}");
        Assert.Contains("data-kpl>2.00<", late);

        // By driver: each pair belongs to the driver who made the later fill.
        var byDriver = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel?view=driver");
        Assert.Matches($"(?s)data-group=\"{anna}\".*?2\\.50", byDriver);
        Assert.Matches($"(?s)data-group=\"{ben}\".*?2\\.00", byDriver);

        // Tap a driver: every fill behind the line, and the one being checked is marked.
        var detail = await FuelFlow.HtmlAsync(owner, $"/company/reports/fuel?view=driver&detail={ben}");
        Assert.Contains("data-detail", detail);
        Assert.Contains($"data-fill=\"{f3}\"", detail);
        Assert.Contains("data-checking-badge", detail);
        Assert.Contains($"href=\"/company/captures/{f3}\"", detail);
        Assert.DoesNotContain($"data-fill=\"{rejected}\"", detail);
        Assert.DoesNotContain($"data-fill=\"{f2}\"", detail);

        // The first reading is the start: no km on it.
        var truckDetail = await FuelFlow.HtmlAsync(owner, $"/company/reports/fuel?detail={truck}");
        Assert.Contains($"data-fill=\"{f1}\" data-kind=\"start\"", truckDetail);
        Assert.Contains($"data-fill=\"{f2}\" data-kind=\"pair\"", truckDetail);

        // CSV: byte order mark, header, one line per counted slip, text with commas quoted.
        var csv = await owner.GetAsync("/company/reports/fuel?handler=Csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var bytes = await csv.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(string.Join(',', FuelCsv.Header), lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Contains($",KKK111NW,Anna Eighta,#{f2},Counted,100500,500,200,200,2.50,4000.00,8.00,", text);
        Assert.Contains($",KKK111NW,Ben Eightb,#{f3},\"Counted, being checked\",101300,800,400,400,2.00,8000.00,10.00,", text);
        Assert.DoesNotContain($"#{rejected},", text);
        Assert.DoesNotContain("ZZZ999GP", text);

        // The other company sees only its own truck.
        var otherPage = await FuelFlow.HtmlAsync(otherOwner, "/company/reports/fuel");
        Assert.Contains("ZZZ999GP", otherPage);
        Assert.DoesNotContain("KKK111NW", otherPage);
    }

    [Fact]
    public async Task Drivers_see_their_own_fills_with_the_same_rule_and_slips_without_a_driver_record_count_by_user()
    {
        const string company = "Fuel Driver Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@fuel-driver8a.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "LLL222NW");
        var cara = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Cara", "Eightc", "0829000003");
        var dan = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Dan", "Eightd", "0829000004");
        var caraUser = await FuelFlow.DriverUserIdAsync(app, cara);
        var danUser = await FuelFlow.DriverUserIdAsync(app, dan);

        var g1 = await FuelFlow.AddFillAsync(app, companyId, truck, cara, caraUser, 9, 50000, 300, 6000);
        var g2 = await FuelFlow.AddFillAsync(app, companyId, truck, dan, danUser, 6, 50600, 300, 6600);
        // Sent by Dan but with no driver on the slip: still his, by the user who sent it. Still being checked.
        var g3 = await FuelFlow.AddFillAsync(app, companyId, truck, null, danUser, 3, 51100, 250, 5000, CaptureStatus.NeedsReview);
        var g4 = await FuelFlow.AddFillAsync(app, companyId, truck, dan, danUser, 2, 51500, 100, 2000, CaptureStatus.Rejected);

        // Dan: 600 km on 300 l and 500 km on 250 l = 1 100 km on 550 l = 2.00 km/l; R11 600 / 1 100 km = R10.55.
        var danPhone = await _s.LoginAsync("0829000004", "driver1");
        var page = await FuelFlow.HtmlAsync(danPhone, "/driver/fuel");
        Assert.Contains("data-kpl>2.00<", page);
        Assert.Contains("data-rpk>R10.55<", page);
        Assert.Contains($"data-fill=\"{g2}\"", page);
        Assert.Contains($"data-fill=\"{g3}\"", page);
        Assert.Contains("data-checking-badge", page); // g3 is still being checked, and counts
        Assert.DoesNotContain($"data-fill=\"{g1}\"", page); // Cara's slip only gave the starting odometer
        Assert.DoesNotContain($"data-fill=\"{g4}\"", page); // rejected slips never count
        Assert.Contains($"href=\"/driver/slips/{g2}\"", page);

        // Cara has only the starting reading: nothing to show yet.
        var caraPhone = await _s.LoginAsync("0829000003", "driver1");
        var empty = await FuelFlow.HtmlAsync(caraPhone, "/driver/fuel");
        Assert.Contains("data-empty", empty);
        Assert.DoesNotContain("data-kpl", empty);
        Assert.DoesNotContain($"data-fill=\"{g2}\"", empty);

        // The office sees Dan's slip without a driver under "No driver".
        var byDriver = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel?view=driver");
        Assert.Contains("No driver", byDriver);

        // The driver's menu and home have the page.
        var home = await FuelFlow.HtmlAsync(danPhone, "/driver");
        Assert.Contains("data-my-fuel", home);
        Assert.Contains("href=\"/driver/fuel\"", home);
    }

    [Fact]
    public async Task Reports_open_for_every_office_role_not_for_drivers_or_visitors_and_the_menu_has_them()
    {
        const string company = "Fuel Roles Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@fuel-roles8a.test");
        var viewer = await _s.AddUserAndLoginAsync(owner, "Viewer Eighta", "viewer@fuel-roles8a.test", "Viewer");
        await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Eve", "Eighte", "0829000005");
        var driver = await _s.LoginAsync("0829000005", "driver1");

        // An empty report still opens, and says why there is nothing.
        var viewerPage = await FuelFlow.HtmlAsync(viewer, "/company/reports/fuel");
        Assert.Contains("data-empty", viewerPage);
        Assert.Contains("Fuel report", viewerPage);
        Assert.Contains("href=\"/company/reports/fuel\"", viewerPage); // the Reports menu

        // A viewer cannot open Check slips from the notes, but the home page card is there for everyone.
        Assert.Contains("data-fuel-report", await FuelFlow.HtmlAsync(viewer, "/company"));
        Assert.Contains("data-fuel-report", await FuelFlow.HtmlAsync(owner, "/company"));

        // Drivers do not open the company report; the company does not open My fuel.
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync("/company/reports/fuel")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync("/company/reports/fuel?handler=Csv")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/driver/fuel")).StatusCode);

        // Not logged in: the login page.
        var visitor = app.NewBrowser();
        var r = await visitor.GetAsync("/company/reports/fuel");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("/login", r.Headers.Location?.OriginalString ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Redirect, (await visitor.GetAsync("/driver/fuel")).StatusCode);

        // A vehicle id of another company is ignored, not an error.
        Assert.Contains("data-empty", await FuelFlow.HtmlAsync(owner, "/company/reports/fuel?vehicleId=999999"));
    }
}

/// <summary>Part 8a: the pairing rules without a database.</summary>
public class FuelCalcTests
{
    private static FuelFill F(int id, int day, decimal? odo, decimal? litres, decimal? amount = null, bool checking = false) =>
        new(id, 1, "TRK1", null, null, 1, new DateOnly(2026, 10, 1).AddDays(day),
            new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc).AddDays(day), litres, odo, amount, checking);

    [Fact]
    public void A_hand_calculation_matches_and_the_figure_is_total_km_over_total_litres()
    {
        var rows = FuelCalc.Pair(new[] { F(1, 0, 100000, 400, 8000), F(2, 5, 100500, 200, 4000), F(3, 10, 101300, 400, 8000) }, null);
        Assert.Equal(new[] { FuelRowKind.Start, FuelRowKind.Pair, FuelRowKind.Pair }, rows.Select(r => r.Kind).ToArray());
        Assert.Equal(500m, rows[1].Km);
        Assert.Equal(200m, rows[1].Litres);
        Assert.Equal(2.5m, rows[1].KmPerLitre);
        Assert.Equal(8m, rows[1].RandPerKm);
        Assert.Equal(2m, rows[2].KmPerLitre);
        Assert.Equal(10m, rows[2].RandPerKm);
        Assert.Equal((int?)2, rows[2].PreviousId);

        var t = FuelCalc.Total(rows);
        Assert.Equal(1300m, t.Km);
        Assert.Equal(600m, t.Litres);
        Assert.Equal(2.17m, Math.Round(t.KmPerLitre!.Value, 2));
        Assert.Equal(46.15m, Math.Round(t.LitresPer100!.Value, 2));
        Assert.Equal(9.23m, Math.Round(t.RandPerKm!.Value, 2));
        Assert.Equal(20m, t.RandPerLitre);
        Assert.Equal(3, t.Fills);
        Assert.Equal(2, t.Pairs);
    }

    [Fact]
    public void A_slip_without_an_odometer_gives_its_litres_to_the_next_one()
    {
        var rows = FuelCalc.Pair(new[] { F(1, 0, 100000, 400, 8000), F(2, 3, null, 100, 2000), F(3, 6, 100600, 200, 4000) }, null);
        Assert.Equal(FuelRowKind.NoOdometer, rows[1].Kind);
        var pair = rows[2];
        Assert.Equal(600m, pair.Km);
        Assert.Equal(300m, pair.Litres);
        Assert.Equal(6000m, pair.Amount);
        Assert.Equal(2m, pair.KmPerLitre);
    }

    [Fact]
    public void An_odometer_that_is_not_higher_is_left_out_and_its_litres_go_on()
    {
        var rows = FuelCalc.Pair(new[] { F(1, 0, 100000, 400), F(2, 3, 99000, 50), F(3, 6, 100400, 150) }, null);
        Assert.Equal(FuelRowKind.Skipped, rows[1].Kind);
        Assert.Contains("not higher", rows[1].Note);
        Assert.Equal(400m, rows[2].Km);
        Assert.Equal(200m, rows[2].Litres);
        Assert.Equal(2m, rows[2].KmPerLitre);
    }

    [Fact]
    public void A_slip_with_no_litres_starts_the_km_again_instead_of_dividing_by_zero()
    {
        var rows = FuelCalc.Pair(new[] { F(1, 0, 100000, 400), F(2, 3, 100500, null), F(3, 6, 101000, 250) }, null);
        Assert.Equal(FuelRowKind.Skipped, rows[1].Kind);
        Assert.Contains("Litres were not read", rows[1].Note);
        Assert.Equal(500m, rows[2].Km); // from the 100 500 reading, not from 100 000
        Assert.Equal(2m, rows[2].KmPerLitre);
        Assert.Equal(0, FuelCalc.Total(rows.Where(r => r.Kind == FuelRowKind.Skipped)).Pairs);
    }

    [Fact]
    public void A_period_starts_from_the_last_reading_before_it_and_only_returns_its_own_slips()
    {
        var fills = new List<FuelFill> { F(1, 0, 100000, 400), F(2, 5, 100500, 200), F(3, 10, 101300, 400) };
        var rows = FuelCalc.Pair(fills, new DateOnly(2026, 10, 7));
        var only = Assert.Single(rows);
        Assert.Equal(FuelRowKind.Pair, only.Kind);
        Assert.Equal(800m, only.Km);
        Assert.Equal((int?)2, only.PreviousId);
    }

    [Fact]
    public void Odd_pairs_are_marked_but_still_counted_and_only_once_there_are_four_pairs()
    {
        // Four normal pairs of 2.50 and one of 5.00 (a part fill).
        var five = new List<FuelFill> { F(1, 0, 100000, 400) };
        var odo = 100000m;
        for (var i = 0; i < 5; i++)
        {
            odo += i == 3 ? 1000 : 500;
            five.Add(F(i + 2, (i + 1) * 3, odo, 200));
        }

        var rows = FuelCalc.Pair(five, null);
        var odd = Assert.Single(rows.Where(r => r.Odd));
        Assert.Equal(5m, odd.KmPerLitre);
        Assert.Contains("part fill", odd.Note);
        var t = FuelCalc.Total(rows);
        Assert.Equal(5, t.Pairs);
        Assert.Equal(1, t.Odd);
        Assert.Equal(3000m, t.Km); // the odd pair is counted
        Assert.Equal(1000m, t.Litres);
        Assert.Equal(3m, t.KmPerLitre);

        // With only three pairs nothing is marked.
        var three = FuelCalc.Pair(five.Take(4), null);
        Assert.DoesNotContain(three, r => r.Odd);

        // Far below the usual: the note says fuel may be missing.
        var low = new List<FuelFill> { F(1, 0, 100000, 400) };
        odo = 100000;
        for (var i = 0; i < 5; i++)
        {
            odo += i == 2 ? 100 : 500;
            low.Add(F(i + 2, (i + 1) * 3, odo, 200));
        }

        Assert.Contains("missing", Assert.Single(FuelCalc.Pair(low, null), r => r.Odd).Note);
    }

    [Fact]
    public void A_pair_without_an_amount_has_no_rand_per_km_and_is_left_out_of_the_rand_sums()
    {
        var rows = FuelCalc.Pair(new[] { F(1, 0, 100000, 400, 8000), F(2, 5, 100500, 200, null), F(3, 10, 101300, 400, 8000) }, null);
        Assert.Null(rows[1].RandPerKm);
        var t = FuelCalc.Total(rows);
        Assert.Equal(1, t.NoAmount);
        Assert.Equal(8000m, t.Amount);
        Assert.Equal(800m, t.AmountKm);
        Assert.Equal(10m, t.RandPerKm);
        Assert.Equal(1300m, t.Km); // km per litre still uses both pairs
    }

    [Fact]
    public void Fuel_is_diesel_and_petrol_not_adblue_or_oil()
    {
        Assert.True(FuelCalc.IsFuelCategory(null));
        Assert.True(FuelCalc.IsFuelCategory("Diesel"));
        Assert.True(FuelCalc.IsFuelCategory("Petrol"));
        Assert.False(FuelCalc.IsFuelCategory("AdBlue"));
        Assert.False(FuelCalc.IsFuelCategory(" adblue "));
        Assert.False(FuelCalc.IsFuelCategory("Oil"));
        Assert.False(FuelCalc.IsFuelCategory("Engine oil"));
    }

    [Fact]
    public void Groups_by_vehicle_and_by_driver_use_the_later_fill()
    {
        var a = new FuelFill(1, 7, "AAA1", 1, "Anna A", 1, new DateOnly(2026, 10, 1), DateTime.UtcNow, 100, 1000, 2000, false);
        var b = new FuelFill(2, 7, "AAA1", 2, "Ben B", 2, new DateOnly(2026, 10, 5), DateTime.UtcNow, 100, 1250, 2000, false);
        var c = new FuelFill(3, 7, "AAA1", null, null, 3, new DateOnly(2026, 10, 9), DateTime.UtcNow, 100, 1500, 2000, false);
        var result = new FuelResult(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), FuelCalc.Pair(new[] { a, b, c }, null), 0);
        Assert.Equal("AAA1", Assert.Single(result.ByVehicle()).Name);
        var drivers = result.ByDriver();
        Assert.Equal(new[] { "Anna A", "Ben B", "No driver" }, drivers.Select(g => g.Name).ToArray());
        Assert.Equal(0, drivers[0].Totals.Pairs); // Anna only has the starting reading
        Assert.Equal(2.5m, drivers[1].Totals.KmPerLitre);
        Assert.Equal(2.5m, drivers[2].Totals.KmPerLitre);
    }

    [Fact]
    public void Csv_text_is_quoted_and_cannot_run_as_a_formula()
    {
        Assert.Equal("plain", FuelCsv.Text("plain"));
        Assert.Equal("\"a,b\"", FuelCsv.Text("a,b"));
        Assert.Equal("\"say \"\"hi\"\"\"", FuelCsv.Text("say \"hi\""));
        Assert.Equal("'=1+1", FuelCsv.Text("=1+1"));
        Assert.Equal("", FuelCsv.Text(null));
    }

    [Fact]
    public void The_range_defaults_to_the_last_90_days_and_never_runs_backwards()
    {
        var today = DateOnly.FromDateTime(AppCulture.ToSast(DateTime.UtcNow));
        var (first, last) = FuelFmt.Range(null, null);
        Assert.Equal(today, last);
        Assert.Equal(today.AddDays(-89), first);
        Assert.Equal((new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 10)), FuelFmt.Range("2026-02-01", "2026-02-10"));
        Assert.Equal((new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 5)), FuelFmt.Range("2026-01-10", "2026-01-05"));
        Assert.Equal(new DateOnly(2026, 3, 1).AddDays(-89), FuelFmt.Range(null, "2026-03-01").From);
    }
}
