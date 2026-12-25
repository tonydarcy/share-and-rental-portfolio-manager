using PortfolioManager.Core.Debt;
using PortfolioManager.Core.Money;
using PortfolioManager.Core.TaxWork;
using PortfolioManager.Web.Api;

namespace PortfolioManager.Tests;

/// <summary>Bills every so many months, the cash calendar by account with transfers, and net worth figures from the ledger.</summary>
public class MoneyAccountsAndGapsTests
{
    private static readonly DateOnly Today = new(2027, 1, 4);
    private const int Everyday = 11, BillsAccount = 12, Savings = 13;

    private static PersonalBill Item(string name, decimal amount, BillFrequency f, DateOnly due, bool income = false, int? cash = null, int? to = null, int? months = null) =>
        new(0, name, amount, f, due, null, false, true, income, months, cash, to);

    [Fact]
    public void Every_24_months_steps_two_years_and_costs_half_a_year()
    {
        var licence = Item("Licence", 300, BillFrequency.EveryNMonths, new(2026, 3, 10), months: 24);

        Assert.Equal(new DateOnly(2028, 3, 10), PersonalBillRules.NextDue(licence.DueDate, licence.Frequency, Today, licence.Months));
        Assert.Equal(150m, licence.PerYear);
        Assert.Equal("Every 2 years", licence.FrequencyLabel);
        Assert.Equal("Every 18 months", PersonalBillRules.Label(BillFrequency.EveryNMonths, 18));
    }

    [Fact]
    public void Set_aside_spreads_a_four_yearly_bill_over_four_years()
    {
        var status = PersonalBillRules.Status(Item("Roof", 4000, BillFrequency.EveryNMonths, new(2025, 1, 4), months: 48), Today);

        Assert.Equal(new DateOnly(2029, 1, 4), status.NextDue);
        Assert.Equal(new DateOnly(2025, 1, 4), status.PreviousDue);
        Assert.InRange(status.SetAsideNow, 1990m, 2010m); // two years in
    }

    [Fact]
    public void A_gap_needs_its_months_and_a_transfer_two_accounts()
    {
        Assert.NotNull(PersonalBillRules.Check(Item("X", 1, BillFrequency.EveryNMonths, Today)));
        Assert.NotNull(PersonalBillRules.Check(Item("X", 1, BillFrequency.EveryNMonths, Today, months: 121)));
        Assert.Null(PersonalBillRules.Check(Item("X", 1, BillFrequency.EveryNMonths, Today, months: 24)));
        Assert.NotNull(PersonalBillRules.Check(Item("Move", 100, BillFrequency.Weekly, Today, to: BillsAccount)));
        Assert.NotNull(PersonalBillRules.Check(Item("Move", 100, BillFrequency.Weekly, Today, cash: BillsAccount, to: BillsAccount)));
        Assert.Null(PersonalBillRules.Check(Item("Move", 100, BillFrequency.Weekly, Today, cash: Everyday, to: BillsAccount)));
    }

    [Fact]
    public void Each_account_is_forecast_on_its_own_with_transfers_in_and_out()
    {
        var items = new[]
        {
            Item("Pay", 2000, BillFrequency.Fortnightly, new(2027, 1, 7), income: true, cash: Everyday),
            Item("To bills", 300, BillFrequency.Weekly, new(2027, 1, 8), cash: Everyday, to: BillsAccount),
            Item("Insurance", 900, BillFrequency.Yearly, new(2027, 1, 9), cash: BillsAccount),
            Item("Coffee", 50, BillFrequency.Once, new(2027, 1, 5)),
        };
        var openings = new Dictionary<int, decimal> { [Everyday] = 500, [BillsAccount] = 100 };

        var byAccount = CashCalendarRules.BuildByAccount(openings, items, Today, 7).ToDictionary(a => a.AccountId, a => a.Report);

        Assert.Equal(500 + 2000 - 300, byAccount[Everyday].Closing);
        Assert.Equal(100 + 300 - 900, byAccount[BillsAccount].Closing);
        Assert.Equal(new DateOnly(2027, 1, 9), byAccount[BillsAccount].FirstShort); // fine together, short in the bills account
        Assert.Equal(-50, byAccount[0].Closing);                                     // not linked to an account

        var total = CashCalendarRules.Build(600, items, Today, 7, [Everyday, BillsAccount]);
        Assert.Equal(600 + 2000 - 900 - 50, total.Closing); // the transfer cancels out
        Assert.Null(total.FirstShort);
    }

    [Fact]
    public void A_transfer_to_an_account_left_out_of_cash_is_money_gone()
    {
        var items = new[] { Item("To savings", 200, BillFrequency.Once, new(2027, 1, 5), cash: Everyday, to: Savings) };

        Assert.Equal(800, CashCalendarRules.Build(1000, items, Today, 7, [Everyday]).Closing);
        Assert.Equal(1000, CashCalendarRules.Build(1000, items, Today, 7, [Everyday, Savings]).Closing);
    }

    [Fact]
    public void The_forecast_goes_out_to_six_months() =>
        Assert.Equal(183, CashCalendarRules.DayChoices.Max());

    [Fact]
    public void Net_worth_picks_up_properties_loans_and_cards()
    {
        var properties = new[]
        {
            new RentalProperty(1, "1 Example St", null, 50, true, null, Value: 800000),
            new RentalProperty(2, "2 Sold St", null, 100, false, null, Value: 500000),
            new RentalProperty(3, "3 Unvalued Rd", null, 100, true, null),
        };
        var accounts = new[]
        {
            new LoanLedgerAccount(21, 2100, "Investment facility", "Liability", 300000), // a loan's account, odd name
            new LoanLedgerAccount(22, 2200, "Visa card", "Liability", 1200),
            new LoanLedgerAccount(23, 2300, "GST payable", "Liability", 400),
            new LoanLedgerAccount(24, 2400, "Car loan", "Liability", 0),
            new LoanLedgerAccount(25, 2500, "Offset card", "Liability", 50),             // already a cash calendar account
            new LoanLedgerAccount(60, 6000, "Loan interest", "Expense", 900),
        };

        var lines = NetWorthRules.LedgerLines(properties, [21], accounts, [25]);

        Assert.Equal(["1 Example St", "Investment facility", "Visa card"], lines.Select(l => l.Name));
        Assert.Equal(400000, lines[0].Amount);
        Assert.All(lines.Skip(1), l => Assert.True(l.IsLiability));
    }

    [Fact]
    public void Ledger_lines_join_a_new_snapshot_without_doubling_a_name()
    {
        var lines = NetWorthRules.Suggest([new("Home", NetWorthRules.Asset, 700000)], 0, [("Everyday", 500)],
            [new("1 Example St", NetWorthRules.Asset, 400000), new("Everyday", NetWorthRules.Asset, 999)]);

        Assert.Single(lines, l => l.Name == "Everyday");
        Assert.Contains(lines, l => l.Name == "1 Example St" && l.Amount == 400000);
        Assert.Contains(lines, l => l.Name == "Home" && l.Amount == 700000);
    }

    [Fact]
    public void The_bill_tool_takes_a_gap_and_a_transfer()
    {
        var (bill, error) = AgentTools.ToPersonalBill(new() { Name = "Rego", Amount = 800, Frequency = "EveryNMonths", EveryMonths = 24, DueDate = Today, CashAccountId = BillsAccount }, null);
        Assert.Null(error);
        Assert.Equal(24, bill!.Months);
        Assert.Equal(BillsAccount, bill.CashAccountId);

        Assert.NotNull(AgentTools.ToPersonalBill(new() { Name = "Rego", Amount = 800, Frequency = "EveryNMonths", DueDate = Today }, null).Error);

        var move = AgentTools.ToPersonalBill(new() { Name = "To bills", Amount = 300, Frequency = "Weekly", DueDate = Today, CashAccountId = Everyday, ToAccountId = BillsAccount }, null).Bill!;
        Assert.True(move.IsTransfer);
        Assert.False(AgentTools.ToPersonalBill(new() { ToAccountId = 0 }, move).Bill!.IsTransfer);
    }

    [Fact]
    public void The_new_tool_reads_only()
    {
        Assert.False(new AgentTools().Find("suggest_net_worth_snapshot")!.Writes);
        Assert.True(new AgentTools().Find("get_cash_calendar")!.InputSchema["properties"]!.AsObject().ContainsKey("accountId"));
    }
}
