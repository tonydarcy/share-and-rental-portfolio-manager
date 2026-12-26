using PortfolioManager.Core.Debt;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Tests;

/// <summary>Linked loans add to interest recorded against the property and never replace it (made-up figures).</summary>
public class RentalLoanInterestTests
{
    private static readonly RentalProperty House = new(1, "1 Example St", null, 100, true, null);

    private static RentalPropertyYear Year(decimal keyedInterest, decimal? loanAdded, decimal linkedInterest = 0, decimal? loanAll = null) =>
        new(House, 2026,
            new Dictionary<string, decimal> { ["GrossRent"] = 20_000, ["Interest"] = keyedInterest, ["Weeks"] = 52 },
            [],
            linkedInterest == 0 ? null : new Dictionary<string, decimal> { ["Interest"] = linkedInterest },
            loanAdded, 0, loanAll ?? loanAdded);

    [Fact]
    public void Linked_loan_with_no_interest_keeps_the_recorded_interest()
    {
        var y = Year(0, 0, linkedInterest: 9_000);
        Assert.False(y.InterestFromLoans);
        Assert.Equal(9_000m, y.Interest);
        Assert.Equal(11_000m, y.Net);
        Assert.Equal(9_000m, y.Lines().Single(l => l.Name == "Interest on loans").Whole);
        Assert.Null(y.InterestWarning);
    }

    [Fact]
    public void Loan_interest_already_on_a_rental_entry_is_counted_once()
    {
        // The loan shows 9,000 but all of it came from rental entries, so nothing is added
        var y = Year(0, 0, linkedInterest: 9_000, loanAll: 9_000);
        Assert.Equal(9_000m, y.Interest);
        Assert.Null(y.InterestWarning);
    }

    [Fact]
    public void Linked_loan_interest_adds_to_recorded_interest()
    {
        var y = Year(4_000, 9_000);
        Assert.True(y.InterestFromLoans);
        Assert.Equal(13_000m, y.Interest);
    }

    [Fact]
    public void Loans_and_property_with_no_interest_give_a_review_note()
    {
        Assert.Contains("show no interest", Year(0, 0, loanAll: 0).InterestWarning);
    }

    [Fact]
    public void No_linked_loans_uses_recorded_interest_and_no_warning()
    {
        var y = Year(5_000, null);
        Assert.Equal(5_000m, y.Interest);
        Assert.Null(y.InterestWarning);
    }

    [Fact]
    public void Weeks_rented_missing_is_flagged_when_rent_came_in()
    {
        var y = new RentalPropertyYear(House, 2026, new Dictionary<string, decimal> { ["GrossRent"] = 1_000 }, []);
        Assert.True(y.WeeksMissing);
        Assert.False(Year(0, null).WeeksMissing);
    }

    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    [Fact]
    public void Interest_charged_matched_to_a_rental_entry_is_interest_on_the_schedule_not_a_drawdown()
    {
        // Bank journal 10 credits the loan 432.10; its line was matched (journal 11) to a rental entry carrying the interest
        var moves = LedgerLoanEntries.Combine([new LedgerLoanMove(7, 10, Nov30, "INTEREST CHARGED", 432.10m, 0)],
            [new CodedLoanInterest(7, 10, 11, 432.10m, OnSchedule: true)], new HashSet<int>());
        var e = Assert.Single(LedgerLoanEntries.From(moves));
        Assert.Equal(LoanEntryKinds.Interest, e.Kind);
        Assert.Equal(432.10m, e.Amount);
        Assert.True(e.OnSchedule);
    }

    [Fact]
    public void Interest_coded_to_a_shared_interest_account_counts_once_for_its_own_loan()
    {
        // Allocation journal 21 debits the interest account; the loan's own query also sees it there
        var moves = LedgerLoanEntries.Combine(
            [new LedgerLoanMove(7, 20, Nov30, "INTEREST CHARGED", 100m, 0), new LedgerLoanMove(7, 21, Nov30, "coded", 0, 100m),
             new LedgerLoanMove(8, 21, Nov30, "coded", 0, 100m)],
            [new CodedLoanInterest(7, 20, 21, 100m, OnSchedule: false)], new HashSet<int> { 7, 8 });
        var entries = LedgerLoanEntries.From(moves);
        Assert.Equal(100m, entries.Where(x => x.LoanId == 7 && LoanEntryKinds.IsInterest(x.Kind)).Sum(x => x.Amount));
        Assert.DoesNotContain(entries, x => x.LoanId == 8);
        Assert.DoesNotContain(entries, x => x.Kind == LoanEntryKinds.Drawdown);
        Assert.False(entries.Single().OnSchedule);
    }

    [Fact]
    public void An_interest_refund_reduces_the_interest()
    {
        var moves = LedgerLoanEntries.Combine([new LedgerLoanMove(7, 30, Nov30, "INTEREST REFUND", -25m, 0)],
            [new CodedLoanInterest(7, 30, 31, -25m, OnSchedule: false)], new HashSet<int>());
        var loan = new Loan(7, "Loan", null, LoanKinds.Investment, 6, 100, null, new DateOnly(2026, 9, 1), null);
        var year = LoanCalc.Year(loan, LedgerLoanEntries.From(moves), new DateOnly(2026, 7, 1), new DateOnly(2027, 6, 30));
        Assert.Equal(-25m, year.Interest);
    }
}
