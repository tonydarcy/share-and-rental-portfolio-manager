using System.Text;
using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.Tax;
using PortfolioManager.Core.TaxWork;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Reports;

public class TaxableIncomeModel(CurrentPortfolio current, TaxableIncomeService income, CgtDiscountService cgt, RentalService rentals) : PeriodReportModel
{
    public PortfolioSummary? Portfolio { get; private set; }
    public TaxableIncomeReport Report { get; private set; } = TaxableIncomeService.Map(null, []);
    public CgtReturnReport? CapitalGains { get; private set; }

    /// <summary>Item 21 rental schedules, for a financial year only (the schedule is yearly).</summary>
    public RentalSchedule Rentals { get; private set; } = RentalSchedule.None;

    public async Task OnGetAsync()
    {
        ResolvePeriod();
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return;

        Report = await income.GetAsync(Portfolio.PortfolioId, Period.From, Period.To);
        CapitalGains = await cgt.GetReturnAsync(Portfolio.PortfolioId, Portfolio.EntityType, Period);
        if (Period.FinancialYear is { } year)
            Rentals = await rentals.GetYearAsync(Portfolio.PortfolioId, year);
    }

    public async Task<IActionResult> OnGetCsvAsync()
    {
        ResolvePeriod();
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return NotFound();

        var rep = await income.GetAsync(Portfolio.PortfolioId, Period.From, Period.To);
        var cg = await cgt.GetReturnAsync(Portfolio.PortfolioId, Portfolio.EntityType, Period);
        var csv = TaxReportCsv.FormatTaxableIncome(rep, cg);
        var fileName = $"taxable-income-{Portfolio.PortfolioId}-{Period.From:yyyyMMdd}-{Period.To:yyyyMMdd}.csv";
        return File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", fileName);
    }
}
