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
    public IReadOnlyList<LedgerAccount> LikelyAccounts { get; private set; } = [];
    public IReadOnlyList<LedgerAccount> OtherAccounts { get; private set; } = [];
    public IReadOnlyList<int> Chosen { get; private set; } = [];
    /// <summary>Money coming in, and one-off amounts in or out (regular bills live on the Bills page).</summary>
    public IReadOnlyList<PersonalBill> Items { get; private set; } = [];
    public int BillCount { get; private set; }

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        Chosen = await calendar.GetAccountIdsAsync(PortfolioId);
        (LikelyAccounts, OtherAccounts) = CashCalendarRules.CashChoices(await chart.GetAccountsAsync(PortfolioId));
        var all = await bills.GetBillsAsync(PortfolioId);
        Items = all.Where(b => b.IsIncome || b.Frequency == BillFrequency.Once).OrderBy(b => b.Frequency == BillFrequency.Once).ThenBy(b => b.DueDate).ToList();
        BillCount = all.Count(b => !b.IsIncome && b.IsActive && !b.IsSinkingFund && b.Frequency != BillFrequency.Once);
        Report = await calendar.BuildAsync(PortfolioId, Today);
    }

    public async Task<IActionResult> OnPostAccountsAsync(int[] accountIds)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => calendar.SaveAccountsAsync(PortfolioId, accountIds));
        return Done(result, "Opening cash accounts saved.");
    }

    public async Task<IActionResult> OnPostItemAsync(string? name, decimal? amount, BillFrequency frequency, DateOnly? dueDate, string? direction)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        if (amount is null || dueDate is null)
            return Done(ProcResult.Failed("Enter the amount and the date."), "");
        var income = direction != "out";
        var result = await RunAsync(() => bills.SaveAsync(PortfolioId,
            new PersonalBill(0, name ?? "", amount.Value, frequency, dueDate.Value, null, false, true, IsIncome: income)));
        current.ForgetMenu(PortfolioId);
        var where = !income && frequency != BillFrequency.Once ? " It's a regular bill, so it's on the Bills page." : "";
        return Done(result, $"\"{name?.Trim()}\" added.{where}");
    }

    public async Task<IActionResult> OnPostDeleteItemAsync(int id)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => bills.DeleteAsync(PortfolioId, id));
        return Done(result, "Deleted.");
    }
}
