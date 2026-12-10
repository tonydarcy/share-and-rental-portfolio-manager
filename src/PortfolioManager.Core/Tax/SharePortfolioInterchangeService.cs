using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortfolioManager.Core.CorporateActions;
using PortfolioManager.Core.Payouts;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.Trades;

namespace PortfolioManager.Core.Tax;

/// <summary>
/// Portable JSON interchange format (`share-portfolio-transfer` v1.0) for moving a single
/// share portfolio's holdings, trades, payouts/dividends, corporate actions, cost-base
/// adjustments and CGT settings between Share Portfolio Manager instances or external tools.
///
/// FX rate convention is explicit in the format:
/// - <c>portfolioPerTradeUnitFx</c>: portfolio currency per 1 trade currency unit (e.g. 1.54 AUD per 1 USD).
/// - <c>tradePerPortfolioUnitFx</c>: trade currency per 1 portfolio currency unit (e.g. 0.649351 USD per 1 AUD).
/// Storing both prevents silent inversion errors between systems.
/// </summary>
public sealed record SharePortfolioTransferBundle(
    string Format,
    string SchemaVersion,
    string SourceApp,
    DateTime ExportedAtUtc,
    SharePortfolioTransferSettings Settings,
    IReadOnlyList<SharePortfolioTransferTrade> Trades,
    IReadOnlyList<SharePortfolioTransferPayout> Payouts,
    IReadOnlyList<SharePortfolioTransferSplit> CorporateActions,
    IReadOnlyList<SharePortfolioTransferCostBaseAdjustment> CostBaseAdjustments,
    IReadOnlyList<SharePortfolioTransferValuation> TransitionalValuations);

public sealed record SharePortfolioTransferSettings(
    string PortfolioName,
    string EntityType,
    string PortfolioCurrency,
    decimal OpeningCapitalLoss,
    int? OpeningLossFy);

public sealed record SharePortfolioTransferTrade(
    string TradeKey,
    DateOnly TradeDate,
    string TradeType, // BUY | SELL
    string ExchangeCode,
    string StockCode,
    string StockName,
    decimal Quantity,
    decimal PricePerUnit,
    decimal Brokerage,
    string Currency,
    decimal PortfolioPerTradeUnitFx,
    decimal TradePerPortfolioUnitFx,
    decimal OrderTotalPortfolio,
    string? ParcelMethod,
    string? Comment);

public sealed record SharePortfolioTransferPayout(
    string PayoutKey,
    DateOnly PaymentDate,
    string ExchangeCode,
    string StockCode,
    decimal CashReceived,
    decimal FrankedAmount,
    decimal UnfrankedAmount,
    decimal FrankingCredit,
    decimal InterestAmount,
    decimal TrustIncome,
    decimal ForeignIncome,
    decimal ForeignTaxPaid,
    decimal TfnWithholding,
    decimal OtherIncome,
    decimal CapitalGainsDistributed,
    bool Confirmed,
    string? Comment);

public sealed record SharePortfolioTransferSplit(
    DateOnly ActionDate,
    string ExchangeCode,
    string StockCode,
    string ActionType, // SPLIT | CONSOLIDATION
    decimal Ratio,
    int? NewUnits,
    int? OldUnits,
    string? Comment);

public sealed record SharePortfolioTransferCostBaseAdjustment(
    DateOnly EffectiveDate,
    string ExchangeCode,
    string StockCode,
    string AdjustmentType, // RETURN_OF_CAPITAL | AMIT_DECREASE | AMIT_INCREASE
    decimal? AmountPerUnit,
    decimal TotalAmount,
    string? Comment);

public sealed record SharePortfolioTransferValuation(
    string ExchangeCode,
    string StockCode,
    DateOnly ValuationDate,
    decimal MarketValuePerUnit,
    string Source,
    string? Comment);

public sealed record SharePortfolioTransferPreview(
    string SourceApp,
    DateTime ExportedAtUtc,
    SharePortfolioTransferSettings Settings,
    int NewTrades,
    int DuplicateTrades,
    int NewPayouts,
    int DuplicatePayouts,
    int NewCostBaseAdjustments,
    int DuplicateCostBaseAdjustments,
    int CorporateActionsCount,
    int TransitionalValuationsCount,
    IReadOnlyList<string> Notes);

public sealed record SharePortfolioTransferImportResult(
    int TradesImported,
    int TradesSkipped,
    int PayoutsImported,
    int PayoutsSkipped,
    int CostBaseAdjustmentsImported,
    int CostBaseAdjustmentsSkipped,
    int ValuationsImported,
    bool SettingsUpdated,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Errors);

/// <summary>
/// Exports, previews and imports a share portfolio using the portable `share-portfolio-transfer` v1.0 JSON format.
/// All financial writes go through SPM's stored-procedure services (`TradeService`, `PayoutService`,
/// `CorporateActionsService`, `Cgt2027SettingsService`) so double-entry journals and FIFO/parcel CGT stay accurate.
/// </summary>
public sealed class SharePortfolioInterchangeService(
    TradesService tradesRead,
    TradeService tradesWrite,
    PayoutService payouts,
    CorporateActionsService corporateActions,
    Cgt2027SettingsService cgt2027)
{
    public const string TransferFormat = "share-portfolio-transfer";
    public const string CurrentSchemaVersion = "1.0";
    public const string AppName = "SharePortfolioManager";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>
    /// Converts SPM's trade exchange rate (trade currency per 1 portfolio currency, e.g. 0.65 USD/AUD)
    /// into portfolio currency per 1 trade currency unit (e.g. 1.53846154 AUD/USD).
    /// </summary>
    public static decimal SpmRateToPortfolioPerTradeUnit(decimal spmRate) =>
        spmRate > 0 ? Math.Round(1m / spmRate, 8, MidpointRounding.AwayFromZero) : 1m;

    /// <summary>
    /// Converts portfolio currency per 1 trade currency unit (e.g. 1.54 AUD/USD) into SPM's
    /// trade currency per 1 portfolio currency unit (e.g. 0.64935065 USD/AUD).
    /// </summary>
    public static decimal PortfolioPerTradeUnitToSpmRate(decimal portfolioPerTradeUnitFx) =>
        portfolioPerTradeUnitFx > 0 ? Math.Round(1m / portfolioPerTradeUnitFx, 8, MidpointRounding.AwayFromZero) : 1m;

    public static string TradeSignature(
        DateOnly date, string tradeType, string exchangeCode, string stockCode, decimal quantity, decimal pricePerUnit) =>
        $"{date:yyyy-MM-dd}|{tradeType.Trim().ToUpperInvariant()}|{exchangeCode.Trim().ToUpperInvariant()}|{stockCode.Trim().ToUpperInvariant()}|{Math.Round(quantity, 6).ToString("0.######", CultureInfo.InvariantCulture)}|{Math.Round(pricePerUnit, 4).ToString("0.####", CultureInfo.InvariantCulture)}";

    public static string PayoutSignature(
        DateOnly date, string exchangeCode, string stockCode, decimal cashReceived, decimal frankingCredit) =>
        $"{date:yyyy-MM-dd}|{exchangeCode.Trim().ToUpperInvariant()}|{stockCode.Trim().ToUpperInvariant()}|{Math.Round(cashReceived, 2).ToString("0.00", CultureInfo.InvariantCulture)}|{Math.Round(frankingCredit, 2).ToString("0.00", CultureInfo.InvariantCulture)}";

    public static string CostBaseAdjustmentSignature(
        DateOnly date, string exchangeCode, string stockCode, string adjustmentType, decimal totalAmount) =>
        $"{date:yyyy-MM-dd}|{exchangeCode.Trim().ToUpperInvariant()}|{stockCode.Trim().ToUpperInvariant()}|{adjustmentType.Trim().ToUpperInvariant()}|{Math.Round(totalAmount, 2).ToString("0.00", CultureInfo.InvariantCulture)}";

    public static string SerializeBundle(SharePortfolioTransferBundle bundle) =>
        JsonSerializer.Serialize(bundle, JsonOpts);

    public static (SharePortfolioTransferBundle? Bundle, string? Error) ParseBundle(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, "Upload or paste a portfolio transfer JSON file first.");
        try
        {
            var raw = JsonSerializer.Deserialize<SharePortfolioTransferBundle>(json, JsonOpts);
            if (raw is null)
                return (null, "The JSON file was empty.");
            if (!string.IsNullOrWhiteSpace(raw.Format) && !string.Equals(raw.Format, TransferFormat, StringComparison.OrdinalIgnoreCase))
                return (null, $"Unexpected file format \"{raw.Format}\". Expected \"{TransferFormat}\".");

            var settings = raw.Settings is null
                ? new SharePortfolioTransferSettings("", "Individual", "AUD", 0m, null)
                : new SharePortfolioTransferSettings(
                    (raw.Settings.PortfolioName ?? "").Trim(),
                    string.IsNullOrWhiteSpace(raw.Settings.EntityType) ? "Individual" : raw.Settings.EntityType.Trim(),
                    string.IsNullOrWhiteSpace(raw.Settings.PortfolioCurrency) ? "AUD" : raw.Settings.PortfolioCurrency.Trim().ToUpperInvariant(),
                    Math.Max(0m, Math.Round(raw.Settings.OpeningCapitalLoss, 2)),
                    raw.Settings.OpeningLossFy);

            var trades = new List<SharePortfolioTransferTrade>();
            foreach (var t in raw.Trades ?? [])
            {
                var ex = (t.ExchangeCode ?? "ASX").Trim().ToUpperInvariant();
                var cd = (t.StockCode ?? "").Trim().ToUpperInvariant();
                var tt = (t.TradeType ?? "").Trim().ToUpperInvariant();
                if (cd.Length == 0 || (tt != "BUY" && tt != "SELL") || t.TradeDate == default || t.Quantity <= 0 || t.PricePerUnit < 0)
                    continue;
                var ccy = string.IsNullOrWhiteSpace(t.Currency) ? settings.PortfolioCurrency : t.Currency.Trim().ToUpperInvariant();
                var pPerT = t.PortfolioPerTradeUnitFx > 0
                    ? t.PortfolioPerTradeUnitFx
                    : t.TradePerPortfolioUnitFx > 0
                        ? SpmRateToPortfolioPerTradeUnit(t.TradePerPortfolioUnitFx)
                        : 1m;
                var tPerP = t.TradePerPortfolioUnitFx > 0
                    ? t.TradePerPortfolioUnitFx
                    : PortfolioPerTradeUnitToSpmRate(pPerT);
                if (ccy == settings.PortfolioCurrency)
                {
                    pPerT = 1m;
                    tPerP = 1m;
                }
                var tradeTotal = tt == "BUY"
                    ? t.Quantity * t.PricePerUnit + Math.Max(0m, t.Brokerage)
                    : t.Quantity * t.PricePerUnit - Math.Max(0m, t.Brokerage);
                var orderTotalPort = t.OrderTotalPortfolio > 0
                    ? Math.Round(t.OrderTotalPortfolio, 2)
                    : Math.Round(tradeTotal * pPerT, 2, MidpointRounding.AwayFromZero);

                trades.Add(new SharePortfolioTransferTrade(
                    string.IsNullOrWhiteSpace(t.TradeKey) ? TradeSignature(t.TradeDate, tt, ex, cd, t.Quantity, t.PricePerUnit) : t.TradeKey.Trim(),
                    t.TradeDate, tt, ex, cd, (t.StockName ?? "").Trim(),
                    Math.Round(t.Quantity, 8), Math.Round(t.PricePerUnit, 6), Math.Max(0m, Math.Round(t.Brokerage, 4)),
                    ccy, Math.Round(pPerT, 8), Math.Round(tPerP, 8), orderTotalPort,
                    string.IsNullOrWhiteSpace(t.ParcelMethod) ? null : t.ParcelMethod.Trim().ToUpperInvariant(),
                    string.IsNullOrWhiteSpace(t.Comment) ? null : t.Comment.Trim()));
            }

            var payoutsList = new List<SharePortfolioTransferPayout>();
            foreach (var p in raw.Payouts ?? [])
            {
                var ex = (p.ExchangeCode ?? "ASX").Trim().ToUpperInvariant();
                var cd = (p.StockCode ?? "").Trim().ToUpperInvariant();
                if (cd.Length == 0 || p.PaymentDate == default)
                    continue;
                payoutsList.Add(new SharePortfolioTransferPayout(
                    string.IsNullOrWhiteSpace(p.PayoutKey) ? PayoutSignature(p.PaymentDate, ex, cd, p.CashReceived, p.FrankingCredit) : p.PayoutKey.Trim(),
                    p.PaymentDate, ex, cd,
                    Math.Round(p.CashReceived, 2), Math.Round(p.FrankedAmount, 2), Math.Round(p.UnfrankedAmount, 2),
                    Math.Round(p.FrankingCredit, 2), Math.Round(p.InterestAmount, 2), Math.Round(p.TrustIncome, 2),
                    Math.Round(p.ForeignIncome, 2), Math.Round(p.ForeignTaxPaid, 2), Math.Round(p.TfnWithholding, 2),
                    Math.Round(p.OtherIncome, 2), Math.Round(p.CapitalGainsDistributed, 2),
                    p.Confirmed, string.IsNullOrWhiteSpace(p.Comment) ? null : p.Comment.Trim()));
            }

            var splits = new List<SharePortfolioTransferSplit>();
            foreach (var s in raw.CorporateActions ?? [])
            {
                var ex = (s.ExchangeCode ?? "ASX").Trim().ToUpperInvariant();
                var cd = (s.StockCode ?? "").Trim().ToUpperInvariant();
                if (cd.Length == 0 || s.ActionDate == default || s.Ratio <= 0)
                    continue;
                var kind = string.Equals(s.ActionType?.Trim(), "CONSOLIDATION", StringComparison.OrdinalIgnoreCase)
                    ? "CONSOLIDATION"
                    : "SPLIT";
                splits.Add(new SharePortfolioTransferSplit(
                    s.ActionDate, ex, cd, kind, Math.Round(s.Ratio, 8), s.NewUnits, s.OldUnits,
                    string.IsNullOrWhiteSpace(s.Comment) ? null : s.Comment.Trim()));
            }

            var adjustments = new List<SharePortfolioTransferCostBaseAdjustment>();
            foreach (var a in raw.CostBaseAdjustments ?? [])
            {
                var ex = (a.ExchangeCode ?? "ASX").Trim().ToUpperInvariant();
                var cd = (a.StockCode ?? "").Trim().ToUpperInvariant();
                if (cd.Length == 0 || a.EffectiveDate == default || a.TotalAmount <= 0)
                    continue;
                var adjType = (a.AdjustmentType ?? "RETURN_OF_CAPITAL").Trim().ToUpperInvariant();
                if (adjType is not ("RETURN_OF_CAPITAL" or "AMIT_DECREASE" or "AMIT_INCREASE"))
                    adjType = "RETURN_OF_CAPITAL";
                adjustments.Add(new SharePortfolioTransferCostBaseAdjustment(
                    a.EffectiveDate, ex, cd, adjType,
                    a.AmountPerUnit is > 0 ? Math.Round(a.AmountPerUnit.Value, 8) : null,
                    Math.Round(a.TotalAmount, 2),
                    string.IsNullOrWhiteSpace(a.Comment) ? null : a.Comment.Trim()));
            }

            var vals = new List<SharePortfolioTransferValuation>();
            foreach (var v in raw.TransitionalValuations ?? [])
            {
                var ex = (v.ExchangeCode ?? "ASX").Trim().ToUpperInvariant();
                var cd = (v.StockCode ?? "").Trim().ToUpperInvariant();
                if (cd.Length == 0 || v.MarketValuePerUnit <= 0)
                    continue;
                vals.Add(new SharePortfolioTransferValuation(
                    ex, cd,
                    v.ValuationDate == default ? new DateOnly(2027, 6, 30) : v.ValuationDate,
                    Math.Round(v.MarketValuePerUnit, 6),
                    string.IsNullOrWhiteSpace(v.Source) ? "MANUAL" : v.Source.Trim().ToUpperInvariant(),
                    string.IsNullOrWhiteSpace(v.Comment) ? null : v.Comment.Trim()));
            }

            if (trades.Count == 0 && payoutsList.Count == 0 && adjustments.Count == 0 && vals.Count == 0)
                return (null, "The transfer file did not contain any valid trades, payouts, cost-base adjustments or valuations.");

            return (new SharePortfolioTransferBundle(
                TransferFormat,
                string.IsNullOrWhiteSpace(raw.SchemaVersion) ? CurrentSchemaVersion : raw.SchemaVersion,
                string.IsNullOrWhiteSpace(raw.SourceApp) ? "External" : raw.SourceApp,
                raw.ExportedAtUtc == default ? DateTime.UtcNow : DateTime.SpecifyKind(raw.ExportedAtUtc, DateTimeKind.Utc),
                settings,
                trades,
                payoutsList,
                splits,
                adjustments,
                vals), null);
        }
        catch (JsonException ex)
        {
            return (null, $"Could not read the JSON file: {ex.Message}");
        }
    }

    public static SharePortfolioTransferBundle BuildExportBundle(
        PortfolioSummary portfolio,
        string portfolioCurrency,
        PortfolioCgtLossSettings cgtLoss,
        IReadOnlyList<ShareTrade> trades,
        IReadOnlyList<Payout> payoutsList,
        IReadOnlyList<SplitRecord> splits,
        IReadOnlyList<CapitalReturnRecord> capitalReturns,
        IReadOnlyList<TransitionalValuationRecord> portfolioValuations,
        DateTime? exportedAtUtc = null)
    {
        var ccy = string.IsNullOrWhiteSpace(portfolioCurrency) ? "AUD" : portfolioCurrency.Trim().ToUpperInvariant();
        var settings = new SharePortfolioTransferSettings(
            portfolio.Name,
            string.IsNullOrWhiteSpace(portfolio.EntityType) ? "Individual" : portfolio.EntityType.Trim(),
            ccy,
            cgtLoss.OpeningCapitalLoss,
            cgtLoss.OpeningLossFy);

        var outTrades = trades
            .OrderBy(t => t.Date).ThenBy(t => t.TradeId)
            .Select(t =>
            {
                var date = DateOnly.FromDateTime(t.Date);
                var tt = t.Type.Trim().ToUpperInvariant();
                var ex = t.ExchangeCode.Trim().ToUpperInvariant();
                var cd = t.StockCode.Trim().ToUpperInvariant();
                var qty = Math.Round((decimal)t.Quantity, 8);
                var price = Math.Round((decimal)t.PricePerUnit, 6);
                var brok = Math.Max(0m, Math.Round((decimal)t.Brokerage, 4));
                var tCcy = string.IsNullOrWhiteSpace(t.Currency) ? ccy : t.Currency.Trim().ToUpperInvariant();
                var spmRate = tCcy == ccy ? 1m : (t.ExchangeRate > 0 ? Math.Round((decimal)t.ExchangeRate, 8) : 1m);
                var pPerT = tCcy == ccy ? 1m : SpmRateToPortfolioPerTradeUnit(spmRate);
                var orderPort = spmRate > 0 ? Math.Round(t.OrderTotal / spmRate, 2, MidpointRounding.AwayFromZero) : Math.Round(t.OrderTotal, 2);
                return new SharePortfolioTransferTrade(
                    TradeSignature(date, tt, ex, cd, qty, price),
                    date, tt, ex, cd, (t.Name ?? "").Trim(), qty, price, brok,
                    tCcy, pPerT, spmRate, orderPort, null,
                    string.IsNullOrWhiteSpace(t.Comment) ? null : t.Comment.Trim());
            })
            .ToList();

        var outPayouts = payoutsList
            .Where(p => !p.IsRental && p.Date is not null)
            .OrderBy(p => p.Date).ThenBy(p => p.PayoutId)
            .Select(p =>
            {
                var dt = DateOnly.FromDateTime(p.Date!.Value);
                var ex = p.StockExchangeCode.Trim().ToUpperInvariant();
                var cd = p.StockCode.Trim().ToUpperInvariant();
                return new SharePortfolioTransferPayout(
                    PayoutSignature(dt, ex, cd, p.Total, p.FrankingCredit),
                    dt, ex, cd,
                    Math.Round(p.Total, 2), Math.Round(p.Franked, 2), Math.Round(p.Unfranked, 2),
                    Math.Round(p.FrankingCredit, 2), Math.Round(p.Interest, 2), Math.Round(p.TrustIncome, 2),
                    0m, Math.Round(p.ForeignTax, 2), Math.Round(p.TaxWithheld, 2), Math.Round(p.Other, 2), 0m,
                    p.Confirmed, string.IsNullOrWhiteSpace(p.Comment) ? null : p.Comment.Trim());
            })
            .ToList();

        var outSplits = splits
            .OrderBy(s => s.Date).ThenBy(s => s.ActionId)
            .Select(s =>
            {
                var parts = s.RatioParts;
                return new SharePortfolioTransferSplit(
                    DateOnly.FromDateTime(s.Date),
                    s.ExchangeCode.Trim().ToUpperInvariant(),
                    s.StockCode.Trim().ToUpperInvariant(),
                    s.ActionType.Trim().ToUpperInvariant(),
                    Math.Round((decimal)s.Ratio, 8),
                    parts?.NewUnits,
                    parts?.OldUnits,
                    null);
            })
            .ToList();

        var outAdj = capitalReturns
            .OrderBy(r => r.Date).ThenBy(r => r.ReturnId)
            .Select(r => new SharePortfolioTransferCostBaseAdjustment(
                DateOnly.FromDateTime(r.Date),
                r.ExchangeCode.Trim().ToUpperInvariant(),
                r.StockCode.Trim().ToUpperInvariant(),
                "RETURN_OF_CAPITAL",
                r.PerUnit is > 0 ? Math.Round((decimal)r.PerUnit.Value, 8) : null,
                Math.Round(r.Total, 2),
                string.IsNullOrWhiteSpace(r.Comment) ? null : r.Comment.Trim()))
            .ToList();

        var outVals = portfolioValuations
            .Where(v => !v.IsShared)
            .OrderBy(v => v.ExchangeCode).ThenBy(v => v.StockCode)
            .Select(v => new SharePortfolioTransferValuation(
                v.ExchangeCode, v.StockCode, v.ValuationDate, v.MarketValuePerUnit, v.Source, v.Comment))
            .ToList();

        return new SharePortfolioTransferBundle(
            TransferFormat, CurrentSchemaVersion, AppName, exportedAtUtc ?? DateTime.UtcNow,
            settings, outTrades, outPayouts, outSplits, outAdj, outVals);
    }

    public static SharePortfolioTransferPreview PreviewImportPure(
        SharePortfolioTransferBundle bundle,
        IReadOnlyList<ShareTrade> existingTrades,
        IReadOnlyList<Payout> existingPayouts,
        IReadOnlyList<CapitalReturnRecord> existingReturns)
    {
        var existingTradeSigs = existingTrades
            .Select(t => TradeSignature(DateOnly.FromDateTime(t.Date), t.Type, t.ExchangeCode, t.StockCode, (decimal)t.Quantity, (decimal)t.PricePerUnit))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingPayoutSigs = existingPayouts
            .Where(p => !p.IsRental && p.Date is not null)
            .Select(p => PayoutSignature(DateOnly.FromDateTime(p.Date!.Value), p.StockExchangeCode, p.StockCode, p.Total, p.FrankingCredit))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingReturnSigs = existingReturns
            .Select(r => CostBaseAdjustmentSignature(DateOnly.FromDateTime(r.Date), r.ExchangeCode, r.StockCode, "RETURN_OF_CAPITAL", r.Total))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int newTrades = 0, dupTrades = 0;
        foreach (var t in bundle.Trades)
        {
            var sig = TradeSignature(t.TradeDate, t.TradeType, t.ExchangeCode, t.StockCode, t.Quantity, t.PricePerUnit);
            if (existingTradeSigs.Contains(sig)) dupTrades++; else newTrades++;
        }

        int newPayouts = 0, dupPayouts = 0;
        foreach (var p in bundle.Payouts)
        {
            var sig = PayoutSignature(p.PaymentDate, p.ExchangeCode, p.StockCode, p.CashReceived, p.FrankingCredit);
            if (existingPayoutSigs.Contains(sig)) dupPayouts++; else newPayouts++;
        }

        int newAdj = 0, dupAdj = 0;
        var notes = new List<string>();
        var nonRocCount = bundle.CostBaseAdjustments.Count(a => !string.Equals(a.AdjustmentType, "RETURN_OF_CAPITAL", StringComparison.OrdinalIgnoreCase));
        foreach (var a in bundle.CostBaseAdjustments.Where(a => string.Equals(a.AdjustmentType, "RETURN_OF_CAPITAL", StringComparison.OrdinalIgnoreCase)))
        {
            var sig = CostBaseAdjustmentSignature(a.EffectiveDate, a.ExchangeCode, a.StockCode, a.AdjustmentType, a.TotalAmount);
            if (existingReturnSigs.Contains(sig)) dupAdj++; else newAdj++;
        }

        if (bundle.CorporateActions.Count > 0)
            notes.Add($"{bundle.CorporateActions.Count} historical split/consolidation record(s) are included for reference only (trades in transfer files are already stored in post-split units).");
        if (nonRocCount > 0)
            notes.Add($"{nonRocCount} AMIT cost-base adjustment(s) should be recorded via Tax > Fund tax statements so tax components match.");

        return new SharePortfolioTransferPreview(
            bundle.SourceApp, bundle.ExportedAtUtc, bundle.Settings,
            newTrades, dupTrades, newPayouts, dupPayouts, newAdj, dupAdj,
            bundle.CorporateActions.Count, bundle.TransitionalValuations.Count, notes);
    }

    public async Task<SharePortfolioTransferBundle> ExportAsync(PortfolioSummary portfolio, string portfolioCurrency)
    {
        var trades = await tradesRead.GetTradesAsync(portfolio.PortfolioId, null, oldestFirst: true);
        var payoutsSummary = await payouts.GetPayoutsAsync(portfolio.PortfolioId, null, null);
        var splits = await corporateActions.GetSplitsAsync(portfolio.PortfolioId);
        var capitalReturns = await corporateActions.GetCapitalReturnsAsync(portfolio.PortfolioId);
        var cgtLoss = await cgt2027.GetSettingsAsync(portfolio.PortfolioId);
        var valuations = await cgt2027.GetTransitionalValuationsAsync(portfolio.PortfolioId);

        return BuildExportBundle(
            portfolio, portfolioCurrency, cgtLoss, trades, payoutsSummary.Payouts, splits, capitalReturns, valuations);
    }

    public async Task<SharePortfolioTransferPreview> PreviewImportAsync(int portfolioId, SharePortfolioTransferBundle bundle)
    {
        var existingTrades = await tradesRead.GetTradesAsync(portfolioId, null, oldestFirst: true);
        var existingPayouts = (await payouts.GetPayoutsAsync(portfolioId, null, null)).Payouts;
        var existingReturns = await corporateActions.GetCapitalReturnsAsync(portfolioId);
        return PreviewImportPure(bundle, existingTrades, existingPayouts, existingReturns);
    }

    public async Task<SharePortfolioTransferImportResult> ImportAsync(
        int portfolioId,
        string portfolioCurrency,
        SharePortfolioTransferBundle bundle)
    {
        var existingTrades = await tradesRead.GetTradesAsync(portfolioId, null, oldestFirst: true);
        var existingPayouts = (await payouts.GetPayoutsAsync(portfolioId, null, null)).Payouts;
        var existingReturns = await corporateActions.GetCapitalReturnsAsync(portfolioId);

        var existingTradeSigs = existingTrades
            .Select(t => TradeSignature(DateOnly.FromDateTime(t.Date), t.Type, t.ExchangeCode, t.StockCode, (decimal)t.Quantity, (decimal)t.PricePerUnit))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingPayoutSigs = existingPayouts
            .Where(p => !p.IsRental && p.Date is not null)
            .Select(p => PayoutSignature(DateOnly.FromDateTime(p.Date!.Value), p.StockExchangeCode, p.StockCode, p.Total, p.FrankingCredit))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingReturnSigs = existingReturns
            .Select(r => CostBaseAdjustmentSignature(DateOnly.FromDateTime(r.Date), r.ExchangeCode, r.StockCode, "RETURN_OF_CAPITAL", r.Total))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int tradesImported = 0, tradesSkipped = 0, payoutsImported = 0, payoutsSkipped = 0,
            adjImported = 0, adjSkipped = 0, valsImported = 0;
        var notes = new List<string>();
        var errors = new List<string>();

        // 1. Trades (chronological: buys before sells on the same day so parcel checks succeed)
        foreach (var t in bundle.Trades.OrderBy(x => x.TradeDate).ThenBy(x => x.TradeType == "BUY" ? 0 : 1))
        {
            var sig = TradeSignature(t.TradeDate, t.TradeType, t.ExchangeCode, t.StockCode, t.Quantity, t.PricePerUnit);
            if (!existingTradeSigs.Add(sig))
            {
                tradesSkipped++;
                continue;
            }
            try
            {
                var tradeType = t.TradeType == "SELL" ? TradeType.Sell : TradeType.Buy;
                var spmRate = t.TradePerPortfolioUnitFx > 0 ? t.TradePerPortfolioUnitFx : PortfolioPerTradeUnitToSpmRate(t.PortfolioPerTradeUnitFx);
                var nt = new NewTrade(
                    t.TradeDate, tradeType, t.ExchangeCode, t.StockCode,
                    string.IsNullOrWhiteSpace(t.StockName) ? null : t.StockName,
                    t.Quantity, t.PricePerUnit, t.Brokerage, t.Currency, spmRate,
                    t.Comment ?? "", Cash: null);
                await tradesWrite.AddAsync(portfolioId, nt);
                tradesImported++;
            }
            catch (Exception ex)
            {
                if (errors.Count < 20)
                    errors.Add($"Trade {t.TradeDate:yyyy-MM-dd} {t.TradeType} {t.StockCode}: {ex.Message}");
            }
        }

        // 2. Payouts (non-rental dividends/distributions)
        foreach (var p in bundle.Payouts.OrderBy(x => x.PaymentDate))
        {
            var sig = PayoutSignature(p.PaymentDate, p.ExchangeCode, p.StockCode, p.CashReceived, p.FrankingCredit);
            if (!existingPayoutSigs.Add(sig))
            {
                payoutsSkipped++;
                continue;
            }
            try
            {
                // Fold foreign income into Other when importing into SPM's payout columns
                var other = p.OtherIncome + p.ForeignIncome;
                var input = new PayoutInput
                {
                    StockExchangeCode = p.ExchangeCode,
                    StockCode = p.StockCode,
                    Date = p.PaymentDate.ToDateTime(TimeOnly.MinValue),
                    Total = p.CashReceived,
                    Franked = p.FrankedAmount,
                    Unfranked = p.UnfrankedAmount,
                    FrankingCredit = p.FrankingCredit,
                    Interest = p.InterestAmount,
                    TrustIncome = p.TrustIncome,
                    TaxWithheld = p.TfnWithholding,
                    ForeignTax = p.ForeignTaxPaid,
                    Other = other,
                    Comment = p.Comment,
                    Confirmed = p.Confirmed,
                };
                await payouts.AddAsync(portfolioId, input, portfolioCurrency);
                payoutsImported++;
            }
            catch (Exception ex)
            {
                if (errors.Count < 20)
                    errors.Add($"Payout {p.PaymentDate:yyyy-MM-dd} {p.StockCode}: {ex.Message}");
            }
        }

        // 3. Returns of Capital
        foreach (var a in bundle.CostBaseAdjustments.OrderBy(x => x.EffectiveDate))
        {
            if (!string.Equals(a.AdjustmentType, "RETURN_OF_CAPITAL", StringComparison.OrdinalIgnoreCase))
            {
                adjSkipped++;
                continue;
            }
            var sig = CostBaseAdjustmentSignature(a.EffectiveDate, a.ExchangeCode, a.StockCode, a.AdjustmentType, a.TotalAmount);
            if (!existingReturnSigs.Add(sig))
            {
                adjSkipped++;
                continue;
            }
            try
            {
                var res = await corporateActions.AddCapitalReturnAsync(
                    portfolioId,
                    new NewCapitalReturn(a.ExchangeCode, a.StockCode, a.EffectiveDate, a.AmountPerUnit, a.TotalAmount, a.Comment),
                    a.TotalAmount);
                if (res.Ok)
                    adjImported++;
                else if (errors.Count < 20)
                    errors.Add($"Return of capital {a.EffectiveDate:yyyy-MM-dd} {a.StockCode}: {res.Error}");
            }
            catch (Exception ex)
            {
                if (errors.Count < 20)
                    errors.Add($"Return of capital {a.EffectiveDate:yyyy-MM-dd} {a.StockCode}: {ex.Message}");
            }
        }

        // 4. Portfolio-specific 30 Jun 2027 valuation overrides & opening capital losses
        bool settingsUpdated = false;
        if (await cgt2027.IsMigratedAsync())
        {
            if (bundle.Settings.OpeningCapitalLoss > 0)
            {
                var current = await cgt2027.GetSettingsAsync(portfolioId);
                if (current.OpeningCapitalLoss == 0m)
                {
                    await cgt2027.SaveSettingsAsync(new PortfolioCgtLossSettings(
                        portfolioId, bundle.Settings.OpeningCapitalLoss, bundle.Settings.OpeningLossFy));
                    settingsUpdated = true;
                }
            }
            foreach (var v in bundle.TransitionalValuations)
            {
                try
                {
                    await cgt2027.UpsertTransitionalValuationAsync(
                        portfolioId, v.ExchangeCode, v.StockCode, v.MarketValuePerUnit, v.Source, v.Comment);
                    valsImported++;
                }
                catch (Exception ex)
                {
                    if (errors.Count < 20)
                        errors.Add($"Valuation {v.ExchangeCode}:{v.StockCode}: {ex.Message}");
                }
            }
        }

        if (bundle.CorporateActions.Count > 0)
            notes.Add($"{bundle.CorporateActions.Count} historical split(s) were not re-applied because transferred trades are already in post-split units.");

        return new SharePortfolioTransferImportResult(
            tradesImported, tradesSkipped, payoutsImported, payoutsSkipped,
            adjImported, adjSkipped, valsImported, settingsUpdated, notes, errors);
    }
}
