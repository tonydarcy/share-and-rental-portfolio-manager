using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Money;
using PortfolioManager.Core.Regions;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>
/// Personal spending: what was spent in each category this week or month, against a monthly budget. Categories are
/// equity accounts under 3900 Personal spending, so none of it reaches the profit and loss or the tax return.
/// </summary>
public class SpendingModel(CurrentPortfolio current, PersonalSpendingService spending, ILogger<SpendingModel> logger)
    : BooksPageModel(current, logger)
{
    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Date { get; set; }

    /// <summary>Posted as Monthly[accountId].</summary>
    [BindProperty] public Dictionary<int, decimal?> Monthly { get; set; } = [];

    public SpendingReport? Report { get; private set; }
    public SpendingView Mode => string.Equals(View, "week", StringComparison.OrdinalIgnoreCase) ? SpendingView.Week : SpendingView.Month;
    public SpendingPeriod Period => PersonalSpendingRules.Period(Mode, Date ?? Today);
    public bool EditingBudget { get; private set; }

    public async Task OnGetAsync(bool budget = false)
    {
        if (!await LoadPortfolioAsync())
            return;
        EditingBudget = budget && CanEdit;
        Report = await spending.GetAsync(PortfolioId, Period, RegionSettings.Current.YearStart);
    }

    public async Task<IActionResult> OnPostSetUpAsync()
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => spending.SetUpAsync(PortfolioId));
        current.ForgetMenu(PortfolioId); // the Money menu shows once this is set up
        return Done(result, "Personal spending categories added. Code bank transactions to them on the Unallocated transactions page.", Route());
    }

    public async Task<IActionResult> OnPostAddCategoryAsync(string? name)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => spending.AddCategoryAsync(PortfolioId, name));
        return Done(result, $"Category \"{name?.Trim()}\" added.", Route());
    }

    public async Task<IActionResult> OnPostBudgetAsync(int year)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var result = await RunAsync(() => spending.SaveBudgetAsync(PortfolioId, year, Monthly));
        return Done(result, "Budget saved.", Route());
    }

    private object Route() => new { view = View, date = Date?.ToString("yyyy-MM-dd") };
}
