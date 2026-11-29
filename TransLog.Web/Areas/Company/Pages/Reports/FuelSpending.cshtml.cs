using Microsoft.AspNetCore.Mvc;
using TransLog.Web.Data;
using TransLog.Web.Reporting;

namespace TransLog.Web.Areas.CompanyArea.Pages.Reports;

/// <summary>
/// Fuel spending (Part 8b), for every office role: what was spent on Diesel, Petrol, AdBlue and Oil from the fuel slips being
/// checked or approved (removed and rejected slips never count). The km per litre figures stay on the Fuel report.
/// </summary>
public class FuelSpendingModel(AppDbContext db, SpendReports reports) : SpendPageModel(db, reports, SpendKind.Fuel)
{
    public override string Route => "/company/reports/fuel-spending";

    public override string Title => "Fuel spending";

    public async Task OnGetAsync(string? from, string? to, int? vehicleId, string? view, string? detail) =>
        await LoadAsync(from, to, vehicleId, view, detail);

    public Task<IActionResult> OnGetCsvAsync(string? from, string? to, int? vehicleId) => CsvResultAsync(from, to, vehicleId);
}
