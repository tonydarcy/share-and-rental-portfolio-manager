using PortfolioManager.Core.Money;

namespace PortfolioManager.Tests;

public class PersonalBillTests
{
    private static PersonalBill Bill(decimal amount, BillFrequency f, DateOnly due) => new(1, "Bill", amount, f, due, null, false, true);

    [Theory]
    [InlineData(BillFrequency.Weekly, 520)]
    [InlineData(BillFrequency.Fortnightly, 260)]
    [InlineData(BillFrequency.Monthly, 120)]
    [InlineData(BillFrequency.Quarterly, 40)]
    [InlineData(BillFrequency.HalfYearly, 20)]
    [InlineData(BillFrequency.Yearly, 10)]
    public void Yearly_cost_follows_the_frequency(BillFrequency f, decimal perYear) =>
        Assert.Equal(perYear, PersonalBillRules.PerYear(10, f));

    [Fact]
    public void Next_due_steps_forward_from_an_old_date()
    {
        var today = new DateOnly(2026, 12, 25);
        Assert.Equal(new DateOnly(2027, 1, 15), PersonalBillRules.NextDue(new DateOnly(2026, 3, 15), BillFrequency.Monthly, today));
        Assert.Equal(new DateOnly(2027, 8, 5), PersonalBillRules.NextDue(new DateOnly(2025, 8, 5), BillFrequency.Yearly, today));
        Assert.Equal(today, PersonalBillRules.NextDue(new DateOnly(2026, 12, 11), BillFrequency.Fortnightly, today));
    }

    [Fact]
    public void Next_due_steps_back_from_a_far_future_date()
    {
        var today = new DateOnly(2026, 12, 25);
        Assert.Equal(new DateOnly(2027, 1, 1), PersonalBillRules.NextDue(new DateOnly(2027, 7, 1), BillFrequency.Monthly, today));
    }

    [Fact]
    public void Month_ends_stay_month_ends()
    {
        var next = PersonalBillRules.NextDue(new DateOnly(2026, 1, 31), BillFrequency.Monthly, new DateOnly(2026, 3, 2));
        Assert.Equal(new DateOnly(2026, 3, 31), next);
    }

    [Fact]
    public void Set_aside_is_spread_over_the_days_since_the_last_due_date()
    {
        // Yearly $365 bill last due 1 Jan 2026, next 1 Jan 2027: 100 days in, $100 should be set aside
        var s = PersonalBillRules.Status(Bill(365, BillFrequency.Yearly, new DateOnly(2027, 1, 1)), new DateOnly(2026, 4, 11));
        Assert.Equal(new DateOnly(2026, 1, 1), s.PreviousDue);
        Assert.Equal(new DateOnly(2027, 1, 1), s.NextDue);
        Assert.Equal(100m, s.SetAsideNow);
        Assert.Equal(265, s.DaysUntilDue);
        Assert.Equal(7.02m, s.PerWeek);
        Assert.Equal(30.42m, s.PerMonth);
    }

    [Fact]
    public void The_whole_bill_is_set_aside_on_its_due_date()
    {
        var s = PersonalBillRules.Status(Bill(50, BillFrequency.Monthly, new DateOnly(2026, 12, 26)), new DateOnly(2026, 12, 26));
        Assert.Equal(new DateOnly(2026, 12, 26), s.NextDue);
        Assert.Equal(50m, s.SetAsideNow); // due today: the whole bill should be there
    }

    [Fact]
    public void Paid_this_cycle_allows_a_week_early()
    {
        var bill = Bill(30, BillFrequency.Monthly, new DateOnly(2026, 12, 29));
        var today = new DateOnly(2026, 12, 25);
        Assert.True(PersonalBillRules.Status(bill, today, new BillPayment(new DateOnly(2026, 11, 24), 30)).PaidThisCycle);
        Assert.False(PersonalBillRules.Status(bill, today, new BillPayment(new DateOnly(2026, 10, 29), 30)).PaidThisCycle);
        Assert.False(PersonalBillRules.Status(bill, today).PaidThisCycle);
    }

    [Fact]
    public void Ledger_amounts_within_5_percent_or_a_dollar_match()
    {
        Assert.True(PersonalBillRules.Matches(16.99m, 17.50m));
        Assert.False(PersonalBillRules.Matches(16.99m, 18.50m));
        Assert.True(PersonalBillRules.Matches(685.27m, 710m));
        Assert.False(PersonalBillRules.Matches(685.27m, 750m));
    }
}
