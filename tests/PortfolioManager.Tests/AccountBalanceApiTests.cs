using System.Text.Json;
using System.Text.Json.Nodes;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Api;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Web.Api;

namespace PortfolioManager.Tests;

public class AccountBalanceApiTests
{
    private static readonly AgentTools Tools = new();
    private static readonly ApiCaller AllPortfolios = new(7, 42, "Script", ReadOnly: true, "tony@example.com");
    private static readonly ApiCaller OnlyFortyThree = AllPortfolios with { PortfolioId = 43 };

    private static LedgerAccount Account(int id, int number, string name, string type, int? parent = null, bool? postable = true) =>
        new(id, number, name, type, null, 1, "", parent, postable);

    private static JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public void Balances_list_cash_then_cards_then_loans_and_leave_out_headings_and_other_accounts()
    {
        LedgerAccount[] chart =
        [
            Account(1, 1100, "Cash at Bank", "Asset"),              // a heading: Westpac sits under it
            Account(2, 1110, "Westpac Everyday", "Asset", 1),
            Account(3, 1300, "ING Savings", "Asset"),
            Account(4, 2100, "Credit Cards", "Liability"),          // a heading
            Account(5, 2101, "Westpac Altitude", "Liability", 4),
            Account(6, 2310, "CBA 123456", "Liability"),            // a loan because Debt > Loans uses it
            Account(7, 1500, "Shares", "Asset"),
            Account(8, 2900, "Suspense", "Liability"),
            Account(9, 1120, "Old bank account", "Asset", 1, postable: false),
        ];

        var picked = AccountBalanceService.Pick(chart, new HashSet<int> { 6 });

        Assert.Equal([2, 3, 5, 6], picked.Select(p => p.Account.AccountId));
        Assert.Equal(["cash", "cash", "card", "loan"], picked.Select(p => p.Type));
    }

    [Fact]
    public void Money_owed_is_negative_and_an_unused_account_is_zero()
    {
        var picked = AccountBalanceService.Pick(
            [Account(2, 1110, "Westpac Everyday ", "Asset"), Account(5, 2101, "Visa card", "Liability")], new HashSet<int>());
        var totals = new Dictionary<int, (decimal, DateOnly?)> { [5] = (-1234.56m, new DateOnly(2026, 12, 20)) };

        var balances = AccountBalanceService.Build(picked, totals);

        Assert.Equal(new AccountBalance(2, "Westpac Everyday", "cash", 0m, null), balances[0]);
        Assert.Equal(new AccountBalance(5, "Visa card", "card", -1234.56m, new DateOnly(2026, 12, 20)), balances[1]);
    }

    [Fact]
    public void Balances_tool_is_read_only_and_at_both_addresses()
    {
        var tool = Tools.Find("get_account_balances")!;
        Assert.False(tool.Writes);
        Assert.True(tool.NeedsPortfolio);
        Assert.Null(AgentToolRunner.Refusal(tool, AllPortfolios, new PortfolioSummary(43, "Mine", Access: PortfolioAccess.View)));

        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "PortfolioManager.Web", "Api", "ApiEndpoints.cs"));
        Assert.Contains("Get(unversioned, \"/portfolios/{portfolioId:int}/balances\", \"get_account_balances\")", source);
        Assert.Contains("Get(api, \"/portfolios/{portfolioId:int}/balances\", \"get_account_balances\")", source);
    }

    [Fact]
    public void A_one_portfolio_key_only_reaches_that_portfolio()
    {
        PortfolioSummary[] accessible = [new(42, "Mine"), new(43, "Rental"), new(44, "Client", Access: PortfolioAccess.Edit)];

        Assert.Equal([43], AgentToolRunner.Reachable(OnlyFortyThree, accessible).Select(p => p.PortfolioId));
        Assert.Equal([42, 43, 44], AgentToolRunner.Reachable(AllPortfolios, accessible).Select(p => p.PortfolioId));
        Assert.True(OnlyFortyThree.Reaches(43));
        Assert.False(OnlyFortyThree.Reaches(42));
    }

    [Theory]
    [InlineData("list_push_devices")]
    [InlineData("register_push_device")]
    [InlineData("export_practice_rules_sync")]
    [InlineData("apply_practice_rules_sync")]
    public void A_one_portfolio_key_cant_use_login_wide_tools(string name)
    {
        var tool = Tools.Find(name)!;
        Assert.Equal(AgentToolRunner.OnePortfolioKeyMessage, AgentToolRunner.LimitRefusal(tool, OnlyFortyThree with { ReadOnly = false }, Args(new { })));
        Assert.Null(AgentToolRunner.LimitRefusal(tool, AllPortfolios, Args(new { })));
    }

    [Fact]
    public void A_one_portfolio_key_cant_write_to_the_practice_rules_library()
    {
        var writer = OnlyFortyThree with { ReadOnly = false };
        var save = Tools.Find("save_allocation_rule")!;
        var copy = Tools.Find("copy_allocation_rule")!;

        Assert.NotNull(AgentToolRunner.LimitRefusal(save, writer, Args(new { portfolioId = 43, isPractice = true })));
        Assert.NotNull(AgentToolRunner.LimitRefusal(save, writer, Args(new { portfolioId = 43, IsPractice = "true" })));
        Assert.Null(AgentToolRunner.LimitRefusal(save, writer, Args(new { portfolioId = 43, isPractice = false })));
        Assert.Null(AgentToolRunner.LimitRefusal(save, writer, Args(new { portfolioId = 43 })));
        Assert.NotNull(AgentToolRunner.LimitRefusal(copy, writer, Args(new { portfolioId = 43, ruleId = 1 })));      // defaults to practice
        Assert.Null(AgentToolRunner.LimitRefusal(copy, writer, Args(new { portfolioId = 43, ruleId = 1, toPractice = false })));
        Assert.Null(AgentToolRunner.LimitRefusal(Tools.Find("list_portfolios")!, OnlyFortyThree, Args(new { })));
    }

    [Fact]
    public void The_portfolio_limit_survives_the_sign_in_claims_and_the_proc()
    {
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(ApiKeyAuthenticationHandler.Claims(OnlyFortyThree), "ApiKey"));
        Assert.Equal(OnlyFortyThree, ApiKeyAuthenticationHandler.Caller(user));

        var row = new Dictionary<string, object?>
        {
            ["iApiKeyID"] = 7, ["iUserID"] = 42, ["strName"] = "Script", ["bReadOnly"] = true, ["strLoginEmail"] = "tony@example.com",
        };
        Assert.Null(ApiKeyService.MapCaller(row).PortfolioId); // before the migration
        row["iPortfolioID"] = 43;
        Assert.Equal(OnlyFortyThree, ApiKeyService.MapCaller(row));
    }

    [Fact]
    public void The_balances_route_maps_the_portfolio_and_date()
    {
        var args = ApiEndpoints.Arguments(Tools.Find("get_account_balances"),
            new Dictionary<string, string> { ["asAt"] = "2026-12-24" }, new Dictionary<string, string?> { ["portfolioId"] = "43" }, null);
        Assert.Equal(43L, (long)args["portfolioId"]!);
        Assert.Equal("2026-12-24", (string)args["asAt"]!);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PortfolioManager.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("PortfolioManager.slnx");
    }
}
