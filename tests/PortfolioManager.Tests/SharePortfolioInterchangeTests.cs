using PortfolioManager.Core.CorporateActions;
using PortfolioManager.Core.Payouts;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.Regions;
using PortfolioManager.Core.Tax;
using PortfolioManager.Core.Trades;

namespace PortfolioManager.Tests;

public class SharePortfolioInterchangeTests
{
    [Fact]
    public void Fx_conversion_helpers_invert_cleanly_between_spm_and_portfolio_per_trade_unit()
    {
        // 1 USD = 1.54 AUD -> SPM stores ~0.64935065 USD per 1 AUD
        var spmRate = SharePortfolioInterchangeService.PortfolioPerTradeUnitToSpmRate(1.54m);
        Assert.Equal(0.64935065m, spmRate);
        var back = SharePortfolioInterchangeService.SpmRateToPortfolioPerTradeUnit(spmRate);
        Assert.Equal(1.54m, Math.Round(back, 2));
    }

    [Fact]
    public void Export_and_parse_round_trip_preserves_foreign_fx_payouts_returns_and_overrides()
    {
        var portfolio = new PortfolioSummary(42, "Smith Family Trust", "Trust", PortfolioAccess.Full);
        var cgtLoss = new PortfolioCgtLossSettings(42, 1250.50m, 2025);
        ShareTrade[] trades =
        [
            new(1, new DateTime(2025, 3, 10), "Buy", "ASX", "BHP", "BHP Group", 100, 42.50, 9.50, "AUD", 1.0, 4259.50m, 42.595, "Initial buy"),
            new(2, new DateTime(2025, 6, 1), "Buy", "NASDAQ", "AAPL", "Apple Inc", 10, 200.0, 5.0, "USD", 0.65, 2005.00m, 308.46, "US buy"),
        ];
        Payout[] payouts =
        [
            new(10, "ASX", "BHP", new DateTime(2025, 9, 25), 110m, 110m, 0m, 47.14m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, "Final div", true),
            new(11, "RENTAL", "12 MAIN ST", new DateTime(2025, 9, 30), 2000m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 2000m, 0m, "Rent", true), // excluded (rental)
        ];
        SplitRecord[] splits =
        [
            new(5, "ASX", "BHP", new DateTime(2024, 1, 15), "SPLIT", 2.0, new DateTime(2024, 1, 16), 1, 0),
        ];
        CapitalReturnRecord[] returns =
        [
            new(8, "ASX", "BHP", new DateTime(2025, 11, 1), 0.50, 50m, "RoC"),
        ];
        TransitionalValuationRecord[] vals =
        [
            new(1, 0, "ASX", "BHP", new DateOnly(2027, 6, 30), 46.50m, "MARKET_CLOSE", "Shared"), // excluded (shared)
            new(2, 42, "ASX", "BHP", new DateOnly(2027, 6, 30), 47.00m, "MANUAL", "Override"), // included (portfolio)
        ];

        var bundle = SharePortfolioInterchangeService.BuildExportBundle(
            portfolio, "AUD", cgtLoss, trades, payouts, splits, returns, vals,
            new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc));
        var json = SharePortfolioInterchangeService.SerializeBundle(bundle);
        var (parsed, err) = SharePortfolioInterchangeService.ParseBundle(json);

        Assert.Null(err);
        Assert.NotNull(parsed);
        Assert.Equal(SharePortfolioInterchangeService.TransferFormat, parsed!.Format);
        Assert.Equal(1250.50m, parsed.Settings.OpeningCapitalLoss);
        Assert.Equal(2, parsed.Trades.Count);
        Assert.Equal(0.65m, parsed.Trades[1].TradePerPortfolioUnitFx);
        Assert.Equal(1.53846154m, parsed.Trades[1].PortfolioPerTradeUnitFx);
        Assert.Single(parsed.Payouts); // rental payout excluded
        Assert.Single(parsed.CorporateActions);
        Assert.Single(parsed.CostBaseAdjustments);
        var ov = Assert.Single(parsed.TransitionalValuations); // only portfolio override exported
        Assert.Equal(47.00m, ov.MarketValuePerUnit);
    }

    [Fact]
    public void Preview_flags_existing_trades_payouts_and_returns_as_duplicates()
    {
        ShareTrade[] existingTrades =
        [
            new(1, new DateTime(2025, 3, 10), "Buy", "ASX", "BHP", "BHP", 100, 42.50, 9.50, "AUD", 1.0, 4259.50m, 42.595, ""),
        ];
        Payout[] existingPayouts =
        [
            new(1, "ASX", "BHP", new DateTime(2025, 9, 25), 110m, 110m, 0m, 47.14m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, "", true),
        ];
        CapitalReturnRecord[] existingReturns =
        [
            new(1, "ASX", "BHP", new DateTime(2025, 11, 1), 0.50, 50m, ""),
        ];

        var bundle = new SharePortfolioTransferBundle(
            SharePortfolioInterchangeService.TransferFormat, "1.0", "External", DateTime.UtcNow,
            new("Client", "Individual", "AUD", 0m, null),
            [
                new("k1", new DateOnly(2025, 3, 10), "BUY", "ASX", "BHP", "BHP", 100m, 42.50m, 9.50m, "AUD", 1m, 1m, 4259.50m, null, null),
                new("k2", new DateOnly(2025, 4, 15), "BUY", "ASX", "CBA", "CBA", 20m, 150.00m, 9.50m, "AUD", 1m, 1m, 3009.50m, null, null),
            ],
            [
                new("p1", new DateOnly(2025, 9, 25), "ASX", "BHP", 110m, 110m, 0m, 47.14m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, true, null),
            ],
            [],
            [
                new(new DateOnly(2025, 11, 1), "ASX", "BHP", "RETURN_OF_CAPITAL", 0.50m, 50m, null),
            ],
            []);

        var preview = SharePortfolioInterchangeService.PreviewImportPure(bundle, existingTrades, existingPayouts, existingReturns);
        Assert.Equal(1, preview.NewTrades);
        Assert.Equal(1, preview.DuplicateTrades);
        Assert.Equal(0, preview.NewPayouts);
        Assert.Equal(1, preview.DuplicatePayouts);
        Assert.Equal(0, preview.NewCostBaseAdjustments);
        Assert.Equal(1, preview.DuplicateCostBaseAdjustments);
    }

    // -----------------------------------------------------------------------
    // Canonical ATO CGT Cross-Engine Parity Fixtures
    // Identical inputs and expected cent-exact outputs verified in both
    // Share Portfolio Manager (C#) and downstream TypeScript CGT tests.
    // -----------------------------------------------------------------------

    private static readonly Dictionary<string, decimal> ParityCpi = new(StringComparer.OrdinalIgnoreCase)
    {
        ["2027-Q2"] = 150.0m,
        ["2027-Q3"] = 150.0m,
        ["2029-Q1"] = 165.0m,
    };

    [Fact]
    public void Parity_1_pre_2027_individual_50pct_discount_and_ato_loss_ordering()
    {
        var rate = CgtDiscount.RateFor("Individual", RegionSettings.Australia);
        var events = new[]
        {
            CgtDiscount.Evaluate(new("ASX", "BHP", new(2024, 1, 10), new(2026, 3, 15), 100m, 10000m, 16000m), rate, null, ParityCpi),
            CgtDiscount.Evaluate(new("ASX", "CBA", new(2025, 10, 1), new(2026, 3, 15), 50m, 5000m, 7000m), rate, null, ParityCpi),
            CgtDiscount.Evaluate(new("ASX", "TLS", new(2025, 1, 10), new(2026, 4, 1), 100m, 4000m, 1000m), rate, null, ParityCpi),
        };

        var summary = CgtDiscount.Summarise(events, rate, priorYearLosses: 500m);
        Assert.Equal(6000m, summary.DiscountGains);
        Assert.Equal(2000m, summary.OtherGains);
        Assert.Equal(3000m, summary.CurrentYearLosses);
        Assert.Equal(2000m, summary.LossesAppliedToOtherGains);
        Assert.Equal(1500m, summary.LossesAppliedToDiscountGains);
        Assert.Equal(2250m, summary.Discount);
        Assert.Equal(2250m, summary.NetCapitalGain);
        Assert.Equal(0m, summary.LossCarriedForward);
    }

    [Fact]
    public void Parity_2_post_2027_individual_cpi_indexation_gain_only()
    {
        var rate = CgtDiscount.RateFor("Individual", RegionSettings.Australia);
        var ev = CgtDiscount.Evaluate(
            new("ASX", "BHP", new(2027, 8, 1), new(2029, 2, 15), 100m, 10000m, 14000m),
            rate, null, ParityCpi);
        var summary = CgtDiscount.Summarise([ev], rate);

        Assert.Equal(CgtRegime.Post2027Indexed, ev.Regime);
        Assert.Equal(1000m, summary.TotalCpiReduction);
        Assert.Equal(3000m, summary.Post2027IndexedGains);
        Assert.Equal(0m, summary.Discount);
        Assert.Equal(3000m, summary.NetCapitalGain);
    }

    [Fact]
    public void Parity_3_post_2027_transitional_split_with_locked_mv_2027()
    {
        var rate = CgtDiscount.RateFor("Individual", RegionSettings.Australia);
        var ev = CgtDiscount.Evaluate(
            new("ASX", "BHP", new(2024, 5, 1), new(2029, 2, 15), 100m, 10000m, 18000m),
            rate, mv2027PerUnit: 140m, cpiByQuarter: ParityCpi);
        var summary = CgtDiscount.Summarise([ev], rate);

        Assert.Equal(CgtRegime.TransitionalSplit, ev.Regime);
        Assert.Equal(4000m, summary.DiscountGains);
        Assert.Equal(2000m, summary.Discount);
        Assert.Equal(2000m, summary.NetLegacyCapitalGain);
        Assert.Equal(1400m, summary.TotalCpiReduction);
        Assert.Equal(2600m, summary.NetPost2027CapitalGain);
        Assert.Equal(4600m, summary.NetCapitalGain);
    }

    [Fact]
    public void Parity_4_and_5_smsf_33pct_and_company_0pct_unchanged_post_2027()
    {
        var smsfRate = CgtDiscount.RateFor("Superfund", RegionSettings.Australia);
        var smsfEv = CgtDiscount.Evaluate(
            new("ASX", "BHP", new(2027, 8, 1), new(2029, 2, 15), 100m, 10000m, 16000m),
            smsfRate, null, ParityCpi);
        var smsfSum = CgtDiscount.Summarise([smsfEv], smsfRate);
        Assert.Equal(2000m, smsfSum.Discount);
        Assert.Equal(4000m, smsfSum.NetCapitalGain);
        Assert.Equal(0m, smsfSum.TotalCpiReduction);

        var coRate = CgtDiscount.RateFor("Company", RegionSettings.Australia);
        var coEv = CgtDiscount.Evaluate(
            new("ASX", "BHP", new(2027, 8, 1), new(2029, 2, 15), 100m, 10000m, 16000m),
            coRate, null, ParityCpi);
        var coSum = CgtDiscount.Summarise([coEv], coRate);
        Assert.Equal(0m, coSum.Discount);
        Assert.Equal(6000m, coSum.NetCapitalGain);
    }
}
