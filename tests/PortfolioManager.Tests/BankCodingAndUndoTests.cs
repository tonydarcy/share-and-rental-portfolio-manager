using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Trades;
using PortfolioManager.Web.Api;

namespace PortfolioManager.Tests;

public class BankCodingAndUndoTests
{
    [Fact]
    public void Trade_from_bank_line_back_calculates_buy_and_sell_unit_price()
    {
        // Withdrawal $4,519.95 for 100 BHP with $19.95 brokerage -> Buy at $45.00/unit
        var buyLine = new UnallocatedLine(1, new DateOnly(2026, 10, 5), "COMMSEC BHP BUY", -4519.95m);
        var buy = BankTradeCalculator.Build(buyLine, new BankTradeInput
        {
            Market = "ASX",
            Code = "bhp",
            Quantity = 100m,
            Brokerage = 19.95m,
            Currency = "AUD",
            ExchangeRate = 1m,
        }, new DateOnly(2026, 12, 8));

        Assert.True(buy.IsValid);
        Assert.Equal(TradeType.Buy, buy.Value!.Type);
        Assert.Equal("BHP", buy.Value.Code);
        Assert.Equal(45.00m, buy.Value.Price);
        Assert.Null(buy.Value.Cash); // Settled via Trade Clearing match
        Assert.Equal(4519.95m, buy.Value.PortfolioCurrencyTotal);

        // Deposit $4,980.05 for 100 BHP with $19.95 brokerage -> Sell at $50.00/unit
        var sellLine = new UnallocatedLine(2, new DateOnly(2026, 11, 1), "COMMSEC BHP SELL", 4980.05m);
        var sell = BankTradeCalculator.Build(sellLine, new BankTradeInput
        {
            Market = "ASX",
            Code = "BHP",
            Quantity = 100m,
            Brokerage = 19.95m,
            Currency = "AUD",
            ExchangeRate = 1m,
        }, new DateOnly(2026, 12, 8));

        Assert.True(sell.IsValid);
        Assert.Equal(TradeType.Sell, sell.Value!.Type);
        Assert.Equal(50.00m, sell.Value.Price);
        Assert.Equal(4980.05m, sell.Value.PortfolioCurrencyTotal);
    }

    [Fact]
    public void Trade_from_bank_line_rejects_brokerage_exceeding_buy_settlement()
    {
        var line = new UnallocatedLine(1, new DateOnly(2026, 10, 5), "SMALL BUY", -15m);
        var res = BankTradeCalculator.Build(line, new BankTradeInput
        {
            Market = "ASX",
            Code = "CBA",
            Quantity = 10m,
            Brokerage = 20m,
            Currency = "AUD",
            ExchangeRate = 1m,
        }, new DateOnly(2026, 12, 8));

        Assert.False(res.IsValid);
    }

    [Theory]
    [InlineData("DIRECT CREDIT 401234 BHP GROUP DIVIDEND", "BHP")]
    [InlineData("CommSec settlement - VAS ETF", "VAS")]
    [InlineData("MONTHLY ACCOUNT FEE", null)]
    public void Ticker_guesser_finds_known_codes_in_bank_narration(string narration, string? expected)
    {
        var guessed = BankTradeCalculator.SuggestTicker(narration, ["BHP", "CBA", "VAS"]);
        Assert.Equal(expected, guessed);
    }

    [Fact]
    public void Undo_batch_keys_and_summary_messages_format_cleanly()
    {
        var key = BankUndoService.NewBatchKey("rules");
        Assert.StartsWith("RULES-", key);
        Assert.Equal(14, key.Length);

        var ok = new UndoBatchResult(key, 3, []);
        Assert.True(ok.Ok);
        Assert.Equal("Undid 3 items.", ok.SummaryMessage);

        var partial = new UndoBatchResult(key, 2, [new UndoSkippedItem(10, "In a locked period.")]);
        Assert.Contains("Undid 2 items", partial.SummaryMessage);
        Assert.Contains("1 skipped", partial.SummaryMessage);
    }

    [Fact]
    public void New_bank_coding_rules_and_undo_mcp_tools_are_registered_with_expected_permissions()
    {
        var tools = new AgentTools();
        string[] readTools = ["list_allocation_rules", "test_allocation_rules", "preview_allocation_rules", "list_undo_batches"];
        string[] writeTools = ["save_allocation_rule", "apply_allocation_rules", "allocate_bank_transactions_bulk", "add_trade_from_bank_transaction", "undo_batch"];

        foreach (var name in readTools)
        {
            var t = tools.Find(name);
            Assert.NotNull(t);
            Assert.False(t!.Writes);
            Assert.True(t.NeedsPortfolio);
        }

        foreach (var name in writeTools)
        {
            var t = tools.Find(name);
            Assert.NotNull(t);
            Assert.True(t!.Writes);
            Assert.True(t.NeedsPortfolio);
        }
    }
}
