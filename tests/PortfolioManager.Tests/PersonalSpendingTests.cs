using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Money;
using PortfolioManager.Core.Portfolios;

namespace PortfolioManager.Tests;

public class PersonalSpendingTests
{
    private static LedgerAccount Account(int id, int number, string name, string type = "Equity", int? parent = null, int owner = 5, bool? postable = true) =>
        new(id, number, name, type, null, owner, "", parent, postable);

    [Fact]
    public void Week_runs_Monday_to_Sunday()
    {
        var p = PersonalSpendingRules.Period(SpendingView.Week, new DateOnly(2026, 12, 25)); // a Friday
        Assert.Equal(new DateOnly(2026, 12, 21), p.From);
        Assert.Equal(new DateOnly(2026, 12, 27), p.To);
        Assert.Equal(new DateOnly(2026, 12, 14), p.Previous.From);
        Assert.Equal(new DateOnly(2026, 12, 28), p.Next.From);
    }

    [Fact]
    public void Month_is_the_calendar_month()
    {
        var p = PersonalSpendingRules.Period(SpendingView.Month, new DateOnly(2027, 2, 14));
        Assert.Equal(new DateOnly(2027, 2, 1), p.From);
        Assert.Equal(new DateOnly(2027, 2, 28), p.To);
        Assert.Equal(new DateOnly(2027, 1, 1), p.Previous.From);
    }

    [Fact]
    public void Categories_are_the_active_accounts_under_3900_at_any_depth()
    {
        var accounts = new List<LedgerAccount>
        {
            Account(1, 3900, "Personal spending"),
            Account(2, 3901, "Groceries", parent: 1),
            Account(3, 3902, "Fuel", parent: 1, postable: false),
            Account(4, 3903, "Pets", parent: 1),
            Account(5, 3904, "Vet", parent: 4),
            Account(6, 6100, "Bank fees", "Expense"),
        };
        var parent = PersonalSpendingRules.Parent(accounts);
        Assert.Equal(1, parent!.AccountId);
        Assert.Equal([2, 4, 5], PersonalSpendingRules.Categories(accounts, parent).Select(a => a.AccountId));
    }

    [Fact]
    public void A_system_or_non_equity_3900_is_not_the_parent()
    {
        Assert.Null(PersonalSpendingRules.Parent([Account(1, 3900, "Shared", owner: 0)]));
        Assert.Null(PersonalSpendingRules.Parent([Account(1, 3900, "Something", "Expense")]));
    }

    [Fact]
    public void A_week_gets_a_52nd_of_a_year_of_monthly_budgets()
    {
        Assert.Equal(600m, PersonalSpendingRules.PeriodBudget(SpendingView.Month, 600));
        Assert.Equal(138.46m, PersonalSpendingRules.PeriodBudget(SpendingView.Week, 600));
    }

    [Fact]
    public void Month_index_follows_the_financial_year()
    {
        Assert.Equal(0, PersonalSpendingRules.MonthIndex(new DateOnly(2026, 7, 3)));
        Assert.Equal(5, PersonalSpendingRules.MonthIndex(new DateOnly(2026, 12, 25)));
        Assert.Equal(11, PersonalSpendingRules.MonthIndex(new DateOnly(2027, 6, 30)));
    }

    [Fact]
    public void Saving_the_budget_keeps_other_accounts_and_drops_blanks()
    {
        var existing = new BudgetAmounts(new Dictionary<int, decimal[]>
        {
            [10] = Enumerable.Repeat(50m, 12).ToArray(),
            [2] = Enumerable.Repeat(99m, 12).ToArray(),
            [4] = Enumerable.Repeat(20m, 12).ToArray(),
        });
        var merged = PersonalSpendingRules.MergeBudget(existing, [2, 4], new Dictionary<int, decimal?> { [2] = 600m, [4] = null, [99] = 5m });
        Assert.Equal(50m, merged[10][0]);
        Assert.All(merged[2], v => Assert.Equal(600m, v));
        Assert.False(merged.ContainsKey(4));
        Assert.False(merged.ContainsKey(99));
    }

    [Fact]
    public void Line_shows_what_is_left_and_when_it_is_over()
    {
        var line = new SpendingLine(1, 3901, "Groceries", 150, 120, 600, 138.46m);
        Assert.True(line.Over);
        Assert.Equal(-11.54m, line.Left);
        Assert.False((line with { Budget = 0 }).Over);
    }

    [Fact]
    public void Money_menu_shows_once_personal_spending_is_set_up()
    {
        var plain = new MenuUsage(false, false, false, "Individual", null, null);
        Assert.False(MenuAreas.ShowsAutomatically(MenuArea.Money, plain));
        Assert.True(MenuAreas.ShowsAutomatically(MenuArea.Money, plain with { HasMoney = true }));
        Assert.True(MenuAreas.Shows(MenuArea.Money, plain with { PortfolioChoices = "Money=on" }));
    }
}
