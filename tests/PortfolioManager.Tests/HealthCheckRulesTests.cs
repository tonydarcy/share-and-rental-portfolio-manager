using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Tests;

/// <summary>The health check's ledger, rental and reconciliation checks, grouping and dismissing (made-up figures).</summary>
public class HealthCheckRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 26);
    private static readonly RentalProperty House = new(1, "1 Example St", null, 100, true, null);
    private static readonly RentalProperty Unit = new(2, "2/3 Sample Rd", null, 100, true, null);

    private static RentalPropertyYear Y(RentalProperty p, int year, Dictionary<string, decimal> amounts) => new(p, year, amounts, []);

    [Fact]
    public void Deductions_claimed_last_year_but_not_this_year_are_serious()
    {
        var last = new RentalSchedule(2026, [Y(House, 2026, new() { ["CapitalWorksEntered"] = 1000, ["DeclineInValue"] = 234.5m })]);
        var none = new RentalSchedule(2027, [Y(House, 2027, new() { ["GrossRent"] = 500 })]);
        var issue = Assert.Single(BooksHealthCheckService.DeductionGapIssues(last, none));
        Assert.True(issue.Serious);
        Assert.Equal(1234.5m, issue.Amount);
        var claimed = new RentalSchedule(2027, [Y(House, 2027, new() { ["CapitalWorksEntered"] = 1000 })]);
        Assert.Empty(BooksHealthCheckService.DeductionGapIssues(last, claimed));
    }

    [Fact]
    public void Weeks_rented_missing_is_one_line_a_year()
    {
        var s = new RentalSchedule(2026, [Y(House, 2026, new() { ["GrossRent"] = 1 }), Y(Unit, 2026, new() { ["GrossRent"] = 1 })]);
        var issue = Assert.Single(BooksHealthCheckService.RentalIssues(s, "2025-26"));
        Assert.Contains("1 Example St, 2/3 Sample Rd", issue.Message);
    }

    private static BooksHealthCheckService.SpecialBalance B(string name, decimal balance, string type = "Liability") => new(9, 2900, name, type, balance);

    [Fact]
    public void Clearing_accounts_not_at_nil_are_serious_over_1000()
    {
        Assert.True(Assert.Single(BooksHealthCheckService.ClearingIssues([B("Trade Clearing", -1500)], [])).Serious);
        Assert.False(Assert.Single(BooksHealthCheckService.ClearingIssues([B("Trade Clearing", -50)], [])).Serious);
        Assert.Empty(BooksHealthCheckService.ClearingIssues([B("Trade Clearing", 0), B("Loan", -50)], []));
    }

    [Fact]
    public void Suspense_equal_to_the_uncoded_lines_is_explained()
    {
        UnallocatedLine L(decimal a) => new(1, Today, "x", a);
        var issue = Assert.Single(BooksHealthCheckService.ClearingIssues([B("Bank Import Suspense", 300, "Asset")], [L(-200), L(-100)]));
        Assert.False(issue.Serious);
        Assert.Contains("2 uncoded bank lines", issue.Message);
    }

    [Fact]
    public void Borrowing_costs_left_after_a_loan_closed_are_flagged()
    {
        var issue = Assert.Single(BooksHealthCheckService.BorrowingCostIssues([B("Borrowing Costs", 123.45m, "Asset")]));
        Assert.Equal(123.45m, issue.Amount);
    }

    [Fact]
    public void No_lock_date_four_months_after_the_year_end_is_flagged()
    {
        Assert.Single(BooksHealthCheckService.LockIssues(null, Today));
        Assert.Empty(BooksHealthCheckService.LockIssues(new DateOnly(2026, 6, 30), Today));
        Assert.Empty(BooksHealthCheckService.LockIssues(null, new DateOnly(2026, 9, 1)));
    }

    [Fact]
    public void Broken_reconciliation_is_serious_and_unreconciled_bank_without_a_feed_is_minor()
    {
        BankRecStatus S(int id, DateOnly? last, params BankRecChange[] changes) => new(id, "Bank " + id, "cash", 100, last, 100, null, false, changes, Today);
        var issues = BooksHealthCheckService.ReconciliationIssues(
            [S(1, new(2026, 11, 30), new BankRecChange(1, "Deleted", 5, Today, "", -10)), S(2, null), S(3, null), S(4, new(2026, 10, 1))],
            new HashSet<int> { 3 }, Today).ToList();
        Assert.True(issues.Single(i => i.Message.StartsWith("Bank 1")).Serious);
        Assert.False(issues.Single(i => i.Message.StartsWith("Bank 2")).Serious);
        Assert.DoesNotContain(issues, i => i.Message.StartsWith("Bank 3"));
        Assert.Contains("last reconciled", issues.Single(i => i.Message.StartsWith("Bank 4")).Message);
    }

    [Fact]
    public void Dismissed_items_return_when_the_amount_changes()
    {
        var issue = new HealthIssue("Ledger", "Clearing has 50", "/x", Amount: 50, Key: "clearing|9");
        var dismissal = new HealthDismissal("clearing|9", 50, "Known timing difference", "me", DateTime.Now);
        var hidden = BooksHealthCheckService.Split([issue], [dismissal]);
        Assert.Empty(hidden.Issues);
        Assert.Single(hidden.Dismissed);
        var back = BooksHealthCheckService.Split([issue with { Amount = 60 }], [dismissal]);
        Assert.Single(back.Issues);
    }
}

/// <summary>Rental expenses in the ledger: categories, the profit and loss by property and the schedule check (made-up figures).</summary>
public class RentalLedgerTests
{
    private static readonly RentalProperty House = new(1, "1 Example St", null, 100, true, null, PayoutCode: "EX1");

    [Fact]
    public void Lines_take_their_category_from_the_description_or_the_account()
    {
        var accounts = new Dictionary<int, string> { [64] = "Insurance" };
        Assert.Equal("Interest", RentalLedgerService.CategoryOf(5, "Interest on loans", accounts));
        Assert.Equal("Sundry", RentalLedgerService.CategoryOf(5, "Sundry expense 3", accounts));
        Assert.Equal("GrossRent", RentalLedgerService.CategoryOf(5, "Rental income", accounts));
        Assert.Equal("Insurance", RentalLedgerService.CategoryOf(64, "AAMI", accounts));
        Assert.Null(RentalLedgerService.CategoryOf(99, "Something", accounts));
    }

    [Fact]
    public void Profit_and_loss_by_property_totals_each_column()
    {
        var pl = new PropertyProfitLoss(new(2026, 7, 1), new(2027, 6, 30), [House],
            [new(1, 44, 4400, "Rental Income", "Revenue", "GrossRent", 1000), new(1, 64, 6408, "Insurance", "Expense", "Insurance", 300)]);
        Assert.Equal(700m, pl.Profit(1));
        Assert.Equal(700m, pl.Profit(null));
    }

    [Fact]
    public void Amounts_typed_or_from_the_maintenance_log_are_named_reasons_not_differences()
    {
        var y = new RentalPropertyYear(House, 2027, new Dictionary<string, decimal> { ["Repairs"] = 200 }, [],
            new Dictionary<string, decimal> { ["Repairs"] = 450 });
        RentalDatedAmount[] dated = [new(1, new(2026, 8, 1), "Repairs", 150, "Agent statement"), new(1, new(2026, 9, 1), "Repairs", 300, "Maintenance log")];
        var reasons = RentalLedgerReasons.For(y, "Repairs", dated);
        // The ledger has only the agent statement's 150; the schedule has 200 typed + 450 dated
        var line = new RentalLedgerCheckLine(1, House.Address, "Repairs", "Repairs", 150, y.Amount("Repairs"), reasons);
        Assert.Equal(0m, line.Unexplained);
        Assert.Equal(2, reasons.Count);
        Assert.Equal(10m, (line with { Ledger = 160 }).Unexplained);
    }
}
