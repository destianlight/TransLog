using Microsoft.AspNetCore.Mvc;
using TransLog.Web.Data;
using TransLog.Web.Reporting;

namespace TransLog.Web.Areas.CompanyArea.Pages.Reports;

/// <summary>
/// Expenses (Part 8b, fuel included from 8b2), for every office role: what was spent on Tolls, Accommodation, Meals, Repairs and parts,
/// Tyres, Parking and Cleaning from the expense receipts being checked or approved, and ("Include fuel", on by default) on Diesel,
/// Petrol, AdBlue and Oil from the fuel slips. Removed and rejected slips never count. A receipt needs no vehicle.
/// </summary>
public class ExpensesModel(AppDbContext db, SpendReports reports) : SpendPageModel(db, reports, SpendKind.Expense)
{
    public override string Route => "/company/reports/expenses";

    public override string Title => "Expenses";

    public override bool CanToggleFuel => true;

    public async Task OnGetAsync(string? from, string? to, int? vehicleId, string? view, string? detail, string? withFuel)
    {
        Kind = FuelOn(withFuel) ? SpendKind.All : SpendKind.Expense;
        await LoadAsync(from, to, vehicleId, view, detail);
    }

    public Task<IActionResult> OnGetCsvAsync(string? from, string? to, int? vehicleId, string? withFuel)
    {
        Kind = FuelOn(withFuel) ? SpendKind.All : SpendKind.Expense;
        return CsvResultAsync(from, to, vehicleId);
    }

    /// <summary>Fuel is included unless the address says withFuel=0 (or false, or no).</summary>
    public static bool FuelOn(string? withFuel) =>
        !(withFuel is "0" || string.Equals(withFuel, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(withFuel, "no", StringComparison.OrdinalIgnoreCase));
}
