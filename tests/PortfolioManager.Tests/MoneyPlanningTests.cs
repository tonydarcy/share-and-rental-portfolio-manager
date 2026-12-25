using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Money;

namespace PortfolioManager.Tests;

public class MoneyPlanningTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    [Fact]
    public void One_off_items_land_once_inside_the_window_only()
    {
        var kogan = new PersonalBill(0, "Kogan card", 4007.14m, BillFrequency.Once, new DateOnly(2027, 1, 10), null, false, true);
        var r = CashCalendarRules.Build(5000, [kogan], Today);
        Assert.Single(r.Days);
        Assert.Equal(992.86m, r.Closing);
        Assert.Empty(CashCalendarRules.Build(0, [kogan with { DueDate = new DateOnly(2026, 12, 1) }], Today).Days);
        Assert.Equal(kogan.DueDate, PersonalBillRules.NextDue(kogan.DueDate, BillFrequency.Once, Today));
        Assert.Equal(0m, PersonalBillRules.PerYear(100, BillFrequency.Once));
        Assert.DoesNotContain(BillFrequency.Once, PersonalBillRules.Regular);
    }

    [Fact]
    public void Goal_finish_date_and_weekly_amount_needed()
    {
        var goal = new SavingsGoal(1, "Buffer", 5000, 1200, null, 500, new DateOnly(2027, 6, 30));
        var p = new GoalProgress(goal, 1200, Today);
        Assert.Equal(3800m, p.Remaining);
        Assert.Equal(24, p.Percent);
        Assert.Equal(8, p.WeeksToGo);
        Assert.Equal(Today.AddDays(56), p.FinishDate);
        Assert.True(p.OnTrack);
        Assert.Equal(142.25m, p.NeededPerWeek); // 3800 over 187 days (26.71 weeks)
    }

    [Fact]
    public void Goal_without_weekly_amount_or_already_reached()
    {
        var goal = new SavingsGoal(1, "Holiday", 3000, 0, null, 0, null);
        Assert.Null(new GoalProgress(goal, 0, Today).FinishDate);
        Assert.Null(new GoalProgress(goal, 0, Today).OnTrack);
        var done = new GoalProgress(goal, 3500, Today);
        Assert.True(done.Reached);
        Assert.Equal(100, done.Percent);
        Assert.Equal(0, done.WeeksToGo);
    }

    [Fact]
    public void Net_worth_suggestion_refreshes_live_figures_and_keeps_the_rest()
    {
        var previous = new List<NetWorthLine>
        {
            new(NetWorthRules.SharesLine, NetWorthRules.Asset, 40000),
            new("Home", NetWorthRules.Asset, 450000),
            new("Home loan", NetWorthRules.Liability, 300000),
        };
        var lines = NetWorthRules.Suggest(previous, 50777, [("Everyday", 1500), ("Visa card", -800)]);
        Assert.Equal(50777m, lines.Single(l => l.Name == NetWorthRules.SharesLine).Amount);
        Assert.Equal(NetWorthRules.Liability, lines.Single(l => l.Name == "Visa card").Kind);
        Assert.Equal(450000m, lines.Single(l => l.Name == "Home").Amount);
        Assert.Equal(0m, lines.Single(l => l.Name == "Super").Amount); // starter back as a blank reminder
        var (assets, liabilities) = NetWorthRules.Totals(lines);
        Assert.Equal(50777m + 1500 + 450000, assets);
        Assert.Equal(300800m, liabilities);
    }

    [Fact]
    public void Net_worth_xml_drops_blank_lines()
    {
        var xml = NetWorthRules.LinesXml([new("Car", "Asset", 12000), new("", "Asset", 5), new("Boat", "Asset", 0), new("Card", "Liability", 50.5m)]);
        Assert.Equal("<lines><l n=\"Car\" k=\"Asset\" v=\"12000\" /><l n=\"Card\" k=\"Liability\" v=\"50.5\" /></lines>", xml);
    }

    [Fact]
    public void Fire_number_and_years()
    {
        Assert.Equal(1_000_000m, FireRules.Target(40000, 4));
        var path = FireRules.Path(100000, 50000, 5, 1_000_000);
        Assert.Equal(100000m, path[0]);
        Assert.Equal(155000m, path[1]);
        Assert.Equal(path.Count - 1, FireRules.YearsToTarget(path, 1_000_000));
        Assert.True(path[^1] >= 1_000_000m && path[^2] < 1_000_000m);
        Assert.Null(FireRules.YearsToTarget(FireRules.Path(0, 0, 4, 100), 100));
        Assert.Equal(0, FireRules.YearsToTarget(FireRules.Path(200, 0, 4, 100), 100));
    }

    [Fact]
    public void Bank_accounts_are_offered_first()
    {
        var accounts = new List<LedgerAccount>
        {
            new(1, 1100, "Cash at Bank", "Asset", null, 0, "", null, true),
            new(2, 1250, "Offset", "Asset", null, 5, "", 1, true),
            new(3, 1400, "Franking Credits Receivable", "Asset", null, 0, "", null, true),
            new(4, 2150, "Visa card", "Liability", null, 5, "", null, true),
            new(5, 3901, "Groceries", "Equity", null, 5, "", null, true),
            new(6, 1110, "Old account", "Asset", null, 5, "", null, false),
        };
        var (likely, others) = CashCalendarRules.CashChoices(accounts);
        Assert.Equal([1, 2, 4], likely.Select(a => a.AccountId));
        Assert.Equal([3], others.Select(a => a.AccountId));
    }
}
