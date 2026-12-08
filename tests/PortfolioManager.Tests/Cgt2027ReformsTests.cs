using PortfolioManager.Core.Regions;
using PortfolioManager.Core.Tax;

namespace PortfolioManager.Tests;

public class Cgt2027ReformsTests
{
    private static readonly CgtDiscountRate Individual = CgtDiscount.RateFor("Individual", RegionSettings.Australia);
    private static readonly CgtDiscountRate Trust = CgtDiscount.RateFor("Family Trust", RegionSettings.Australia);
    private static readonly CgtDiscountRate Super = CgtDiscount.RateFor("SMSF", RegionSettings.Australia);
    private static readonly CgtDiscountRate Company = CgtDiscount.RateFor("Company", RegionSettings.Australia);
    private static readonly CgtDiscountRate NonAu = CgtDiscount.RateFor("Individual", RegionSettings.From("GB", 4, 6, "GBP", "en-GB"));

    private static readonly IReadOnlyDictionary<string, decimal> TestCpi = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
    {
        ["2027-Q2"] = 150.0m,
        ["2027-Q3"] = 151.5m,
        ["2028-Q3"] = 165.0m, // 165 / 150 = 1.100
        ["2028-Q4"] = 166.65m, // 166.65 / 151.5 = 1.100
        ["2029-Q3"] = 180.0m, // 180 / 150 = 1.200
    };

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Cpi_factor_rounds_to_three_decimal_places_and_floors_at_one()
    {
        Assert.Equal(1.100m, CpiIndex.Factor(165.0m, 150.0m));
        Assert.Equal(1.067m, CpiIndex.Factor(160.0m, 150.0m));
        Assert.Equal(1.000m, CpiIndex.Factor(145.0m, 150.0m)); // deflation floored at 1.000
    }

    [Fact]
    public void Individual_post_2027_over_12_months_uses_cpi_indexation()
    {
        // Acquired 15 Jul 2027 (2027-Q3 = 151.5), disposed 15 Oct 2028 (2028-Q4 = 166.65) -> factor 1.100
        var raw = new CgtEvent("ASX", "BHP", D(2027, 7, 15), D(2028, 10, 15), 100, 10_000m, 15_000m);
        var ev = CgtDiscount.Evaluate(raw, Individual, null, TestCpi);

        Assert.Equal(CgtRegime.Post2027Indexed, ev.Regime);
        Assert.Equal(1.100m, ev.CpiFactor);
        Assert.Equal(1_000m, ev.CpiReduction); // 10,000 * 0.100
        Assert.Equal(4_000m, ev.Post2027RealGain); // 15,000 - 11,000
        Assert.Equal(0m, ev.CapitalLoss);

        var summary = CgtDiscount.Summarise([ev], Individual);
        Assert.Equal(4_000m, summary.Post2027IndexedGains);
        Assert.Equal(0m, summary.Discount);
        Assert.Equal(4_000m, summary.NetCapitalGain);
        Assert.Equal(4_000m, summary.NetPost2027CapitalGain);
        Assert.Equal(0m, summary.NetLegacyCapitalGain);
        Assert.Equal(1_000m, summary.TotalCpiReduction);
    }

    [Fact]
    public void Cpi_indexation_is_gain_only_and_never_creates_or_increases_a_loss()
    {
        // Nominal gain of $500, indexed cost would be $11,000 (> $10,500 proceeds) -> capped at $0 gain, $0 loss
        var smallGain = new CgtEvent("ASX", "BHP", D(2027, 7, 15), D(2028, 10, 15), 100, 10_000m, 10_500m);
        var evGain = CgtDiscount.Evaluate(smallGain, Individual, null, TestCpi);
        Assert.Equal(CgtRegime.Post2027Indexed, evGain.Regime);
        Assert.Equal(0m, evGain.Post2027RealGain);
        Assert.Equal(500m, evGain.CpiReduction);
        Assert.Equal(0m, evGain.CapitalLoss);

        // Nominal loss of $800 -> remains $800 capital loss (not $1,800)
        var nominalLoss = new CgtEvent("ASX", "BHP", D(2027, 7, 15), D(2028, 10, 15), 100, 10_000m, 9_200m);
        var evLoss = CgtDiscount.Evaluate(nominalLoss, Individual, null, TestCpi);
        Assert.Equal(800m, evLoss.CapitalLoss);
        Assert.Equal(0m, evLoss.CpiReduction);
    }

    [Fact]
    public void Individual_post_2027_held_12_months_or_less_gets_no_indexation()
    {
        var raw = new CgtEvent("ASX", "CBA", D(2027, 8, 1), D(2028, 7, 1), 10, 1_000m, 1_500m);
        var ev = CgtDiscount.Evaluate(raw, Individual, null, TestCpi);

        Assert.Equal(CgtRegime.Post2027Other, ev.Regime);
        Assert.Equal(500m, ev.Post2027RealGain);
        Assert.Equal(0m, ev.CpiReduction);
        Assert.Equal(1m, ev.CpiFactor);
    }

    [Fact]
    public void Transitional_asset_with_30_june_2027_mv_splits_legacy_discount_and_post_2027_cpi()
    {
        // Bought 100 units @ $100 ($10,000) in 2025; MV on 30 Jun 2027 = $140 ($14,000); sold in Sep 2028 (2028-Q3 = 165, 2027-Q2 = 150 -> 1.100) for $18,000
        // Pre-2027 gain = 14,000 - 10,000 = $4,000 (legacy 50% discount -> $2,000 net)
        // Post-2027 gain = 18,000 - (14,000 * 1.100 = 15,400) = $2,600 real gain (CPI saved $1,400)
        var raw = new CgtEvent("ASX", "CSL", D(2025, 1, 10), D(2028, 9, 10), 100, 10_000m, 18_000m);
        var ev = CgtDiscount.Evaluate(raw, Trust, mv2027PerUnit: 140m, TestCpi);

        Assert.Equal(CgtRegime.TransitionalSplit, ev.Regime);
        Assert.False(ev.UsedTimeApportionmentFallback);
        Assert.Equal(4_000m, ev.LegacyDiscountGain);
        Assert.Equal(2_600m, ev.Post2027RealGain);
        Assert.Equal(1_400m, ev.CpiReduction);

        var s = CgtDiscount.Summarise([ev], Trust);
        Assert.Equal(2_000m, s.Discount);
        Assert.Equal(2_000m, s.NetLegacyCapitalGain);
        Assert.Equal(2_600m, s.NetPost2027CapitalGain);
        Assert.Equal(4_600m, s.NetCapitalGain);
    }

    [Fact]
    public void Transitional_asset_without_mv_falls_back_to_time_apportionment_and_flags_warning()
    {
        var raw = new CgtEvent("ASX", "WOW", D(2025, 6, 30), D(2029, 6, 30), 100, 10_000m, 14_000m);
        var ev = CgtDiscount.Evaluate(raw, Individual, mv2027PerUnit: null, TestCpi);

        Assert.Equal(CgtRegime.TransitionalSplit, ev.Regime);
        Assert.True(ev.UsedTimeApportionmentFallback);
        Assert.True((ev.LegacyDiscountGain ?? 0m) > 0m);

        var s = CgtDiscount.Summarise([ev], Individual);
        Assert.Equal(1, s.MissingTransitionalValuations);
    }

    [Fact]
    public void Pre_cgt_asset_is_exempt_pre_2027_and_only_post_2027_growth_is_taxable_after_reform()
    {
        // Disposed before 1 July 2027 -> completely exempt
        var preDisposal = new CgtEvent("ASX", "BHP", D(1984, 5, 1), D(2026, 5, 1), 100, 500m, 5_000m);
        var evExempt = CgtDiscount.Evaluate(preDisposal, Individual, null, TestCpi);
        Assert.Equal(CgtRegime.PreCgtExempt, evExempt.Regime);
        Assert.Equal(0m, CgtDiscount.Summarise([evExempt], Individual).NetCapitalGain);

        // Disposed on/after 1 July 2027 with 30 Jun 2027 MV = $50 ($5,000), sold for $6,500 at 2028-Q3 (factor 1.100 -> indexed MV $5,500 -> real gain $1,000)
        var postDisposal = new CgtEvent("ASX", "BHP", D(1984, 5, 1), D(2028, 9, 1), 100, 500m, 6_500m);
        var evPost = CgtDiscount.Evaluate(postDisposal, Individual, mv2027PerUnit: 50m, TestCpi);
        Assert.Equal(CgtRegime.TransitionalSplit, evPost.Regime);
        Assert.Equal(0m, evPost.LegacyDiscountGain);
        Assert.Equal(1_000m, evPost.Post2027RealGain);
        Assert.Equal(500m, evPost.CpiReduction);
    }

    [Fact]
    public void Super_fund_and_company_are_unchanged_after_1_july_2027()
    {
        var raw = new CgtEvent("ASX", "VAS", D(2027, 7, 15), D(2028, 10, 15), 100, 10_000m, 13_000m);

        var evSuper = CgtDiscount.Evaluate(raw, Super, null, TestCpi);
        Assert.Equal(CgtRegime.LegacyDiscount, evSuper.Regime);
        Assert.Equal(0m, evSuper.CpiReduction);
        var sumSuper = CgtDiscount.Summarise([evSuper], Super);
        Assert.Equal(1_000m, sumSuper.Discount); // 33⅓% of 3,000
        Assert.Equal(2_000m, sumSuper.NetCapitalGain);

        var evCo = CgtDiscount.Evaluate(raw, Company, null, TestCpi);
        Assert.Equal(CgtRegime.LegacyDiscount, evCo.Regime);
        var sumCo = CgtDiscount.Summarise([evCo], Company);
        Assert.Equal(0m, sumCo.Discount);
        Assert.Equal(3_000m, sumCo.NetCapitalGain);
    }

    [Fact]
    public void Non_australian_portfolios_are_completely_unaffected()
    {
        var raw = new CgtEvent("LSE", "HSBA", D(2027, 7, 15), D(2028, 10, 15), 100, 10_000m, 13_000m);
        var ev = CgtDiscount.Evaluate(raw, NonAu, null, TestCpi);

        Assert.Null(ev.Regime);
        Assert.Equal(0m, ev.CpiReduction);
        var sum = CgtDiscount.Summarise([ev], NonAu);
        Assert.Equal(0m, sum.Discount);
        Assert.Equal(3_000m, sum.NetCapitalGain);
    }

    [Fact]
    public void Losses_offset_other_then_post_2027_then_legacy_discount_gains()
    {
        var events = new[]
        {
            new CgtEvent("ASX", "A", D(2026, 1, 1), D(2028, 8, 1), 10, 1000m, 2000m, Regime: CgtRegime.LegacyDiscount, LegacyDiscountGain: 1000m),
            new CgtEvent("ASX", "B", D(2027, 8, 1), D(2028, 9, 1), 10, 1000m, 1800m, Regime: CgtRegime.Post2027Indexed, Post2027RealGain: 600m, CpiReduction: 200m),
            new CgtEvent("ASX", "C", D(2028, 1, 1), D(2028, 8, 1), 10, 1000m, 1300m, Regime: CgtRegime.LegacyOther, LegacyOtherGain: 300m),
            new CgtEvent("ASX", "D", D(2028, 1, 1), D(2028, 8, 1), 10, 2000m, 1000m, Regime: CgtRegime.Post2027Other, CapitalLoss: 1000m),
        };

        var s = CgtDiscount.Summarise(events, Individual);
        // 1000 loss -> 300 to Other, 600 to Post2027, 100 to LegacyDiscount (leaving 900 -> 450 discount -> 450 net)
        Assert.Equal(300m, s.LossesAppliedToOtherGains);
        Assert.Equal(600m, s.LossesAppliedToPost2027Gains);
        Assert.Equal(100m, s.LossesAppliedToDiscountGains);
        Assert.Equal(450m, s.Discount);
        Assert.Equal(450m, s.NetLegacyCapitalGain);
        Assert.Equal(0m, s.NetPost2027CapitalGain);
        Assert.Equal(450m, s.NetCapitalGain);
    }

    [Fact]
    public void Opening_capital_loss_chains_into_losses_brought_forward()
    {
        var events = new[]
        {
            new CgtEvent("ASX", "AAA", D(2023, 1, 1), D(2025, 9, 1), 100, 1000m, 2200m), // FY2026: 1200 discount gain
        };

        // $5,000 opening loss starting in FY2026 -> entering FY2026 = $5,000; entering FY2027 = $3,800 (5000 - 1200)
        Assert.Equal(0m, CgtDiscount.LossesBroughtForward(events, 2025, Individual, openingCapitalLoss: 5000m, openingLossFy: 2026));
        Assert.Equal(5000m, CgtDiscount.LossesBroughtForward(events, 2026, Individual, openingCapitalLoss: 5000m, openingLossFy: 2026));
        Assert.Equal(3800m, CgtDiscount.LossesBroughtForward(events, 2027, Individual, openingCapitalLoss: 5000m, openingLossFy: 2026));

        // Without starting FY, opening loss applies from earliest year
        Assert.Equal(5000m, CgtDiscount.LossesBroughtForward(events, 2025, Individual, openingCapitalLoss: 5000m));
        Assert.Equal(3800m, CgtDiscount.LossesBroughtForward(events, 2027, Individual, openingCapitalLoss: 5000m));
    }

    [Fact]
    public void Csv_formatters_emit_valid_headers_and_escape_quotes_and_commas()
    {
        var ev = new CgtEvent("ASX", "BHP", D(2027, 7, 15), D(2028, 10, 15), 100, 10_000m, 15_000m,
            Regime: CgtRegime.Post2027Indexed, Post2027RealGain: 4_000m, CpiFactor: 1.100m, CpiReduction: 1_000m,
            Note: "Note with, comma and \"quotes\"");
        var report = new CgtReturnReport(CgtDiscount.Summarise([ev], Individual), [ev], true, []);

        var csv = TaxReportCsv.FormatCapitalGains(report);
        Assert.Contains("EventType,Exchange,Code,Acquired,Disposed,Units,CostBase,Proceeds,NominalGain,HeldOver12m,Regime", csv);
        Assert.Contains("Post2027Indexed", csv);
        Assert.Contains("\"Note with, comma and \"\"quotes\"\"\"", csv);

        var inc = new TaxableIncomeReport(
            new TaxableIncomeSummary(0m, 500m, 214.29m, 0m, 0m, 0m, 0m, 714.29m),
            [new TaxableIncomeLine("ASX", "BHP", 2, 500m, 0m, 500m, 214.29m, 0m, 0m, 0m, 714.29m)]);
        var incCsv = TaxReportCsv.FormatTaxableIncome(inc, report);
        Assert.Contains("Exchange,Code,Payments,CashReceived,Unfranked,Franked,FrankingCredits", incCsv);
        Assert.Contains("NetCapitalGain,4000.00", incCsv);
    }
}
