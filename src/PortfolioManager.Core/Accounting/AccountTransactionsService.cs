using Dapper;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Accounting;

/// <summary>One journal line in a ledger account, with the account's balance after it (debits less credits).</summary>
public sealed record AccountTransaction(int JournalId, int LineId, DateOnly Date, string Description, string? Source, decimal Debit, decimal Credit, decimal Balance);

/// <summary>A ledger account's lines between two dates, with the opening balance and a running balance.</summary>
public sealed record AccountTransactions(int AccountId, string AccountName, DateOnly From, DateOnly To, decimal Opening, IReadOnlyList<AccountTransaction> Lines,
    bool Truncated)
{
    public decimal Closing => Lines.Count == 0 ? Opening : Lines[^1].Balance;
}

/// <summary>Reads one ledger account's transactions (read only; nothing here writes).</summary>
public sealed class AccountTransactionsService(IDbConnectionFactory db)
{
    public const int MaxLines = 2000;

    /// <summary>Null when the account isn't one this portfolio can use.</summary>
    public async Task<AccountTransactions?> GetAsync(int portfolioId, int accountId, DateOnly from, DateOnly to)
    {
        await using var con = db.Create();
        var name = await con.ExecuteScalarAsync<string?>("""
            SELECT CAST(ISNULL(CAST(iAccountNumber AS VARCHAR(10)) + ' - ', '') + strAccountName AS NVARCHAR(300))
            FROM tblChartOfAccounts WHERE iAccountID = @accountId AND (iUserID = @portfolioId OR iUserID = 0)
            """, new { portfolioId, accountId });
        if (name is null)
            return null;
        var opening = await con.ExecuteScalarAsync<decimal?>("""
            SELECT CAST(SUM(ISNULL(JL.dblDebit, 0) - ISNULL(JL.dblCredit, 0)) AS DECIMAL(19,2))
            FROM tblJournalLines JL JOIN tblJournal J ON J.iJournalID = JL.iJournalID
            WHERE J.iUserID = @portfolioId AND JL.iAccountID = @accountId AND J.dtmTransactionDate < @from
            """, new { portfolioId, accountId, from = from.ToDateTime(TimeOnly.MinValue) }) ?? 0;
        var rows = (await con.QueryAsync<(int JournalId, int LineId, DateTime Date, string? Description, string? Source, decimal Debit, decimal Credit)>("""
            SELECT TOP (@take) J.iJournalID, JL.iJournalLineID, J.dtmTransactionDate, J.strDescription, J.strSourceModule,
                   CAST(ISNULL(JL.dblDebit, 0) AS DECIMAL(19,2)), CAST(ISNULL(JL.dblCredit, 0) AS DECIMAL(19,2))
            FROM tblJournalLines JL JOIN tblJournal J ON J.iJournalID = JL.iJournalID
            WHERE J.iUserID = @portfolioId AND JL.iAccountID = @accountId AND J.dtmTransactionDate >= @from AND J.dtmTransactionDate < @toNext
            ORDER BY J.dtmTransactionDate, J.iJournalID, JL.iJournalLineID
            """, new { portfolioId, accountId, from = from.ToDateTime(TimeOnly.MinValue), toNext = to.AddDays(1).ToDateTime(TimeOnly.MinValue), take = MaxLines + 1 })).ToList();
        var truncated = rows.Count > MaxLines;
        return new AccountTransactions(accountId, name, from, to, opening, Running(opening, rows.Take(MaxLines)
            .Select(r => (r.JournalId, r.LineId, DateOnly.FromDateTime(r.Date), r.Description?.Trim() ?? "", r.Source, r.Debit, r.Credit))), truncated);
    }

    /// <summary>The lines with the balance after each, starting from the opening balance.</summary>
    public static IReadOnlyList<AccountTransaction> Running(decimal opening,
        IEnumerable<(int JournalId, int LineId, DateOnly Date, string Description, string? Source, decimal Debit, decimal Credit)> lines)
    {
        var balance = opening;
        var list = new List<AccountTransaction>();
        foreach (var l in lines)
        {
            balance += l.Debit - l.Credit;
            list.Add(new AccountTransaction(l.JournalId, l.LineId, l.Date, l.Description, l.Source, l.Debit, l.Credit, balance));
        }
        return list;
    }
}
