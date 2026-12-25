using PortfolioManager.Core.Money;
using PortfolioManager.Core.Regions;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>The Money overview: this month's spending, bills due soon, the cash calendar's low point, goals and net worth, plus a getting-started list.</summary>
public class IndexModel(CurrentPortfolio current, PersonalSpendingService spending, PersonalBillService bills, CashCalendarService cash,
    SavingsGoalService goals, NetWorthService netWorth, ILogger<IndexModel> logger) : BooksPageModel(current, logger)
{
    public sealed record Step(string Text, string Page, bool Done);

    public SpendingReport? Spending { get; private set; }
    public IReadOnlyList<BillStatus> DueSoon { get; private set; } = [];
    public CashCalendarReport? Cash { get; private set; }
    public IReadOnlyList<GoalProgress> Goals { get; private set; } = [];
    public NetWorthSnapshot? Latest { get; private set; }
    public NetWorthSnapshot? Before { get; private set; }
    public IReadOnlyList<Step> Steps { get; private set; } = [];
    public bool AllDone => Steps.All(s => s.Done);

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        Spending = await spending.GetAsync(PortfolioId, PersonalSpendingRules.Period(SpendingView.Month, Today), RegionSettings.Current.YearStart);
        var all = await bills.GetBillsAsync(PortfolioId);
        var status = await bills.GetStatusAsync(PortfolioId, Today);
        DueSoon = status.Where(s => !s.Bill.IsIncome && !s.Bill.IsSinkingFund && s.Bill.Frequency != BillFrequency.Once && s.DaysUntilDue <= 14 && !s.PaidThisCycle)
            .OrderBy(s => s.NextDue).Take(6).ToList();
        var accountIds = await cash.GetAccountIdsAsync(PortfolioId);
        Cash = await cash.BuildAsync(PortfolioId, Today);
        Goals = await goals.GetProgressAsync(PortfolioId, Today);
        var snaps = await netWorth.GetSnapshotsAsync(PortfolioId);
        Latest = snaps.Count > 0 ? snaps[^1] : null;
        Before = snaps.Count > 1 ? snaps[^2] : null;

        Steps =
        [
            new("Set up personal spending categories", "/Money/Spending", Spending.IsSetUp),
            new("Code your bank transactions to them", "/Accounting/Unallocated", Spending.Spent != 0 || Spending.PreviousSpent != 0),
            new("Add your regular bills", "/Money/Bills", all.Any(b => !b.IsIncome && b.Frequency != BillFrequency.Once)),
            new("Tick your cash accounts and add your pay on the cash calendar", "/Money/CashCalendar", accountIds.Count > 0 && all.Any(b => b.IsIncome)),
            new("Set a savings goal", "/Money/Goals", Goals.Count > 0),
            new("Take a net worth snapshot", "/Money/NetWorth", Latest is not null),
        ];
    }
}
