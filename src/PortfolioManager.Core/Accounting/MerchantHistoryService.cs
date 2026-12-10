using Dapper;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Portfolios;

namespace PortfolioManager.Core.Accounting;

public sealed record MerchantHistoryQuery(
    string Keyword,
    string Direction = RuleDirection.Any, // Any | Deposit | Withdrawal
    bool AllAccessiblePortfolios = true,
    int YearsBack = 5,
    int Limit = 8);

public sealed record MerchantHistoryMatch(
    int AccountNumber,
    string AccountName,
    string AccountType,
    string? TaxCode,
    string Direction, // Withdrawal | Deposit
    int TransactionCount,
    int DistinctPortfolios,
    DateOnly LastUsed,
    string SampleNarration);

public sealed record MerchantHistoryRuleHit(
    int RuleId,
    bool IsPractice,
    string Scope,
    int? AccountNumber,
    string AccountName,
    string? TaxCode,
    IReadOnlyList<string> IncludeWords,
    bool IsActive);

public sealed record MerchantHistoryResult(
    string Keyword,
    string Direction,
    bool SearchedAllPortfolios,
    int PortfoliosSearched,
    int YearsBack,
    IReadOnlyList<MerchantHistoryRuleHit> ExistingRules,
    IReadOnlyList<MerchantHistoryMatch> History);

public sealed record RawMerchantLedgerLine(
    int PortfolioId,
    DateOnly Date,
    int AccountNumber,
    string AccountName,
    string AccountType,
    string? TaxCode,
    decimal Debit,
    decimal Credit,
    string Narration);

/// <summary>
/// Looks up how a merchant or narration keyword was historically coded in posted ledger journals
/// (for one portfolio or across all portfolios the signed-in user can access), alongside any
/// matching portfolio or practice allocation rules.
/// </summary>
public sealed class MerchantHistoryService(
    IDbConnectionFactory db,
    PortfolioService portfolios,
    AllocationRuleService rules)
{
    public const int MaxPortfolios = 500;

    /// <summary>Pure aggregation helper ranking historical target accounts by distinct portfolios, then transaction count.</summary>
    public static IReadOnlyList<MerchantHistoryMatch> SummariseHistory(
        IEnumerable<RawMerchantLedgerLine> lines,
        string direction,
        int limit = 8)
    {
        var dir = RuleDirection.All.Contains(direction) ? direction : RuleDirection.Any;
        var cap = Math.Clamp(limit, 1, 25);

        return lines
            .Where(l => l.AccountNumber > 0
                && !string.Equals(l.AccountName.Trim(), BankImportService.SuspenseAccountName, StringComparison.OrdinalIgnoreCase))
            .Select(l => (Line: l, Side: l.Debit > 0 && l.Credit == 0 ? RuleDirection.Withdrawal : l.Credit > 0 && l.Debit == 0 ? RuleDirection.Deposit : null))
            .Where(x => x.Side is not null && (dir == RuleDirection.Any || x.Side == dir))
            .GroupBy(x => (
                x.Line.AccountNumber,
                TaxCode: (x.Line.TaxCode ?? "").Trim().ToUpperInvariant(),
                Side: x.Side!))
            .Select(g =>
            {
                var latest = g.OrderByDescending(x => x.Line.Date).First().Line;
                var topName = g.GroupBy(x => x.Line.AccountName.Trim(), StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(ng => ng.Count())
                    .First().Key;
                return new MerchantHistoryMatch(
                    g.Key.AccountNumber,
                    topName,
                    latest.AccountType.Trim(),
                    string.IsNullOrEmpty(g.Key.TaxCode) ? null : g.Key.TaxCode,
                    g.Key.Side,
                    g.Count(),
                    g.Select(x => x.Line.PortfolioId).Distinct().Count(),
                    latest.Date,
                    latest.Narration.Trim());
            })
            .OrderByDescending(m => m.DistinctPortfolios)
            .ThenByDescending(m => m.TransactionCount)
            .ThenByDescending(m => m.LastUsed)
            .Take(cap)
            .ToList();
    }

    public static IReadOnlyList<MerchantHistoryRuleHit> FilterMatchingRules(
        IEnumerable<AllocationRule> effectiveRules,
        string keyword,
        string direction,
        int limit = 10)
    {
        var kw = keyword.Trim();
        var dir = RuleDirection.All.Contains(direction) ? direction : RuleDirection.Any;
        return effectiveRules
            .Where(r => dir == RuleDirection.Any || r.Direction == RuleDirection.Any || r.Direction == dir)
            .Where(r =>
                r.Contains.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || (r.ContainsAll?.Contains(kw, StringComparison.OrdinalIgnoreCase) == true)
                || (r.Description?.Contains(kw, StringComparison.OrdinalIgnoreCase) == true))
            .Take(Math.Clamp(limit, 1, 25))
            .Select(r => new MerchantHistoryRuleHit(
                r.RuleId,
                r.IsPractice,
                r.IsPractice ? "Practice" : "Portfolio",
                r.AccountNumber,
                r.AccountName,
                r.TaxCode,
                r.IncludeWords,
                r.IsActive))
            .ToList();
    }

    public async Task<MerchantHistoryResult> LookupAsync(
        int portfolioId,
        int callerUserId,
        MerchantHistoryQuery query)
    {
        var kw = (query.Keyword ?? "").Trim();
        if (kw.Length < 2)
            throw new ArgumentException("Enter at least 2 characters to search merchant history.");

        var dir = RuleDirection.All.Contains(query.Direction) ? query.Direction : RuleDirection.Any;
        var years = Math.Clamp(query.YearsBack <= 0 ? 5 : query.YearsBack, 1, 20);
        var limit = Math.Clamp(query.Limit <= 0 ? 8 : query.Limit, 1, 25);

        List<int> portfolioIds;
        if (query.AllAccessiblePortfolios)
        {
            var accessible = await portfolios.GetAccessibleAsync(callerUserId);
            portfolioIds = accessible.Select(p => p.PortfolioId).Distinct().Take(MaxPortfolios).ToList();
            if (!portfolioIds.Contains(portfolioId))
                portfolioIds.Insert(0, portfolioId);
        }
        else
        {
            portfolioIds = [portfolioId];
        }

        var since = DateTime.Today.AddYears(-years);
        var kwUpper = kw.ToUpperInvariant();

        await using var con = db.Create();
        var rows = await con.QueryAsync<HistoryRow>("""
            SELECT TOP (2000)
                   J.iUserID AS PortfolioId,
                   J.dtmTransactionDate AS TxDate,
                   A.iAccountNumber AS AccountNumber,
                   A.strAccountName AS AccountName,
                   ISNULL(A.strAccountType, '') AS AccountType,
                   T.strCode AS TaxCode,
                   ISNULL(L.dblDebit, 0) AS Debit,
                   ISNULL(L.dblCredit, 0) AS Credit,
                   COALESCE(NULLIF(LTRIM(RTRIM(L.strDescription)), ''), J.strDescription, '') AS Narration
            FROM dbo.tblJournal J
            INNER JOIN dbo.tblJournalLines L ON L.iJournalID = J.iJournalID
            INNER JOIN dbo.tblChartOfAccounts A ON A.iAccountID = L.iAccountID
            LEFT JOIN dbo.tblTaxCodes T ON T.iTaxCodeID = L.iTaxCodeID AND T.iUserID = J.iUserID
            WHERE J.iUserID IN @portfolioIds
              AND J.dtmTransactionDate >= @since
              AND ISNULL(L.bIsTaxLine, 0) = 0
              AND A.strAccountName <> @suspense
              AND ISNULL(A.strAccountType, '') <> 'Bank'
              AND (
                    CHARINDEX(@kw, UPPER(ISNULL(J.strDescription, ''))) > 0
                 OR CHARINDEX(@kw, UPPER(ISNULL(L.strDescription, ''))) > 0
              )
            ORDER BY J.dtmTransactionDate DESC
            """, new
        {
            portfolioIds,
            since,
            suspense = AnsiText.Of(BankImportService.SuspenseAccountName),
            kw = AnsiText.Of(kwUpper),
        });

        var rawLines = rows.Select(r => new RawMerchantLedgerLine(
            r.PortfolioId,
            DateOnly.FromDateTime(r.TxDate),
            r.AccountNumber,
            r.AccountName ?? "",
            r.AccountType ?? "",
            r.TaxCode,
            r.Debit,
            r.Credit,
            r.Narration ?? "")).ToList();

        var effectiveRules = await rules.GetEffectiveAsync(portfolioId, callerUserId);
        var matchedRules = FilterMatchingRules(effectiveRules, kw, dir);
        var history = SummariseHistory(rawLines, dir, limit);

        return new MerchantHistoryResult(
            kw, dir, query.AllAccessiblePortfolios, portfolioIds.Count, years, matchedRules, history);
    }

    private sealed class HistoryRow
    {
        public int PortfolioId { get; set; }
        public DateTime TxDate { get; set; }
        public int AccountNumber { get; set; }
        public string? AccountName { get; set; }
        public string? AccountType { get; set; }
        public string? TaxCode { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
        public string? Narration { get; set; }
    }
}
