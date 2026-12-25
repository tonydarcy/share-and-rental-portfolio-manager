using PortfolioManager.Core.Money;
using PortfolioManager.Web.Api;

namespace PortfolioManager.Tests;

public class AgentMoneyToolTests
{
    private static readonly AgentTools Tools = new();

    [Theory]
    [InlineData("get_spending_report", false)]
    [InlineData("set_up_personal_spending", true)]
    [InlineData("add_spending_category", true)]
    [InlineData("save_spending_budget", true)]
    [InlineData("list_personal_bills", false)]
    [InlineData("save_personal_bill", true)]
    [InlineData("delete_personal_bill", true)]
    [InlineData("get_cash_calendar", false)]
    [InlineData("save_cash_calendar_accounts", true)]
    [InlineData("list_savings_goals", false)]
    [InlineData("save_savings_goal", true)]
    [InlineData("delete_savings_goal", true)]
    [InlineData("list_net_worth_snapshots", false)]
    [InlineData("get_net_worth_snapshot", false)]
    [InlineData("save_net_worth_snapshot", true)]
    [InlineData("delete_net_worth_snapshot", true)]
    public void Each_money_tool_is_there_and_only_the_changes_need_edit_access(string name, bool writes)
    {
        var tool = Tools.Find(name);
        Assert.NotNull(tool);
        Assert.Equal(writes, tool.Writes); // a read-only key is refused write tools by the runner
        Assert.True(tool.NeedsPortfolio);
    }

    [Fact]
    public void Personal_bill_tools_dont_reuse_the_supplier_bill_names()
    {
        Assert.Contains("supplier", Tools.Find("list_bills")!.Description + Tools.Find("list_personal_bills")!.Description, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(Tools.Find("save_bill")!.Title, Tools.Find("save_personal_bill")!.Title);
    }

    [Fact]
    public void Save_personal_bill_takes_a_list()
    {
        var schema = Tools.Find("save_personal_bill")!.InputSchema;
        Assert.Equal("array", schema["properties"]!["bills"]!["type"]!.GetValue<string>());
        Assert.Contains("bills", schema["required"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void A_new_bill_needs_name_amount_frequency_and_date()
    {
        Assert.NotNull(AgentTools.ToPersonalBill(new() { Amount = 120, Frequency = "Monthly", DueDate = new(2027, 1, 5) }, null).Error);
        Assert.NotNull(AgentTools.ToPersonalBill(new() { Name = "Phone", Frequency = "Monthly", DueDate = new(2027, 1, 5) }, null).Error);
        Assert.NotNull(AgentTools.ToPersonalBill(new() { Name = "Phone", Amount = 120, DueDate = new(2027, 1, 5) }, null).Error);
        Assert.NotNull(AgentTools.ToPersonalBill(new() { Name = "Phone", Amount = 120, Frequency = "Monthly" }, null).Error);

        var (bill, error) = AgentTools.ToPersonalBill(new() { Name = "Phone", Amount = 120, Frequency = "half-yearly", DueDate = new(2027, 1, 5) }, null);
        Assert.Null(error);
        Assert.Equal(BillFrequency.HalfYearly, bill!.Frequency);
        Assert.True(bill.IsActive);
        Assert.Equal(0, bill.BillId);
    }

    [Theory]
    [InlineData("Daily")]
    [InlineData("7")]
    public void An_unknown_frequency_is_refused(string frequency) =>
        Assert.Contains("frequency", AgentTools.ToPersonalBill(new() { Name = "X", Amount = 1, Frequency = frequency, DueDate = new(2027, 1, 1) }, null).Error);

    [Fact]
    public void An_edit_changes_only_the_fields_given()
    {
        var stored = new PersonalBill(7, "Car rego", 900, BillFrequency.Yearly, new(2027, 3, 1), 42, true, true);
        var (bill, error) = AgentTools.ToPersonalBill(new() { BillId = 7, Amount = 950 }, stored);

        Assert.Null(error);
        Assert.Equal(stored with { Amount = 950 }, bill);
    }

    [Fact]
    public void Account_zero_clears_the_account() =>
        Assert.Null(AgentTools.ToPersonalBill(new() { AccountId = 0 }, new PersonalBill(1, "Gym", 20, BillFrequency.Weekly, new(2027, 1, 1), 42, false, true)).Bill!.AccountId);

    [Fact]
    public void An_item_cant_be_income_and_a_sinking_fund() =>
        Assert.NotNull(AgentTools.ToPersonalBill(new() { Name = "Pay", Amount = 2000, Frequency = "Fortnightly", DueDate = new(2027, 1, 1), Income = true, SinkingFund = true }, null).Error);

    [Fact]
    public void A_one_off_can_be_saved_but_not_as_a_sinking_fund()
    {
        Assert.Null(AgentTools.ToPersonalBill(new() { Name = "Holiday deposit", Amount = 500, Frequency = "Once", DueDate = new(2027, 2, 1) }, null).Error);
        Assert.NotNull(AgentTools.ToPersonalBill(new() { Name = "Holiday deposit", Amount = 500, Frequency = "Once", DueDate = new(2027, 2, 1), SinkingFund = true }, null).Error);
    }

    [Fact]
    public void Net_worth_lines_are_checked_and_zero_lines_left_out()
    {
        var (lines, error) = AgentTools.ToNetWorthLines([
            new() { Name = "Home", Kind = "asset", Amount = 650000 },
            new() { Name = "Car", Kind = "Asset", Amount = 0 },
            new() { Name = "Home loan", Kind = "Liability", Amount = 400000 },
        ]);
        Assert.Null(error);
        Assert.Equal(2, lines.Count);
        Assert.Equal(NetWorthRules.Asset, lines[0].Kind);
        Assert.True(lines[1].IsLiability);
    }

    [Fact]
    public void A_negative_or_untyped_net_worth_line_is_refused()
    {
        Assert.NotNull(AgentTools.ToNetWorthLines([new() { Name = "Card", Kind = "Asset", Amount = -500 }]).Error);
        Assert.NotNull(AgentTools.ToNetWorthLines([new() { Name = "Card", Kind = "Debt", Amount = 500 }]).Error);
        Assert.NotNull(AgentTools.ToNetWorthLines([new() { Name = "Car", Kind = "Asset", Amount = 0 }]).Error);
    }

    [Fact]
    public void A_net_worth_snapshot_can_take_a_past_date()
    {
        var date = Tools.Find("save_net_worth_snapshot")!.InputSchema["properties"]!["date"]!;
        Assert.Equal("date", date["format"]!.GetValue<string>());
        Assert.Contains("past dates", Tools.Find("save_net_worth_snapshot")!.Description);
    }

    [Fact]
    public void Saving_some_budgets_keeps_the_others()
    {
        var merged = AgentTools.MergeMonthlyBudget(new Dictionary<int, decimal> { [1] = 600, [2] = 200, [3] = 50 }, [(2, 250m), (3, 0m)]);

        Assert.Equal(600, merged[1]);
        Assert.Equal(250, merged[2]);
        Assert.Equal(0, merged[3]);
    }

    [Fact]
    public void The_mcp_instructions_mention_the_money_tools() =>
        Assert.Contains("save_personal_bill", McpServer.Instructions);
}
