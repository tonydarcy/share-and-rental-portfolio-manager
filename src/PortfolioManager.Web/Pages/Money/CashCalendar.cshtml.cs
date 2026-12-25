using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Money;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>
/// The next 60 days of cash: today's balance of the chosen bank accounts, plus money coming in (net pay, rent) and the
/// bills on the Bills and sinking funds page, day by day.
/// </summary>
public class CashCalendarModel(CurrentPortfolio current, CashCalendarService calendar, PersonalBillService bills,
    ChartOfAccountsService chart, ILogger<CashCalendarModel> logger) : BooksPageModel(current, logger)
{
    public CashCalendarReport? Report { get; private set; }
    public IReadOnlyList<AccountChoice> AccountChoices { get; private set; } = [];
    public IReadOnlyList<int> Chosen { get; private set; } = [];
    public IReadOnlyList<PersonalBill> Income { get; private set; } = [];
    public int BillCount { get; private set; }

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        Chosen = await calendar.GetAccountIdsAsync(PortfolioId);
        AccountChoices = await chart.GetImportAccountsAsync(PortfolioId);
        var all = await bills.GetBillsAsync(PortfolioId);
        Income = all.Where(b => b.IsIncome).ToList();
        BillCount = all.Count(b => !b.IsIncome && b.IsActive && !b.IsSinkingFund);
        Report = await calendar.BuildAsync(PortfolioId, Today);
    }

    public async Task<IActionResult> OnPostAccountsAsync(int[] accountIds)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => calendar.SaveAccountsAsync(PortfolioId, accountIds));
        return Done(result, "Opening cash accounts saved.");
    }

    public async Task<IActionResult> OnPostIncomeAsync(string? name, decimal? amount, BillFrequency frequency, DateOnly? dueDate)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        if (amount is null || dueDate is null)
            return Done(ProcResult.Failed("Enter the amount and the next date it comes in."), "");
        var result = await RunAsync(() => bills.SaveAsync(PortfolioId,
            new PersonalBill(0, name ?? "", amount.Value, frequency, dueDate.Value, null, false, true, IsIncome: true)));
        return Done(result, $"\"{name?.Trim()}\" added.");
    }

    public async Task<IActionResult> OnPostDeleteIncomeAsync(int id)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => bills.DeleteAsync(PortfolioId, id));
        return Done(result, "Deleted.");
    }
}
