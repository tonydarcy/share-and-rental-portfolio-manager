using PortfolioManager.Core.CorporateActions;
using PortfolioManager.Core.Trades;

namespace PortfolioManager.Core.Tax;

/// <summary>
/// The CGT figures for a period. PriorYearLossesIncluded is false for custom dates, where losses
/// from earlier years aren't worked out.
/// </summary>
public sealed record CgtReturnReport(
    CgtSummary Summary,
    IReadOnlyList<CgtEvent> Events,
    bool PriorYearLossesIncluded,
    IReadOnlyList<ParcelProblem> Problems,
    int CapitalReturns = 0,
    IReadOnlyList<string>? Warnings = null)
{
    public decimal TotalGain => Events.Sum(e => e.Gain);

    public decimal CapitalReturnGains => Events.Where(e => e.IsCapitalReturn).Sum(e => e.Gain);

    public IReadOnlyList<string> AllWarnings => Warnings ?? [];
}

/// <summary>
/// Applies the CGT discount (and Australian 1 July 2027 CPI indexation / transitional splits) using
/// parcel dates matched from the trades list (TradesService), since the legacy GetCapitalGainsTaxSummary
/// has no purchase dates and nothing keeps tblCGTParcelMatching up to date.
/// Returns of capital (tblReturnsOfCapital) reduce the cost bases, with any excess a G1 gain.
/// </summary>
public sealed class CgtDiscountService(TradesService trades, CorporateActionsService actions, ParcelChoiceService parcelChoices,
    TaxWork.RentalService rentals, TradeService tradeEntry, Cgt2027SettingsService cgt2027)
{
    /// <summary>Saved parcel choices apply. Rental properties sold (Rental properties > Sale) are added as events of their own.</summary>
    public async Task<CgtReturnReport> GetReturnAsync(int portfolioId, string? entityType, ReportPeriod period)
    {
        var lots = await LoadTradesAsync(portfolioId);
        var returns = await actions.GetTaxCostBaseLotsAsync(portfolioId);
        var choices = await parcelChoices.GetAsync(portfolioId);
        var properties = await rentals.GetSaleEventsAsync(portfolioId);
        var match = CgtParcels.Match(lots, null, returns, choices);
        if (properties.Count > 0)
            match = match with { Events = [.. match.Events, .. properties] };

        var rate = CgtDiscount.RateFor(entityType);
        var settings = await cgt2027.GetSettingsAsync(portfolioId);
        var warnings = new List<string>();

        if (rate.Applies)
        {
            var hasPost2027 = match.Events.Any(e => e.Disposed >= CpiIndex.ReformDate);
            IReadOnlyDictionary<string, decimal>? cpi = hasPost2027 ? await cgt2027.GetCpiMapAsync() : null;
            IReadOnlyDictionary<(string Exchange, string Code), decimal>? mv2027 =
                hasPost2027 && rate.SubjectTo2027Reform ? await cgt2027.GetTransitionalMvMapAsync(portfolioId) : null;

            var evaluated = new List<CgtEvent>(match.Events.Count);
            foreach (var ev in match.Events)
            {
                decimal? mv = null;
                if (mv2027 is not null && !ev.IsPropertySale && !ev.IsFundGain)
                {
                    var key = (ev.ExchangeCode.Trim().ToUpperInvariant(), ev.StockCode.Trim().ToUpperInvariant());
                    if (mv2027.TryGetValue(key, out var found))
                        mv = found;
                }
                evaluated.Add(CgtDiscount.Evaluate(ev, rate, mv, cpi));
            }
            match = match with { Events = evaluated };
        }

        var report = Build(match, rate, period, settings.OpeningCapitalLoss, settings.OpeningLossFy, warnings);

        if (rate.Applies && report.Summary.MissingTransitionalValuations > 0)
        {
            warnings.Add(
                $"{report.Summary.MissingTransitionalValuations} transitional parcel(s) sold on or after 1 July 2027 had no 30 June 2027 market valuation recorded; linear time apportionment was used as an estimate. Record closing valuations under Reports > CGT 2027 & opening losses.");
        }
        if (rate.Applies && report.Events.Any(e => e.Note?.Contains("CPI fallback", StringComparison.OrdinalIgnoreCase) == true || e.Note?.Contains("CPI missing", StringComparison.OrdinalIgnoreCase) == true))
        {
            warnings.Add("Some post-1 July 2027 parcels used a fallback CPI quarter because the exact ABS CPI quarter hasn't been entered yet.");
        }

        return report;
    }

    /// <summary>Parcels still held at the date, with what can't be matched.</summary>
    public async Task<ParcelMatch> GetOpenParcelsAsync(int portfolioId, DateOnly asAt) =>
        CgtParcels.Match(await LoadTradesAsync(portfolioId), asAt, await actions.GetTaxCostBaseLotsAsync(portfolioId),
            await parcelChoices.GetAsync(portfolioId));

    public static CgtReturnReport Build(
        ParcelMatch match,
        CgtDiscountRate rate,
        ReportPeriod period,
        decimal openingCapitalLoss = 0m,
        int? openingLossFy = null,
        IReadOnlyList<string>? warnings = null)
    {
        bool InPeriod(CgtEvent e) => e.Disposed >= period.From && e.Disposed <= period.To;

        var inPeriod = match.Events.Where(InPeriod).ToList();
        var prior = period.FinancialYear is { } fy
            ? CgtDiscount.LossesBroughtForward(match.Events, fy, rate, openingCapitalLoss, openingLossFy)
            : 0m;
        return new CgtReturnReport(
            CgtDiscount.Summarise(inPeriod, rate, prior),
            inPeriod,
            period.FinancialYear is not null,
            match.Problems.Where(p => p.Date <= period.To).ToList(),
            match.CapitalReturns,
            warnings);
    }

    /// <summary>All the portfolio's trades, oldest first, for parcel matching. India's securities transaction tax is taken out.</summary>
    public async Task<IReadOnlyList<TradeLot>> LoadTradesAsync(int portfolioId)
    {
        var lots = (await trades.GetTradesAsync(portfolioId, null, oldestFirst: true))
            .Select(t => new TradeLot(t.TradeId, t.ExchangeCode, t.StockCode, t.Type, DateOnly.FromDateTime(t.Date),
                (decimal)t.Quantity, (decimal)t.CostBasisPerUnit))
            .ToList();
        return Regions.RegionSettings.Current.CountryCode == "IN"
            ? WithoutSecuritiesTax(lots, await tradeEntry.GetSecuritiesTaxAsync(portfolioId))
            : lots;
    }

    /// <summary>
    /// India: STT isn't part of the cost of acquisition or a cost of transfer, so it comes off a buy's cost per unit
    /// and is added back to a sale's net proceeds per unit.
    /// </summary>
    public static IReadOnlyList<TradeLot> WithoutSecuritiesTax(IReadOnlyList<TradeLot> lots, IReadOnlyDictionary<int, decimal> tax) =>
        tax.Count == 0
            ? lots
            : lots.Select(l => tax.TryGetValue(l.TradeId, out var stt) && stt > 0 && l.Quantity != 0
                ? l with { CostBasisPerUnit = l.CostBasisPerUnit + (l.Type.Trim().Equals("BUY", StringComparison.OrdinalIgnoreCase) ? -1 : 1) * stt / Math.Abs(l.Quantity) }
                : l).ToList();
}
