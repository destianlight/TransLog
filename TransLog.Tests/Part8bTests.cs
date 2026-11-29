using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TransLog.Web;
using TransLog.Web.Data;
using TransLog.Web.Reporting;
using Capture = TransLog.Web.Data.Capture;

namespace TransLog.Tests;

/// <summary>Part 8b helpers: fuel slips and expense receipts written straight to the database as the worker and the review leave them.</summary>
public static class SpendFlow
{
    /// <summary>One read slip of <paramref name="daysAgo"/> days ago (slip date) of the type with that key ("fuel" or "receipt").</summary>
    public static Task<int> AddAsync(TestApp app, int companyId, string typeKey, int? vehicleId, int? driverId, int userId, int daysAgo,
        string? category, decimal? amount, decimal? litres = null, string? vendor = null, CaptureStatus status = CaptureStatus.Approved)
    {
        return Part5bFlow.InDbAsync(app, async db =>
        {
            var typeId = await db.CaptureTypes.Where(t => t.Key == typeKey && t.Scope == PromptScope.Global).Select(t => t.Id).SingleAsync();
            var day = FuelFlow.Today.AddDays(-daysAgo);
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
                Amount = amount,
                Category = category,
                Vendor = vendor,
                AiReadAt = photo,
            };
            db.Captures.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
    }

    public static int At(string html, string needle) => html.IndexOf(needle, StringComparison.Ordinal);

    public static string[] CsvLines(string csv) => csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    public static async Task<string> CsvAsync(Browser b, string url)
    {
        var r = await b.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/csv", r.Content.Headers.ContentType?.MediaType);
        var bytes = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    }
}

/// <summary>Part 8b: the Fuel spending and Expenses reports.</summary>
public class Part8bTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    [Fact]
    public async Task Fuel_spending_counts_the_fuel_report_slips_in_every_category_and_groups_them()
    {
        const string company = "Spend Fuel Co";
        const string other = "Spend Fuel Other Co";
        var otherOwner = await _s.CompanyWithOwnerAsync(other, "owner@spend-fuel-other8b.test");
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@spend-fuel8b.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var otherId = await ChecksFlow.CompanyIdAsync(app, other);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@spend-fuel8b.test");
        var otherUser = await FuelFlow.UserIdAsync(app, "owner@spend-fuel-other8b.test");

        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "KKK811NW");
        var anna = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Anna", "Spenda", "0829100001");
        var ben = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Ben", "Spendb", "0829100002");

        // Counted: 15 850 rand in six slips, one of them still being checked.
        var s1 = await SpendFlow.AddAsync(app, companyId, "fuel", truck, anna, ownerId, 20, "Diesel", 8000, 400, "Engen");
        var s2 = await SpendFlow.AddAsync(app, companyId, "fuel", truck, ben, ownerId, 10, "Diesel", 4000, 200, "Shell", CaptureStatus.NeedsReview);
        var s3 = await SpendFlow.AddAsync(app, companyId, "fuel", null, null, ownerId, 5, "Petrol", 1100, 50, "BP");
        var s4 = await SpendFlow.AddAsync(app, companyId, "fuel", truck, anna, ownerId, 8, "AdBlue", 300, 20);
        var s5 = await SpendFlow.AddAsync(app, companyId, "fuel", truck, ben, ownerId, 7, "Oil", 450);
        var s6 = await SpendFlow.AddAsync(app, companyId, "fuel", truck, anna, ownerId, 3, null, 2000, 100);
        // Never counted: rejected, removed, not read yet, another type, another company.
        var rejected = await SpendFlow.AddAsync(app, companyId, "fuel", truck, ben, ownerId, 6, "Diesel", 9999, 100, null, CaptureStatus.Rejected);
        await SpendFlow.AddAsync(app, companyId, "fuel", truck, ben, ownerId, 6, "Diesel", 8888, 100, null, CaptureStatus.Removed);
        await SpendFlow.AddAsync(app, companyId, "fuel", truck, ben, ownerId, 6, "Diesel", 7777, 100, null, CaptureStatus.Processing);
        await SpendFlow.AddAsync(app, companyId, "receipt", truck, ben, ownerId, 6, "Tolls", 6666);
        var otherTruck = await FuelFlow.AddVehicleAsync(app, otherId, "ZZZ811GP");
        await SpendFlow.AddAsync(app, otherId, "fuel", otherTruck, null, otherUser, 6, "Diesel", 5555, 100);

        var page = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending");
        Assert.Contains("data-total>R15 850.00<", page);
        Assert.Contains("data-litres>770<", page);
        Assert.Contains("data-perlitre>R20.00<", page); // 15 400 rand over the 770 litres that have an amount
        Assert.Contains("data-slips>6<", page);
        Assert.Contains("data-checking", page);
        Assert.Contains("data-ranges", page);
        Assert.Contains("This month", page);
        Assert.Contains("spendChartData", page);
        Assert.Contains("/resources/lib-chart", page);
        Assert.Contains("/resources/page-reports", page);
        Assert.Contains("\"name\":\"Diesel\"", page);
        foreach (var never in new[] { "9 999.00", "8 888.00", "7 777.00", "6 666.00", "5 555.00", "ZZZ811GP" })
            Assert.DoesNotContain(never, page);

        // By category, the biggest spend first; AdBlue and Oil are lines of their own; no category is shown as such.
        Assert.Matches("(?s)data-group=\"Diesel\".*?data-amount>R12 000.00<", page);
        Assert.Matches("(?s)data-group=\"Petrol\".*?data-amount>R1 100.00<", page);
        Assert.Matches("(?s)data-group=\"AdBlue\".*?data-amount>R300.00<", page);
        Assert.Matches("(?s)data-group=\"Oil\".*?data-amount>R450.00<", page);
        Assert.Matches("(?s)data-group=\"Fuel\".*?data-amount>R2 000.00<", page);
        var order = new[] { "Diesel", "Fuel", "Petrol", "Oil", "AdBlue" }.Select(n => SpendFlow.At(page, $"data-group=\"{n}\"")).ToArray();
        Assert.All(order, i => Assert.True(i > 0));
        Assert.Equal(order.OrderBy(i => i).ToArray(), order);
        Assert.DoesNotContain("data-nocategory", page); // a fuel slip with no saved category is shown as its fuel type, or Fuel

        // By vehicle and by driver.
        var byVehicle = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending?view=vehicle");
        Assert.Matches($"(?s)data-group=\"{truck}\".*?data-amount>R14 750.00<", byVehicle);
        Assert.Matches("(?s)data-group=\"0\".*?No vehicle", byVehicle);
        var byDriver = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending?view=driver");
        Assert.Matches($"(?s)data-group=\"{anna}\".*?data-amount>R10 300.00<", byDriver);
        Assert.Matches($"(?s)data-group=\"{ben}\".*?data-amount>R4 450.00<", byDriver);
        Assert.Matches("(?s)data-group=\"0\".*?data-amount>R1 100.00<", byDriver);
        Assert.Contains("No driver", byDriver);

        // Tap a category: the slips behind it, the one being checked is marked, with a link to its review page.
        var detail = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending?detail=Diesel");
        Assert.Contains("data-detail", detail);
        Assert.Contains($"data-slip=\"{s1}\"", detail);
        Assert.Contains($"data-slip=\"{s2}\"", detail);
        Assert.Contains("data-checking-badge", detail);
        Assert.Contains($"href=\"/company/captures/{s1}\"", detail);
        Assert.Contains("Engen", detail);
        Assert.DoesNotContain($"data-slip=\"{s3}\"", detail);
        Assert.DoesNotContain($"data-slip=\"{rejected}\"", detail);
        var noVehicle = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending?view=vehicle&detail=0");
        Assert.Contains($"data-slip=\"{s3}\"", noVehicle);
        Assert.DoesNotContain($"data-slip=\"{s1}\"", noVehicle);

        // Filters: one vehicle, and the last week only.
        var one = await FuelFlow.HtmlAsync(owner, $"/company/reports/fuel-spending?vehicleId={truck}");
        Assert.Contains("data-total>R14 750.00<", one);
        var week = await FuelFlow.HtmlAsync(owner,
            $"/company/reports/fuel-spending?from={FuelFlow.Day(FuelFlow.Today.AddDays(-6))}&to={FuelFlow.Day(FuelFlow.Today)}");
        Assert.Contains("data-total>R3 100.00<", week); // s3 (5 days ago) and s6 (3 days ago)

        // CSV: one line per counted slip with the header, byte order mark, "." decimals.
        var csv = await SpendFlow.CsvAsync(owner, "/company/reports/fuel-spending?handler=Csv");
        var lines = SpendFlow.CsvLines(csv);
        Assert.Equal(string.Join(',', SpendCsv.FuelHeader), lines[0]);
        Assert.Equal(7, lines.Length);
        Assert.Contains($",KKK811NW,Anna Spenda,#{s1},Approved,Diesel,Engen,400,8000.00,20.00", csv);
        Assert.Contains($",KKK811NW,Ben Spendb,#{s2},Being checked,Diesel,Shell,200,4000.00,20.00", csv);
        Assert.Contains($",,,#{s3},Approved,Petrol,BP,50,1100.00,22.00", csv);
        Assert.Contains($"#{s4},Approved,AdBlue,,20,300.00,15.00", csv);
        Assert.Contains($"#{s5},Approved,Oil,,,450.00,", csv);
        Assert.Contains($"#{s6},Approved,Fuel,,100,2000.00,20.00", csv);
        Assert.DoesNotContain($"#{rejected},", csv);
        Assert.DoesNotContain("ZZZ811GP", csv);
        var weekCsv = await SpendFlow.CsvAsync(owner,
            $"/company/reports/fuel-spending?handler=Csv&from={FuelFlow.Day(FuelFlow.Today.AddDays(-6))}&to={FuelFlow.Day(FuelFlow.Today)}");
        Assert.Equal(3, SpendFlow.CsvLines(weekCsv).Length);

        // The other company sees only its own slip.
        var otherPage = await FuelFlow.HtmlAsync(otherOwner, "/company/reports/fuel-spending");
        Assert.Contains("data-total>R5 555.00<", otherPage);
        Assert.DoesNotContain("KKK811NW", otherPage);
    }

    [Fact]
    public async Task Expenses_count_receipts_without_a_vehicle_and_the_csv_stops_formulas()
    {
        const string company = "Spend Expense Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@spend-expense8b.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@spend-expense8b.test");
        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "LLL822NW");
        var cara = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Cara", "Spendc", "0829100003");

        var e1 = await SpendFlow.AddAsync(app, companyId, "receipt", truck, cara, ownerId, 12, "Tolls", 250, null, "N1 Toll Plaza");
        var e2 = await SpendFlow.AddAsync(app, companyId, "receipt", null, null, ownerId, 9, "Meals", 180, null, "Wimpy", CaptureStatus.NeedsReview);
        var e3 = await SpendFlow.AddAsync(app, companyId, "receipt", truck, null, ownerId, 6, "Repairs and parts", 4500, null, "Truck Spares");
        var e4 = await SpendFlow.AddAsync(app, companyId, "receipt", truck, cara, ownerId, 4, "Tyres", 12000, null, "=cmd|calc");
        var e5 = await SpendFlow.AddAsync(app, companyId, "receipt", null, null, ownerId, 2, null, null, null, "Unknown");
        // Never counted: rejected, removed, and a fuel slip (it is on the Fuel spending page).
        await SpendFlow.AddAsync(app, companyId, "receipt", truck, cara, ownerId, 5, "Parking", 999, null, null, CaptureStatus.Rejected);
        await SpendFlow.AddAsync(app, companyId, "receipt", truck, cara, ownerId, 5, "Parking", 888, null, null, CaptureStatus.Removed);
        await SpendFlow.AddAsync(app, companyId, "fuel", truck, cara, ownerId, 5, "Diesel", 1234, 100);

        var page = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses?withFuel=0");
        Assert.Contains("data-total>R16 930.00<", page);
        Assert.Contains("data-average>R4 232.50<", page); // four receipts have an amount
        Assert.Contains("data-biggest>Tyres<", page);
        Assert.Contains("data-slips>5<", page);
        Assert.Contains("data-noamount", page);
        Assert.Contains("data-checking", page);
        Assert.Contains("data-nocategory", page);
        Assert.DoesNotContain("data-litres", page); // litres belong to fuel
        foreach (var never in new[] { "999.00", "888.00", "1 234.00" })
            Assert.DoesNotContain(never, page);
        Assert.Matches("(?s)data-group=\"Tyres\".*?data-amount>R12 000.00<", page);
        Assert.Matches("(?s)data-group=\"Repairs and parts\".*?data-amount>R4 500.00<", page);
        Assert.Matches("(?s)data-group=\"Tolls\".*?data-amount>R250.00<", page);
        Assert.Matches("(?s)data-group=\"Meals\".*?data-amount>R180.00<", page);
        Assert.Contains("data-group=\"No category\"", page);

        // A meal with no truck still counts, under No vehicle.
        var byVehicle = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses?withFuel=0&view=vehicle");
        Assert.Matches("(?s)data-group=\"0\".*?data-amount>R180.00<", byVehicle);
        Assert.Matches($"(?s)data-group=\"{truck}\".*?data-amount>R16 750.00<", byVehicle);
        var byDriver = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses?withFuel=0&view=driver");
        Assert.Matches($"(?s)data-group=\"{cara}\".*?data-amount>R12 250.00<", byDriver);

        // A category with spaces opens by its name.
        var detail = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses?withFuel=0&detail=Repairs%20and%20parts");
        Assert.Contains("data-detail", detail);
        Assert.Contains($"data-slip=\"{e3}\"", detail);
        Assert.Contains("Truck Spares", detail);
        Assert.DoesNotContain($"data-slip=\"{e1}\"", detail);

        // CSV: one line per counted receipt; a supplier that starts with = is not run as a formula; no amount stays empty.
        var csv = await SpendFlow.CsvAsync(owner, "/company/reports/expenses?handler=Csv&withFuel=0");
        var lines = SpendFlow.CsvLines(csv);
        Assert.Equal(string.Join(',', SpendCsv.ExpenseHeader), lines[0]);
        Assert.Equal(6, lines.Length);
        Assert.Contains($",LLL822NW,Cara Spendc,#{e1},Approved,Tolls,N1 Toll Plaza,250.00", csv);
        Assert.Contains($",,,#{e2},Being checked,Meals,Wimpy,180.00", csv);
        Assert.Contains($"#{e4},Approved,Tyres,'=cmd|calc,12000.00", csv);
        Assert.Contains($",,,#{e5},Approved,No category,Unknown,", csv);
        Assert.DoesNotContain(",=cmd", csv);
        Assert.DoesNotContain("1234", csv);
        var download = await owner.GetAsync("/company/reports/expenses?handler=Csv&withFuel=0");
        Assert.StartsWith("expenses-", download.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "");
    }

    [Fact]
    public async Task Both_reports_open_for_every_office_role_not_for_drivers_or_visitors_and_the_menu_and_home_have_them()
    {
        const string company = "Spend Roles Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@spend-roles8b.test");
        var viewer = await _s.AddUserAndLoginAsync(owner, "Viewer Spendr", "viewer@spend-roles8b.test", "Viewer");
        await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Dina", "Spendd", "0829100004");
        var driver = await _s.LoginAsync("0829100004", "driver1");

        // An empty report still opens and says why.
        foreach (var url in new[] { "/company/reports/fuel-spending", "/company/reports/expenses" })
        {
            var page = await FuelFlow.HtmlAsync(viewer, url);
            Assert.Contains("data-empty", page);
            Assert.Contains("data-ranges", page);
            Assert.Contains("href=\"/company/reports/fuel-spending\"", page); // the Reports menu
            Assert.Contains("href=\"/company/reports/expenses\"", page);
            Assert.Contains("href=\"/company/reports/fuel\"", page);
            var csv = await SpendFlow.CsvAsync(viewer, url + "?handler=Csv");
            Assert.Single(SpendFlow.CsvLines(csv)); // the header only
        }

        // The menu marks the page you are on, and only that one.
        var fuelPage = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending");
        Assert.Matches("class=\"dropdown-item tl-navlink active\"[^>]*href=\"/company/reports/fuel-spending\"", fuelPage);
        Assert.DoesNotMatch("class=\"dropdown-item tl-navlink active\"[^>]*href=\"/company/reports/fuel\"", fuelPage);
        var expensesPage = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses");
        Assert.Matches("class=\"dropdown-item tl-navlink active\"[^>]*href=\"/company/reports/expenses\"", expensesPage);

        // The home page cards are for everyone in the office.
        foreach (var who in new[] { owner, viewer })
        {
            var home = await FuelFlow.HtmlAsync(who, "/company");
            Assert.Contains("data-fuel-spending", home);
            Assert.Contains("data-expenses", home);
        }

        // Drivers and visitors do not open them.
        foreach (var url in new[] { "/company/reports/fuel-spending", "/company/reports/expenses", "/company/reports/expenses?handler=Csv", "/company/reports/fuel-spending?handler=Csv" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync(url)).StatusCode);
            var visitor = app.NewBrowser();
            var r = await visitor.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.Contains("/login", r.Headers.Location?.OriginalString ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // A vehicle id of another company is ignored, not an error; nonsense dates fall back to the last 90 days.
        Assert.Contains("data-empty", await FuelFlow.HtmlAsync(owner, "/company/reports/expenses?vehicleId=999999"));
        Assert.Contains("data-empty", await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending?from=nonsense&to=2026-13-45&view=other"));
    }
}

/// <summary>Part 8b: the sums, groups, months and date shortcuts without a database.</summary>
public class SpendCalcTests
{
    private static SpendLine L(int id, string? category, decimal? amount, decimal? litres = null, int month = 10, int day = 5,
        int? vehicleId = null, string vehicle = "", int? driverId = null, string? driver = null, bool checking = false) =>
        new(id, vehicleId, vehicle, driverId, driver, new DateOnly(2026, month, day),
            new DateTime(2026, month, day, 8, 0, 0, DateTimeKind.Utc), SpendCalc.CategoryOf(category), null, litres, amount, checking);

    [Fact]
    public void Totals_add_the_rand_and_litres_and_price_only_the_slips_that_have_both()
    {
        var lines = new List<SpendLine>
        {
            L(1, "Diesel", 8000, 400),
            L(2, "Diesel", 4000, 200, checking: true),
            L(3, "Oil", 450),
            L(4, "Diesel", null, 100),
        };
        var t = SpendCalc.Total(lines);
        Assert.Equal(4, t.Slips);
        Assert.Equal(1, t.Checking);
        Assert.Equal(1, t.NoAmount);
        Assert.Equal(12450m, t.Amount);
        Assert.Equal(700m, t.Litres);
        Assert.Equal(12000m, t.PricedAmount);
        Assert.Equal(600m, t.PricedLitres);
        Assert.Equal(20m, t.RandPerLitre);
        Assert.Equal(4150m, t.AveragePerSlip); // three slips have an amount
        Assert.Null(SpendCalc.Total(new List<SpendLine>()).RandPerLitre);
        Assert.Null(SpendCalc.Total(new List<SpendLine>()).AveragePerSlip);
    }

    [Fact]
    public void Categories_ignore_capitals_and_spaces_blank_ones_are_no_category_and_the_biggest_comes_first()
    {
        Assert.Equal("No category", SpendCalc.CategoryOf(null));
        Assert.Equal("No category", SpendCalc.CategoryOf("   "));
        Assert.Equal("Tolls", SpendCalc.CategoryOf(" Tolls "));

        var groups = SpendCalc.ByCategory(new List<SpendLine> { L(1, "Tolls", 100), L(2, "tolls", 150), L(3, "Meals", 400), L(4, null, 50) });
        Assert.Equal(new[] { "Meals", "Tolls", "No category" }, groups.Select(g => g.Name).ToArray());
        Assert.Equal(250m, groups[1].Totals.Amount);
        Assert.Equal(2, groups[1].Totals.Slips);
    }

    [Fact]
    public void Vehicles_and_drivers_group_by_id_with_zero_for_none()
    {
        var lines = new List<SpendLine>
        {
            L(1, "Tolls", 100, vehicleId: 7, vehicle: "AAA1", driverId: 3, driver: "Anna A"),
            L(2, "Tolls", 300, vehicleId: 7, vehicle: "AAA1"),
            L(3, "Meals", 50),
        };
        var vehicles = SpendCalc.ByVehicle(lines);
        Assert.Equal(new[] { "AAA1", "No vehicle" }, vehicles.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { "7", "0" }, vehicles.Select(g => g.Key).ToArray());
        var drivers = SpendCalc.ByDriver(lines);
        Assert.Equal(new[] { "No driver", "Anna A" }, drivers.Select(g => g.Name).ToArray()); // 350 against 100
        Assert.Equal("0", drivers[0].Key);
    }

    [Fact]
    public void Months_run_from_the_first_to_the_last_month_and_slips_without_an_amount_add_nothing()
    {
        var lines = new List<SpendLine>
        {
            L(1, "Tolls", 100, month: 9, day: 20),
            L(2, "Tolls", 50, month: 11, day: 3),
            L(3, "Tolls", null, month: 10, day: 3),
            L(4, "Meals", 70.456m, month: 11, day: 9),
        };
        var m = SpendCalc.Months(lines, new DateOnly(2026, 9, 15), new DateOnly(2026, 11, 20));
        Assert.Equal(new[] { "2026-09", "2026-10", "2026-11" }, m.Labels.ToArray());
        Assert.Equal(new[] { "Tolls", "Meals" }, m.Series.Select(s => s.Name).ToArray());
        Assert.Equal(new[] { 100m, 0m, 50m }, m.Series[0].Values.ToArray());
        Assert.Equal(new[] { 0m, 0m, 70.46m }, m.Series[1].Values.ToArray());

        // Across a year end, and capped at the latest 36 months.
        var year = SpendCalc.Months(new List<SpendLine>(), new DateOnly(2025, 11, 1), new DateOnly(2026, 2, 1));
        Assert.Equal(new[] { "2025-11", "2025-12", "2026-01", "2026-02" }, year.Labels.ToArray());
        var capped = SpendCalc.Months(new List<SpendLine>(), new DateOnly(2018, 1, 1), new DateOnly(2026, 11, 29));
        Assert.Equal(SpendCalc.MaxMonths, capped.Labels.Count);
        Assert.Equal("2026-11", capped.Labels[^1]);
        Assert.Equal("2023-12", capped.Labels[0]);
    }

    [Fact]
    public void Date_shortcuts_follow_today_and_the_percent_text_is_south_african()
    {
        var r = SpendCalc.Ranges(new DateOnly(2026, 11, 29));
        Assert.Equal(new[] { "This month", "Last month", "Last 90 days", "This year" }, r.Select(x => x.Label).ToArray());
        Assert.Equal((new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 29)), (r[0].From, r[0].To));
        Assert.Equal((new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), (r[1].From, r[1].To));
        Assert.Equal((new DateOnly(2026, 9, 1), new DateOnly(2026, 11, 29)), (r[2].From, r[2].To));
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 29)), (r[3].From, r[3].To));

        var january = SpendCalc.Ranges(new DateOnly(2026, 1, 15));
        Assert.Equal((new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31)), (january[1].From, january[1].To));

        Assert.Equal("25.0%", SpendCalc.Percent(25, 100));
        Assert.Equal("33.3%", SpendCalc.Percent(1, 3));
        Assert.Equal("–", SpendCalc.Percent(5, 0));
    }

    [Fact]
    public void The_csv_has_one_line_per_slip_with_dot_decimals_and_no_formulas()
    {
        var lines = new List<SpendLine>
        {
            L(1, "Diesel", 8000, 400, vehicleId: 1, vehicle: "AAA1", driverId: 1, driver: "Anna, A"),
            new SpendLine(2, null, "", null, null, new DateOnly(2026, 10, 6), DateTime.UtcNow, "Oil", "=evil", null, 450, true),
        };
        var fuel = SpendCsv.Build(new SpendResult(SpendKind.Fuel, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), lines));
        var rows = SpendFlow.CsvLines(fuel);
        Assert.Equal(3, rows.Length);
        Assert.Equal("2026-10-05,AAA1,\"Anna, A\",#1,Approved,Diesel,,400,8000.00,20.00", rows[1]);
        Assert.Equal("2026-10-06,,,#2,Being checked,Oil,'=evil,,450.00,", rows[2]);

        var expense = SpendCsv.Build(new SpendResult(SpendKind.Expense, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), lines));
        var expenseRows = SpendFlow.CsvLines(expense);
        Assert.Equal(string.Join(',', SpendCsv.ExpenseHeader), expenseRows[0]);
        Assert.Equal("2026-10-05,AAA1,\"Anna, A\",#1,Approved,Diesel,,8000.00", expenseRows[1]);
    }

    [Fact]
    public void The_two_reports_read_their_own_types_and_the_counting_rule_is_the_fuel_reports()
    {
        Assert.Equal("fuel", SpendReports.TypeKeyOf(SpendKind.Fuel));
        Assert.Equal("receipt", SpendReports.TypeKeyOf(SpendKind.Expense));
        Assert.Equal(new[] { CaptureStatus.NeedsReview, CaptureStatus.Approved }, FuelReports.Counted.ToArray());
    }
}
