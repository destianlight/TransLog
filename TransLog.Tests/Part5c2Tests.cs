using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TransLog.Web.Captures;
using TransLog.Web.Data;

namespace TransLog.Tests;

/// <summary>Part 5c2: the number checks on real slips (sums, odometer, tank, price per litre) and the two 5c1 fixes.</summary>
public class Part5c2Tests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<int> VehicleAsync(string company, string plate, decimal? tank, int? odometer, int daysAgo)
    {
        var companyId = await ChecksFlow.CompanyIdAsync(app, company);
        return await Part5bFlow.InDbAsync(app, async db =>
        {
            var v = new Vehicle
            {
                CompanyId = companyId,
                RegistrationNo = plate,
                TankCapacity = tank,
                CurrentOdometer = odometer,
                CreatedAt = DateTime.UtcNow.AddDays(-daysAgo),
            };
            db.Vehicles.Add(v);
            await db.SaveChangesAsync();
            return v.Id;
        });
    }

    [Fact]
    public async Task A_fuel_slip_is_checked_against_its_sums_tank_and_the_last_odometer_reading()
    {
        const string company = "Numbers Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@numbers.test");
        var truck = await VehicleAsync(company, "NUM100GP", tank: 400m, odometer: 100000, daysAgo: 60);
        var today = ChecksFlow.TodaySa;

        // An earlier slip of the same truck: 120 000 km two days ago, all fine.
        var earlier = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600), vehicleId: truck);
        await ChecksFlow.MakeFuelAsync(app, earlier, new()
        {
            ["registration"] = "NUM100GP", ["litres"] = "300", ["price_per_litre"] = "20", ["amount"] = "6000",
            ["odometer"] = "120000", ["slip_date"] = Day(today.AddDays(-2)),
        }, today.AddDays(-2), 6000m, "E-1");
        await ChecksFlow.RunAsync(app, earlier);
        Assert.Empty(await ChecksFlow.FlagsAsync(app, earlier)); // 20 000 km since the vehicle page reading 60 days ago is fine

        // Today: 450 litres in a 400 litre tank, 450 × 20 is not 8 000, the odometer went back, no registration printed.
        var id = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600), vehicleId: truck);
        await ChecksFlow.MakeFuelAsync(app, id, new()
        {
            ["litres"] = "450", ["price_per_litre"] = "20", ["amount"] = "8000", ["odometer"] = "119000", ["slip_date"] = Day(today),
        }, today, 8000m, "T-1");
        await ChecksFlow.RunAsync(app, id);

        var flags = await ChecksFlow.FlagsAsync(app, id);
        Assert.Contains(flags, f => f.Rule == CheckRules.Sum && f.Message == "Litres × price per litre is R9 000.00, but the amount is R8 000.00.");
        Assert.Contains(flags, f => f.Rule == CheckRules.Tank && f.Message == "450 litres is more than the tank of NUM100GP (400 litres).");
        var odo = Assert.Single(flags, f => f.Rule == CheckRules.OdometerRule);
        Assert.Equal(earlier, odo.OtherCaptureId);
        Assert.Equal($"Odometer 119 000 km is lower than the last reading of 120 000 km (#{earlier} on {Day(today.AddDays(-2))}).", odo.Message);
        // Linked to a vehicle: a missing registration is only a note.
        var reg = Assert.Single(flags, f => f.Rule == CheckRules.Required && f.FieldKey == "registration");
        Assert.Equal(CheckLevel.Note, reg.Level);
        Assert.Equal("Vehicle registration was not read; the slip is linked to NUM100GP.", reg.Message);

        // The office list shows them; the odometer line links to the earlier slip.
        var r = await owner.GetAsync("/company/captures");
        var list = await r.Content.ReadAsStringAsync();
        Assert.Contains($"href=\"/company/captures?slip={earlier}\"", list);
        Assert.Contains("is more than the tank of NUM100GP", list);

        // Corrected values: the checks run again and the number lines go.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var c = await db.Captures.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
            c.Quantity = 400m;
            c.Odometer = 120900m;
            c.DataJson = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?>
            {
                ["registration"] = "NUM100GP", ["litres"] = "400", ["price_per_litre"] = "20", ["amount"] = "8000",
                ["odometer"] = "120900", ["slip_date"] = Day(today),
            });
            await scope.ServiceProvider.GetRequiredService<CaptureChecks>().RunAsync(c);
        }
        Assert.Empty(await ChecksFlow.FlagsAsync(app, id));
    }

    [Fact]
    public async Task The_price_per_litre_is_compared_with_the_usual_price_once_there_are_five_slips()
    {
        const string company = "Price Band Co";
        var owner = await _s.CompanyWithOwnerAsync(company, "owner@price-band.test");
        var today = ChecksFlow.TodaySa;

        async Task<int> SlipAsync(string price, int daysAgo, string refNo)
        {
            var id = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600));
            var litres = 100m;
            var amount = decimal.Parse(price, CultureInfo.InvariantCulture) * litres;
            await ChecksFlow.MakeFuelAsync(app, id, new()
            {
                ["registration"] = "PRICE1GP", ["litres"] = "100", ["price_per_litre"] = price,
                ["amount"] = amount.ToString(CultureInfo.InvariantCulture), ["odometer"] = "1000",
                ["slip_date"] = Day(today.AddDays(-daysAgo)), ["fuel_type"] = "Diesel",
            }, today.AddDays(-daysAgo), amount, refNo);
            await ChecksFlow.RunAsync(app, id);
            return id;
        }

        // Four slips: not enough to know the usual price, so even a far price is not flagged.
        foreach (var (p, ago, reference) in new[] { ("20.10", 3, "P1"), ("20.20", 5, "P2"), ("19.90", 8, "P3"), ("20.00", 12, "P4") })
            await SlipAsync(p, ago, reference);
        var early = await SlipAsync("26.00", 1, "P5");
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, early), f => f.Rule == CheckRules.Price);

        // A slip older than 30 days does not count; with five recent slips the usual price is known.
        await SlipAsync("40.00", 45, "OLD");
        var far = await SlipAsync("25.00", 0, "P6");
        var flag = Assert.Single(await ChecksFlow.FlagsAsync(app, far), f => f.Rule == CheckRules.Price);
        Assert.StartsWith("Price per litre R25.00 is far from the usual R20.", flag.Message);
        var near = await SlipAsync("21.50", 0, "P7");
        Assert.DoesNotContain(await ChecksFlow.FlagsAsync(app, near), f => f.Rule == CheckRules.Price);
    }

    [Fact]
    public async Task The_same_photo_read_anyway_shows_one_line_not_two()
    {
        var owner = await _s.CompanyWithOwnerAsync("One Line Co", "owner@one-line.test");
        var photo = TestJpeg.Fixed(1100, 1500);
        var first = await ChecksFlow.UploadAsync(owner, photo);
        var second = await ChecksFlow.UploadAsync(owner, photo);
        var today = ChecksFlow.TodaySa;
        foreach (var id in new[] { first, second })
        {
            await ChecksFlow.MakeFuelAsync(app, id, new()
            {
                ["registration"] = "ONE1GP", ["litres"] = "50", ["amount"] = "1000", ["odometer"] = "500", ["slip_date"] = Day(today),
                ["reference_no"] = "SAME-1",
            }, today, 1000m, "SAME-1");
        }
        await ChecksFlow.RunAsync(app, first);

        var flags = await ChecksFlow.FlagsAsync(app, second);
        var same = Assert.Single(flags, f => f.OtherCaptureId == first);
        Assert.Equal(CheckRules.SamePhoto, same.Rule);
        Assert.DoesNotContain(flags, f => f.Rule == CheckRules.SameSlip);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/company/captures")).StatusCode);
    }
}

/// <summary>Part 5c2: when the rules change, read slips are checked again once.</summary>
public class CheckAgainTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task Newer_rules_mark_read_slips_to_be_checked_again_once()
    {
        var owner = await new Scenario(app).CompanyWithOwnerAsync("Again Co", "owner@again.test");
        var id = await ChecksFlow.UploadAsync(owner, TestJpeg.Make(1200, 1600));
        var today = ChecksFlow.TodaySa;
        await ChecksFlow.MakeFuelAsync(app, id, new() { ["litres"] = "100", ["slip_date"] = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }, today, null, null);
        await ChecksFlow.RunAsync(app, id);
        Assert.NotNull((await AiFlow.LoadAsync(app.Services, id)).ChecksAt);

        // As if the site still ran the 5c1 rules.
        await Part5bFlow.InDbAsync(app, db => db.PlatformSettings.Where(x => x.Key == CaptureChecks.VersionKey)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.Value, "1")));
        Assert.True(await Part5bFlow.InDbAsync(app, db => CaptureChecks.CheckAgainWhenRulesChangedAsync(db)) >= 1);
        Assert.Null((await AiFlow.LoadAsync(app.Services, id)).ChecksAt);
        Assert.Equal(CaptureChecks.RulesVersion.ToString(CultureInfo.InvariantCulture), await Part5bFlow.InDbAsync(app, db => TransLog.Web.Ai.PlatformSettings.GetAsync(db, CaptureChecks.VersionKey)));
        Assert.Equal(0, await Part5bFlow.InDbAsync(app, db => CaptureChecks.CheckAgainWhenRulesChangedAsync(db)));

        // The worker's sweep checks it again.
        using (var scope = app.Services.CreateScope())
        {
            var job = scope.ServiceProvider.GetRequiredService<TransLog.Web.Ai.CaptureReader>();
            while (await job.CheckOldAsync(50) > 0)
            {
            }
        }
        Assert.NotNull((await AiFlow.LoadAsync(app.Services, id)).ChecksAt);
    }
}

/// <summary>Part 5c2: the number rules without the database.</summary>
public class NumberRuleTests
{
    [Fact]
    public void Litres_times_price_must_be_the_amount()
    {
        Assert.Null(CheckRules.SumFlag(412.5m, 20m, 8250m));
        Assert.Null(CheckRules.SumFlag(412.5m, 20m, 8250.90m));     // within R1
        Assert.Null(CheckRules.SumFlag(412.5m, 20m, 8300m));        // within 1%
        Assert.NotNull(CheckRules.SumFlag(412.5m, 20m, 8400m));
        Assert.Null(CheckRules.SumFlag(null, 20m, 8400m));          // a value missing: not checked
        Assert.Null(CheckRules.SumFlag(412.5m, null, 8400m));
    }

    [Fact]
    public void Vat_and_weights()
    {
        Assert.Null(CheckRules.VatFlag(150m, 1150m));
        Assert.Null(CheckRules.VatFlag(150.40m, 1150m));
        Assert.Equal("VAT is R160.00, but 15% VAT in R1 150.00 is R150.00.", CheckRules.VatFlag(160m, 1150m)!.Message);
        Assert.Null(CheckRules.VatFlag(0m, 1150m));                 // zero-rated
        Assert.Null(CheckRules.VatFlag(null, 1150m));

        Assert.Null(CheckRules.WeightFlag(40000m, 15000m, 25000m));
        Assert.Null(CheckRules.WeightFlag(40000m, 15000m, 25150m)); // within 0.5% of the gross (200 kg)
        Assert.Equal("Gross 40 000 kg − tare 15 000 kg is 25 000 kg, but the net is 24 000 kg.",
            CheckRules.WeightFlag(40000m, 15000m, 24000m)!.Message);
        Assert.Null(CheckRules.WeightFlag(null, 15000m, 24000m));
    }

    [Fact]
    public void Odometer_against_the_last_reading()
    {
        var day = new DateOnly(2026, 11, 28);
        var last = new OdoReading(120000m, new DateOnly(2026, 11, 25), 7);
        Assert.Null(CheckRules.OdometerFlag(124000m, day, last, "odometer"));       // 4 000 km in 3 days
        Assert.Null(CheckRules.OdometerFlag(120000m, day, last, "odometer"));       // same reading
        Assert.Null(CheckRules.OdometerFlag(124000m, day, null, "odometer"));       // nothing to compare with
        var back = CheckRules.OdometerFlag(119999m, day, last, "odometer")!;
        Assert.Equal("Odometer 119 999 km is lower than the last reading of 120 000 km (#7 on 2026-11-25).", back.Message);
        Assert.Equal(7, back.OtherCaptureId);
        Assert.Equal("Odometer went up 5 000 km in 3 days since the last reading (#7 on 2026-11-25); more than 1 500 km a day.",
            CheckRules.OdometerFlag(125000m, day, last, "odometer")!.Message);
        // The same day counts as one day.
        Assert.NotNull(CheckRules.OdometerFlag(121600m, last.Day, last, "odometer"));
        Assert.Contains("the vehicle page, 2026-11-01",
            CheckRules.OdometerFlag(99000m, day, new OdoReading(100000m, new DateOnly(2026, 11, 1), null), "odometer")!.Message);
    }

    [Fact]
    public void Tank_and_price_per_litre()
    {
        Assert.Null(CheckRules.TankFlag(420m, 400m, "ABC1GP"));    // within 5%
        Assert.NotNull(CheckRules.TankFlag(421m, 400m, "ABC1GP"));
        Assert.Null(CheckRules.TankFlag(900m, null, "ABC1GP"));    // tank not filled in

        Assert.Equal(20m, CheckRules.PricePerLitre(20m, 100m, 3000m));   // printed wins
        Assert.Equal(25m, CheckRules.PricePerLitre(null, 100m, 2500m));  // worked out
        Assert.Null(CheckRules.PricePerLitre(null, null, 2500m));

        var recent = new[] { 20m, 20.2m, 19.8m, 20.1m };
        Assert.Null(CheckRules.PriceFlag(30m, recent));                   // only 4 slips
        recent = [20m, 20.2m, 19.8m, 20.1m, 19.9m];
        Assert.Equal(20m, CheckRules.Median(recent));
        Assert.Null(CheckRules.PriceFlag(22.9m, recent));
        Assert.Equal("Price per litre R23.10 is far from the usual R20.00 (last 30 days).", CheckRules.PriceFlag(23.1m, recent)!.Message);
        Assert.Equal(20.05m, CheckRules.Median(new[] { 20m, 20.1m }));
    }

    [Fact]
    public void A_missing_registration_is_a_note_when_the_slip_has_a_vehicle()
    {
        var fields = new List<TransLog.Web.Ai.PromptField> { new() { Key = "registration", Label = "Vehicle registration", Required = true } };
        var none = new Dictionary<string, string?>();
        Assert.Equal(CheckLevel.Check, Assert.Single(CheckRules.RequiredFlags(fields, none)).Level);
        var note = Assert.Single(CheckRules.RequiredFlags(fields, none, "KKK666NW"));
        Assert.Equal(CheckLevel.Note, note.Level);
        Assert.Equal("Vehicle registration was not read; the slip is linked to KKK666NW.", note.Message);
        Assert.Equal("R8 250.75", CheckRules.Rand(8250.75m));
    }
}
