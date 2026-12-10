using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Tax;

namespace PortfolioManager.Core.Prices;

/// <summary>
/// Portable JSON bundle for syncing public, non-client market reference data across
/// Share Portfolio Manager instances (or downstream tools): daily prices &amp; FX rates,
/// security metadata, ABS quarterly CPI index, and shared 30 June 2027 transitional valuations.
/// Strictly excludes portfolio-private manual prices and per-portfolio valuation overrides.
/// </summary>
public sealed record MarketReferenceSyncBundle(
    string Format,
    string SchemaVersion,
    string SourceApp,
    DateTime ExportedAtUtc,
    DateOnly? PricesFrom,
    DateOnly? PricesTo,
    IReadOnlyList<MarketSecurityRef> Securities,
    IReadOnlyList<MarketPriceRef> Prices,
    IReadOnlyList<MarketCpiRef> CpiIndex,
    IReadOnlyList<MarketTransitionalValRef> TransitionalValuations);

public sealed record MarketSecurityRef(
    string ExchangeCode,
    string StockCode,
    string StockName,
    string? Sector,
    string? IndustryGroup);

public sealed record MarketPriceRef(
    string ExchangeCode,
    string StockCode,
    DateOnly Date,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal Close,
    long? Volume);

public sealed record MarketCpiRef(
    string Quarter,
    int Year,
    int QuarterNum,
    decimal Value,
    string? Note);

public sealed record MarketTransitionalValRef(
    string ExchangeCode,
    string StockCode,
    DateOnly ValuationDate,
    decimal MarketValuePerUnit,
    string Source,
    string? Comment);

public sealed class MarketReferenceExportOptions
{
    public DateOnly? PricesFrom { get; set; }
    public DateOnly? PricesTo { get; set; }
    /// <summary>Optional list of symbols ("ASX:BHP", "FOREX:USD/AUD", "FOREX:USDAUD") to filter prices &amp; securities.</summary>
    public IReadOnlyList<string>? Symbols { get; set; }
    public bool IncludePrices { get; set; } = true;
    public bool IncludeSecurities { get; set; } = true;
    public bool IncludeCpi { get; set; } = true;
    public bool IncludeTransitionalValuations { get; set; } = true;
    public int MaxPriceRows { get; set; } = 50_000;
}

public sealed record MarketReferenceImportResult(
    int PricesSaved,
    int SecuritiesSaved,
    int CpiSaved,
    int TransitionalValuationsSaved,
    int Skipped,
    IReadOnlyList<string> Errors);

/// <summary>
/// Exports and imports site-wide public market reference data (prices, FX, securities, CPI,
/// and shared 30 June 2027 transitional valuations) using the open market-reference-data-sync JSON format.
/// </summary>
public sealed partial class MarketReferenceSyncService(
    IDbConnectionFactory db,
    Cgt2027SettingsService? cgt2027 = null)
{
    public const string SyncFormat = "market-reference-data-sync";
    public const string CurrentSchemaVersion = "1.0";
    public const string AppName = "SharePortfolioManager";
    public const int HardMaxPriceRows = 100_000;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly JsonSerializerOptions PrettyJsonOpts = new(JsonOpts)
    {
        WriteIndented = true,
    };

    /// <summary>
    /// Normalises an exchange + code pair into the canonical wire representation.
    /// FX pairs are standardised as "FOREX" + "AAA/BBB" (e.g. "USDAUD" -&gt; "USD/AUD").
    /// </summary>
    public static (string ExchangeCode, string StockCode) NormaliseSymbol(string? exchange, string? code)
    {
        var ex = (exchange ?? "").Trim().ToUpperInvariant();
        var cd = (code ?? "").Trim().ToUpperInvariant();
        if (ex == PriceSymbol.ForexExchange && SixLetterForex().IsMatch(cd))
            cd = $"{cd[..3]}/{cd[3..]}";
        return (ex, cd);
    }

    /// <summary>Parses "ASX:BHP" or "FOREX:USDAUD" filter strings into distinct normalised pairs.</summary>
    public static IReadOnlyList<(string ExchangeCode, string StockCode)> ParseSymbolFilters(IEnumerable<string>? rawSymbols)
    {
        if (rawSymbols is null)
            return [];
        var list = new List<(string ExchangeCode, string StockCode)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawSymbols)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var parts = raw.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
                continue;
            var norm = NormaliseSymbol(parts[0], parts[1]);
            if (norm.ExchangeCode.Length == 0 || norm.StockCode.Length == 0)
                continue;
            var key = $"{norm.ExchangeCode}:{norm.StockCode}";
            if (seen.Add(key))
                list.Add(norm);
        }
        return list;
    }

    public static string SerializeBundle(MarketReferenceSyncBundle bundle, bool indented = false) =>
        JsonSerializer.Serialize(bundle, indented ? PrettyJsonOpts : JsonOpts);

    public static (MarketReferenceSyncBundle? Bundle, string? Error) ParseBundle(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, "Upload or paste a market reference JSON file first.");
        try
        {
            var raw = JsonSerializer.Deserialize<MarketReferenceSyncBundle>(json, JsonOpts);
            if (raw is null)
                return (null, "The JSON file was empty.");
            if (!string.IsNullOrWhiteSpace(raw.Format) && !string.Equals(raw.Format, SyncFormat, StringComparison.OrdinalIgnoreCase))
                return (null, $"Unexpected file format \"{raw.Format}\". Expected \"{SyncFormat}\".");

            var securities = new List<MarketSecurityRef>();
            foreach (var s in raw.Securities ?? [])
            {
                var (ex, cd) = NormaliseSymbol(s.ExchangeCode, s.StockCode);
                if (ex.Length == 0 || cd.Length == 0)
                    continue;
                securities.Add(new MarketSecurityRef(
                    ex, cd,
                    (s.StockName ?? "").Trim(),
                    string.IsNullOrWhiteSpace(s.Sector) ? null : s.Sector.Trim(),
                    string.IsNullOrWhiteSpace(s.IndustryGroup) ? null : s.IndustryGroup.Trim()));
            }

            var prices = new List<MarketPriceRef>();
            foreach (var p in raw.Prices ?? [])
            {
                var (ex, cd) = NormaliseSymbol(p.ExchangeCode, p.StockCode);
                if (ex.Length == 0 || cd.Length == 0 || p.Close <= 0 || p.Date == default)
                    continue;
                prices.Add(new MarketPriceRef(
                    ex, cd, p.Date,
                    p.Open is > 0 ? p.Open : p.Close,
                    p.High is > 0 ? p.High : p.Close,
                    p.Low is > 0 ? p.Low : p.Close,
                    p.Close,
                    p.Volume is >= 0 ? p.Volume : 0));
            }

            var cpi = new List<MarketCpiRef>();
            foreach (var c in raw.CpiIndex ?? [])
            {
                if (c.Year is < 1980 or > 2100 || c.QuarterNum is < 1 or > 4 || c.Value <= 0)
                    continue;
                var qKey = $"{c.Year}-Q{c.QuarterNum}";
                cpi.Add(new MarketCpiRef(
                    qKey, c.Year, c.QuarterNum, Math.Round(c.Value, 2),
                    string.IsNullOrWhiteSpace(c.Note) ? "ABS All Groups CPI" : c.Note.Trim()));
            }

            var vals = new List<MarketTransitionalValRef>();
            foreach (var v in raw.TransitionalValuations ?? [])
            {
                var (ex, cd) = NormaliseSymbol(v.ExchangeCode, v.StockCode);
                if (ex.Length == 0 || cd.Length == 0 || v.MarketValuePerUnit <= 0)
                    continue;
                vals.Add(new MarketTransitionalValRef(
                    ex, cd,
                    v.ValuationDate == default ? new DateOnly(2027, 6, 30) : v.ValuationDate,
                    Math.Round(v.MarketValuePerUnit, 6),
                    string.IsNullOrWhiteSpace(v.Source) ? "MARKET_CLOSE" : v.Source.Trim().ToUpperInvariant(),
                    string.IsNullOrWhiteSpace(v.Comment) ? null : v.Comment.Trim()));
            }

            if (securities.Count == 0 && prices.Count == 0 && cpi.Count == 0 && vals.Count == 0)
                return (null, "The sync file did not contain any valid prices, securities, CPI entries or transitional valuations.");

            return (new MarketReferenceSyncBundle(
                SyncFormat,
                string.IsNullOrWhiteSpace(raw.SchemaVersion) ? CurrentSchemaVersion : raw.SchemaVersion,
                string.IsNullOrWhiteSpace(raw.SourceApp) ? "External" : raw.SourceApp,
                raw.ExportedAtUtc == default ? DateTime.UtcNow : DateTime.SpecifyKind(raw.ExportedAtUtc, DateTimeKind.Utc),
                raw.PricesFrom,
                raw.PricesTo,
                securities,
                prices,
                cpi,
                vals), null);
        }
        catch (JsonException ex)
        {
            return (null, $"Could not read the JSON file: {ex.Message}");
        }
    }

    public async Task<MarketReferenceSyncBundle> ExportAsync(MarketReferenceExportOptions? options = null, CancellationToken ct = default)
    {
        var opts = options ?? new MarketReferenceExportOptions();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var pricesTo = opts.PricesTo ?? today;
        var pricesFrom = opts.PricesFrom ?? pricesTo.AddDays(-30);
        if (pricesFrom > pricesTo)
            (pricesFrom, pricesTo) = (pricesTo, pricesFrom);

        var maxRows = Math.Clamp(opts.MaxPriceRows <= 0 ? 50_000 : opts.MaxPriceRows, 1, HardMaxPriceRows);
        var symbolFilters = ParseSymbolFilters(opts.Symbols);
        var filterKeys = symbolFilters
            .Select(s => $"{s.ExchangeCode}:{s.StockCode}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await using var con = db.Create();

        var prices = new List<MarketPriceRef>();
        if (opts.IncludePrices)
        {
            if (symbolFilters.Count > 0 && symbolFilters.Count <= 250)
            {
                // Fetch filtered symbols efficiently using varchar parameters (index-friendly)
                var perSymbolBudget = Math.Max(1, maxRows / symbolFilters.Count);
                foreach (var (ex, cd) in symbolFilters)
                {
                    if (prices.Count >= maxRows)
                        break;
                    var take = Math.Min(perSymbolBudget + 50, maxRows - prices.Count);
                    var rows = await con.QueryAsync<PriceRow>(new CommandDefinition("""
                        SELECT TOP (@take)
                               strStockExchangeCode AS ExchangeCode,
                               strStockCode AS StockCode,
                               dtmDetailsAsAtDate AS PriceDate,
                               dblOpenPrice AS OpenPrice,
                               dblHighPrice AS HighPrice,
                               dblLowPrice AS LowPrice,
                               dblClosePrice AS ClosePrice,
                               iVolume AS Volume
                        FROM dbo.tblSharePrice
                        WHERE ISNULL(iUserID, 0) = 0
                          AND strStockExchangeCode = @ex
                          AND strStockCode = @cd
                          AND dtmDetailsAsAtDate >= @from
                          AND dtmDetailsAsAtDate <= @to
                          AND dblClosePrice > 0
                        ORDER BY dtmDetailsAsAtDate ASC
                        """, new
                    {
                        take,
                        ex = AnsiText.Of(ex),
                        cd = AnsiText.Of(cd),
                        from = pricesFrom.ToDateTime(TimeOnly.MinValue),
                        to = pricesTo.ToDateTime(TimeOnly.MaxValue),
                    }, cancellationToken: ct));

                    foreach (var r in rows)
                        prices.Add(ToPriceRef(r));
                }
            }
            else
            {
                var rows = await con.QueryAsync<PriceRow>(new CommandDefinition("""
                    SELECT TOP (@take)
                           strStockExchangeCode AS ExchangeCode,
                           strStockCode AS StockCode,
                           dtmDetailsAsAtDate AS PriceDate,
                           dblOpenPrice AS OpenPrice,
                           dblHighPrice AS HighPrice,
                           dblLowPrice AS LowPrice,
                           dblClosePrice AS ClosePrice,
                           iVolume AS Volume
                    FROM dbo.tblSharePrice
                    WHERE ISNULL(iUserID, 0) = 0
                      AND dtmDetailsAsAtDate >= @from
                      AND dtmDetailsAsAtDate <= @to
                      AND dblClosePrice > 0
                    ORDER BY dtmDetailsAsAtDate DESC, strStockExchangeCode ASC, strStockCode ASC
                    """, new
                {
                    take = maxRows,
                    from = pricesFrom.ToDateTime(TimeOnly.MinValue),
                    to = pricesTo.ToDateTime(TimeOnly.MaxValue),
                }, cancellationToken: ct));

                foreach (var r in rows)
                {
                    var item = ToPriceRef(r);
                    if (filterKeys.Count == 0 || filterKeys.Contains($"{item.ExchangeCode}:{item.StockCode}"))
                        prices.Add(item);
                }
            }
        }

        var securities = new List<MarketSecurityRef>();
        if (opts.IncludeSecurities)
        {
            var secRows = await con.QueryAsync<SecurityRow>(new CommandDefinition("""
                SELECT strStockExchangeCode AS ExchangeCode,
                       strStockCode AS StockCode,
                       ISNULL(strStockName, '') AS StockName,
                       strSector AS Sector,
                       strIndustryGroup AS IndustryGroup
                FROM dbo.tblShareDetails
                WHERE strStockExchangeCode IS NOT NULL AND strStockCode IS NOT NULL
                ORDER BY strStockExchangeCode, strStockCode
                """, cancellationToken: ct));

            foreach (var s in secRows)
            {
                var (ex, cd) = NormaliseSymbol(s.ExchangeCode, s.StockCode);
                if (ex.Length == 0 || cd.Length == 0)
                    continue;
                if (filterKeys.Count > 0 && !filterKeys.Contains($"{ex}:{cd}"))
                    continue;
                securities.Add(new MarketSecurityRef(
                    ex, cd, (s.StockName ?? "").Trim(),
                    string.IsNullOrWhiteSpace(s.Sector) ? null : s.Sector.Trim(),
                    string.IsNullOrWhiteSpace(s.IndustryGroup) ? null : s.IndustryGroup.Trim()));
            }
        }

        var cpiList = new List<MarketCpiRef>();
        if (opts.IncludeCpi)
        {
            var series = cgt2027 is not null
                ? await cgt2027.GetCpiSeriesAsync()
                : CpiIndex.DefaultSeries.Select(kv =>
                {
                    var parts = kv.Key.Split("-Q");
                    return new CpiEntry(kv.Key, int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), kv.Value);
                }).ToList();

            foreach (var c in series.OrderBy(x => x.Year).ThenBy(x => x.QuarterNum))
                cpiList.Add(new MarketCpiRef(c.Quarter.Trim().ToUpperInvariant(), c.Year, c.QuarterNum, c.Value, c.Note));
        }

        var transVals = new List<MarketTransitionalValRef>();
        if (opts.IncludeTransitionalValuations)
        {
            var valRows = await con.QueryAsync<TransValRow>(new CommandDefinition("""
                IF OBJECT_ID('dbo.tblTransitionalValuations', 'U') IS NOT NULL
                    SELECT strStockExchangeCode AS ExchangeCode,
                           strStockCode AS StockCode,
                           dtmValuationDate AS ValuationDate,
                           dblMarketValuePerUnit AS MarketValuePerUnit,
                           strSource AS Source,
                           strComment AS Comment
                    FROM dbo.tblTransitionalValuations
                    WHERE iUserID = 0
                    ORDER BY strStockExchangeCode, strStockCode
                ELSE
                    SELECT '' AS ExchangeCode, '' AS StockCode, CAST('2027-06-30' AS DATE) AS ValuationDate,
                           CAST(0 AS DECIMAL(19,6)) AS MarketValuePerUnit, '' AS Source, CAST(NULL AS VARCHAR(500)) AS Comment
                    WHERE 1 = 0
                """, cancellationToken: ct));

            foreach (var v in valRows)
            {
                var (ex, cd) = NormaliseSymbol(v.ExchangeCode, v.StockCode);
                if (ex.Length == 0 || cd.Length == 0 || v.MarketValuePerUnit <= 0)
                    continue;
                if (filterKeys.Count > 0 && !filterKeys.Contains($"{ex}:{cd}"))
                    continue;
                transVals.Add(new MarketTransitionalValRef(
                    ex, cd, DateOnly.FromDateTime(v.ValuationDate), v.MarketValuePerUnit,
                    string.IsNullOrWhiteSpace(v.Source) ? "MARKET_CLOSE" : v.Source.Trim(),
                    string.IsNullOrWhiteSpace(v.Comment) ? null : v.Comment.Trim()));
            }
        }

        return new MarketReferenceSyncBundle(
            SyncFormat,
            CurrentSchemaVersion,
            AppName,
            DateTime.UtcNow,
            opts.IncludePrices ? pricesFrom : null,
            opts.IncludePrices ? pricesTo : null,
            securities,
            prices,
            cpiList,
            transVals);
    }

    public async Task<MarketReferenceImportResult> ImportAsync(MarketReferenceSyncBundle bundle, CancellationToken ct = default)
    {
        int pricesSaved = 0, securitiesSaved = 0, cpiSaved = 0, transSaved = 0, skipped = 0;
        var errors = new List<string>();
        var touchedExchanges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var con = db.Create();

        foreach (var p in bundle.Prices)
        {
            var (ex, cd) = NormaliseSymbol(p.ExchangeCode, p.StockCode);
            if (ex.Length == 0 || cd.Length == 0 || p.Close <= 0 || AssetTypes.IsManual(ex))
            {
                skipped++;
                continue;
            }
            try
            {
                await con.ExecuteAsync(new CommandDefinition("uspUploadSharePrice", new
                {
                    strStockExchangeCode = ex,
                    strStockCode = cd,
                    dtmDetailsAsAtDate = p.Date.ToDateTime(TimeOnly.MinValue),
                    dblOpenPrice = (double)(p.Open is > 0 ? p.Open.Value : p.Close),
                    dblHighPrice = (double)(p.High is > 0 ? p.High.Value : p.Close),
                    dblLowPrice = (double)(p.Low is > 0 ? p.Low.Value : p.Close),
                    dblClosePrice = (double)p.Close,
                    iVolume = (double)(p.Volume is >= 0 ? p.Volume.Value : 0),
                }, commandType: CommandType.StoredProcedure, cancellationToken: ct));
                pricesSaved++;
                touchedExchanges.Add(ex);
            }
            catch (Exception exErr)
            {
                if (errors.Count < 20)
                    errors.Add($"Price {ex}:{cd} {p.Date:yyyy-MM-dd}: {exErr.Message}");
            }
        }

        foreach (var s in bundle.Securities)
        {
            var (ex, cd) = NormaliseSymbol(s.ExchangeCode, s.StockCode);
            if (ex.Length == 0 || cd.Length == 0)
            {
                skipped++;
                continue;
            }
            try
            {
                await con.ExecuteAsync(new CommandDefinition("""
                    IF EXISTS (SELECT 1 FROM dbo.tblShareDetails WHERE strStockExchangeCode = @ex AND strStockCode = @cd)
                        UPDATE dbo.tblShareDetails
                        SET strStockName = CASE WHEN @name <> '' THEN @name ELSE strStockName END,
                            strSector = COALESCE(@sector, strSector),
                            strIndustryGroup = COALESCE(@ind, strIndustryGroup)
                        WHERE strStockExchangeCode = @ex AND strStockCode = @cd;
                    ELSE
                        INSERT INTO dbo.tblShareDetails (strStockExchangeCode, strStockCode, strStockName, strSector, strIndustryGroup)
                        VALUES (@ex, @cd, @name, @sector, @ind);
                    """, new
                {
                    ex = AnsiText.Of(ex),
                    cd = AnsiText.Of(cd),
                    name = AnsiText.Of(s.StockName ?? ""),
                    sector = s.Sector is { Length: > 0 } sec ? (object)AnsiText.Of(sec) : null,
                    ind = s.IndustryGroup is { Length: > 0 } ind ? (object)AnsiText.Of(ind) : null,
                }, cancellationToken: ct));
                securitiesSaved++;
            }
            catch (Exception exErr)
            {
                if (errors.Count < 20)
                    errors.Add($"Security {ex}:{cd}: {exErr.Message}");
            }
        }

        if (bundle.CpiIndex.Count > 0 && cgt2027 is not null)
        {
            foreach (var c in bundle.CpiIndex)
            {
                try
                {
                    await cgt2027.UpsertCpiAsync(c.Year, c.QuarterNum, c.Value, c.Note);
                    cpiSaved++;
                }
                catch (SqlException sqlEx) when (sqlEx.Number == 208)
                {
                    if (errors.Count < 20)
                        errors.Add("CPI table not migrated yet (run 2026-12-07-cgt-2027-reforms.sql).");
                    break;
                }
                catch (Exception exErr)
                {
                    if (errors.Count < 20)
                        errors.Add($"CPI {c.Quarter}: {exErr.Message}");
                }
            }
        }

        if (bundle.TransitionalValuations.Count > 0)
        {
            foreach (var v in bundle.TransitionalValuations)
            {
                var (ex, cd) = NormaliseSymbol(v.ExchangeCode, v.StockCode);
                if (ex.Length == 0 || cd.Length == 0 || v.MarketValuePerUnit <= 0)
                {
                    skipped++;
                    continue;
                }
                try
                {
                    await con.ExecuteAsync(new CommandDefinition("""
                        MERGE dbo.tblTransitionalValuations AS T
                        USING (SELECT 0 AS iUserID, @ex AS strStockExchangeCode, @cd AS strStockCode) AS S
                           ON T.iUserID = S.iUserID AND T.strStockExchangeCode = S.strStockExchangeCode AND T.strStockCode = S.strStockCode
                        WHEN MATCHED THEN
                            UPDATE SET dtmValuationDate = @dt, dblMarketValuePerUnit = @mv, strSource = @src, strComment = @cmt, dtmUpdated = SYSUTCDATETIME()
                        WHEN NOT MATCHED THEN
                            INSERT (iUserID, strStockExchangeCode, strStockCode, dtmValuationDate, dblMarketValuePerUnit, strSource, strComment)
                            VALUES (0, @ex, @cd, @dt, @mv, @src, @cmt);
                        """, new
                    {
                        ex = AnsiText.Of(ex),
                        cd = AnsiText.Of(cd),
                        dt = v.ValuationDate.ToDateTime(TimeOnly.MinValue),
                        mv = v.MarketValuePerUnit,
                        src = AnsiText.Of(string.IsNullOrWhiteSpace(v.Source) ? "FEED_SYNC" : v.Source.Trim()),
                        cmt = v.Comment is { Length: > 0 } cmt ? (object)AnsiText.Of(cmt) : null,
                    }, cancellationToken: ct));
                    transSaved++;
                }
                catch (SqlException sqlEx) when (sqlEx.Number == 208)
                {
                    if (errors.Count < 20)
                        errors.Add("Transitional valuations table not migrated yet (run 2026-12-07-cgt-2027-reforms.sql).");
                    break;
                }
                catch (Exception exErr)
                {
                    if (errors.Count < 20)
                        errors.Add($"Valuation {ex}:{cd}: {exErr.Message}");
                }
            }
        }

        // Best-effort trend refresh for imported exchanges
        if (touchedExchanges.Count > 0)
        {
            var store = new PriceStore(db);
            foreach (var ex in touchedExchanges)
            {
                try
                {
                    await store.UpdateTrendsAsync(ex, ct);
                }
                catch (Exception exErr)
                {
                    if (errors.Count < 20)
                        errors.Add($"Trend update for {ex}: {exErr.Message}");
                }
            }
        }

        return new MarketReferenceImportResult(pricesSaved, securitiesSaved, cpiSaved, transSaved, skipped, errors);
    }

    private static MarketPriceRef ToPriceRef(PriceRow r)
    {
        var (ex, cd) = NormaliseSymbol(r.ExchangeCode, r.StockCode);
        var close = Math.Round((decimal)(r.ClosePrice ?? 0d), 6);
        return new MarketPriceRef(
            ex, cd, DateOnly.FromDateTime(r.PriceDate),
            r.OpenPrice is > 0 ? Math.Round((decimal)r.OpenPrice.Value, 6) : close,
            r.HighPrice is > 0 ? Math.Round((decimal)r.HighPrice.Value, 6) : close,
            r.LowPrice is > 0 ? Math.Round((decimal)r.LowPrice.Value, 6) : close,
            close,
            r.Volume is >= 0 ? (long)Math.Round(r.Volume.Value) : 0L);
    }

    private sealed class PriceRow
    {
        public string ExchangeCode { get; set; } = "";
        public string StockCode { get; set; } = "";
        public DateTime PriceDate { get; set; }
        public double? OpenPrice { get; set; }
        public double? HighPrice { get; set; }
        public double? LowPrice { get; set; }
        public double? ClosePrice { get; set; }
        public double? Volume { get; set; }
    }

    private sealed class SecurityRow
    {
        public string? ExchangeCode { get; set; }
        public string? StockCode { get; set; }
        public string? StockName { get; set; }
        public string? Sector { get; set; }
        public string? IndustryGroup { get; set; }
    }

    private sealed class TransValRow
    {
        public string ExchangeCode { get; set; } = "";
        public string StockCode { get; set; } = "";
        public DateTime ValuationDate { get; set; }
        public decimal MarketValuePerUnit { get; set; }
        public string? Source { get; set; }
        public string? Comment { get; set; }
    }

    [GeneratedRegex("^[A-Z]{6}$")]
    private static partial Regex SixLetterForex();
}
