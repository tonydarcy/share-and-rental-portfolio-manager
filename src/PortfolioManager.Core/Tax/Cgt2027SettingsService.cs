using Dapper;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Tax;

public sealed record PortfolioCgtLossSettings(int PortfolioId, decimal OpeningCapitalLoss = 0m, int? OpeningLossFy = null);

public sealed record TransitionalValuationRecord(
    int ValuationId,
    int UserId,
    string ExchangeCode,
    string StockCode,
    DateOnly ValuationDate,
    decimal MarketValuePerUnit,
    string Source,
    string? Comment)
{
    public bool IsShared => UserId == 0;
}

/// <summary>
/// Manages opening capital losses (tblCgtSettings), 30 June 2027 transitional valuations
/// (tblTransitionalValuations), and the ABS quarterly CPI index (tblCpiIndex).
/// Gracefully falls back to defaults until Database/Migrations/2026-12-07-cgt-2027-reforms.sql is applied.
/// </summary>
public sealed class Cgt2027SettingsService(IDbConnectionFactory db)
{
    public async Task<bool> IsMigratedAsync()
    {
        await using var con = db.Create();
        return await con.ExecuteScalarAsync<int>(
            "SELECT CASE WHEN OBJECT_ID('dbo.tblCgtSettings', 'U') IS NOT NULL AND OBJECT_ID('dbo.tblTransitionalValuations', 'U') IS NOT NULL AND OBJECT_ID('dbo.tblCpiIndex', 'U') IS NOT NULL THEN 1 ELSE 0 END") == 1;
    }

    public async Task<PortfolioCgtLossSettings> GetSettingsAsync(int portfolioId)
    {
        await using var con = db.Create();
        var row = await con.QuerySingleOrDefaultAsync<SettingsRow>("""
            IF OBJECT_ID('dbo.tblCgtSettings', 'U') IS NOT NULL
                SELECT iUserID AS PortfolioId, decOpeningCapitalLoss AS OpeningCapitalLoss, iOpeningLossFy AS OpeningLossFy
                FROM dbo.tblCgtSettings
                WHERE iUserID = @portfolioId
            ELSE
                SELECT CAST(0 AS INT) AS PortfolioId, CAST(0 AS DECIMAL(19,2)) AS OpeningCapitalLoss, CAST(NULL AS INT) AS OpeningLossFy
                WHERE 1 = 0
            """, new { portfolioId });

        return row is null
            ? new PortfolioCgtLossSettings(portfolioId)
            : new PortfolioCgtLossSettings(portfolioId, Math.Max(0m, row.OpeningCapitalLoss), row.OpeningLossFy);
    }

    public async Task SaveSettingsAsync(PortfolioCgtLossSettings settings)
    {
        await using var con = db.Create();
        await con.ExecuteAsync("""
            MERGE dbo.tblCgtSettings AS T
            USING (SELECT @PortfolioId AS iUserID) AS S ON T.iUserID = S.iUserID
            WHEN MATCHED THEN
                UPDATE SET decOpeningCapitalLoss = @OpenLoss, iOpeningLossFy = @OpenFy, dtmUpdated = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN
                INSERT (iUserID, decOpeningCapitalLoss, iOpeningLossFy)
                VALUES (@PortfolioId, @OpenLoss, @OpenFy);
            """, new
        {
            settings.PortfolioId,
            OpenLoss = Math.Max(0m, Math.Round(settings.OpeningCapitalLoss, 2, MidpointRounding.AwayFromZero)),
            OpenFy = settings.OpeningLossFy,
        });
    }

    public async Task<IReadOnlyList<CpiEntry>> GetCpiSeriesAsync()
    {
        await using var con = db.Create();
        var rows = await con.QueryAsync<CpiEntry>("""
            IF OBJECT_ID('dbo.tblCpiIndex', 'U') IS NOT NULL
                SELECT strQuarter AS Quarter, iYear AS Year, iQuarter AS QuarterNum, dblCpiValue AS Value, strNote AS Note
                FROM dbo.tblCpiIndex
                ORDER BY iYear DESC, iQuarter DESC
            ELSE
                SELECT '' AS Quarter, 0 AS Year, 0 AS QuarterNum, CAST(0 AS DECIMAL(10,2)) AS Value, '' AS Note
                WHERE 1 = 0
            """);
        var list = rows.ToList();
        if (list.Count > 0)
            return list;

        return CpiIndex.DefaultSeries
            .Select(kv =>
            {
                var parts = kv.Key.Split("-Q");
                return new CpiEntry(kv.Key, int.Parse(parts[0]), int.Parse(parts[1]), kv.Value);
            })
            .OrderByDescending(e => e.Year).ThenByDescending(e => e.QuarterNum)
            .ToList();
    }

    public async Task<IReadOnlyDictionary<string, decimal>> GetCpiMapAsync()
    {
        var series = await GetCpiSeriesAsync();
        return series.ToDictionary(c => c.Quarter.Trim().ToUpperInvariant(), c => c.Value, StringComparer.OrdinalIgnoreCase);
    }

    public async Task UpsertCpiAsync(int year, int quarterNum, decimal value, string? note)
    {
        if (year < 1980 || year > 2100) throw new ArgumentOutOfRangeException(nameof(year));
        if (quarterNum < 1 || quarterNum > 4) throw new ArgumentOutOfRangeException(nameof(quarterNum));
        if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));

        var key = $"{year}-Q{quarterNum}";
        await using var con = db.Create();
        await con.ExecuteAsync("""
            MERGE dbo.tblCpiIndex AS T
            USING (SELECT @key AS strQuarter) AS S ON T.strQuarter = S.strQuarter
            WHEN MATCHED THEN
                UPDATE SET iYear = @year, iQuarter = @quarterNum, dblCpiValue = @value, strNote = @note
            WHEN NOT MATCHED THEN
                INSERT (strQuarter, iYear, iQuarter, dblCpiValue, strNote)
                VALUES (@key, @year, @quarterNum, @value, @note);
            """, new
        {
            key = AnsiText.Of(key),
            year,
            quarterNum,
            value,
            note = AnsiText.Of(string.IsNullOrWhiteSpace(note) ? "ABS All Groups CPI" : note.Trim()),
        });
    }

    public async Task<IReadOnlyList<TransitionalValuationRecord>> GetTransitionalValuationsAsync(int portfolioId)
    {
        await using var con = db.Create();
        var rows = await con.QueryAsync<TransValRow>("""
            IF OBJECT_ID('dbo.tblTransitionalValuations', 'U') IS NOT NULL
                SELECT iValuationID AS ValuationId, iUserID AS UserId, strStockExchangeCode AS ExchangeCode,
                       strStockCode AS StockCode, dtmValuationDate AS ValuationDate,
                       dblMarketValuePerUnit AS MarketValuePerUnit, strSource AS Source, strComment AS Comment
                FROM dbo.tblTransitionalValuations
                WHERE iUserID IN (0, @portfolioId)
                ORDER BY strStockCode, iUserID DESC
            ELSE
                SELECT CAST(0 AS INT) AS ValuationId, 0 AS UserId, '' AS ExchangeCode, '' AS StockCode,
                       CAST('2027-06-30' AS DATE) AS ValuationDate, CAST(0 AS DECIMAL(19,6)) AS MarketValuePerUnit,
                       '' AS Source, CAST(NULL AS VARCHAR(500)) AS Comment
                WHERE 1 = 0
            """, new { portfolioId });

        return rows.Select(r => new TransitionalValuationRecord(
            r.ValuationId, r.UserId, r.ExchangeCode.Trim().ToUpperInvariant(), r.StockCode.Trim().ToUpperInvariant(),
            DateOnly.FromDateTime(r.ValuationDate), r.MarketValuePerUnit, r.Source.Trim(), r.Comment)).ToList();
    }

    /// <summary>
    /// Resolves 30 June 2027 Market Value per unit (in portfolio currency) per security:
    /// portfolio override &gt; shared 30 Jun 2027 valuation &gt; closest price &lt;= 2027-06-30 in tblSharePrice (+ FX).
    /// </summary>
    public async Task<IReadOnlyDictionary<(string Exchange, string Code), decimal>> GetTransitionalMvMapAsync(int portfolioId)
    {
        var map = new Dictionary<(string Exchange, string Code), decimal>();
        await using var con = db.Create();

        var portCcy = string.IsNullOrWhiteSpace(Regions.RegionSettings.Current.Currency)
            ? "AUD"
            : Regions.RegionSettings.Current.Currency.Trim().ToUpperInvariant();

        var prices = await con.QueryAsync<PriceAsAtRow>("""
            WITH Held AS (
                SELECT DISTINCT strStockExchangeCode AS Exch, strStockCode AS Code,
                       MAX(ISNULL(NULLIF(LTRIM(RTRIM(strCurrency)), ''), @portCcy)) AS Ccy
                FROM tblShareTrades
                WHERE iUserId = @portfolioId AND dtmDateOfTransaction <= '2027-06-30'
                GROUP BY strStockExchangeCode, strStockCode
            )
            SELECT H.Exch AS ExchangeCode, H.Code AS StockCode,
                   PR.Price * ISNULL(FX.Rate, 1.0) AS PricePort
            FROM Held H
            CROSS APPLY (
                SELECT TOP 1 dblClosePrice AS Price
                FROM tblSharePrice P
                WHERE P.strStockExchangeCode = H.Exch AND P.strStockCode = H.Code
                  AND P.dtmDetailsAsAtDate <= '2027-06-30' AND P.dblClosePrice > 0
                  AND (P.iUserID IS NULL OR P.iUserID = 0 OR P.iUserID = @portfolioId)
                ORDER BY P.dtmDetailsAsAtDate DESC, CASE WHEN P.iUserID = @portfolioId THEN 0 ELSE 1 END
            ) PR
            OUTER APPLY (
                SELECT TOP 1 dblClosePrice AS Rate
                FROM tblSharePrice F
                WHERE H.Ccy <> @portCcy AND F.strStockExchangeCode = 'FOREX'
                  AND REPLACE(F.strStockCode, '/', '') = H.Ccy + @portCcy
                  AND F.dtmDetailsAsAtDate <= '2027-06-30' AND F.dblClosePrice > 0
                  AND (F.iUserID IS NULL OR F.iUserID = 0 OR F.iUserID = @portfolioId)
                ORDER BY F.dtmDetailsAsAtDate DESC
            ) FX
            """, new { portfolioId, portCcy = AnsiText.Of(portCcy) });

        foreach (var p in prices)
            map[(p.ExchangeCode.Trim().ToUpperInvariant(), p.StockCode.Trim().ToUpperInvariant())] = (decimal)p.PricePort;

        var locked = await GetTransitionalValuationsAsync(portfolioId);
        foreach (var v in locked.OrderBy(x => x.UserId))
            map[(v.ExchangeCode, v.StockCode)] = v.MarketValuePerUnit;

        return map;
    }

    public async Task UpsertTransitionalValuationAsync(int userId, string exchangeCode, string stockCode, decimal marketValuePerUnit, string source, string? comment)
    {
        var ex = exchangeCode.Trim().ToUpperInvariant();
        var code = stockCode.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(ex) || string.IsNullOrEmpty(code) || marketValuePerUnit <= 0)
            throw new ArgumentException("Exchange, code and a positive market value are required.");

        await using var con = db.Create();
        await con.ExecuteAsync("""
            MERGE dbo.tblTransitionalValuations AS T
            USING (SELECT @userId AS iUserID, @ex AS strStockExchangeCode, @code AS strStockCode) AS S
               ON T.iUserID = S.iUserID AND T.strStockExchangeCode = S.strStockExchangeCode AND T.strStockCode = S.strStockCode
            WHEN MATCHED THEN
                UPDATE SET dblMarketValuePerUnit = @mv, strSource = @src, strComment = @cmt, dtmUpdated = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN
                INSERT (iUserID, strStockExchangeCode, strStockCode, dtmValuationDate, dblMarketValuePerUnit, strSource, strComment)
                VALUES (@userId, @ex, @code, '2027-06-30', @mv, @src, @cmt);
            """, new
        {
            userId,
            ex = AnsiText.Of(ex),
            code = AnsiText.Of(code),
            mv = marketValuePerUnit,
            src = AnsiText.Of(source),
            cmt = comment is null ? null : AnsiText.Of(comment.Trim()),
        });
    }

    public async Task DeleteTransitionalValuationAsync(int portfolioId, int valuationId, bool isAdmin)
    {
        await using var con = db.Create();
        await con.ExecuteAsync(
            isAdmin
                ? "DELETE FROM dbo.tblTransitionalValuations WHERE iValuationID = @valuationId AND iUserID IN (0, @portfolioId)"
                : "DELETE FROM dbo.tblTransitionalValuations WHERE iValuationID = @valuationId AND iUserID = @portfolioId",
            new { portfolioId, valuationId });
    }

    public async Task<int> SnapshotTransitionalValuationsAsync(int portfolioId, bool shared)
    {
        var map = await GetTransitionalMvMapAsync(portfolioId);
        var targetUser = shared ? 0 : portfolioId;
        var count = 0;
        foreach (var (key, mv) in map)
        {
            if (mv <= 0) continue;
            await UpsertTransitionalValuationAsync(targetUser, key.Exchange, key.Code, mv, "MARKET_CLOSE", "Snapshotted from closing market price");
            count++;
        }
        return count;
    }

    private sealed class SettingsRow
    {
        public int PortfolioId { get; set; }
        public decimal OpeningCapitalLoss { get; set; }
        public int? OpeningLossFy { get; set; }
    }

    private sealed class TransValRow
    {
        public int ValuationId { get; set; }
        public int UserId { get; set; }
        public string ExchangeCode { get; set; } = "";
        public string StockCode { get; set; } = "";
        public DateTime ValuationDate { get; set; }
        public decimal MarketValuePerUnit { get; set; }
        public string Source { get; set; } = "";
        public string? Comment { get; set; }
    }

    private sealed class PriceAsAtRow
    {
        public string ExchangeCode { get; set; } = "";
        public string StockCode { get; set; } = "";
        public double PricePort { get; set; }
    }
}
