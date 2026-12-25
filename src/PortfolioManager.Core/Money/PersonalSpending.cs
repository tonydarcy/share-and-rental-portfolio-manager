using Dapper;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Regions;
using PortfolioManager.Core.Tax;

namespace PortfolioManager.Core.Money;

/// <summary>Whether the spending page shows a week or a calendar month.</summary>
public enum SpendingView { Week, Month }

/// <summary>One spending period: its first and last day.</summary>
public sealed record SpendingPeriod(SpendingView View, DateOnly From, DateOnly To)
{
    public string Label => View == SpendingView.Week
        ? $"Week of {From:d MMM yyyy}"
        : From.ToString("MMMM yyyy");

    public SpendingPeriod Previous => PersonalSpendingRules.Period(View, From.AddDays(-1));
    public SpendingPeriod Next => PersonalSpendingRules.Period(View, To.AddDays(1));
}

/// <summary>One spending category's figures for a period.</summary>
public sealed record SpendingLine(int AccountId, int Number, string Name, decimal Spent, decimal PreviousSpent, decimal MonthlyBudget, decimal Budget)
{
    /// <summary>What is left of the budget; negative when over.</summary>
    public decimal Left => Budget - Spent;
    public bool Over => Budget > 0 && Spent > Budget;
}

/// <summary>The spending page: the categories and their figures for one period.</summary>
public sealed record SpendingReport(SpendingPeriod Period, LedgerAccount? Parent, IReadOnlyList<SpendingLine> Lines, int BudgetYear)
{
    public bool IsSetUp => Parent is not null;
    public decimal Spent => Lines.Sum(l => l.Spent);
    public decimal PreviousSpent => Lines.Sum(l => l.PreviousSpent);
    public decimal Budget => Lines.Sum(l => l.Budget);
}

/// <summary>
/// Personal spending categories are equity accounts (drawings) under one parent account, so they never reach the
/// profit and loss, the tax workpapers or the tax return: personal spending isn't deductible. Bank lines are coded to
/// them with the usual allocation and rules, and the spending page compares them with a simple monthly budget.
/// </summary>
public static class PersonalSpendingRules
{
    public const int ParentNumber = 3900;
    public const string ParentName = "Personal spending";
    public const string BudgetName = "Personal spending";

    /// <summary>Categories added by "Set up personal spending". Names already in the chart are skipped.</summary>
    public static readonly IReadOnlyList<string> StarterCategories =
    [
        "Groceries",
        "Eating out and takeaway",
        "Fuel and transport",
        "Home utilities and phone",
        "Personal insurance",
        "Health and medical",
        "Subscriptions and memberships",
        "Clothing and personal care",
        "Entertainment and holidays",
        "Gifts",
        "Household and furniture",
        "Other personal spending",
    ];

    /// <summary>The week (Monday to Sunday) or calendar month holding the date.</summary>
    public static SpendingPeriod Period(SpendingView view, DateOnly date)
    {
        if (view == SpendingView.Month)
        {
            var first = new DateOnly(date.Year, date.Month, 1);
            return new(view, first, first.AddMonths(1).AddDays(-1));
        }
        var monday = date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        return new(view, monday, monday.AddDays(6));
    }

    /// <summary>The portfolio's own equity account numbered 3900, which holds the categories.</summary>
    public static LedgerAccount? Parent(IReadOnlyList<LedgerAccount> accounts) =>
        accounts.FirstOrDefault(a => a.Number == ParentNumber && a.Type == "Equity" && !a.IsSystem);

    /// <summary>The categories: every active account under the parent, at any depth.</summary>
    public static IReadOnlyList<LedgerAccount> Categories(IReadOnlyList<LedgerAccount> accounts, LedgerAccount? parent)
    {
        if (parent is null)
            return [];
        var ids = new HashSet<int> { parent.AccountId };
        var found = new List<LedgerAccount>();
        bool added;
        do
        {
            added = false;
            foreach (var a in accounts)
                if (a.ParentId is { } p && ids.Contains(p) && ids.Add(a.AccountId))
                {
                    found.Add(a);
                    added = true;
                }
        } while (added);
        return found.Where(a => !a.IsInactive).OrderBy(a => a.Number).ToList();
    }

    /// <summary>The month's budget for a month, or a week's share of it (a year of months spread over 52 weeks).</summary>
    public static decimal PeriodBudget(SpendingView view, decimal monthly) =>
        view == SpendingView.Month ? monthly : Math.Round(monthly * 12m / 52m, 2, MidpointRounding.AwayFromZero);

    /// <summary>Which of the financial year's months (0 to 11) the date falls in.</summary>
    public static int MonthIndex(DateOnly date, YearStart? start = null)
    {
        var first = FinancialYear.StartDate(FinancialYear.EndYearFor(date, start), start);
        return (date.Year - first.Year) * 12 + date.Month - first.Month;
    }

    /// <summary>
    /// The budget lines to save: the year's other accounts kept as they are, and each category's monthly figure in
    /// all twelve months (or left out when blank or zero).
    /// </summary>
    public static Dictionary<int, decimal[]> MergeBudget(BudgetAmounts existing, IEnumerable<int> categoryIds, IReadOnlyDictionary<int, decimal?> monthly)
    {
        var categories = categoryIds.ToHashSet();
        var result = existing.ByAccount.Where(a => !categories.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Value);
        foreach (var (id, amount) in monthly)
            if (categories.Contains(id) && amount is > 0)
                result[id] = Enumerable.Repeat(Math.Round(amount.Value, 2), 12).ToArray();
        return result;
    }
}

/// <summary>Personal spending categories, what was spent in each, and their budget.</summary>
public sealed class PersonalSpendingService(IDbConnectionFactory db, ChartOfAccountsService chart, BudgetService budgets)
{
    public async Task<SpendingReport> GetAsync(int portfolioId, SpendingPeriod period, YearStart? start = null)
    {
        var accounts = await chart.GetAccountsAsync(portfolioId);
        var parent = PersonalSpendingRules.Parent(accounts);
        var year = FinancialYear.EndYearFor(period.From, start);
        var categories = PersonalSpendingRules.Categories(accounts, parent);
        if (categories.Count == 0)
            return new SpendingReport(period, parent, [], year);

        var previous = period.Previous;
        var ids = categories.Select(c => c.AccountId).ToList();
        await using var con = db.Create();
        var rows = await con.QueryAsync<(int AccountId, decimal Now, decimal Before)>("""
            SELECT L.iAccountID,
                   SUM(CASE WHEN J.dtmTransactionDate >= @from THEN ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0) ELSE 0 END),
                   SUM(CASE WHEN J.dtmTransactionDate < @from THEN ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0) ELSE 0 END)
            FROM tblJournalLines L
            JOIN tblJournal J ON J.iJournalID = L.iJournalID
            WHERE J.iUserID = @portfolioId AND L.iAccountID IN @ids AND J.dtmTransactionDate BETWEEN @prevFrom AND @to
            GROUP BY L.iAccountID
            """, new
        {
            portfolioId, ids,
            from = period.From.ToDateTime(TimeOnly.MinValue),
            to = period.To.ToDateTime(TimeOnly.MinValue),
            prevFrom = previous.From.ToDateTime(TimeOnly.MinValue),
        });
        var spent = rows.ToDictionary(r => r.AccountId);

        var budget = (await budgets.GetBudgetsAsync(portfolioId))
            .FirstOrDefault(b => b.Year == year && b.TrackingOptionId is null && b.Name == PersonalSpendingRules.BudgetName);
        var amounts = budget is null ? new BudgetAmounts(new Dictionary<int, decimal[]>()) : await budgets.GetAmountsAsync(portfolioId, budget.BudgetId);
        var month = PersonalSpendingRules.MonthIndex(period.From, start);

        var lines = categories.Select(c =>
        {
            var monthly = amounts.ByAccount.TryGetValue(c.AccountId, out var m) && month is >= 0 and < 12 ? m[month] : 0;
            spent.TryGetValue(c.AccountId, out var s);
            return new SpendingLine(c.AccountId, c.Number, c.Name, s.Now, s.Before, monthly, PersonalSpendingRules.PeriodBudget(period.View, monthly));
        }).ToList();
        return new SpendingReport(period, parent, lines, year);
    }

    /// <summary>Adds the parent account (3900 Personal spending) if it's missing, then the starter categories not already in the chart.</summary>
    public async Task<ProcResult> SetUpAsync(int portfolioId)
    {
        var accounts = await chart.GetAccountsAsync(portfolioId);
        var parent = PersonalSpendingRules.Parent(accounts);
        if (parent is null)
        {
            if (accounts.Any(a => a.Number == PersonalSpendingRules.ParentNumber))
                return ProcResult.Failed($"Account {PersonalSpendingRules.ParentNumber} is already used for something else. Renumber it in the chart of accounts first.");
            var made = await chart.AddAsync(portfolioId, new AccountInput
            {
                Number = PersonalSpendingRules.ParentNumber,
                Name = PersonalSpendingRules.ParentName,
                Type = "Equity",
            });
            if (!made.Ok)
                return ProcResult.Failed(made.Error!);
            accounts = await chart.GetAccountsAsync(portfolioId);
            parent = PersonalSpendingRules.Parent(accounts);
            if (parent is null)
                return ProcResult.Failed("The Personal spending account couldn't be added.");
        }
        foreach (var name in PersonalSpendingRules.StarterCategories)
        {
            if (accounts.Any(a => a.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)))
                continue;
            var result = await AddCategoryAsync(portfolioId, name, accounts, parent);
            if (!result.Ok)
                return result;
            accounts = await chart.GetAccountsAsync(portfolioId);
        }
        return ProcResult.Success();
    }

    public async Task<ProcResult> AddCategoryAsync(int portfolioId, string? name)
    {
        var accounts = await chart.GetAccountsAsync(portfolioId);
        var parent = PersonalSpendingRules.Parent(accounts);
        return parent is null
            ? ProcResult.Failed("Set up personal spending first.")
            : await AddCategoryAsync(portfolioId, name, accounts, parent);
    }

    private async Task<ProcResult> AddCategoryAsync(int portfolioId, string? name, IReadOnlyList<LedgerAccount> accounts, LedgerAccount parent)
    {
        var number = AccountTypes.NextNumber(accounts, parent, "Equity");
        if (number is null)
            return ProcResult.Failed("There are no free account numbers left under Personal spending.");
        var made = await chart.AddAsync(portfolioId, new AccountInput { Number = number, Name = name?.Trim() ?? "", Type = "Equity", ParentId = parent.AccountId });
        return made.Ok ? ProcResult.Success() : ProcResult.Failed(made.Error!);
    }

    /// <summary>Saves each category's monthly budget into the year's "Personal spending" budget, adding the budget if needed.</summary>
    public async Task<ProcResult> SaveBudgetAsync(int portfolioId, int year, IReadOnlyDictionary<int, decimal?> monthly)
    {
        if (monthly.Values.Any(v => v is < 0))
            return ProcResult.Failed("Budgets can't be negative.");
        var accounts = await chart.GetAccountsAsync(portfolioId);
        var categories = PersonalSpendingRules.Categories(accounts, PersonalSpendingRules.Parent(accounts)).Select(c => c.AccountId).ToList();
        if (categories.Count == 0)
            return ProcResult.Failed("Set up personal spending first.");

        var budget = (await budgets.GetBudgetsAsync(portfolioId))
            .FirstOrDefault(b => b.Year == year && b.TrackingOptionId is null && b.Name == PersonalSpendingRules.BudgetName);
        int budgetId;
        if (budget is null)
        {
            var added = await budgets.SaveBudgetAsync(portfolioId, 0, PersonalSpendingRules.BudgetName, year, null);
            if (!added.Ok || added.Id is null)
                return added.Ok ? ProcResult.Failed("The budget couldn't be added.") : added;
            budgetId = added.Id.Value;
        }
        else
            budgetId = budget.BudgetId;

        var existing = await budgets.GetAmountsAsync(portfolioId, budgetId);
        return await budgets.SaveAmountsAsync(portfolioId, budgetId, PersonalSpendingRules.MergeBudget(existing, categories, monthly));
    }
}
