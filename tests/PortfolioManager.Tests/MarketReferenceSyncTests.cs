using PortfolioManager.Core.Prices;

namespace PortfolioManager.Tests;

public class MarketReferenceSyncTests
{
    [Theory]
    [InlineData("ASX", "bhp", "ASX", "BHP")]
    [InlineData("FOREX", "USDAUD", "FOREX", "USD/AUD")]
    [InlineData("forex", "usd/aud", "FOREX", "USD/AUD")]
    [InlineData("NASDAQ", "aapl", "NASDAQ", "AAPL")]
    public void NormaliseSymbol_standardises_case_and_six_letter_forex_pairs(
        string exIn, string codeIn, string exOut, string codeOut)
    {
        var (ex, cd) = MarketReferenceSyncService.NormaliseSymbol(exIn, codeIn);
        Assert.Equal(exOut, ex);
        Assert.Equal(codeOut, cd);
    }

    [Fact]
    public void ParseSymbolFilters_deduplicates_and_normalises_fx_pairs()
    {
        var filters = MarketReferenceSyncService.ParseSymbolFilters([
            "asx:bhp",
            "ASX:BHP",
            "FOREX:USDAUD",
            "FOREX:USD/AUD",
            "invalid-no-colon",
            "  ",
        ]);

        Assert.Equal(2, filters.Count);
        Assert.Contains(("ASX", "BHP"), filters);
        Assert.Contains(("FOREX", "USD/AUD"), filters);
    }

    [Fact]
    public void Bundle_round_trips_all_four_reference_sections_and_filters_invalid_rows()
    {
        var original = new MarketReferenceSyncBundle(
            MarketReferenceSyncService.SyncFormat,
            MarketReferenceSyncService.CurrentSchemaVersion,
            MarketReferenceSyncService.AppName,
            new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 10),
            [
                new("asx", "bhp", "BHP Group Limited", "Materials", "Metals & Mining"),
            ],
            [
                new("ASX", "BHP", new DateOnly(2026, 12, 9), 45.10m, 45.80m, 44.95m, 45.62m, 8123456),
                new("FOREX", "USDAUD", new DateOnly(2026, 12, 9), null, null, null, 1.545m, 0),
                new("ASX", "BAD", new DateOnly(2026, 12, 9), null, null, null, 0m, 0), // invalid close <= 0
            ],
            [
                new("2026-Q3", 2026, 3, 146.9m, "ABS All Groups CPI"),
                new("bad", 1900, 9, -1m, null), // invalid
            ],
            [
                new("ASX", "BHP", new DateOnly(2027, 6, 30), 46.50m, "MARKET_CLOSE", "30 Jun 2027 close"),
            ]);

        var json = MarketReferenceSyncService.SerializeBundle(original);
        var (parsed, err) = MarketReferenceSyncService.ParseBundle(json);

        Assert.Null(err);
        Assert.NotNull(parsed);
        Assert.Equal(MarketReferenceSyncService.SyncFormat, parsed!.Format);
        Assert.Single(parsed.Securities);
        Assert.Equal("BHP", parsed.Securities[0].StockCode);
        Assert.Equal(2, parsed.Prices.Count);
        Assert.Equal("USD/AUD", parsed.Prices[1].StockCode);
        Assert.Equal(1.545m, parsed.Prices[1].Open); // defaults to close when null
        Assert.Single(parsed.CpiIndex);
        Assert.Equal("2026-Q3", parsed.CpiIndex[0].Quarter);
        Assert.Single(parsed.TransitionalValuations);
        Assert.Equal(46.50m, parsed.TransitionalValuations[0].MarketValuePerUnit);
    }

    [Fact]
    public void ParseBundle_rejects_wrong_format_or_empty_payload()
    {
        var (b1, e1) = MarketReferenceSyncService.ParseBundle("""{"format":"something-else","prices":[]}""");
        Assert.Null(b1);
        Assert.Contains("Unexpected file format", e1!);

        var (b2, e2) = MarketReferenceSyncService.ParseBundle("""{"format":"market-reference-data-sync","prices":[]}""");
        Assert.Null(b2);
        Assert.Contains("did not contain any valid", e2!);
    }
}
