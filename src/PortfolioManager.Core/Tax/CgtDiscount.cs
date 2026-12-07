using PortfolioManager.Core.Regions;

namespace PortfolioManager.Core.Tax;

/// <summary>NotApplicable is a portfolio outside Australia, where no CGT discount is worked out.</summary>
public enum CgtEntityKind { Individual, Trust, SuperFund, Company, Unknown, NotApplicable }

/// <summary>The CGT discount for a portfolio's entity type. Assumed is true when the type wasn't recognised and 50% was used.</summary>
public sealed record CgtDiscountRate(CgtEntityKind Kind, decimal Rate, bool Assumed)
{
    /// <summary>No discount, because the portfolio isn't in Australia.</summary>
    public static readonly CgtDiscountRate None = new(CgtEntityKind.NotApplicable, 0m, false);

    public bool Applies => Kind != CgtEntityKind.NotApplicable;

    /// <summary>
    /// True for Australian Individuals and Trusts subject to the 1 July 2027 CGT reforms
    /// (CPI cost-base indexation replacing the 50% discount on post-1 Jul 2027 growth).
    /// Super funds (33⅓%) and companies (0%) are unchanged.
    /// </summary>
    public bool SubjectTo2027Reform => Applies && Kind is CgtEntityKind.Individual or CgtEntityKind.Trust or CgtEntityKind.Unknown;

    public string RateText => Kind == CgtEntityKind.SuperFund ? "33⅓%" : $"{Rate * 100:0.##}%";
}

public enum CgtEventType
{
    /// <summary>CGT event A1: shares sold.</summary>
    Sale,

    /// <summary>CGT event G1: a return of capital more than the parcel's cost base. Proceeds is the excess.</summary>
    CapitalReturnExcess,

    /// <summary>A capital gain distributed by a fund (its annual tax statement). Discount gains are grossed up and dated
    /// as held over a year, so the holder's own discount applies; other gains are not discounted.</summary>
    FundCapitalGain,

    /// <summary>A rental property sold (Rental properties > Sale): the owner's share after any main residence exemption.</summary>
    PropertySale,
}

/// <summary>Australian CGT calculation regime applied to a parcel disposal.</summary>
public enum CgtRegime
{
    LegacyDiscount,
    LegacyOther,
    PreCgtExempt,
    Post2027Indexed,
    Post2027Other,
    TransitionalSplit,
}

/// <summary>
/// Shares from one purchase sold in one sale, which is one CGT event, or the part of a return of
/// capital that one parcel's cost base couldn't absorb (G1). Amounts are in dollars and cents.
/// </summary>
public sealed record CgtEvent(
    string ExchangeCode,
    string StockCode,
    DateOnly Acquired,
    DateOnly Disposed,
    decimal Units,
    decimal CostBase,
    decimal Proceeds,
    CgtEventType Type = CgtEventType.Sale,
    int SellTradeId = 0,
    int BuyTradeId = 0,
    CgtRegime? Regime = null,
    decimal? LegacyDiscountGain = null,
    decimal? LegacyOtherGain = null,
    decimal? Post2027RealGain = null,
    decimal? CpiFactor = null,
    decimal CpiReduction = 0m,
    decimal? CapitalLoss = null,
    decimal? TransitionalMvPerUnit = null,
    bool UsedTimeApportionmentFallback = false,
    string? Note = null)
{
    public decimal Gain => Proceeds - CostBase;

    public bool IsCapitalReturn => Type == CgtEventType.CapitalReturnExcess;

    public bool IsFundGain => Type == CgtEventType.FundCapitalGain;

    public bool IsPropertySale => Type == CgtEventType.PropertySale;

    public bool DiscountEligible => CgtDiscount.Qualifies(Acquired, Disposed);
}

/// <summary>
/// The capital gains figures for a tax return. Losses go against other gains first, then post-1 Jul 2027
/// real gains, then legacy discount gains, and the discount is taken off the legacy discount gains that are left.
/// </summary>
public sealed record CgtSummary(
    CgtDiscountRate Rate,
    decimal DiscountGains,
    decimal OtherGains,
    decimal CurrentYearLosses,
    decimal PriorYearLosses,
    decimal LossesAppliedToOtherGains,
    decimal LossesAppliedToDiscountGains,
    decimal Discount,
    decimal NetCapitalGain,
    decimal LossCarriedForward,
    decimal Post2027IndexedGains = 0m,
    decimal LossesAppliedToPost2027Gains = 0m,
    decimal TotalCpiReduction = 0m,
    decimal NetLegacyCapitalGain = 0m,
    decimal NetPost2027CapitalGain = 0m,
    int MissingTransitionalValuations = 0)
{
    public decimal GrossGains => DiscountGains + OtherGains + Post2027IndexedGains;

    public decimal LossesApplied => LossesAppliedToOtherGains + LossesAppliedToPost2027Gains + LossesAppliedToDiscountGains;

    public bool Has2027ReformActivity => Post2027IndexedGains > 0 || TotalCpiReduction > 0 || NetPost2027CapitalGain > 0;
}

/// <summary>
/// The Australian CGT discount and 1 July 2027 CGT reforms (Treasury Laws Amendment (Tax Reform No. 1) Act 2026):
/// who gets the discount, when CPI cost-base indexation and 30 June 2027 transitional splits apply, and how losses are applied.
/// </summary>
public static class CgtDiscount
{
    /// <summary>
    /// Individuals and trusts get 50%, complying super funds 33⅓% and companies nothing. The legacy
    /// site offers Individual, Company, Superfund and Other, and the profile page takes free text,
    /// so anything else (Other included) is treated as 50% and flagged.
    /// </summary>
    public static CgtDiscountRate RateFor(string? entityType) => RateFor(entityType, RegionSettings.Current);

    /// <summary>The discount for the entity type, or none when the portfolio isn't in Australia.</summary>
    public static CgtDiscountRate RateFor(string? entityType, RegionSettings region)
    {
        if (!region.IsAustralia)
            return CgtDiscountRate.None;
        var t = new string((entityType ?? "").ToLowerInvariant().Where(char.IsLetter).ToArray());
        if (t.Contains("super") || t.Contains("smsf"))
            return new(CgtEntityKind.SuperFund, 1m / 3m, false);
        if (t.Contains("trust"))
            return new(CgtEntityKind.Trust, 0.5m, false);
        if (t.Contains("company") || t.Contains("ptyltd") || t.Contains("corporat"))
            return new(CgtEntityKind.Company, 0m, false);
        if (t.Contains("individual") || t is "person" or "personal")
            return new(CgtEntityKind.Individual, 0.5m, false);
        return new(CgtEntityKind.Unknown, 0.5m, true);
    }

    /// <summary>
    /// The first sale date that qualifies. The parcel must be held for more than 12 months, not
    /// counting the days it was bought and sold, so that's the day after the anniversary. A parcel
    /// bought on 29 February has its anniversary on 28 February in other years.
    /// </summary>
    public static DateOnly EligibleFrom(DateOnly acquired) => acquired.AddYears(1).AddDays(1);

    public static bool Qualifies(DateOnly acquired, DateOnly disposed) => disposed >= EligibleFrom(acquired);

    private static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Evaluates one CGT event under Australian legacy and 1 July 2027 reform rules.
    /// Returns the event unchanged for non-Australian portfolios.
    /// </summary>
    public static CgtEvent Evaluate(
        CgtEvent raw,
        CgtDiscountRate rate,
        decimal? mv2027PerUnit = null,
        IReadOnlyDictionary<string, decimal>? cpiByQuarter = null)
    {
        if (!rate.Applies)
            return raw;

        var cpi = cpiByQuarter is { Count: > 0 } ? cpiByQuarter : CpiIndex.DefaultSeries;
        var isPreCgt = raw.Acquired < CpiIndex.PreCgtCutoff && !raw.IsFundGain;

        // Fund distributed capital gains (AMMA statements)
        if (raw.IsFundGain)
        {
            if (raw.Disposed >= CpiIndex.ReformDate && rate.SubjectTo2027Reform)
            {
                return raw.Gain < 0
                    ? raw with { Regime = CgtRegime.Post2027Other, CapitalLoss = -raw.Gain }
                    : raw with { Regime = CgtRegime.Post2027Other, Post2027RealGain = raw.Gain, Note = "Fund distribution (post-1 Jul 2027)" };
            }
            return raw.Gain < 0
                ? raw with { Regime = raw.DiscountEligible ? CgtRegime.LegacyDiscount : CgtRegime.LegacyOther, CapitalLoss = -raw.Gain }
                : raw.DiscountEligible
                    ? raw with { Regime = CgtRegime.LegacyDiscount, LegacyDiscountGain = raw.Gain }
                    : raw with { Regime = CgtRegime.LegacyOther, LegacyOtherGain = raw.Gain };
        }

        // Pre-1 July 2027 disposals, or SuperFund / Company (unchanged by 1 July 2027 reform)
        if (raw.Disposed < CpiIndex.ReformDate || !rate.SubjectTo2027Reform)
        {
            if (isPreCgt)
            {
                return raw with
                {
                    Regime = CgtRegime.PreCgtExempt,
                    LegacyDiscountGain = 0m,
                    LegacyOtherGain = 0m,
                    Post2027RealGain = 0m,
                    CapitalLoss = 0m,
                    Note = "Pre-CGT asset (acquired before 20 Sep 1985) — exempt",
                };
            }
            if (raw.Gain < 0)
            {
                return raw with
                {
                    Regime = raw.DiscountEligible ? CgtRegime.LegacyDiscount : CgtRegime.LegacyOther,
                    CapitalLoss = -raw.Gain,
                };
            }
            return raw.DiscountEligible
                ? raw with { Regime = CgtRegime.LegacyDiscount, LegacyDiscountGain = raw.Gain }
                : raw with { Regime = CgtRegime.LegacyOther, LegacyOtherGain = raw.Gain };
        }

        // Post-1 July 2027 disposal for Individual / Trust / Unknown
        if (raw.IsCapitalReturn)
        {
            return raw.Gain < 0
                ? raw with { Regime = CgtRegime.Post2027Other, CapitalLoss = -raw.Gain }
                : raw with { Regime = CgtRegime.Post2027Other, Post2027RealGain = raw.Gain, Note = "CGT event G1 excess (post-1 Jul 2027)" };
        }

        // Pure post-1 July 2027 acquisition
        if (raw.Acquired >= CpiIndex.ReformDate)
        {
            if (raw.Gain < 0)
            {
                return raw with
                {
                    Regime = CgtRegime.Post2027Other,
                    Post2027RealGain = 0m,
                    CapitalLoss = -raw.Gain,
                    CpiFactor = 1m,
                    CpiReduction = 0m,
                };
            }
            if (raw.Gain == 0 || !raw.DiscountEligible || raw.CostBase <= 0)
            {
                return raw with
                {
                    Regime = CgtRegime.Post2027Other,
                    Post2027RealGain = raw.Gain,
                    CapitalLoss = 0m,
                    CpiFactor = 1m,
                    CpiReduction = 0m,
                    Note = raw.Gain > 0 && !raw.DiscountEligible ? "Held ≤ 12 months (no CPI indexation)" : null,
                };
            }

            var baseQ = CpiIndex.QuarterKey(raw.Acquired);
            var dispQ = CpiIndex.QuarterKey(raw.Disposed);
            var (factor, cpiNote) = ResolveCpiFactor(baseQ, dispQ, cpi);
            var indexedCost = R2(raw.CostBase * factor);
            var realGain = Math.Max(0m, R2(raw.Proceeds - indexedCost));
            var cpiSaved = Math.Max(0m, R2(raw.Gain - realGain));

            return raw with
            {
                Regime = CgtRegime.Post2027Indexed,
                Post2027RealGain = realGain,
                CapitalLoss = 0m,
                CpiFactor = factor,
                CpiReduction = cpiSaved,
                Note = cpiNote,
            };
        }

        // Transitional asset: acquired < 2027-07-01, disposed >= 2027-07-01
        var dispQuarter = CpiIndex.QuarterKey(raw.Disposed);
        var (postFactor, postCpiNote) = raw.DiscountEligible
            ? ResolveCpiFactor(CpiIndex.TransitionBaseQuarter, dispQuarter, cpi)
            : (1m, (string?)null);

        if (mv2027PerUnit is > 0 && raw.Units > 0 && !raw.IsPropertySale)
        {
            var mvTotal = R2(mv2027PerUnit.Value * raw.Units);
            var postRaw = R2(raw.Proceeds - mvTotal);

            if (isPreCgt)
            {
                // Pre-1 Jul 2027 growth on Pre-CGT asset is exempt; post-1 Jul 2027 growth/loss is taxable
                if (postRaw < 0)
                {
                    return raw with
                    {
                        Regime = CgtRegime.TransitionalSplit,
                        LegacyDiscountGain = 0m,
                        Post2027RealGain = 0m,
                        CapitalLoss = -postRaw,
                        TransitionalMvPerUnit = mv2027PerUnit,
                        CpiFactor = 1m,
                        Note = "Pre-CGT asset: pre-1 Jul 2027 exempt; post-1 Jul 2027 loss from 30 Jun 2027 MV",
                    };
                }
                var indexedMv = raw.DiscountEligible ? R2(mvTotal * postFactor) : mvTotal;
                var postReal = Math.Max(0m, R2(raw.Proceeds - indexedMv));
                var cpiSaved = Math.Max(0m, R2(postRaw - postReal));
                return raw with
                {
                    Regime = CgtRegime.TransitionalSplit,
                    LegacyDiscountGain = 0m,
                    Post2027RealGain = postReal,
                    CapitalLoss = 0m,
                    TransitionalMvPerUnit = mv2027PerUnit,
                    CpiFactor = raw.DiscountEligible ? postFactor : 1m,
                    CpiReduction = cpiSaved,
                    Note = JoinNotes("Pre-CGT asset: pre-1 Jul 2027 exempt; post-1 Jul 2027 indexed from 30 Jun 2027 MV", postCpiNote),
                };
            }

            var preRaw = R2(mvTotal - raw.CostBase);
            decimal legDisc = 0m, legOther = 0m, postRealGain = 0m, cpiReduction = 0m, capLoss = 0m;

            if (preRaw >= 0 && postRaw >= 0)
            {
                if (raw.DiscountEligible) legDisc = preRaw;
                else legOther = preRaw;

                if (postRaw > 0)
                {
                    var indexedMv = raw.DiscountEligible ? R2(mvTotal * postFactor) : mvTotal;
                    postRealGain = Math.Max(0m, R2(raw.Proceeds - indexedMv));
                    cpiReduction = Math.Max(0m, R2(postRaw - postRealGain));
                }
            }
            else if (preRaw > 0 && postRaw < 0)
            {
                // Overall gain stays in pre-2027 bucket; overall loss is a capital loss
                if (raw.Gain > 0)
                {
                    if (raw.DiscountEligible) legDisc = raw.Gain;
                    else legOther = raw.Gain;
                }
                else
                {
                    capLoss = -raw.Gain;
                }
            }
            else if (preRaw < 0 && postRaw > 0)
            {
                if (raw.Gain <= 0)
                {
                    capLoss = -raw.Gain;
                }
                else
                {
                    var indexAllowance = raw.DiscountEligible ? R2(mvTotal * (postFactor - 1m)) : 0m;
                    postRealGain = Math.Max(0m, R2(raw.Gain - indexAllowance));
                    cpiReduction = Math.Max(0m, R2(raw.Gain - postRealGain));
                }
            }
            else
            {
                capLoss = -raw.Gain;
            }

            return raw with
            {
                Regime = CgtRegime.TransitionalSplit,
                LegacyDiscountGain = legDisc,
                LegacyOtherGain = legOther,
                Post2027RealGain = postRealGain,
                CapitalLoss = capLoss,
                TransitionalMvPerUnit = mv2027PerUnit,
                CpiFactor = raw.DiscountEligible && postRealGain + cpiReduction > 0 ? postFactor : 1m,
                CpiReduction = cpiReduction,
                Note = JoinNotes($"Transitional split at 30 Jun 2027 MV ({mv2027PerUnit.Value:C4}/unit)", postCpiNote),
            };
        }

        // Fallback: no 30 June 2027 market value recorded — linear time apportionment with explicit warning
        var totalDays = Math.Max(1, raw.Disposed.DayNumber - raw.Acquired.DayNumber);
        var preDays = Math.Clamp(CpiIndex.TransitionValuationDate.DayNumber - raw.Acquired.DayNumber, 0, totalDays);
        var preRatio = (decimal)preDays / totalDays;
        var postRatio = 1m - preRatio;

        if (raw.Gain <= 0)
        {
            var loss = isPreCgt ? R2((-raw.Gain) * postRatio) : -raw.Gain;
            return raw with
            {
                Regime = CgtRegime.TransitionalSplit,
                LegacyDiscountGain = 0m,
                LegacyOtherGain = 0m,
                Post2027RealGain = 0m,
                CapitalLoss = loss,
                UsedTimeApportionmentFallback = true,
                Note = "No 30 Jun 2027 MV recorded — used linear time-apportionment estimate",
            };
        }

        var estPreGain = isPreCgt ? 0m : R2(raw.Gain * preRatio);
        var estPostRaw = isPreCgt ? R2(raw.Gain * postRatio) : R2(raw.Gain - estPreGain);
        var impliedMv = raw.CostBase + R2(raw.Gain * preRatio);
        var estIndexAllowance = raw.DiscountEligible && impliedMv > 0 ? R2(impliedMv * (postFactor - 1m)) : 0m;
        var estPostReal = Math.Max(0m, R2(estPostRaw - estIndexAllowance));
        var estCpiSaved = Math.Max(0m, R2(estPostRaw - estPostReal));

        return raw with
        {
            Regime = CgtRegime.TransitionalSplit,
            LegacyDiscountGain = raw.DiscountEligible ? estPreGain : 0m,
            LegacyOtherGain = raw.DiscountEligible ? 0m : estPreGain,
            Post2027RealGain = estPostReal,
            CapitalLoss = 0m,
            CpiFactor = raw.DiscountEligible ? postFactor : 1m,
            CpiReduction = estCpiSaved,
            UsedTimeApportionmentFallback = true,
            Note = JoinNotes("No 30 Jun 2027 MV recorded — used linear time-apportionment estimate", postCpiNote),
        };
    }

    private static (decimal Factor, string? Note) ResolveCpiFactor(string baseQ, string dispQ, IReadOnlyDictionary<string, decimal> cpi)
    {
        var baseHit = CpiIndex.Lookup(baseQ, cpi);
        var dispHit = CpiIndex.Lookup(dispQ, cpi);
        if (baseHit.Value is not { } b || dispHit.Value is not { } d)
            return (1m, $"CPI missing for {baseQ}/{dispQ}; factor defaulted to 1.000");

        var factor = CpiIndex.Factor(d, b);
        string? note = null;
        if (!baseHit.Exact || !dispHit.Exact)
            note = $"CPI fallback used ({baseHit.UsedQuarter ?? baseQ} -> {dispHit.UsedQuarter ?? dispQ}; factor {factor:0.000})";
        return (factor, note);
    }

    private static string? JoinNotes(string primary, string? secondary) =>
        string.IsNullOrWhiteSpace(secondary) ? primary : $"{primary}; {secondary}";

    /// <summary>Works out the return figures for one year's CGT events, given losses brought forward from earlier years.</summary>
    public static CgtSummary Summarise(IEnumerable<CgtEvent> events, CgtDiscountRate rate, decimal priorYearLosses = 0m)
    {
        decimal discountGains = 0, otherGains = 0, post2027Gains = 0, losses = 0, totalCpiReduction = 0;
        int missingTransitional = 0;

        foreach (var e in events)
        {
            if (e.Regime is not null)
            {
                discountGains += e.LegacyDiscountGain ?? 0m;
                otherGains += e.LegacyOtherGain ?? 0m;
                post2027Gains += e.Post2027RealGain ?? 0m;
                losses += e.CapitalLoss ?? 0m;
                totalCpiReduction += e.CpiReduction;
                if (e.UsedTimeApportionmentFallback)
                    missingTransitional++;
            }
            else if (e.Gain < 0)
            {
                losses -= e.Gain;
            }
            else if (e.DiscountEligible)
            {
                discountGains += e.Gain;
            }
            else
            {
                otherGains += e.Gain;
            }
        }

        // ATO-optimal loss offset order: unindexed/other gains first, then post-1 Jul 2027 real gains, then legacy discount gains
        var prior = Math.Max(priorYearLosses, 0m);
        var available = losses + prior;

        var toOther = Math.Min(available, otherGains);
        available -= toOther;

        var toPost2027 = Math.Min(available, post2027Gains);
        available -= toPost2027;

        var toDiscount = Math.Min(available, discountGains);
        available -= toDiscount;

        var discountGainsLeft = discountGains - toDiscount;
        var discount = Math.Round(discountGainsLeft * rate.Rate, 2, MidpointRounding.AwayFromZero);

        var netLegacy = (otherGains - toOther) + (discountGainsLeft - discount);
        var netPost2027 = post2027Gains - toPost2027;
        var net = netLegacy + netPost2027;

        return new CgtSummary(
            rate,
            discountGains,
            otherGains,
            losses,
            prior,
            toOther,
            toDiscount,
            discount,
            net,
            available,
            post2027Gains,
            toPost2027,
            totalCpiReduction,
            netLegacy,
            netPost2027,
            missingTransitional);
    }

    /// <summary>
    /// Net capital losses carried into a financial year, worked out by running each earlier year's
    /// sales through Summarise in order, optionally seeded from a portfolio's opening capital loss.
    /// </summary>
    public static decimal LossesBroughtForward(
        IEnumerable<CgtEvent> events,
        int financialYearEnd,
        CgtDiscountRate rate,
        decimal openingCapitalLoss = 0m,
        int? openingLossFy = null)
    {
        var opening = Math.Max(openingCapitalLoss, 0m);
        var earlierYears = events
            .GroupBy(e => FinancialYear.EndYearFor(e.Disposed))
            .Where(g => g.Key < financialYearEnd)
            .OrderBy(g => g.Key)
            .ToList();

        if (openingLossFy is { } startFy)
        {
            if (financialYearEnd < startFy)
            {
                var pre = 0m;
                foreach (var year in earlierYears)
                    pre = Summarise(year, rate, pre).LossCarriedForward;
                return pre;
            }
            var carriedFromStart = opening;
            foreach (var year in earlierYears.Where(g => g.Key >= startFy))
                carriedFromStart = Summarise(year, rate, carriedFromStart).LossCarriedForward;
            return carriedFromStart;
        }

        var carried = opening;
        foreach (var year in earlierYears)
            carried = Summarise(year, rate, carried).LossCarriedForward;
        return carried;
    }
}
