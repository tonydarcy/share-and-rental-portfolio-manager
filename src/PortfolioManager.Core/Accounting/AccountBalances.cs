using Dapper;
using PortfolioManager.Core.BankFeeds;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Accounting;

/// <summary>
/// One cash, card or loan account's ledger balance. Balance is debits less credits, so money in a bank account is positive
/// and a card or loan (money owed) is negative. NewestTransactionDate is the newest journal on or before the date asked for.
/// </summary>
public sealed record AccountBalance(int AccountId, string Name, string Type, decimal Balance, DateOnly? NewestTransactionDate);

/// <summary>The balances of a portfolio's cash, card and loan accounts as at a date.</summary>
public sealed record AccountBalances(DateOnly AsAt, IReadOnlyList<AccountBalance> Accounts);

/// <summary>
/// Reads the balances of a portfolio's cash (bank), credit card and loan accounts from its journals. Which accounts count as which
/// is decided the same way as for bank feeds (<see cref="BankFeedTargets"/>): by account type, the 11xx bank range, the account's
/// and its parents' names, and the loans linked on Debt > Loans. Read only.
/// </summary>
public sealed class AccountBalanceService(IDbConnectionFactory db, ChartOfAccountsService chart)
{
    public const string Cash = "cash";
    public const string Card = "card";
    public const string Loan = "loan";

    private sealed record Totals(int AccountId, decimal Balance, DateTime? Newest);

    public async Task<AccountBalances> GetAsync(int portfolioId, DateOnly asAt)
    {
        var accounts = await chart.GetAccountsAsync(portfolioId);
        await using var con = db.Create();
        HashSet<int> loans;
        try
        {
            loans = (await con.QueryAsync<int>(
                "SELECT iAccountID FROM tblLoans WHERE iUserID = @portfolioId AND iAccountID IS NOT NULL", new { portfolioId })).ToHashSet();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
        {
            loans = []; // the loans-in-ledger migration hasn't been run
        }

        var picked = Pick(accounts, loans);
        if (picked.Count == 0)
            return new AccountBalances(asAt, []);

        var totals = (await con.QueryAsync<Totals>("""
            SELECT JL.iAccountID AS AccountId,
                   CAST(SUM(ISNULL(JL.dblDebit, 0) - ISNULL(JL.dblCredit, 0)) AS DECIMAL(19,2)) AS Balance,
                   MAX(J.dtmTransactionDate) AS Newest
            FROM tblJournal J
            JOIN tblJournalLines JL ON JL.iJournalID = J.iJournalID
            WHERE J.iUserID = @portfolioId AND J.dtmTransactionDate < @before AND JL.iAccountID IN @ids
            GROUP BY JL.iAccountID
            """, new { portfolioId, before = asAt.AddDays(1).ToDateTime(TimeOnly.MinValue), ids = picked.Select(p => p.Account.AccountId).ToList() }))
            .ToDictionary(t => t.AccountId);

        return new AccountBalances(asAt, Build(picked, totals.ToDictionary(t => t.Key,
            t => (t.Value.Balance, t.Value.Newest is { } d ? DateOnly.FromDateTime(d) : (DateOnly?)null))));
    }

    /// <summary>
    /// The cash, card and loan accounts, in that order and then by account number. Accounts that are parents of other accounts
    /// (headings such as "Credit cards") and inactive accounts are left out.
    /// </summary>
    public static IReadOnlyList<(LedgerAccount Account, string Type)> Pick(IReadOnlyList<LedgerAccount> accounts, IReadOnlySet<int> loanAccountIds)
    {
        var byId = accounts.GroupBy(a => a.AccountId).ToDictionary(g => g.Key, g => g.First());
        var parents = accounts.Where(a => a.ParentId is not null).Select(a => a.ParentId!.Value).ToHashSet();
        return byId.Values
            .Where(a => !parents.Contains(a.AccountId) && !a.IsInactive)
            .Select(a => (Account: a, Kind: BankFeedTargets.Classify(a, byId, loanAccountIds)))
            .Where(x => x.Kind != FeedTargetKind.Other)
            .OrderBy(x => x.Kind).ThenBy(x => x.Account.Number)
            .Select(x => (x.Account, TypeName(x.Kind)))
            .ToList();
    }

    public static string TypeName(FeedTargetKind kind) => kind switch
    {
        FeedTargetKind.Cash => Cash,
        FeedTargetKind.CreditCard => Card,
        FeedTargetKind.Loan => Loan,
        _ => "other",
    };

    /// <summary>Each picked account with its totals; an account with no journals yet has a zero balance and no date.</summary>
    public static IReadOnlyList<AccountBalance> Build(IReadOnlyList<(LedgerAccount Account, string Type)> picked,
        IReadOnlyDictionary<int, (decimal Balance, DateOnly? Newest)> totals) =>
        picked.Select(p => totals.TryGetValue(p.Account.AccountId, out var t)
                ? new AccountBalance(p.Account.AccountId, p.Account.Name.Trim(), p.Type, t.Balance, t.Newest)
                : new AccountBalance(p.Account.AccountId, p.Account.Name.Trim(), p.Type, 0m, null))
            .ToList();
}
