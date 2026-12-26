using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Rentals;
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
    public void Rent_received_for_a_property_with_agent_statements_is_flagged_as_not_on_the_schedule()
    {
        RentalProperty Property(int id, string? code) => new(id, $"{id} Smith St", null, 100, true, null) { PayoutCode = code };
        var tenancies = new[]
        {
            new Tenancy(1, 7, "Lee", null, null, new DateOnly(2025, 9, 1), null, 550, "Week", null, null, null, null, null),
            new Tenancy(2, 8, "Kim", null, null, new DateOnly(2025, 9, 1), null, 550, "Week", null, null, null, null, null),
        };
        var payments = new[] { new RentPayment(1, 1, new DateOnly(2026, 3, 2), 2200, null), new RentPayment(2, 2, new DateOnly(2026, 3, 2), 2200, null) };
        var issue = Assert.Single(LedgerCrossCheckService.RentLedgerOnlyIssues([Property(7, "7SMITH"), Property(8, null)], tenancies, payments, new DateOnly(2025, 7, 1)));
        Assert.Contains("7 Smith St", issue.Message);
        Assert.Contains("7SMITH", issue.Message);
    }
}
