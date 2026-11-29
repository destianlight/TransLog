using Microsoft.AspNetCore.Mvc;
using TransLog.Web.Data;
using TransLog.Web.Reporting;

namespace TransLog.Web.Areas.CompanyArea.Pages.Reports;

/// <summary>
/// Expenses (Part 8b), for every office role: what was spent on Tolls, Accommodation, Meals, Repairs and parts, Tyres, Parking and
/// Cleaning from the expense receipts being checked or approved (removed and rejected slips never count). A receipt needs no vehicle.
/// </summary>
public class ExpensesModel(AppDbContext db, SpendReports reports) : SpendPageModel(db, reports, SpendKind.Expense)
{
    public override string Route => "/company/reports/expenses";

    public override string Title => "Expenses";

    public async Task OnGetAsync(string? from, string? to, int? vehicleId, string? view, string? detail) =>
        await LoadAsync(from, to, vehicleId, view, detail);

    public Task<IActionResult> OnGetCsvAsync(string? from, string? to, int? vehicleId) => CsvResultAsync(from, to, vehicleId);
}
