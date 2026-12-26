using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Money;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>
/// Regular bills and sinking funds: what each costs a week, month and year, when it's next due, how much should be
/// set aside by now, and when it was last paid (from the ledger, when the bill names its account).
/// </summary>
public class BillsModel(CurrentPortfolio current, PersonalBillService bills, ChartOfAccountsService chart, ILogger<BillsModel> logger)
    : BooksPageModel(current, logger)
{
    public sealed class BillInput
    {
        public int BillId { get; set; }
        public string Name { get; set; } = "";
        public decimal? Amount { get; set; }
        public BillFrequency Frequency { get; set; } = BillFrequency.Monthly;
        public DateOnly? DueDate { get; set; }
        public int? AccountId { get; set; }
        public int? EveryMonths { get; set; }
        public int? CashAccountId { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public bool IsSinkingFund { get; set; }
        public bool IsActive { get; set; } = true;
    }

    [BindProperty] public BillInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public int? Edit { get; set; }

    public IReadOnlyList<BillStatus> Active { get; private set; } = [];
    public IReadOnlyList<PersonalBill> Inactive { get; private set; } = [];
    public IReadOnlyList<LedgerAccount> Accounts { get; private set; } = [];
    /// <summary>Bank accounts a bill can be paid from, for the cash calendar by account.</summary>
    public IReadOnlyList<LedgerAccount> CashAccounts { get; private set; } = [];

    public IEnumerable<BillStatus> Bills => Active.Where(b => !b.Bill.IsSinkingFund);
    public IEnumerable<BillStatus> SinkingFunds => Active.Where(b => b.Bill.IsSinkingFund);

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        await LoadAsync();
        if (Edit is > 0)
        {
            var b = (await bills.GetBillsAsync(PortfolioId)).FirstOrDefault(x => x.BillId == Edit);
            if (b is not null && !b.IsIncome && !b.IsTransfer && b.Frequency != BillFrequency.Once)
                Input = new BillInput
                {
                    BillId = b.BillId, Name = b.Name, Amount = b.Amount, Frequency = b.Frequency, DueDate = b.DueDate,
                    AccountId = b.AccountId, EveryMonths = b.EveryMonths, CashAccountId = b.CashAccountId,
                    StartDate = b.StartDate, EndDate = b.EndDate, IsSinkingFund = b.IsSinkingFund, IsActive = b.IsActive,
                };
        }
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        if (Input.Amount is null || Input.DueDate is null)
            return Done(ProcResult.Failed("Enter the amount and a due date."), "");
        var bill = new PersonalBill(Input.BillId, Input.Name, Input.Amount.Value, Input.Frequency, Input.DueDate.Value,
            Input.AccountId is > 0 ? Input.AccountId : null, Input.IsSinkingFund, Input.IsActive,
            EveryMonths: Input.Frequency == BillFrequency.EveryNMonths ? Input.EveryMonths : null,
            CashAccountId: Input.CashAccountId is > 0 ? Input.CashAccountId : null,
            StartDate: Input.StartDate, EndDate: Input.EndDate);
        var result = await RunAsync(() => bills.SaveAsync(PortfolioId, bill));
        current.ForgetMenu(PortfolioId);
        return Done(result, Input.BillId == 0 ? $"\"{Input.Name.Trim()}\" added." : $"\"{Input.Name.Trim()}\" saved.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => bills.DeleteAsync(PortfolioId, id));
        return Done(result, "Deleted.");
    }

    private async Task LoadAsync()
    {
        Active = (await bills.GetStatusAsync(PortfolioId, Today)).Where(s => !s.Bill.IsIncome && !s.Bill.IsTransfer && s.Bill.Frequency != BillFrequency.Once && !s.Bill.HasEnded(Today)).ToList();
        Inactive = (await bills.GetBillsAsync(PortfolioId)).Where(b => (!b.IsActive || b.HasEnded(Today)) && !b.IsIncome && !b.IsTransfer && b.Frequency != BillFrequency.Once).ToList();
        // Personal spending categories first, then expense accounts (some bills are deductible)
        var all = await chart.GetAccountsAsync(PortfolioId);
        var personal = PersonalSpendingRules.Categories(all, PersonalSpendingRules.Parent(all));
        var (likely, _) = CashCalendarRules.CashChoices(all);
        CashAccounts = likely;
        Accounts = [.. personal, .. all.Where(a => a.Type == "Expense" && !a.IsInactive && a.Postable != false).OrderBy(a => a.Number)];
    }
}
