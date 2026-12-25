using PortfolioManager.Core.Money;

namespace PortfolioManager.Tests;

public class CashCalendarTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    private static PersonalBill Item(string name, decimal amount, BillFrequency f, DateOnly due, bool income = false, bool sinking = false, bool active = true) =>
        new(0, name, amount, f, due, null, sinking, active, income);

    [Fact]
    public void Occurrences_cover_the_window_both_ends_included()
    {
        var pay = Item("Pay", 1252, BillFrequency.Weekly, new DateOnly(2026, 10, 5)); // Mondays
        var dates = CashCalendarRules.Occurrences(pay, Today, Today.AddDays(13)).ToList();
        Assert.Equal([new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 4)], dates);
        Assert.Equal([Today], CashCalendarRules.Occurrences(pay with { DueDate = Today }, Today, Today));
    }

    [Fact]
    public void Running_balance_adds_income_and_takes_off_bills()
    {
        var items = new[]
        {
            Item("Pay", 1000, BillFrequency.Fortnightly, new DateOnly(2027, 1, 1), income: true),
            Item("Phone", 165, BillFrequency.Monthly, new DateOnly(2026, 12, 28)),
            Item("Rego", 935, BillFrequency.Yearly, new DateOnly(2027, 2, 21)),
            Item("Gifts", 50, BillFrequency.Yearly, new DateOnly(2027, 1, 2), sinking: true),
            Item("Old gym", 60, BillFrequency.Monthly, new DateOnly(2027, 1, 3), active: false),
        };
        var r = CashCalendarRules.Build(100, items, Today);
        Assert.Equal(Today.AddDays(59), r.To);
        Assert.DoesNotContain(r.Days.SelectMany(d => d.Events), e => e.Name is "Gifts" or "Old gym");
        Assert.Contains(r.Days, d => d.Date == new DateOnly(2027, 2, 21) && d.Events.Any(e => e.Name == "Rego")); // day 59 of 60
        var first = r.Days[0];
        Assert.Equal(new DateOnly(2026, 12, 28), first.Date);
        Assert.Equal(-65m, first.Balance);
        Assert.Equal(new DateOnly(2026, 12, 28), r.FirstShort);
        Assert.Equal(935m, r.Days[1].Balance);
        Assert.Equal(4 * 1000m, r.MoneyIn); // 1, 15 and 29 Jan, 12 Feb (26 Feb is past 22 Feb)
    }

    [Fact]
    public void Lowest_point_is_the_smallest_balance()
    {
        var r = CashCalendarRules.Build(500, [Item("Insurance", 685, BillFrequency.Yearly, new DateOnly(2027, 1, 10)),
            Item("Pay", 1000, BillFrequency.Monthly, new DateOnly(2027, 1, 15), income: true)], Today);
        Assert.Equal(-185m, r.Lowest!.Balance);
        Assert.Equal(new DateOnly(2027, 1, 10), r.Lowest.Date);
    }

    [Fact]
    public void Nothing_on_means_no_days_and_closing_is_opening()
    {
        var r = CashCalendarRules.Build(42, [], Today);
        Assert.Empty(r.Days);
        Assert.Equal(42m, r.Closing);
        Assert.Null(r.Lowest);
    }

    [Fact]
    public void Accounts_xml_lists_each_account_once() =>
        Assert.Equal("<accounts><a id=\"3\" /><a id=\"7\" /></accounts>", CashCalendarRules.AccountsXml([3, 7, 3]));
}
