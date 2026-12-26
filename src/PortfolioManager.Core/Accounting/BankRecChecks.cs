using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Accounting;

/// <summary>
/// Something that changed on or before a finished reconciliation's statement date after it was finished: a ticked line
/// deleted, re-dated or changed, or a new line dated inside the reconciled period. Kind is Deleted, Changed or Added.
/// </summary>
public sealed record BankRecChange(int ReconciliationId, string Kind, int LineId, DateOnly Date, string Description, decimal Amount, decimal? NewAmount = null,
    DateOnly? NewDate = null)
{
    public string Text => Kind switch
    {
        "Deleted" => $"A reconciled line of {Amount:C} on {Date:d MMM yyyy} was deleted.",
        "Changed" => $"The reconciled line \"{Description}\" on {Date:d MMM yyyy} changed"
            + (NewAmount is { } a && a != Amount ? $" from {Amount:C} to {a:C}" : "")
            + (NewDate is { } d && d != Date ? $" and is now dated {d:d MMM yyyy}" : "") + ".",
        _ => $"A line of {Amount:C} dated {Date:d MMM yyyy} ({Description}) was added after the reconciliation was finished.",
    };
}

/// <summary>Where an account's reconciliations stand. Kind is cash, card, loan or other; owed accounts show what is owed.</summary>
public sealed record BankRecStatus(int AccountId, string Name, string Kind, decimal LedgerBalance, DateOnly? LastStatementDate, decimal? LastStatementBalance,
    string? LastBy, bool InProgress, IReadOnlyList<BankRecChange> Changes, DateOnly? NewestLine)
{
    public bool Owed => BankRecRules.IsOwed(Kind);
    public decimal ShownBalance => BankRecRules.Shown(Kind, LedgerBalance);
    public bool Broken => Changes.Count > 0;

    /// <summary>Reconciled before, but not for more than 45 days while lines kept coming in.</summary>
    public bool Overdue(DateOnly today) => LastStatementDate is { } d && d < today.AddDays(-BankRecRules.OverdueDays) && NewestLine is { } n && n > d;

    public string State(DateOnly today) => Broken ? "Broken" : InProgress ? "In progress" : LastStatementDate is null ? "Never reconciled" : Overdue(today) ? "Overdue" : "Reconciled";
}

/// <summary>A line worth a look when the ledger and the statement disagree.</summary>
public sealed record BankRecHint(int LineId, DateOnly Date, string Description, string Source, decimal Amount);

/// <summary>
/// The ledger against a statement balance at a date, and what could explain a difference: uncoded lines, entries that
/// didn't come from the bank statement, possible duplicates and gaps in the feed. Amounts on owed accounts (cards, loans)
/// are shown as what is owed.
/// </summary>
public sealed record BankRecCheck(int AccountId, string Name, string Kind, DateOnly Date, DateOnly From, decimal LedgerBalance, decimal? StatementBalance,
    IReadOnlyList<BankRecHint> Uncoded, IReadOnlyList<BankRecHint> NotFromStatement, IReadOnlyList<IReadOnlyList<BankRecHint>> PossibleDuplicates,
    IReadOnlyList<(DateOnly From, DateOnly To)> Gaps)
{
    public decimal ShownLedger => BankRecRules.Shown(Kind, LedgerBalance);
    public decimal? Difference => StatementBalance is { } s ? Math.Round(s - ShownLedger, 2) : null;
    public bool CanReconcile => Difference == 0;
    public decimal NotFromStatementNet => BankRecRules.Shown(Kind, NotFromStatement.Sum(h => h.Amount));
}

public static partial class BankRecRules
{
    public const int OverdueDays = 45;
    public const int GapDays = 31;

    public static bool IsOwed(string kind) => kind is AccountBalanceService.Card or AccountBalanceService.Loan;

    /// <summary>A ledger balance (debits less credits) as the statement shows it: what is owed, for cards and loans.</summary>
    public static decimal Shown(string kind, decimal ledger) => IsOwed(kind) ? -ledger : ledger;

    /// <summary>A statement balance as entered (owed is positive for cards and loans) in ledger terms.</summary>
    public static decimal ToLedger(string kind, decimal shown) => IsOwed(kind) ? -shown : shown;

    [GeneratedRegex("[^a-z]")]
    private static partial Regex NotLetters();

    /// <summary>The first 12 letters of a description, for "similar" (bank feeds and statements word the same line slightly differently).</summary>
    public static string Similar(string description)
    {
        var letters = NotLetters().Replace(description.ToLowerInvariant(), "");
        return letters.Length > 12 ? letters[..12] : letters;
    }

    /// <summary>Statement lines with the same date, amount and a similar description.</summary>
    public static IReadOnlyList<IReadOnlyList<BankRecHint>> Duplicates(IEnumerable<BankRecHint> lines) =>
        lines.GroupBy(l => (l.Date, l.Amount, Similar(l.Description))).Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<BankRecHint>)g.ToList()).ToList();

    /// <summary>Stretches of more than 31 days without a statement line, between from and to.</summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> Gaps(IEnumerable<DateOnly> lineDates, DateOnly from, DateOnly to)
    {
        var dates = lineDates.Where(d => d >= from && d <= to).Distinct().Order().ToList();
        var gaps = new List<(DateOnly, DateOnly)>();
        var previous = from;
        foreach (var d in dates.Append(to))
        {
            if (d.DayNumber - previous.DayNumber > GapDays)
                gaps.Add((previous, d));
            previous = d;
        }
        return gaps;
    }
}

/// <summary>
/// Reconciliation status for every bank, card and loan account, checks of the ledger against a statement balance, and a
/// one-step reconcile for accounts whose lines all come from the bank (ticks every line to the date). Finished
/// reconciliations are written through uspSaveBankReconciliation, which refuses any difference.
/// </summary>
public sealed class BankRecCheckService(IDbConnectionFactory db, BankReconciliationService recs, AccountBalanceService balances)
{
    public async Task<IReadOnlyList<BankRecStatus>> GetStatusAsync(int portfolioId, DateOnly today)
    {
        var accounts = (await balances.GetAsync(portfolioId, today)).Accounts.ToList();
        await using var con = db.Create();
        var last = (await con.QueryAsync<LastRow>("""
            SELECT R.iAccountID AS AccountId, MAX(CASE WHEN R.dtmCompletedDate IS NOT NULL THEN R.dtmStatementDate END) AS LastDate,
                   MAX(CASE WHEN R.dtmCompletedDate IS NULL THEN 1 ELSE 0 END) AS InProgress
            FROM tblBankReconciliation R WHERE R.iUserID = @portfolioId GROUP BY R.iAccountID
            """, new { portfolioId })).ToDictionary(r => r.AccountId);
        Dictionary<int, LastRecRow> lastRecs;
        try
        {
            lastRecs = (await con.QueryAsync<LastRecRow>(SelectLastRecs, new { portfolioId })).ToDictionary(r => r.AccountId);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 207)
        {
            // Before 2026-12-26-03-bank-reconciliation-checks.sql there is no strCompletedBy
            lastRecs = (await con.QueryAsync<LastRecRow>(SelectLastRecs.Replace("R.strCompletedBy", "CAST(NULL AS NVARCHAR(200))"), new { portfolioId }))
                .ToDictionary(r => r.AccountId);
        }
        var changes = (await GetChangesAsync(portfolioId)).ToLookup(c => c.AccountId, c => c.Change);

        // Accounts reconciled before but not picked as cash, card or loan (e.g. a clearing account) are still listed
        var known = accounts.Select(a => a.AccountId).ToHashSet();
        var names = (await recs.GetAccountsAsync(portfolioId)).ToDictionary(a => a.AccountId, a => a.DisplayName);
        foreach (var id in last.Keys.Where(id => !known.Contains(id)))
            accounts.Add(new AccountBalance(id, names.GetValueOrDefault(id) ?? $"Account {id}", "other",
                await con.ExecuteScalarAsync<decimal?>(BalanceSql, new { portfolioId, accountId = id, day = today.ToDateTime(TimeOnly.MinValue) }) ?? 0, null));

        return accounts.Select(a =>
        {
            var r = last.GetValueOrDefault(a.AccountId);
            var lr = lastRecs.GetValueOrDefault(a.AccountId);
            return new BankRecStatus(a.AccountId, a.Name, a.Type, a.Balance, r?.LastDate is { } d ? DateOnly.FromDateTime(d) : null,
                lr?.StatementBalance is { } sb ? BankRecRules.Shown(a.Type, sb) : null, lr?.CompletedBy, r?.InProgress == 1,
                changes[a.AccountId].ToList(), a.NewestTransactionDate);
        }).ToList();
    }

    private const string SelectLastRecs = """
        SELECT R.iAccountID AS AccountId, R.dblStatementBalance AS StatementBalance, R.strCompletedBy AS CompletedBy
        FROM tblBankReconciliation R
        WHERE R.iUserID = @portfolioId AND R.dtmCompletedDate IS NOT NULL
          AND R.dtmStatementDate = (SELECT MAX(X.dtmStatementDate) FROM tblBankReconciliation X
                                    WHERE X.iUserID = R.iUserID AND X.iAccountID = R.iAccountID AND X.dtmCompletedDate IS NOT NULL)
        """;

    private const string BalanceSql = """
        SELECT SUM(ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0))
        FROM tblJournalLines L JOIN tblJournal J ON J.iJournalID = L.iJournalID
        WHERE J.iUserID = @portfolioId AND L.iAccountID = @accountId AND J.dtmTransactionDate <= @day
        """;

    /// <summary>
    /// Changes since each finished reconciliation: ticked lines deleted, re-dated or changed, and lines added later that
    /// are dated on or before the account's latest finished statement date and aren't ticked on any finished one.
    /// Empty until 2026-12-26-03-bank-reconciliation-checks.sql has been run.
    /// </summary>
    public async Task<IReadOnlyList<(int AccountId, BankRecChange Change)>> GetChangesAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            var rows = await con.QueryAsync<ChangeRow>("""
                SELECT R.iAccountID AS AccountId, R.iReconciliationID AS ReconciliationId,
                       CASE WHEN L.iJournalLineID IS NULL THEN 'Deleted' ELSE 'Changed' END AS Kind, RL.iJournalLineID AS LineId,
                       CAST(RL.dtmDate AS datetime) AS Date, ISNULL(COALESCE(NULLIF(LTRIM(RTRIM(L.strDescription)), ''), J.strDescription), '') AS Description,
                       RL.dblAmount AS Amount, ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0) AS NewAmount, CAST(J.dtmTransactionDate AS datetime) AS NewDate
                FROM tblBankReconciliation R
                JOIN tblBankReconciliationLine RL ON RL.iReconciliationID = R.iReconciliationID
                LEFT JOIN tblJournalLines L ON L.iJournalLineID = RL.iJournalLineID
                LEFT JOIN tblJournal J ON J.iJournalID = L.iJournalID
                WHERE R.iUserID = @portfolioId AND R.dtmCompletedDate IS NOT NULL AND RL.dblAmount IS NOT NULL
                  AND (L.iJournalLineID IS NULL OR L.iAccountID <> R.iAccountID
                       OR ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0) <> RL.dblAmount OR J.dtmTransactionDate <> RL.dtmDate)
                UNION ALL
                SELECT R.iAccountID, R.iReconciliationID, 'Added', L.iJournalLineID, CAST(J.dtmTransactionDate AS datetime),
                       ISNULL(COALESCE(NULLIF(LTRIM(RTRIM(L.strDescription)), ''), J.strDescription), ''),
                       ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0), NULL, NULL
                FROM tblBankReconciliation R
                JOIN tblJournalLines L ON L.iAccountID = R.iAccountID
                JOIN tblJournal J ON J.iJournalID = L.iJournalID AND J.iUserID = R.iUserID
                WHERE R.iUserID = @portfolioId AND R.dtmCompletedDate IS NOT NULL
                  AND R.dtmStatementDate = (SELECT MAX(X.dtmStatementDate) FROM tblBankReconciliation X
                                            WHERE X.iUserID = R.iUserID AND X.iAccountID = R.iAccountID AND X.dtmCompletedDate IS NOT NULL)
                  AND J.dtmTransactionDate <= R.dtmStatementDate AND J.dtmCreatedDate > R.dtmCompletedDate
                  AND ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0) <> 0
                  AND NOT EXISTS (SELECT 1 FROM tblBankReconciliationLine RL JOIN tblBankReconciliation X ON X.iReconciliationID = RL.iReconciliationID
                                  WHERE RL.iJournalLineID = L.iJournalLineID AND X.dtmCompletedDate IS NOT NULL)
                """, new { portfolioId });
            return rows.Select(r => (r.AccountId, new BankRecChange(r.ReconciliationId, r.Kind, r.LineId, DateOnly.FromDateTime(r.Date ?? DateTime.MinValue),
                r.Description.Trim(), r.Amount, r.Kind == "Changed" ? r.NewAmount : null, r.NewDate is { } nd ? DateOnly.FromDateTime(nd) : null))).ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
        {
            return [];
        }
    }

    /// <summary>The ledger against the statement balance (as on the statement; owed for cards and loans) at the date.</summary>
    public async Task<BankRecCheck?> CheckAsync(int portfolioId, int accountId, DateOnly date, decimal? statementBalance)
    {
        var status = (await GetStatusAsync(portfolioId, date)).FirstOrDefault(s => s.AccountId == accountId);
        string name, kind;
        if (status is not null)
            (name, kind) = (status.Name, status.Kind);
        else if ((await recs.GetAccountsAsync(portfolioId)).FirstOrDefault(a => a.AccountId == accountId) is { } choice)
            (name, kind) = (choice.DisplayName, "other");
        else
            return null;

        var from = status?.LastStatementDate is { } last && last < date ? last.AddDays(1) : date.AddMonths(-3);
        await using var con = db.Create();
        var args = new { portfolioId, accountId, from = from.ToDateTime(TimeOnly.MinValue), day = date.ToDateTime(TimeOnly.MinValue) };
        var ledger = await con.ExecuteScalarAsync<decimal?>(BalanceSql, args) ?? 0;
        var rows = (await con.QueryAsync<HintRow>("""
            SELECT L.iJournalLineID AS LineId, J.dtmTransactionDate AS Date,
                   ISNULL(COALESCE(NULLIF(LTRIM(RTRIM(L.strDescription)), ''), J.strDescription), '') AS Description,
                   ISNULL(J.strSourceModule, '') AS Source, ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0) AS Amount,
                   CAST(CASE WHEN J.strSourceModule = 'BankImport' AND EXISTS (
                        SELECT 1 FROM tblJournalLines S WHERE S.iJournalID = J.iJournalID AND S.iJournalLineID <> L.iJournalLineID AND S.iMatchedJournalID IS NULL)
                        THEN 1 ELSE 0 END AS BIT) AS Uncoded
            FROM tblJournalLines L JOIN tblJournal J ON J.iJournalID = L.iJournalID
            WHERE J.iUserID = @portfolioId AND L.iAccountID = @accountId AND J.dtmTransactionDate BETWEEN @from AND @day
            ORDER BY J.dtmTransactionDate, L.iJournalLineID
            """, args)).ToList();
        BankRecHint Hint(HintRow r) => new(r.LineId, DateOnly.FromDateTime(r.Date), r.Description.Trim(), r.Source.Trim(), r.Amount);
        var statementLines = rows.Where(r => r.Source.Trim() == "BankImport").Select(Hint).ToList();
        // Rental entries and their bank matches post in pairs that cancel out, so journals that net to nil are left out
        var notFromStatement = rows.Where(r => r.Source.Trim() != "BankImport").Select(Hint).ToList();
        var cancelled = notFromStatement.GroupBy(h => (h.Date, Math.Abs(h.Amount))).Where(g => g.Sum(h => h.Amount) == 0).SelectMany(g => g).ToHashSet();
        return new BankRecCheck(accountId, name, kind, date, from, ledger, statementBalance,
            rows.Where(r => r.Uncoded).Select(Hint).ToList(),
            notFromStatement.Where(h => !cancelled.Contains(h)).ToList(),
            BankRecRules.Duplicates(statementLines),
            statementLines.Count > 0 ? BankRecRules.Gaps(statementLines.Select(l => l.Date), from, date) : []);
    }

    /// <summary>
    /// Reconciles the account to the date in one step: ticks every line to the date that no finished reconciliation has
    /// ticked, and finishes it. The database refuses it unless the statement balance (as on the statement; owed for cards
    /// and loans) agrees to the cent. Uses the reconciliation in progress, if there is one.
    /// </summary>
    public async Task<ProcResult> ReconcileAsync(int portfolioId, int accountId, DateOnly date, decimal statementBalance, string? by)
    {
        var check = await CheckAsync(portfolioId, accountId, date, statementBalance);
        if (check is null)
            return ProcResult.Failed("Choose a bank, card or loan account of this portfolio.");
        if (!check.CanReconcile)
            return ProcResult.Failed($"The ledger shows {check.ShownLedger:C} at {date:d MMM yyyy} but the statement shows {statementBalance:C}: a difference of {check.Difference:C}. Only a difference of nil can be reconciled.");
        var sheet = await recs.GetWorksheetAsync(portfolioId, accountId, null, date);
        if (sheet.Current is { } open && open.StatementDate != date)
            return ProcResult.Failed($"A reconciliation to {open.StatementDate:d MMM yyyy} is in progress for this account. Finish or delete it on the Bank reconciliation page first.");
        var input = new BankRecInput
        {
            ReconciliationId = sheet.Current?.ReconciliationId,
            AccountId = accountId,
            StatementDate = date.ToDateTime(TimeOnly.MinValue),
            OpeningBalance = sheet.OpeningBalance,
            StatementBalance = BankRecRules.ToLedger(check.Kind, statementBalance),
            Ticked = sheet.Lines.Where(l => l.Date <= date).Select(l => l.LineId).ToList(),
        };
        var saved = await recs.SaveAsync(portfolioId, input, complete: true);
        if (saved.Ok && saved.Id is { } id && !string.IsNullOrWhiteSpace(by))
            await SetUserAsync(portfolioId, id, by);
        return saved;
    }

    /// <summary>Records who finished it (does nothing before the 2026-12-26-03 migration).</summary>
    public async Task SetUserAsync(int portfolioId, int reconciliationId, string by)
    {
        await using var con = db.Create();
        try
        {
            await con.ExecuteScalarAsync<string>("uspSetBankReconciliationUser",
                new { iUserID = portfolioId, iReconciliationID = reconciliationId, strCompletedBy = by }, commandType: CommandType.StoredProcedure);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 2812)
        {
        }
    }

    private sealed record LastRow(int AccountId, DateTime? LastDate, int InProgress);
    private sealed record LastRecRow(int AccountId, decimal StatementBalance, string? CompletedBy);
    private sealed record ChangeRow(int AccountId, int ReconciliationId, string Kind, int LineId, DateTime? Date, string Description, decimal Amount,
        decimal? NewAmount, DateTime? NewDate);
    private sealed record HintRow(int LineId, DateTime Date, string Description, string Source, decimal Amount, bool Uncoded);
}
