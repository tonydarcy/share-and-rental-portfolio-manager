using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Money;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>
/// The next 30 days to six months of cash: today's balance of the chosen bank accounts, plus money coming in (net pay,
/// rent) and the bills on the Bills and sinking funds page, day by day. Each account can be shown on its own, with
/// transfers between accounts, since together they can look fine while one runs short.
/// </summary>
public class CashCalendarModel(CurrentPortfolio current, CashCalendarService calendar, PersonalBillService bills,
    ChartOfAccountsService chart, ILogger<CashCalendarModel> logger) : BooksPageModel(current, logger)
{
    [BindProperty(SupportsGet = true)] public int Days { get; set; } = CashCalendarRules.DefaultDays;
    /// <summary>The account shown in the day list (0 or missing: all accounts together; -1: items not linked to an account).</summary>
    [BindProperty(SupportsGet = true)] public int? Account { get; set; }

    public CashCalendarReport? Report { get; private set; }
    /// <summary>The calendar the day list shows: the total, or one account's.</summary>
    public CashCalendarReport? Shown { get; private set; }
    public IReadOnlyList<(int AccountId, CashCalendarReport Report)> ByAccount { get; private set; } = [];
    public IReadOnlyDictionary<int, string> AccountNames { get; private set; } = new Dictionary<int, string>();
    public string AccountName(int? id) => id is null or 0 ? "Not linked to an account" : AccountNames.TryGetValue(id.Value, out var n) ? n : $"Account {id}";
    public IReadOnlyList<LedgerAccount> LikelyAccounts { get; private set; } = [];
    public IReadOnlyList<LedgerAccount> OtherAccounts { get; private set; } = [];
    public IReadOnlyList<int> Chosen { get; private set; } = [];
    /// <summary>Money coming in, and one-off amounts in or out (regular bills live on the Bills page).</summary>
    public IReadOnlyList<PersonalBill> Items { get; private set; } = [];
    public int BillCount { get; private set; }
    /// <summary>The item being changed (?edit=id), whose values fill the form.</summary>
    [BindProperty(SupportsGet = true, Name = "edit")] public int? EditId { get; set; }
    public PersonalBill? Editing { get; private set; }

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        Chosen = await calendar.GetAccountIdsAsync(PortfolioId);
        var chartAccounts = await chart.GetAccountsAsync(PortfolioId);
        AccountNames = chartAccounts.ToDictionary(a => a.AccountId, a => a.Name);
        (LikelyAccounts, OtherAccounts) = CashCalendarRules.CashChoices(chartAccounts);
        if (!CashCalendarRules.DayChoices.Contains(Days))
            Days = CashCalendarRules.DefaultDays;
        var all = await bills.GetBillsAsync(PortfolioId);
        Items = all.Where(b => b.IsIncome || b.IsTransfer || b.Frequency == BillFrequency.Once).OrderBy(b => b.Frequency == BillFrequency.Once).ThenBy(b => b.DueDate).ToList();
        Editing = EditId is > 0 ? Items.FirstOrDefault(b => b.BillId == EditId) : null;
        BillCount = all.Count(b => !b.IsIncome && !b.IsTransfer && b.IsActive && !b.IsSinkingFund && b.Frequency != BillFrequency.Once);
        Report = await calendar.BuildAsync(PortfolioId, Today, Days);
        ByAccount = await calendar.BuildByAccountAsync(PortfolioId, Today, Days);
        var key = Account == -1 ? 0 : Account ?? 0;
        Shown = Account is null or 0 ? Report : ByAccount.FirstOrDefault(a => a.AccountId == key).Report ?? Report;
        if (Shown == Report)
            Account = null;
    }

    public async Task<IActionResult> OnPostAccountsAsync(int[] accountIds)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => calendar.SaveAccountsAsync(PortfolioId, accountIds));
        return Done(result, "Opening cash accounts saved.");
    }

    public async Task<IActionResult> OnPostItemAsync(string? name, decimal? amount, BillFrequency frequency, DateOnly? dueDate, string? direction,
        int? everyMonths, int? cashAccountId, int? toAccountId, DateOnly? startDate, DateOnly? endDate, int id = 0)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        if (amount is null || dueDate is null)
            return Done(ProcResult.Failed("Enter the amount and the date."), "");
        var transfer = direction == "transfer";
        if (transfer && (cashAccountId is not > 0 || toAccountId is not > 0))
            return Done(ProcResult.Failed("Choose the account the transfer comes from and the one it goes to."), "");
        var income = direction == "in";
        // A change keeps what the form doesn't show (the ledger account, switched on or off)
        var stored = id > 0 ? (await bills.GetBillsAsync(PortfolioId)).FirstOrDefault(b => b.BillId == id) : null;
        if (id > 0 && stored is null)
            return Done(ProcResult.Failed("That item isn't in this portfolio."), "");
        var once = frequency == BillFrequency.Once;
        var result = await RunAsync(() => bills.SaveAsync(PortfolioId,
            new PersonalBill(id, name ?? "", amount.Value, frequency, dueDate.Value, stored?.AccountId, false, stored?.IsActive ?? true, IsIncome: income,
                EveryMonths: frequency == BillFrequency.EveryNMonths ? everyMonths : null,
                CashAccountId: cashAccountId is > 0 ? cashAccountId : null,
                ToAccountId: transfer ? toAccountId : null,
                StartDate: once ? null : startDate, EndDate: once ? null : endDate)));
        current.ForgetMenu(PortfolioId);
        var where = !income && !transfer && !once ? " It's a regular bill, so it's on the Bills page." : "";
        return Done(result, $"\"{name?.Trim()}\" {(id > 0 ? "saved" : "added")}.{where}");
    }

    public async Task<IActionResult> OnPostDeleteItemAsync(int id)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => bills.DeleteAsync(PortfolioId, id));
        return Done(result, "Deleted.");
    }
}
