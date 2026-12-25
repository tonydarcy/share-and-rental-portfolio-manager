using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Dashboard;
using PortfolioManager.Core.Money;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>
/// A financial independence (FIRE) calculator: how much invested is enough, and how many years until you get there.
/// Figures start from the site's own numbers (portfolio value, spending, pay and bills) and can be changed; nothing is saved.
/// </summary>
public class FireModel(CurrentPortfolio current, DashboardService dashboard, PersonalSpendingService spending, PersonalBillService bills,
    ILogger<FireModel> logger) : BooksPageModel(current, logger)
{
    [BindProperty(SupportsGet = true)] public decimal? Invested { get; set; }
    [BindProperty(SupportsGet = true)] public decimal? Spending { get; set; }
    [BindProperty(SupportsGet = true)] public decimal? Saving { get; set; }
    [BindProperty(SupportsGet = true)] public decimal? Return { get; set; }
    [BindProperty(SupportsGet = true)] public decimal? Rate { get; set; }

    public decimal Target { get; private set; }
    public IReadOnlyList<decimal> Path { get; private set; } = [];
    public int? Years { get; private set; }
    public bool UsedDefaults { get; private set; }

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        if (Invested is null || Spending is null || Saving is null)
        {
            UsedDefaults = true;
            Invested ??= Math.Round((await dashboard.GetValueAsync(PortfolioId)).TotalPortfolioValue, 0);
            var all = await bills.GetBillsAsync(PortfolioId);
            var active = all.Where(b => b.IsActive && !b.IsSinkingFund).ToList();
            var billsYear = active.Where(b => !b.IsIncome).Sum(b => PersonalBillRules.PerYear(b.Amount, b.Frequency));
            var incomeYear = active.Where(b => b.IsIncome).Sum(b => PersonalBillRules.PerYear(b.Amount, b.Frequency));
            // Last 12 months of personal spending; bills are added only if spending isn't being tracked yet
            var year = new SpendingPeriod(SpendingView.Month, Today.AddYears(-1).AddDays(1), Today);
            var spent = (await spending.GetAsync(PortfolioId, year)).Spent;
            Spending ??= Math.Round(spent > 0 ? spent : billsYear, 0);
            Saving ??= Math.Max(0, Math.Round(incomeYear - Spending.Value, 0));
        }
        Return ??= 4;
        Rate ??= 4;
        Target = FireRules.Target(Spending!.Value, Rate.Value);
        Path = FireRules.Path(Invested!.Value, Saving!.Value, Return.Value, Target);
        Years = FireRules.YearsToTarget(Path, Target);
    }
}
