using System.Net;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Reporting;

namespace TransLog.Tests;

/// <summary>Part 8b2: Expenses with the fuel included (and a pie chart), and the driver's My expenses.</summary>
public class Part8b2Tests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    [Fact]
    public async Task Expenses_include_the_fuel_by_default_with_a_switch_and_the_csv_follows()
    {
        const string company = "Spend All Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@spend-all8b2.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@spend-all8b2.test");
        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "MMM833NW");

        var tolls = await SpendFlow.AddAsync(app, companyId, "receipt", truck, null, ownerId, 12, "Tolls", 250, null, "N1 Toll Plaza");
        await SpendFlow.AddAsync(app, companyId, "receipt", null, null, ownerId, 9, "Meals", 150, null, "Wimpy", CaptureStatus.NeedsReview);
        var diesel = await SpendFlow.AddAsync(app, companyId, "fuel", truck, null, ownerId, 10, "Diesel", 800, 40, "Engen");
        await SpendFlow.AddAsync(app, companyId, "fuel", truck, null, ownerId, 5, "Petrol", 300, 15, "BP");
        await SpendFlow.AddAsync(app, companyId, "fuel", truck, null, ownerId, 5, "Diesel", 9999, 100, null, CaptureStatus.Rejected);

        // Fuel is in by default: 1 500 rand in four slips, 1 100 of it fuel; fuel categories are lines (and pie slices) of their own.
        var page = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses");
        Assert.Contains("data-total>R1 500.00<", page);
        Assert.Contains("data-slips>4<", page);
        Assert.Contains("data-fuelshare", page);
        Assert.Contains("R1 100.00", page);
        Assert.Contains("73.3%", page);
        Assert.Contains("data-fuel-toggle", page);
        Assert.Contains("id=\"chartCategory\"", page);
        Assert.Contains("\"name\":\"Diesel\"", page);
        Assert.Contains("\"name\":\"Tolls\"", page);
        Assert.Matches("(?s)data-group=\"Diesel\".*?data-amount>R800.00<", page);
        Assert.Matches("(?s)data-group=\"Petrol\".*?data-amount>R300.00<", page);
        Assert.Matches("(?s)data-group=\"Tolls\".*?data-amount>R250.00<", page);
        Assert.DoesNotContain("9 999.00", page);
        Assert.DoesNotContain("data-litres", page);

        // Expenses only leaves the fuel out and says so in every link.
        var only = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses?withFuel=0");
        Assert.Contains("data-total>R400.00<", only);
        Assert.DoesNotContain("data-group=\"Diesel\"", only);
        Assert.DoesNotContain("data-fuelshare", only);
        Assert.Contains("withFuel=0", only);

        // The CSV follows the switch: with fuel it has a Type column and litres; without it is the expense CSV.
        var csv = await SpendFlow.CsvAsync(owner, "/company/reports/expenses?handler=Csv");
        var lines = SpendFlow.CsvLines(csv);
        Assert.Equal(string.Join(',', SpendCsv.AllHeader), lines[0]);
        Assert.Equal(5, lines.Length);
        Assert.Contains($"#{diesel},Approved,Fuel,Diesel,Engen,40,800.00", csv);
        Assert.Contains($"#{tolls},Approved,Expense,Tolls,N1 Toll Plaza,,250.00", csv);
        var onlyCsv = SpendFlow.CsvLines(await SpendFlow.CsvAsync(owner, "/company/reports/expenses?handler=Csv&withFuel=0"));
        Assert.Equal(string.Join(',', SpendCsv.ExpenseHeader), onlyCsv[0]);
        Assert.Equal(3, onlyCsv.Length);

        // The Fuel spending page is unchanged: fuel only.
        var fuelPage = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending");
        Assert.Contains("data-total>R1 100.00<", fuelPage);
    }

    [Fact]
    public async Task Drivers_see_only_their_own_expenses_and_fuel_with_the_same_counting_rule()
    {
        const string company = "Spend Driver Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@spend-driver8b2.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@spend-driver8b2.test");
        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "NNN844NW");
        var anna = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Anna", "Expa", "0829100011");
        var ben = await Part5bFlow.AddDriverWithLoginAsync(app, owner, "Ben", "Expb", "0829100012");

        await SpendFlow.AddAsync(app, companyId, "receipt", truck, anna, ownerId, 3, "Tolls", 100, null, "N1 Toll Plaza");
        await SpendFlow.AddAsync(app, companyId, "fuel", truck, anna, ownerId, 4, "Diesel", 500, 25, "Engen");
        await SpendFlow.AddAsync(app, companyId, "receipt", null, anna, ownerId, 2, "Meals", 60, null, "Wimpy", CaptureStatus.NeedsReview);
        await SpendFlow.AddAsync(app, companyId, "receipt", truck, anna, ownerId, 2, "Parking", 555, null, null, CaptureStatus.Rejected);
        await SpendFlow.AddAsync(app, companyId, "receipt", truck, ben, ownerId, 3, "Parking", 777);
        await SpendFlow.AddAsync(app, companyId, "fuel", truck, ben, ownerId, 3, "Petrol", 999, 50);

        var annaPhone = await _s.LoginAsync("0829100011", "driver1");
        var page = await FuelFlow.HtmlAsync(annaPhone, "/driver/expenses");
        Assert.Contains("data-total>R660.00<", page);
        Assert.Contains("data-slips>3<", page);
        Assert.Contains("data-checking", page);
        Assert.Contains("data-checking-badge", page);
        Assert.Contains("data-fuelshare", page);
        Assert.Contains("id=\"chartCategory\"", page);
        Assert.Contains("spendChartData", page);
        Assert.Matches("(?s)data-group=\"Diesel\".*?data-amount>R500.00<", page);
        Assert.Matches("(?s)data-group=\"Meals\".*?data-amount>R60.00<", page);
        foreach (var never in new[] { "777.00", "999.00", "555.00", "Expb", "Parking", "Petrol" })
            Assert.DoesNotContain(never, page);

        var only = await FuelFlow.HtmlAsync(annaPhone, "/driver/expenses?withFuel=0");
        Assert.Contains("data-total>R160.00<", only);
        Assert.DoesNotContain("data-group=\"Diesel\"", only);

        // Another driver sees only his own.
        var benPhone = await _s.LoginAsync("0829100012", "driver1");
        var benPage = await FuelFlow.HtmlAsync(benPhone, "/driver/expenses");
        Assert.Contains("data-total>R1 776.00<", benPage);
        Assert.DoesNotContain("R660.00", benPage);

        // The driver home and menu have it; office users do not get the driver page.
        var home = await FuelFlow.HtmlAsync(benPhone, "/driver");
        Assert.Contains("data-my-expenses", home);
        Assert.Contains("href=\"/driver/expenses\"", home);
        var office = await owner.GetAsync("/driver/expenses");
        Assert.Equal(HttpStatusCode.NotFound, office.StatusCode);
    }

    [Fact]
    public void Fuel_slips_without_a_category_take_the_fuel_type_then_the_truck_then_plain_fuel()
    {
        Assert.Equal("Oil", SpendCalc.FuelCategoryOf("Oil", "{\"fuel_type\":\"Diesel\"}", "Petrol"));
        Assert.Equal("Diesel", SpendCalc.FuelCategoryOf(null, "{\"fuel_type\":\"Diesel 50ppm\"}", "Petrol"));
        Assert.Equal("Petrol", SpendCalc.FuelCategoryOf(" ", "{\"fuel_type\":\"ULP 95\"}", null));
        Assert.Equal("AdBlue", SpendCalc.FuelCategoryOf(null, "{\"fuel_type\":\"AdBlue\"}", "Diesel"));
        Assert.Equal("Diesel", SpendCalc.FuelCategoryOf(null, "{\"litres\":\"40\"}", "Diesel"));
        Assert.Equal("Diesel", SpendCalc.FuelCategoryOf(null, "not json", "Diesel"));
        Assert.Equal("Fuel", SpendCalc.FuelCategoryOf(null, null, "Other"));
        Assert.Equal("Fuel", SpendCalc.FuelCategoryOf(null, "{\"fuel_type\":\"mystery\"}", null));
    }

    [Fact]
    public async Task Old_fuel_slips_with_no_saved_category_show_under_their_fuel_type_on_the_pie_and_table()
    {
        const string company = "Spend Old Fuel Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@spend-old8b2.test");
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        var ownerId = await FuelFlow.UserIdAsync(app, "owner@spend-old8b2.test");
        var truck = await FuelFlow.AddVehicleAsync(app, companyId, "PPP855NW");
        var id = await SpendFlow.AddAsync(app, companyId, "fuel", truck, null, ownerId, 3, null, 1000, 50, "Engen");
        await Part5bFlow.InDbAsync(app, async db =>
        {
            var c = await db.Captures.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
            c.DataJson = "{\"fuel_type\":\"Diesel 50ppm\"}";
            await db.SaveChangesAsync();
            return 0;
        });

        var page = await FuelFlow.HtmlAsync(owner, "/company/reports/expenses");
        Assert.Contains("\"name\":\"Diesel\"", page);
        Assert.Matches("(?s)data-group=\"Diesel\".*?data-amount>R1 000.00<", page);
        Assert.DoesNotContain("data-group=\"No category\"", page);
        var fuelPage = await FuelFlow.HtmlAsync(owner, "/company/reports/fuel-spending");
        Assert.Matches("(?s)data-group=\"Diesel\".*?data-amount>R1 000.00<", fuelPage);
    }

    [Fact]
    public void All_reads_both_types_and_has_its_own_csv_header()
    {
        Assert.Equal(new[] { "fuel", "receipt" }, SpendReports.KeysOf(SpendKind.All));
        Assert.Equal(new[] { "fuel" }, SpendReports.KeysOf(SpendKind.Fuel));
        Assert.Equal(SpendCsv.AllHeader, SpendCsv.HeaderOf(SpendKind.All));

        var lines = new List<SpendLine>
        {
            new SpendLine(1, null, "", null, null, new DateOnly(2026, 10, 5), DateTime.UtcNow, "Diesel", null, 40, 800, false, true),
            new SpendLine(2, null, "", null, null, new DateOnly(2026, 10, 6), DateTime.UtcNow, "Tolls", null, null, 250, true),
        };
        var rows = SpendFlow.CsvLines(SpendCsv.Build(new SpendResult(SpendKind.All, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), lines)));
        Assert.Equal("2026-10-05,,,#1,Approved,Fuel,Diesel,,40,800.00", rows[1]);
        Assert.Equal("2026-10-06,,,#2,Being checked,Expense,Tolls,,,250.00", rows[2]);
    }
}
