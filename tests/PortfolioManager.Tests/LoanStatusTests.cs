using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Debt;

namespace PortfolioManager.Tests;

/// <summary>Closed loans and the loan health checks (made-up figures).</summary>
public class LoanStatusTests
{
    private static readonly DateOnly Today = new(2026, 12, 26);
    private static readonly Loan Open = new(1, "Old loan", null, LoanKinds.Investment, 6, 100, null, new DateOnly(2020, 1, 1), null);
    private static readonly IReadOnlyDictionary<int, int> Linked = new Dictionary<int, int> { [1] = 9 };

    private static LoanEntry E(DateOnly d, string kind, decimal amount) => new(0, 1, d, kind, amount, null);

    private static readonly LoanEntry[] PaidOut =
        [E(new(2020, 1, 1), LoanEntryKinds.Drawdown, 1000), E(new(2026, 9, 15), LoanEntryKinds.Repayment, 1000)];

    [Fact]
    public void Paid_out_quiet_loan_is_suggested_for_closing_not_closed()
    {
        Assert.True(LoanStatusCheck.SuggestClose(Open, PaidOut, Today));
        Assert.False(Open.IsClosed);
        var issue = Assert.Single(BooksHealthCheckService.LoanIssues([Open], PaidOut, Linked, Today));
        Assert.False(issue.Serious);
        Assert.Contains("close it", issue.Message);
    }

    [Fact]
    public void Recent_activity_means_no_suggestion()
    {
        Assert.False(LoanStatusCheck.SuggestClose(Open, PaidOut, new DateOnly(2026, 10, 1)));
    }

    [Fact]
    public void Closed_loan_has_no_notes_and_keeps_its_figures()
    {
        var closed = Open with { Closed = new DateOnly(2026, 9, 15) };
        Assert.Empty(BooksHealthCheckService.LoanIssues([closed], PaidOut, Linked, Today));
        Assert.Equal(1000m, LoanCalc.Year(closed, PaidOut, new(2026, 7, 1), new(2027, 6, 30)).OpeningBalance);
        Assert.False(closed.ClosedBefore(new(2026, 7, 1)));
        Assert.True(closed.ClosedBefore(new(2027, 7, 1)));
    }

    [Fact]
    public void Closed_loan_with_a_later_transaction_is_flagged()
    {
        var closed = Open with { Closed = new DateOnly(2026, 9, 15) };
        var entries = PaidOut.Append(E(new(2026, 11, 30), LoanEntryKinds.Interest, 12)).ToList();
        var issue = Assert.Single(BooksHealthCheckService.LoanIssues([closed], entries, Linked, Today));
        Assert.Contains("30 Nov 2026", issue.Message);
    }

    [Fact]
    public void Open_loan_owing_money_without_interest_for_45_days_is_serious()
    {
        LoanEntry[] entries = [E(new(2026, 9, 1), LoanEntryKinds.Drawdown, 1000), E(new(2026, 10, 31), LoanEntryKinds.Interest, 5)];
        var issue = Assert.Single(BooksHealthCheckService.LoanIssues([Open], entries, Linked, Today));
        Assert.True(issue.Serious);
        Assert.Empty(BooksHealthCheckService.LoanIssues([Open], entries.Append(E(new(2026, 11, 30), LoanEntryKinds.Interest, 5)).ToList(), Linked, Today));
    }
}
