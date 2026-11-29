using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using TransLog.Web;
using TransLog.Web.Data;
using TransLog.Web.Reporting;

namespace TransLog.Tests;

/// <summary>Part 8b3 helpers for reading the dashboard page.</summary>
public static class DashFlow
{
    /// <summary>The markup of one tile: from its marker to the end of its link.</summary>
    public static string Tile(string html, string key)
    {
        var start = html.IndexOf($"data-tile=\"{key}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, $"No tile {key}");
        var end = html.IndexOf("</a>", start, StringComparison.Ordinal);
        return html.Substring(start, end - start);
    }

    /// <summary>The json the page gives to the charts.</summary>
    public static JsonElement Chart(string html)
    {
        var marker = "id=\"dashChartData\">";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "No chart data");
        start += marker.Length;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        return JsonDocument.Parse(html.Substring(start, end - start)).RootElement.Clone();
    }

    public static int DaysAgo(DateOnly day) => FuelFlow.Today.DayNumber - day.DayNumber;

    public static decimal Num(JsonElement e, string name) => e.GetProperty(name).GetDecimal();
}

/// <summary>Part 8b3: the Dashboard page for every office role.</summary>
public class Part8b3Tests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    [Fact]
    public async Task The_dashboard_puts_this_period_against_the_one_before_with_the_same_counting_rule()
    {
        const string company = "Dash Main Co";
        const string other = "Dash Other Co";
        await _s.CompanyWithOwnerAsync(other, "owner@dash-other8b3.test");
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@dash-main8b3.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var otherId = await ChecksFlow.CompanyIdAsync(app, other);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@dash-main8b3.test");
        var otherUser = await FuelFlow.UserIdAsync(app, "owner@dash-other8b3.test");

        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "DDD831NW");
        var otherTruck = await FuelFlow.AddVehicleAsync(app, otherId, "ZZZ831GP");

        // The period is 10 days (11 when the first day would be the 1st: that would be a calendar month and compare differently).
        var length = FuelFlow.Today.AddDays(-9).Day == 1 ? 11 : 10;
        var end = FuelFlow.Today;
        var start = end.AddDays(-(length - 1));
        var beforeEnd = start.AddDays(-1);
        var beforeStart = beforeEnd.AddDays(-(length - 1));

        // Before: 300 l, then 200 l after 600 km (3.00 km per litre, R7.00 per km); fuel 10 200, a toll 500.
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 18, 100000, 300, 6000);
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 12, 100600, 200, 4200);
        await SpendFlow.AddAsync(app, companyId, "receipt", truck, null, ownerId, 15, "Tolls", 500, null, "N1 Toll Plaza");
        // This period: 600 km on 150 l and 500 km on 100 l (1 100 km on 250 l: 4.40 km per litre, R5.00 per km), AdBlue 300 (fuel, not km),
        // a meal still being checked and a toll with no vehicle.
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 6, 101200, 150, 3300);
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 2, 101700, 100, 2200);
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 5, null, 20, 300, category: "AdBlue");
        await SpendFlow.AddAsync(app, companyId, "receipt", truck, null, ownerId, 4, "Meals", 300, null, "Wimpy", CaptureStatus.NeedsReview);
        await SpendFlow.AddAsync(app, companyId, "receipt", null, null, ownerId, 1, "Tolls", 400, null, "N3 Toll Plaza");
        // Never counted: rejected, removed, not read yet, another company.
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 3, 101450, 100, 9999, CaptureStatus.Rejected);
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 3, 101460, 100, 8888, CaptureStatus.Removed);
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 3, 101470, 100, 7777, CaptureStatus.Processing);
        await FuelFlow.AddFillAsync(app, otherId, otherTruck, null, otherUser, 3, 5000, 100, 5555);
        // Far outside both periods but waiting for a check right now: only the "still to check" tile counts it.
        await FuelFlow.AddFillAsync(app, companyId, truck, null, ownerId, 40, null, 100, 100, CaptureStatus.NeedsReview);

        var url = $"/company/reports/dashboard?from={FuelFlow.Day(start)}&to={FuelFlow.Day(end)}";
        var page = await FuelFlow.HtmlAsync(owner, url);

        // The dates of both periods are said out loud.
        Assert.Contains("data-compare", page);
        Assert.Contains($"{FuelFlow.Day(start)} to {FuelFlow.Day(end)}", page);
        Assert.Contains($"{FuelFlow.Day(beforeStart)} to {FuelFlow.Day(beforeEnd)}", page);
        Assert.Contains($"(the {length} days before)", page);
        Assert.Contains("data-ranges", page);
        Assert.Contains("Last 30 days", page);
        Assert.Contains("data-checking", page); // the meal in this period is still being checked

        // Total spend: 6 500 against 10 700; spending down is good.
        var total = DashFlow.Tile(page, "total");
        Assert.Contains("data-value>R6 500.00<", total);
        Assert.Matches("data-change=\"down\">[^<]*-39.3%<", total);
        Assert.Contains("text-success", total);
        Assert.Contains("data-before>Before: R10 700.00<", total);
        Assert.Contains("data-sub>5 slips<", total);
        Assert.Contains($"/company/reports/expenses?from={FuelFlow.Day(start)}&to={FuelFlow.Day(end)}", total);

        // Fuel includes AdBlue (5 800); expenses 700, up 40%, which is bad. Fuel and expenses add up to the total.
        var fuel = DashFlow.Tile(page, "fuel");
        Assert.Contains("data-value>R5 800.00<", fuel);
        Assert.Matches("data-change=\"down\">[^<]*-43.1%<", fuel);
        Assert.Contains("data-before>Before: R10 200.00<", fuel);
        Assert.Contains("89.2% of the total", fuel);
        Assert.Contains("/company/reports/fuel-spending?from=", fuel);
        var expenses = DashFlow.Tile(page, "expenses");
        Assert.Contains("data-value>R700.00<", expenses);
        Assert.Matches("data-change=\"up\">[^<]*\\+40.0%<", expenses);
        Assert.Contains("text-danger", expenses);
        Assert.Contains("data-before>Before: R500.00<", expenses);
        Assert.Contains("withFuel=0", expenses);

        // Km per litre and fuel rand per km come from the fuel report: 4.40 against 3.00 (more is good), R5.00 against R7.00.
        var kpl = DashFlow.Tile(page, "kpl");
        Assert.Contains("data-value>4.40<", kpl);
        Assert.Matches("data-change=\"up\">[^<]*\\+46.7%<", kpl);
        Assert.Contains("text-success", kpl);
        Assert.Contains("data-before>Before: 3.00<", kpl);
        Assert.Contains("2 fills counted", kpl);
        Assert.Contains("/company/reports/fuel?from=", kpl);
        var rpk = DashFlow.Tile(page, "rpk");
        Assert.Contains("data-value>R5.00<", rpk);
        Assert.Matches("data-change=\"down\">[^<]*-28.6%<", rpk);
        Assert.Contains("data-before>Before: R7.00<", rpk);

        // Slips still to check: the meal and the old fill, whatever their dates, and no change figure.
        var toCheck = DashFlow.Tile(page, "tocheck");
        Assert.Contains("data-value>2<", toCheck);
        Assert.Contains("href=\"/company/captures?handler=Next\"", toCheck);
        Assert.DoesNotContain("data-change", toCheck);
        Assert.Equal(5, Regex.Matches(page, "data-change=").Count);

        foreach (var never in new[] { "9 999.00", "8 888.00", "7 777.00", "5 555.00", "ZZZ831GP" })
            Assert.DoesNotContain(never, page);

        // The charts: the category pie, six months, spend per vehicle, and the two periods side by side.
        Assert.Contains("id=\"chartCategory\"", page);
        Assert.Contains("id=\"chartMonths\"", page);
        Assert.Contains("id=\"chartVehicles\"", page);
        Assert.Contains("id=\"chartCompare\"", page);
        Assert.Contains("/resources/lib-chart", page);
        Assert.Contains("/resources/page-reports", page);
        var chart = DashFlow.Chart(page);
        var categories = chart.GetProperty("categories").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => DashFlow.Num(c, "amount"));
        Assert.Equal(5500m, categories["Diesel"]);
        Assert.Equal(400m, categories["Tolls"]);
        Assert.Equal(300m, categories["AdBlue"]);
        Assert.Equal(300m, categories["Meals"]);
        var labels = chart.GetProperty("months").GetProperty("labels").EnumerateArray().Select(l => l.GetString()).ToList();
        Assert.Equal(6, labels.Count);
        Assert.Equal(end.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), labels[^1]);
        var vehicles = chart.GetProperty("vehicles").EnumerateArray().ToList();
        Assert.Equal(2, vehicles.Count);
        Assert.Equal("DDD831NW", vehicles[0].GetProperty("name").GetString());
        Assert.Equal(5800m, DashFlow.Num(vehicles[0], "fuel"));
        Assert.Equal(300m, DashFlow.Num(vehicles[0], "expenses"));
        Assert.Equal("No vehicle", vehicles[1].GetProperty("name").GetString());
        Assert.Equal(0m, DashFlow.Num(vehicles[1], "fuel"));
        Assert.Equal(400m, DashFlow.Num(vehicles[1], "expenses"));
        var compare = chart.GetProperty("compare");
        Assert.Equal($"{FuelFlow.Day(start)} to {FuelFlow.Day(end)}", compare.GetProperty("nowLabel").GetString());
        Assert.Equal($"{FuelFlow.Day(beforeStart)} to {FuelFlow.Day(beforeEnd)}", compare.GetProperty("beforeLabel").GetString());
        var rows = compare.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(new[] { "Diesel", "Tolls", "AdBlue", "Meals" }, rows.Select(r => r.GetProperty("name").GetString()).ToArray());
        Assert.Equal(5500m, DashFlow.Num(rows[0], "now"));
        Assert.Equal(10200m, DashFlow.Num(rows[0], "before"));
        Assert.Equal(400m, DashFlow.Num(rows[1], "now"));
        Assert.Equal(500m, DashFlow.Num(rows[1], "before"));
        Assert.Equal(0m, DashFlow.Num(rows[2], "before"));

        // One vehicle: the toll with no vehicle drops out of every figure; another company's vehicle id is ignored, not an error.
        var one = await FuelFlow.HtmlAsync(owner, url + $"&vehicleId={truck}");
        Assert.Contains("data-value>R6 100.00<", DashFlow.Tile(one, "total"));
        Assert.Contains("data-value>R300.00<", DashFlow.Tile(one, "expenses"));
        Assert.Contains($"vehicleId={truck}", DashFlow.Tile(one, "kpl"));
        var ignored = await FuelFlow.HtmlAsync(owner, url + $"&vehicleId={otherTruck}");
        Assert.Contains("data-value>R6 500.00<", DashFlow.Tile(ignored, "total"));
    }

    [Fact]
    public async Task A_whole_month_is_compared_with_the_same_days_of_the_month_before_and_missing_figures_say_so()
    {
        const string company = "Dash Month Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@dash-month8b3.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@dash-month8b3.test");

        var today = FuelFlow.Today;
        var lastFirst = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        var lastEnd = new DateOnly(lastFirst.Year, lastFirst.Month, DateTime.DaysInMonth(lastFirst.Year, lastFirst.Month));
        var beforeFirst = lastFirst.AddMonths(-1);
        var beforeEnd = new DateOnly(beforeFirst.Year, beforeFirst.Month, DateTime.DaysInMonth(beforeFirst.Year, beforeFirst.Month));

        // Meals 1 000 and a toll 200 last month; Meals 400 the month before. No fuel slips at all.
        await SpendFlow.AddAsync(app, companyId, "receipt", null, null, ownerId, DashFlow.DaysAgo(lastFirst.AddDays(9)), "Meals", 1000);
        await SpendFlow.AddAsync(app, companyId, "receipt", null, null, ownerId, DashFlow.DaysAgo(lastFirst.AddDays(19)), "Tolls", 200);
        await SpendFlow.AddAsync(app, companyId, "receipt", null, null, ownerId, DashFlow.DaysAgo(beforeFirst.AddDays(9)), "Meals", 400);

        var page = await FuelFlow.HtmlAsync(owner, $"/company/reports/dashboard?from={FuelFlow.Day(lastFirst)}&to={FuelFlow.Day(lastEnd)}");
        var last = Math.Min(lastEnd.Day, beforeEnd.Day);
        Assert.Contains($"{FuelFlow.Day(beforeFirst)} to {FuelFlow.Day(new DateOnly(beforeFirst.Year, beforeFirst.Month, last))}", page);
        Assert.Contains("(the same days of the month before)", page);

        var total = DashFlow.Tile(page, "total");
        Assert.Contains("data-value>R1 200.00<", total);
        Assert.Matches("data-change=\"up\">[^<]*\\+200.0%<", total);
        Assert.Contains("text-danger", total);
        Assert.Contains("data-before>Before: R400.00<", total);

        // No fuel in either period: no change, and no km per litre or rand per km to compare.
        var fuel = DashFlow.Tile(page, "fuel");
        Assert.Contains("data-value>R0.00<", fuel);
        Assert.Contains("data-change=\"same\">", fuel);
        Assert.Contains("no change", fuel);
        var kpl = DashFlow.Tile(page, "kpl");
        Assert.Contains("data-value>–<", kpl);
        Assert.Contains("data-change=\"none\">", kpl);
        Assert.Contains("data-change=\"none\">", DashFlow.Tile(page, "rpk"));
        Assert.Contains("data-value>0<", DashFlow.Tile(page, "tocheck"));

        // The month bars end with the month shown.
        var labels = DashFlow.Chart(page).GetProperty("months").GetProperty("labels").EnumerateArray().Select(l => l.GetString()).ToList();
        Assert.Equal(6, labels.Count);
        Assert.Equal(lastFirst.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), labels[^1]);

        // Dates typed the wrong way round show that one day; dates over two years are cut and say so.
        var backwards = await FuelFlow.HtmlAsync(owner, "/company/reports/dashboard?from=2026-03-10&to=2026-03-05");
        Assert.Contains("2026-03-05 to 2026-03-05", backwards);
        var long_ = await FuelFlow.HtmlAsync(owner, "/company/reports/dashboard?from=2001-01-01&to=2026-03-05");
        Assert.Contains("data-limited", long_);
        Assert.Contains("(732 days)", long_);
    }

    [Fact]
    public async Task Every_office_role_opens_it_with_this_month_by_default_drivers_and_visitors_do_not()
    {
        const string company = "Dash Roles Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@dash-roles8b3.test");
        var viewer = await _s.AddUserAndLoginAsync(owner, "Viewer Eightc", "viewer@dash-roles8b3.test", "Viewer");
        await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Eve", "Eightcee", "0829200001");
        var driver = await _s.LoginAsync("0829200001", "driver1");

        // An empty company still opens: tiles with nothing in them, and a note that says why.
        var today = FuelFlow.Today;
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var page = await FuelFlow.HtmlAsync(viewer, "/company/reports/dashboard");
        Assert.Contains("data-empty", page);
        Assert.Contains($"{FuelFlow.Day(monthStart)} to {FuelFlow.Day(today)}", page);
        Assert.Contains("the same days of the month before", page);
        Assert.Contains("data-value>R0.00<", DashFlow.Tile(page, "total"));
        Assert.DoesNotContain("id=\"chartVehicles\"", page);

        // This month is the highlighted shortcut; a viewer's "still to check" tile opens the list, not the check queue.
        Assert.Matches("btn-tl\"[^>]*>This month<", page);
        Assert.Contains("href=\"/company/captures\"", DashFlow.Tile(page, "tocheck"));
        Assert.Contains("href=\"/company/captures?handler=Next\"", DashFlow.Tile(await FuelFlow.HtmlAsync(owner, "/company/reports/dashboard"), "tocheck"));

        // The Reports menu and Company home have it.
        Assert.Contains("href=\"/company/reports/dashboard\"", page);
        Assert.Contains("data-dashboard", await FuelFlow.HtmlAsync(viewer, "/company"));
        var home = await FuelFlow.HtmlAsync(owner, "/company");
        Assert.Contains("data-dashboard", home);
        Assert.Contains("href=\"/company/reports/dashboard\"", home);

        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync("/company/reports/dashboard")).StatusCode);
        var visitor = app.NewBrowser();
        var r = await visitor.GetAsync("/company/reports/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("/login", r.Headers.Location?.OriginalString ?? "", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Part 8b3: the dashboard's periods and figures without a database.</summary>
public class DashboardCalcTests
{
    private static SpendLine L(int id, int? vehicleId, string plate, string category, decimal? amount, bool fuel, int day = 10) =>
        new(id, vehicleId, plate, null, null, new DateOnly(2026, 11, day), new DateTime(2026, 11, day, 8, 0, 0, DateTimeKind.Utc), category, null,
            fuel ? 10m : null, amount, false, fuel);

    [Fact]
    public void A_month_or_the_start_of_one_is_compared_with_the_same_days_of_the_month_before()
    {
        var a = DashboardCalc.Compare(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 29));
        Assert.Equal(new DateOnly(2026, 10, 1), a.BeforeFrom);
        Assert.Equal(new DateOnly(2026, 10, 29), a.BeforeTo);
        Assert.True(a.SameDays);
        Assert.Equal(29, a.Days);
        Assert.Equal("the same days of the month before", a.BeforeText);

        // A whole month against a shorter or longer month before: the days are cut to that month.
        var b = DashboardCalc.Compare(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));
        Assert.Equal((new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)), (b.BeforeFrom, b.BeforeTo));
        var c = DashboardCalc.Compare(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        Assert.Equal((new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)), (c.BeforeFrom, c.BeforeTo));
        var d = DashboardCalc.Compare(new DateOnly(2024, 3, 1), new DateOnly(2024, 3, 31));
        Assert.Equal((new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 29)), (d.BeforeFrom, d.BeforeTo));
        var e = DashboardCalc.Compare(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15));
        Assert.Equal((new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 15)), (e.BeforeFrom, e.BeforeTo));
    }

    [Fact]
    public void Any_other_period_is_compared_with_the_period_of_the_same_length_right_before_it()
    {
        var a = DashboardCalc.Compare(new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 29));
        Assert.Equal((new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 19)), (a.BeforeFrom, a.BeforeTo));
        Assert.False(a.SameDays);
        Assert.Equal("the 10 days before", a.BeforeText);

        var day = DashboardCalc.Compare(new DateOnly(2026, 11, 29), new DateOnly(2026, 11, 29));
        Assert.Equal(new DateOnly(2026, 11, 28), day.BeforeFrom);
        Assert.Equal(new DateOnly(2026, 11, 28), day.BeforeTo);
        Assert.Equal("the day before", day.BeforeText);

        // Starting on the 1st is not enough: the period must stay inside one month.
        var across = DashboardCalc.Compare(new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 15));
        Assert.False(across.SameDays);
        Assert.Equal(46, across.Days);
        Assert.Equal((new DateOnly(2026, 8, 16), new DateOnly(2026, 9, 30)), (across.BeforeFrom, across.BeforeTo));
    }

    [Fact]
    public void The_dates_default_to_this_month_so_far_and_are_kept_inside_the_limits()
    {
        var today = new DateOnly(2026, 11, 29);
        Assert.Equal(new DashboardRange(new DateOnly(2026, 11, 1), today, false), DashboardCalc.Range(null, null, today));
        Assert.Equal(new DashboardRange(new DateOnly(2026, 11, 1), today, false), DashboardCalc.Range(" ", "", today));
        Assert.Equal(new DashboardRange(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 20), false), DashboardCalc.Range(null, "2026-10-20", today));
        Assert.Equal(new DashboardRange(new DateOnly(2026, 3, 5), new DateOnly(2026, 3, 5), false), DashboardCalc.Range("2026-03-10", "2026-03-05", today));
        Assert.Equal(new DashboardRange(new DateOnly(2026, 11, 1), today, false), DashboardCalc.Range("nonsense", null, today));

        var long_ = DashboardCalc.Range("2020-01-01", "2026-11-29", today);
        Assert.True(long_.Limited);
        Assert.Equal(DashboardCalc.MaxDays, long_.To.DayNumber - long_.From.DayNumber + 1);
        var silly = DashboardCalc.Range("0001-01-01", "0001-01-05", today);
        Assert.Equal(new DateOnly(2000, 1, 1), silly.From);
        Assert.Equal(new DateOnly(2000, 1, 1), silly.To);
    }

    [Fact]
    public void The_month_bars_start_five_months_before_the_month_of_the_end_and_the_shortcuts_have_the_last_30_days()
    {
        Assert.Equal(new DateOnly(2026, 6, 1), DashboardCalc.MonthsStart(new DateOnly(2026, 11, 29)));
        Assert.Equal(new DateOnly(2025, 9, 1), DashboardCalc.MonthsStart(new DateOnly(2026, 2, 10)));

        var today = new DateOnly(2026, 11, 29);
        var ranges = DashboardCalc.Ranges(today);
        Assert.Equal(new[] { "This month", "Last month", "Last 30 days", "Last 90 days", "This year" }, ranges.Select(r => r.Label).ToArray());
        Assert.Equal(new DateOnly(2026, 10, 31), ranges[2].From);
        Assert.Equal(today, ranges[2].To);
    }

    [Fact]
    public void Changes_say_up_down_same_new_or_nothing_and_whether_the_move_is_good()
    {
        var down = new DashboardChange(6500m, 10700m);
        Assert.Equal(ChangeKind.Down, down.Kind);
        Assert.Equal("good", down.Tone(false));
        Assert.Equal("bad", down.Tone(true));
        Assert.Equal("-39.3%", DashboardFmt.Percent(down));
        Assert.Equal(-4200m, down.Diff);

        var up = new DashboardChange(700m, 500m);
        Assert.Equal(ChangeKind.Up, up.Kind);
        Assert.Equal(40m, up.Percent);
        Assert.Equal("+40.0%", DashboardFmt.Percent(up));
        Assert.Equal("bad", up.Tone(false));
        Assert.Equal("good", up.Tone(true));

        // Nothing before: a percentage would mean nothing.
        var fresh = new DashboardChange(5m, 0m);
        Assert.Equal(ChangeKind.New, fresh.Kind);
        Assert.Null(fresh.Percent);
        Assert.Equal("new", DashboardFmt.Percent(fresh));
        Assert.Equal("neutral", fresh.Tone(false));

        Assert.Equal(ChangeKind.Same, new DashboardChange(0m, 0m).Kind);
        Assert.Equal(ChangeKind.Same, new DashboardChange(1.004m, 1.001m).Kind);
        Assert.Equal("no change", DashboardFmt.Percent(new DashboardChange(2m, 2m)));
        Assert.Equal(ChangeKind.Down, new DashboardChange(0m, 500m).Kind);
        Assert.Equal("-100.0%", DashboardFmt.Percent(new DashboardChange(0m, 500m)));

        Assert.Equal(ChangeKind.None, new DashboardChange(null, 3m).Kind);
        Assert.Equal(ChangeKind.None, new DashboardChange(3m, null).Kind);
        Assert.Equal("–", DashboardFmt.Percent(new DashboardChange(null, null)));
        Assert.Equal("neutral", new DashboardChange(null, 3m).Tone(true));

        Assert.Equal("1 slip", DashboardFmt.Slips(1));
        Assert.Equal("0 slips", DashboardFmt.Slips(0));
    }

    [Fact]
    public void Spend_per_vehicle_splits_fuel_from_the_rest_and_adds_up_the_vehicles_after_the_first_ten()
    {
        var lines = new List<SpendLine>();
        for (var i = 1; i <= 12; i++)
        {
            lines.Add(L(i * 10, i, "V" + i.ToString("00"), "Diesel", i * 100m, true));
            lines.Add(L(i * 10 + 1, i, "V" + i.ToString("00"), "Tolls", 50m, false));
        }

        lines.Add(L(500, null, "", "Meals", 25m, false));
        lines.Add(L(501, 99, "NOAMOUNT", "Tolls", null, false));

        var list = DashboardCalc.Vehicles(lines);
        Assert.Equal(11, list.Count);
        Assert.Equal("V12", list[0].Name);
        Assert.Equal(1200m, list[0].Fuel);
        Assert.Equal(50m, list[0].Expenses);
        Assert.Equal("V03", list[9].Name);
        var other = list[10];
        Assert.Equal(DashboardCalc.OtherVehicles, other.Name);
        Assert.Equal(300m, other.Fuel); // V02 and V01 (200 + 100); "No vehicle" with only 25 is among the small ones, not first
        Assert.Equal(125m, other.Expenses); // 50 + 50 + 25
        Assert.DoesNotContain(list, v => v.Name == "NOAMOUNT");

        var few = DashboardCalc.Vehicles(lines.Where(l => l.VehicleId is null or 1));
        Assert.Equal(new[] { "V01", "No vehicle" }, few.Select(v => v.Name).ToArray());
    }

    [Fact]
    public void The_comparison_rows_join_the_categories_of_both_periods_biggest_of_this_period_first()
    {
        var now = new List<SpendLine> { L(1, 1, "A", "Diesel", 800m, true), L(2, 1, "A", "tolls", 100m, false), L(3, 1, "A", "Meals", 100m, false) };
        var before = new List<SpendLine> { L(4, 1, "A", "Tolls", 300m, false), L(5, 1, "A", "Parking", 40m, false), L(6, 1, "A", "Diesel", 500m, true) };

        var rows = DashboardCalc.CompareRows(now, before);
        Assert.Equal(new[] { "Diesel", "tolls", "Meals", "Parking" }, rows.Select(r => r.Name).ToArray());
        Assert.Equal((800m, 500m), (rows[0].Now, rows[0].Before));
        Assert.Equal((100m, 300m), (rows[1].Now, rows[1].Before)); // capitals ignored: one line for Tolls
        Assert.Equal((100m, 0m), (rows[2].Now, rows[2].Before));
        Assert.Equal((0m, 40m), (rows[3].Now, rows[3].Before));

        Assert.Empty(DashboardCalc.CompareRows(new List<SpendLine>(), new List<SpendLine>()));
    }

    [Fact]
    public void Lines_are_split_between_two_dates_inclusive()
    {
        var lines = new List<SpendLine> { L(1, 1, "A", "Diesel", 1m, true, 9), L(2, 1, "A", "Diesel", 1m, true, 10), L(3, 1, "A", "Diesel", 1m, true, 20), L(4, 1, "A", "Diesel", 1m, true, 21) };
        var got = DashboardCalc.Between(lines, new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 20));
        Assert.Equal(new[] { 2, 3 }, got.Select(l => l.CaptureId).ToArray());
    }
}
