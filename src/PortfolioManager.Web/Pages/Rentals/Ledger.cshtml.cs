using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.TaxWork;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Rentals;

/// <summary>
/// Rental expenses in the ledger: the profit and loss by property for a year, a check of it against the rental schedule,
/// which ledger account each rental category posts to, and moving past entries off 5400.
/// </summary>
public class LedgerModel(CurrentPortfolio current, RentalService rentals, RentalLedgerService ledger, ChartOfAccountsService chart)
    : RentalYearPageModel(current, rentals)
{
    public PropertyProfitLoss? ProfitLoss { get; private set; }
    public IReadOnlyList<RentalLedgerCheckLine> Check { get; private set; } = [];
    public IReadOnlyList<RentalCategoryAccount> Accounts { get; private set; } = [];
    public IReadOnlyList<LedgerAccount> ExpenseAccounts { get; private set; } = [];
    public IReadOnlyList<RentalMoveLine> Preview { get; private set; } = [];
    public IReadOnlyList<RentalUnmapped> Unmapped { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync(allProperties: true))
            return Page();
        var id = Portfolio!.PortfolioId;
        ProfitLoss = await ledger.ProfitByPropertyAsync(id, FinancialYearDates.Start(Year), FinancialYearDates.End(Year));
        Check = await ledger.CheckAsync(id, Year);
        Accounts = await ledger.GetAccountsAsync(id);
        ExpenseAccounts = (await chart.GetAccountsAsync(id)).Where(a => a.Type == "Expense" && !a.IsInactive).OrderBy(a => a.Number).ToList();
        if (Accounts.Count > 0)
        {
            Preview = await ledger.MoveAsync(id, back: false, preview: true);
            Unmapped = await ledger.UnmappedAsync(id);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAccountAsync(string category, int? accountId)
    {
        if (!await LoadAsync())
            return RedirectToPage();
        var r = await ledger.SaveAccountAsync(Portfolio!.PortfolioId, category, accountId);
        Message = r.Ok ? "Saved. New rental entries post there; move past entries below to match." : r.Error;
        return RedirectToPage(new { fy = Fy });
    }

    public async Task<IActionResult> OnPostMoveAsync(bool back)
    {
        if (!await LoadAsync())
            return RedirectToPage();
        var moved = await ledger.MoveAsync(Portfolio!.PortfolioId, back, preview: false);
        var locked = moved.Sum(m => m.Locked);
        Message = $"Moved {moved.Sum(m => m.Lines)} lines{(back ? " back to 5400" : "")}. Totals and net profit are unchanged."
            + (locked > 0 ? $" {locked} lines in the locked period were left where they are." : "");
        return RedirectToPage(new { fy = Fy });
    }
}

/// <summary>The financial year's first and last days, for the selected portfolio's region.</summary>
public static class FinancialYearDates
{
    public static DateOnly Start(int year) => PortfolioManager.Core.Tax.FinancialYear.StartDate(year);
    public static DateOnly End(int year) => PortfolioManager.Core.Tax.FinancialYear.EndDate(year);
}
