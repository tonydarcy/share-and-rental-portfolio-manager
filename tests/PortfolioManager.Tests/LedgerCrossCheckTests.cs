using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Tests;

public class LedgerCrossCheckTests
{
    [Fact]
    public void A_cash_page_balance_that_matches_the_ledger_is_fine() =>
        Assert.Empty(LedgerCrossCheckService.CashIssues([new RegisterBalance("Cash page", "CBA Everyday", 1000.40m, 1000m)]));

    [Fact]
    public void A_cash_page_balance_that_differs_is_reported_with_both_figures()
    {
        var issue = Assert.Single(LedgerCrossCheckService.CashIssues([new RegisterBalance("Cash page", "CBA Everyday", 1500m, 1000m)]));
        Assert.Contains("CBA Everyday", issue.Message);
        Assert.Contains("difference", issue.Message);
        Assert.StartsWith("/Cash/Index?account=CBA%20Everyday", issue.Link);
    }

    [Fact]
    public void A_register_that_differs_links_to_its_own_page()
    {
        var issues = LedgerCrossCheckService.RegisterIssues([
            new RegisterBalance("Term deposits and bonds", "Term deposits", 50000m, 40000m),
            new RegisterBalance("Stock on hand", "Inventory", 10m, 10m),
        ]).ToList();
        Assert.Equal("/Debt/FixedIncome", Assert.Single(issues).Link);
    }

    [Fact]
    public void Rent_in_the_rent_ledger_and_on_an_agent_statement_in_one_month_is_flagged()
    {
        var dated = new[]
        {
            new RentalDatedAmount(7, new DateOnly(2026, 3, 2), RentalCategories.GrossRent, 600m, "Rent ledger"),
            new RentalDatedAmount(7, new DateOnly(2026, 3, 31), RentalCategories.GrossRent, 2400m, "Agent statement"),
            new RentalDatedAmount(7, new DateOnly(2026, 4, 30), RentalCategories.GrossRent, 2400m, "Agent statement"),
        };
        var issue = Assert.Single(LedgerCrossCheckService.DoubleRentIssues(dated, new Dictionary<int, string> { [7] = "12 Smith St" }));
        Assert.Contains("12 Smith St, Mar 2026", issue.Message);
        Assert.True(issue.Serious);
    }
}
