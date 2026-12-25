using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Tests;

/// <summary>Linked loans must never wipe out interest recorded against the property (made-up figures).</summary>
public class RentalLoanInterestTests
{
    private static readonly RentalProperty House = new(1, "1 Example St", null, 100, true, null);

    private static RentalPropertyYear Year(decimal keyedInterest, decimal? loanInterest, decimal linkedInterest = 0) =>
        new(House, 2026,
            new Dictionary<string, decimal> { ["GrossRent"] = 20_000, ["Interest"] = keyedInterest, ["Weeks"] = 52 },
            [],
            linkedInterest == 0 ? null : new Dictionary<string, decimal> { ["Interest"] = linkedInterest },
            loanInterest);

    [Fact]
    public void Linked_loan_with_no_interest_keeps_the_recorded_interest()
    {
        var y = Year(0, 0, linkedInterest: 9_000);
        Assert.False(y.InterestFromLoans);
        Assert.Equal(9_000m, y.Interest);
        Assert.Equal(11_000m, y.Net);
        Assert.Equal(9_000m, y.Lines().Single(l => l.Name == "Interest on loans").Whole);
        Assert.Contains("show no interest", y.InterestWarning);
    }

    [Fact]
    public void Linked_loan_interest_replaces_recorded_interest_without_double_counting()
    {
        var y = Year(0, 9_000, linkedInterest: 9_000);
        Assert.True(y.InterestFromLoans);
        Assert.Equal(9_000m, y.Interest);
        Assert.Null(y.InterestWarning);
    }

    [Fact]
    public void Linked_loan_and_recorded_interest_that_differ_give_a_warning()
    {
        var y = Year(4_000, 9_000);
        Assert.Equal(9_000m, y.Interest);
        Assert.Contains("check neither is missing", y.InterestWarning);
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
}
