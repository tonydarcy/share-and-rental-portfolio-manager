using PortfolioManager.Core.Money;
using PortfolioManager.Web.Api;

namespace PortfolioManager.Tests;

public class BillStartEndDateTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    // Weekly transfer on Mondays (28 Dec, 4 Jan, 11 Jan, 18 Jan ...) from savings to the bills account
    private static PersonalBill Transfer(DateOnly? start = null, DateOnly? end = null) =>
        new(1, "To bills", 200, BillFrequency.Weekly, new DateOnly(2026, 10, 5), null, false, true,
            CashAccountId: 1, ToAccountId: 2, StartDate: start, EndDate: end);

    [Fact]
    public void Start_and_end_dates_limit_the_due_dates_both_included()
    {
        var dates = CashCalendarRules.Occurrences(Transfer(new(2027, 1, 4), new(2027, 1, 11)), Today, Today.AddDays(60)).ToList();
        Assert.Equal([new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 11)], dates);
        Assert.Equal(4, CashCalendarRules.Occurrences(Transfer(), Today, Today.AddDays(27)).Count());
    }

    [Fact]
    public void Transfer_after_its_end_date_leaves_the_calendar()
    {
        var events = CashCalendarRules.Events([Transfer(end: new(2026, 12, 28))], Today, Today.AddDays(30)).ToList();
        Assert.Equal(2, events.Count); // out of one account and into the other, on 28 Dec only
        Assert.All(events, e => Assert.Equal(new DateOnly(2026, 12, 28), e.Date));
    }

    [Fact]
    public void Ended_and_not_started_items_are_told_apart()
    {
        Assert.True(Transfer(end: new(2026, 12, 1)).HasEnded(Today));
        Assert.False(Transfer(end: Today).HasEnded(Today));
        Assert.Equal(new DateOnly(2027, 2, 1), PersonalBillRules.Status(Transfer(new(2027, 2, 1)), Today).NextDue);
        Assert.Equal("From 1 Feb 2027 until 30 Jun 2027", Transfer(new(2027, 2, 1), new(2027, 6, 30)).DatesLabel);
        Assert.Equal("", Transfer().DatesLabel);
    }

    [Fact]
    public void End_before_start_is_refused_and_one_offs_ignore_dates()
    {
        Assert.NotNull(PersonalBillRules.Check(Transfer(new(2027, 2, 1), new(2027, 1, 1))));
        var once = new PersonalBill(0, "Refund", 900, BillFrequency.Once, new(2027, 1, 10), null, false, true, true,
            StartDate: new(2027, 2, 1), EndDate: new(2027, 3, 1));
        Assert.Single(CashCalendarRules.Occurrences(once, Today, Today.AddDays(60)));
    }

    [Fact]
    public void Connector_keeps_dates_on_edit_and_clears_them_when_asked()
    {
        var stored = Transfer(new(2027, 1, 4), new(2027, 6, 28));
        Assert.Equal(new DateOnly(2027, 6, 28), AgentTools.ToPersonalBill(new() { Amount = 250 }, stored).Bill!.EndDate);
        Assert.Equal(new DateOnly(2027, 3, 1), AgentTools.ToPersonalBill(new() { EndDate = new(2027, 3, 1) }, stored).Bill!.EndDate);
        var cleared = AgentTools.ToPersonalBill(new() { ClearDates = true }, stored).Bill!;
        Assert.Null(cleared.StartDate);
        Assert.Null(cleared.EndDate);
    }
}
