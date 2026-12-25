using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Money;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>Savings goals: progress, when each will be reached at the weekly amount, and what's needed to hit its date.</summary>
public class GoalsModel(CurrentPortfolio current, SavingsGoalService goals, ChartOfAccountsService chart, ILogger<GoalsModel> logger)
    : BooksPageModel(current, logger)
{
    public sealed class GoalInput
    {
        public int GoalId { get; set; }
        public string Name { get; set; } = "";
        public decimal? Target { get; set; }
        public decimal? Saved { get; set; }
        public int? AccountId { get; set; }
        public decimal? Weekly { get; set; }
        public DateOnly? TargetDate { get; set; }
    }

    [BindProperty] public GoalInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public int? Edit { get; set; }
    public IReadOnlyList<GoalProgress> Goals { get; private set; } = [];
    public IReadOnlyList<LedgerAccount> Accounts { get; private set; } = [];

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        Goals = await goals.GetProgressAsync(PortfolioId, Today);
        var (likely, others) = CashCalendarRules.CashChoices(await chart.GetAccountsAsync(PortfolioId));
        Accounts = [.. likely, .. others.Where(a => a.Type == "Asset")];
        if (Goals.FirstOrDefault(g => g.Goal.GoalId == Edit)?.Goal is { } g)
            Input = new GoalInput { GoalId = g.GoalId, Name = g.Name, Target = g.Target, Saved = g.Saved, AccountId = g.AccountId, Weekly = g.Weekly, TargetDate = g.TargetDate };
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        if (Input.Target is null)
            return Done(ProcResult.Failed("Enter the target amount."), "");
        var goal = new SavingsGoal(Input.GoalId, Input.Name, Input.Target.Value, Input.Saved ?? 0, Input.AccountId is > 0 ? Input.AccountId : null,
            Input.Weekly ?? 0, Input.TargetDate);
        var result = await RunAsync(() => goals.SaveAsync(PortfolioId, goal));
        current.ForgetMenu(PortfolioId);
        return Done(result, $"\"{Input.Name.Trim()}\" saved.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        return Done(await RunAsync(() => goals.DeleteAsync(PortfolioId, id)), "Deleted.");
    }
}
