using PortfolioManager.Core.Holdings;
using PortfolioManager.Core.Prices;

namespace PortfolioManager.Tests;

public class PriceAgeTests
{
    private static readonly DateOnly Monday = new(2026, 12, 21);

    [Theory]
    [InlineData("2026-12-18", 1)] // Friday's price on Monday
    [InlineData("2026-12-21", 0)]
    [InlineData("2026-12-22", 0)] // a future date is never old
    [InlineData("2026-12-14", 5)] // a week ago
    [InlineData("2026-12-11", 6)]
    [InlineData("2026-11-21", 21)] // a Saturday four weeks back
    public void Trading_days_are_weekdays(string priceDate, int expected) =>
        Assert.Equal(expected, PriceAge.TradingDaysSince(DateOnly.Parse(priceDate), Monday));

    [Theory]
    [InlineData("ASX", "2026-12-14", false)]
    [InlineData("ASX", "2026-12-11", true)]
    [InlineData("NASDAQ", null, true)]
    [InlineData("CRYPTO", "2025-04-23", true)]
    [InlineData("FUND", "2025-04-23", false)]   // hand-entered valuations last until the next one
    [InlineData(" property ", null, false)]
    [InlineData("FOREX", "2025-04-23", false)]
    public void Old_market_prices_are_flagged(string exchange, string? priceDate, bool old) =>
        Assert.Equal(old, PriceAge.IsOld(exchange, priceDate is null ? null : DateOnly.Parse(priceDate), Monday));

    [Theory]
    [InlineData(null, 1000, "2026-12-11")]          // nothing on file: the normal window
    [InlineData("2026-12-15", 1000, "2026-12-11")]  // up to date
    [InlineData("2025-04-23", 1000, "2025-04-24")]  // a long gap is filled from the day after
    [InlineData("2025-04-23", 0, "2026-12-11")]     // catching up turned off
    [InlineData("2020-01-01", 365, "2025-12-21")]   // but no further back than the limit
    [InlineData("2020-01-01", 5, "2026-12-11")]     // a limit shorter than the window keeps the window
    public void A_gap_in_prices_is_fetched_from_the_day_after_the_last_price(string? latest, int maxDays, string expected) =>
        Assert.Equal(DateOnly.Parse(expected),
            PriceAge.FetchFrom(new DateOnly(2026, 12, 11), Monday, latest is null ? null : DateOnly.Parse(latest), maxDays));

    [Fact]
    public void Holdings_get_their_price_date_and_old_ones_are_listed()
    {
        var summary = new HoldingsSummary(
        [
            new("NEW", "ASX", 10, 1, 10, 0, 0, 0, "-"),
            new("OLD", "ASX", 10, 1, 10, 0, 0, 0, "-"),
            new("NONE", "NYSE", 5, 0, 0, 0, 0, 0, "-"),
            new("SOLD", "ASX", 0, 0, 0, 0, 0, 0, "-"),
            new("HOME", "PROPERTY", 1, 1, 1, 0, 0, 0, "-"),
        ], new(0, 0, 0, 0));
        var dates = new[] { ("asx", "new ", new DateOnly(2026, 12, 18)), ("ASX", "OLD", new DateOnly(2025, 4, 23)), ("ASX", "SOLD", new DateOnly(2025, 1, 1)) };

        var result = HoldingsService.WithPriceDates(summary, dates, Monday);

        Assert.Equal(new DateOnly(2026, 12, 18), result.Holdings[0].PriceDate);
        Assert.Equal(["OLD", "NONE"], result.OldPrices);
        Assert.Null(result.Holdings[4].PriceDate);
    }

    [Fact]
    public void Updater_is_overdue_only_after_it_has_run_and_then_stopped()
    {
        var now = new DateTime(2026, 12, 21, 9, 0, 0);
        PriceUpdateRun Run(DateTime finished, int exit = 0, int symbols = 10, int failed = 0) =>
            new(finished.AddMinutes(-5), finished, exit, symbols, failed, 10, null, null);

        Assert.False(PriceUpdateRunRules.IsOverdue([], now)); // never set up: no nagging
        Assert.False(PriceUpdateRunRules.IsOverdue([Run(now.AddHours(-13))], now));
        Assert.True(PriceUpdateRunRules.IsOverdue([Run(now.AddHours(-13), exit: 2, failed: 10), Run(now.AddDays(-3))], now));
        Assert.True(PriceUpdateRunRules.IsOverdue([Run(now.AddHours(-13), exit: 2, symbols: 0)], now)); // e.g. no API key
        Assert.False(PriceUpdateRunRules.IsOverdue([Run(now.AddHours(-13), exit: 1, failed: 2)], now)); // one delisted code isn't a stop
    }

    [Fact]
    public void Run_message_lists_failures_and_is_cut_to_fit()
    {
        var summary = new PriceUpdateSummary(Monday, Monday,
        [
            new(new PriceSymbol("ASX", "AAA"), PriceFetchStatus.Ok, 1, Monday, null),
            new(new PriceSymbol("ASX", "BBB"), PriceFetchStatus.NotFound, 0, null, "Unknown ticker"),
        ], ["ASX: timeout"]);

        Assert.Equal("ASX:BBB: Unknown ticker; ASX: timeout", PriceUpdateRunRules.Summarise(summary, null));
        Assert.Null(PriceUpdateRunRules.Summarise(null, null));
        Assert.Equal(20, PriceUpdateRunRules.Summarise(summary, new string('x', 50), max: 20)!.Length);
    }
}
