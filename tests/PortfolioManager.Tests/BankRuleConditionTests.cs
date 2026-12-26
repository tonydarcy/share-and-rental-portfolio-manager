using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.BankFeeds;
using PortfolioManager.Core.Debt;
using PortfolioManager.Core.Payouts;

namespace PortfolioManager.Tests;

/// <summary>Bank account and property conditions on rules, recoding lines, account balances and the health check (made-up data).</summary>
public class BankRuleConditionTests
{
    private static UnallocatedLine Line(decimal amount, int? bank, string text = "INTEREST CHARGED", string? batch = "b1") =>
        new(10, new DateOnly(2026, 3, 1), text, amount, bank, bank is null ? null : $"Bank {bank}", batch);

    private static AllocationRule Rule(int? bank = null, string? property = null, string? field = null, int account = 5) =>
        new(1, "INTEREST CHARGED", RuleDirection.Any, account, "Interest", null, 0, BankAccountId: bank, PropertyCode: property, RentalField: field);

    [Fact]
    public void Rule_limited_to_a_bank_account_only_matches_lines_from_it()
    {
        var rule = Rule(bank: 7);
        Assert.True(rule.Matches(Line(-100, 7)));
        Assert.Equal("Different bank account", rule.MatchReason(Line(-100, 8)));
        Assert.Equal("Bank account not known for this line", rule.MatchReason(Line(-100, null)));
        Assert.True(Rule().Matches(Line(-100, 8)));
    }

    [Fact]
    public void Property_rule_needs_no_account_and_makes_a_rental_entry_for_the_whole_line()
    {
        var rule = Rule(property: "1EX", field: "InterestOnLoans", account: 0);
        Assert.True(rule.IsRental);
        Assert.True(rule.Matches(Line(-812.40m, 7)));
        var (entry, error) = RentalRule.Entry(rule, Line(-812.40m, 7));
        Assert.Null(error);
        Assert.Equal("1EX", entry!.PropertyCode);
        Assert.Equal(812.40m, entry.Expenses);
        Assert.Equal(-812.40m, entry.Net);
        Assert.Equal(new DateTime(2026, 3, 1), entry.Date);
    }

    [Fact]
    public void Property_rule_refuses_the_wrong_direction()
    {
        var (entry, error) = RentalRule.Entry(Rule(property: "1EX", field: "Rent received"), Line(-50, 7));
        Assert.Null(entry);
        Assert.Contains("must be a deposit", error);
    }

    [Theory]
    [InlineData("InterestOnLoans", "dblInterestOnLoansExpenseAmount")]
    [InlineData("rent received", "dblRentalIncomeAmount")]
    [InlineData("dblPropertyAgentFeesAndCommissionExpenseAmount", "dblPropertyAgentFeesAndCommissionExpenseAmount")]
    public void Rental_amounts_are_found_by_key_label_or_column(string name, string column) =>
        Assert.Equal(column, RentalRule.Field(name)!.Column);

    [Fact]
    public void Unallocated_rows_carry_bank_account_and_batch()
    {
        var rows = new[]
        {
            new Dictionary<string, object?> { ["iJournalLineID"] = 3, ["dtmTransactionDate"] = new DateTime(2026, 1, 2), ["strDescription"] = "X", ["Amount"] = 5m,
                ["iBankAccountID"] = 42, ["strBankAccountName"] = "Everyday", ["strBatchID"] = "abc" },
            new Dictionary<string, object?> { ["iJournalLineID"] = 4, ["dtmTransactionDate"] = new DateTime(2026, 1, 2), ["strDescription"] = "Y", ["Amount"] = 5m },
        };
        var lines = BankImportService.MapUnallocated(rows);
        Assert.Equal((42, "Everyday", "abc"), (lines[0].BankAccountId!.Value, lines[0].BankAccountName, lines[0].BatchId));
        Assert.Null(lines[1].BankAccountId);
    }

    [Fact]
    public void Undo_item_remembers_the_rental_entry()
    {
        Assert.Equal(55, BankUndoService.RentalPayoutId("""{"suspenseLineId":1,"allocationJournalId":2,"rentalPayoutId":55}"""));
        Assert.Null(BankUndoService.RentalPayoutId("""{"suspenseLineId":1,"allocationJournalId":2,"rentalPayoutId":null}"""));
        Assert.Null(BankUndoService.RentalPayoutId(null));
    }

    [Fact]
    public void Running_balance_starts_from_the_opening_balance()
    {
        var lines = AccountTransactionsService.Running(100m,
        [
            (1, 1, new DateOnly(2026, 1, 1), "Deposit", null, 50m, 0m),
            (2, 2, new DateOnly(2026, 1, 2), "Card", null, 0m, 30m),
        ]);
        Assert.Equal([150m, 120m], lines.Select(l => l.Balance));
    }

    [Fact]
    public void Health_check_flags_loans_and_old_lines_and_failed_feeds()
    {
        var loan = new Loan(1, "Example loan", null, "Investment", 6, 100, null, new DateOnly(2024, 1, 1), null);
        var issues = BooksHealthCheckService.LoanIssues([loan], [], new Dictionary<int, int> { [1] = 9 }, new DateOnly(2026, 6, 1)).ToList();
        Assert.Single(issues);
        Assert.True(issues[0].Serious);

        var today = new DateOnly(2026, 6, 1);
        Assert.Single(BooksHealthCheckService.BankLineIssues([Line(-5, 1) with { Date = new DateOnly(2026, 1, 1) }], today));
        Assert.Empty(BooksHealthCheckService.BankLineIssues([Line(-5, 1) with { Date = new DateOnly(2026, 5, 25) }], today));

        var feed = new BankFeedConnection("Redbark", "abcd", true, true, DateTime.UtcNow, "Imported 3. Card: not synced, x (reference A).");
        Assert.Single(BooksHealthCheckService.FeedIssues(feed));
    }
}
