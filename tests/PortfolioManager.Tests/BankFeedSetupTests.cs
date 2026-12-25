using System.Text.Json;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.BankFeeds;
using PortfolioManager.Web.Api;

namespace PortfolioManager.Tests;

public class BankFeedSetupTests
{
    private static readonly AgentTools Tools = new();

    private static LedgerAccount Account(int id, int number, string name, string type, int? parent = null) =>
        new(id, number, name, type, null, 1, "", parent, true);

    [Fact]
    public void Feed_accounts_list_cash_then_cards_then_loans_then_others()
    {
        LedgerAccount[] chart =
        [
            Account(1, 1100, "Cash at Bank", "Asset"),
            Account(2, 1110, "Westpac Everyday", "Asset", 1),
            Account(3, 1300, "ING Savings Maximiser", "Asset"),
            Account(4, 2100, "Credit Cards", "Liability"),
            Account(5, 2101, "Westpac Altitude", "Liability", 4), // a card only by its parent's name
            Account(6, 2200, "Amex Platinum", "Liability"),
            Account(7, 2300, "Home Loan", "Liability"),
            Account(8, 2310, "CBA 123456", "Liability"),          // a loan only because Debt > Loans uses it
            Account(9, 2900, "Trade Clearing / Suspense", "Liability"),
            Account(10, 1500, "Shares", "Asset"),
            Account(11, 3100, "Owner's Capital", "Equity"),
        ];
        // The proc's order: alphabetical after its bank accounts
        var choices = new[] { 2, 11, 7, 3, 10, 8, 9, 6, 5 }.Select(id => new AccountChoice(id, chart[id - 1].Name)).ToList();

        var ordered = BankFeedTargets.Order(choices, chart, new HashSet<int> { 8 });

        Assert.Equal([2, 3, 6, 5, 7, 8, 11, 10, 9], ordered.Select(t => t.AccountId));
        Assert.Equal(
            [FeedTargetKind.Cash, FeedTargetKind.Cash, FeedTargetKind.CreditCard, FeedTargetKind.CreditCard, FeedTargetKind.Loan,
             FeedTargetKind.Loan, FeedTargetKind.Other, FeedTargetKind.Other, FeedTargetKind.Other],
            ordered.Select(t => t.Kind));
        Assert.Equal("Credit cards", ordered[2].KindLabel);
    }

    [Fact]
    public void Parent_loops_do_not_hang()
    {
        var a = Account(1, 2000, "A", "Liability", 2);
        var b = Account(2, 2001, "B", "Liability", 1);
        var byId = new Dictionary<int, LedgerAccount> { [1] = a, [2] = b };
        Assert.Equal(FeedTargetKind.Other, BankFeedTargets.Classify(a, byId, new HashSet<int>()));
    }

    [Fact]
    public void Long_catch_ups_are_asked_for_in_pieces()
    {
        var pieces = BankFeedService.Chunks(new DateOnly(2026, 1, 1), new DateOnly(2026, 7, 1), 90).ToList();
        Assert.Equal(3, pieces.Count);
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31)), pieces[0]);
        Assert.Equal((new DateOnly(2026, 3, 31).AddDays(1), new DateOnly(2026, 6, 29)), pieces[1]);
        Assert.Equal(new DateOnly(2026, 7, 1), pieces[2].To);
        Assert.Single(BankFeedService.Chunks(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 1), 90));
    }

    [Fact]
    public void Lines_already_imported_from_a_statement_are_skipped_one_for_one()
    {
        var day = new DateOnly(2026, 8, 20);
        RedbarkTransaction T(string id, decimal amount) => new(id, day, "x", amount, "AUD", true);
        var fresh = new[] { T("a", -4.50m), T("b", -4.50m), T("c", -10m), T("d", 100m) };
        var existing = new[] { (day, -4.5000m), (day, 100m), (day.AddDays(1), -10m) };

        var keep = BankFeedService.SkipAlreadyInLedger(fresh, existing);

        Assert.Equal(["b", "c"], keep.Select(t => t.Id));
    }

    [Fact]
    public void Summary_says_how_many_were_already_in_the_ledger()
    {
        Assert.Contains("Skipped 3 already in your ledger", new BankFeedResult(2, 0, [], 3).Summary);
        Assert.DoesNotContain("Skipped", new BankFeedResult(2, 0, []).Summary);
    }

    [Fact]
    public void Every_bank_feed_setting_is_a_connector_tool()
    {
        foreach (var name in new[] { "connect_bank_feed", "refresh_bank_feed_accounts", "link_bank_feed_account", "save_bank_feed_settings", "sync_bank_feed", "disconnect_bank_feed" })
            Assert.True(Tools.Find(name)!.Writes, name);
        Assert.False(Tools.Find("get_bank_feed")!.Writes);
        var sync = Tools.Find("sync_bank_feed")!.InputSchema["properties"]!.AsObject();
        Assert.True(sync.ContainsKey("since"));
        Assert.True(sync.ContainsKey("externalAccountId"));
    }

    [Fact]
    public void The_change_log_never_holds_the_redbark_key()
    {
        var args = JsonDocument.Parse("""{ "portfolioId": 3, "apiKey": "rbk_live_secretvalue9876" }""").RootElement;
        var logged = AgentToolRunner.AuditDetail(args)!;
        Assert.DoesNotContain("secretvalue", logged);
        Assert.Contains("9876", logged);
    }
}
