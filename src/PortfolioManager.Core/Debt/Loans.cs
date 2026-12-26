using System.Data;
using System.Data.Common;
using Dapper;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Debt;

public static class LoanKinds
{
    public const string Margin = "Margin", Investment = "Investment";
    public static readonly string[] All = [Margin, Investment];
    public static string Text(string k) => k == Margin ? "Margin loan" : "Investment loan";
}

public static class LoanEntryKinds
{
    public const string Drawdown = "Drawdown", Repayment = "Repayment", Interest = "Interest", Fee = "Fee", Redraw = "Redraw";
    public static readonly string[] All = [Drawdown, Repayment, Interest, Fee, Redraw];

    /// <summary>
    /// Interest paid from elsewhere (e.g. the bank) that doesn't change what's owed. Only made from the ledger, never entered.
    /// </summary>
    public const string InterestPaid = "InterestPaid";

    /// <summary>+1 when the entry adds to what's owed (interest and fees charged to the loan), nil for interest paid from elsewhere.</summary>
    public static int Sign(string k) => k switch { Repayment => -1, InterestPaid => 0, _ => 1 };

    public static bool IsInterest(string k) => k is Interest or InterestPaid;

    public static string Text(string k) => k switch
    {
        Drawdown => "Drawdown",
        Repayment => "Repayment",
        Interest => "Interest charged",
        Redraw => "Private redraw (not deductible)",
        InterestPaid => "Interest paid",
        _ => "Fee charged",
    };
}

/// <summary>
/// A margin or investment loan (tblLoans). DeductiblePercent is the part used for income-producing investments.
/// AccountId is the liability account its entries post to and its balance is read from; InterestAccountId, when set,
/// is the expense account its interest is read from (loans may share one). Closed is the date it was paid out or
/// refinanced (null while open); RefinancedToId is the loan that replaced it.
/// </summary>
public sealed record Loan(int Id, string Name, string? Lender, string Kind, decimal RatePercent, decimal DeductiblePercent, decimal? Limit,
    DateOnly Opened, string? Comment, int? AccountId = null, int? InterestAccountId = null, DateOnly? Closed = null, int? RefinancedToId = null)
{
    public bool IsClosed => Closed is not null;
    public string Status => IsClosed ? "Closed" : "Open";

    /// <summary>Closed before the financial year (or day) starting at from, so it is hidden for that year by default.</summary>
    public bool ClosedBefore(DateOnly from) => Closed is { } c && c < from;
}

/// <summary>When to suggest closing a loan, and when a closed loan needs a look. Nothing is ever closed automatically.</summary>
public static class LoanStatusCheck
{
    public const int QuietDays = 60;

    public static decimal Balance(Loan loan, IEnumerable<LoanEntry> entries, DateOnly date) =>
        entries.Where(e => e.LoanId == loan.Id && e.Date <= date).Sum(e => e.Signed);

    public static DateOnly? LastActivity(Loan loan, IEnumerable<LoanEntry> entries) =>
        entries.Where(e => e.LoanId == loan.Id).Select(e => (DateOnly?)e.Date).Max();

    /// <summary>An open loan with nothing owed and no activity for 60 days: offer to close it.</summary>
    public static bool SuggestClose(Loan loan, IReadOnlyList<LoanEntry> entries, DateOnly today) =>
        !loan.IsClosed && LastActivity(loan, entries) is { } last && last <= today.AddDays(-QuietDays) && Balance(loan, entries, today) == 0;

    /// <summary>A closed loan that has an entry after it closed or still shows a balance. Null when all is well.</summary>
    public static string? ClosedWarning(Loan loan, IReadOnlyList<LoanEntry> entries, DateOnly today)
    {
        if (loan.Closed is not { } closed)
            return null;
        var later = entries.Where(e => e.LoanId == loan.Id && e.Date > closed).OrderBy(e => e.Date).FirstOrDefault();
        if (later is not null)
            return $"is closed (from {closed:d MMM yyyy}) but has a transaction on {later.Date:d MMM yyyy}. Reopen it or check that entry.";
        var balance = Balance(loan, entries, today);
        return balance != 0 ? $"is closed but still shows {balance:C} owed. Reopen it or check its entries." : null;
    }
}

/// <summary>
/// An entry on a loan. FromLedger marks one read from the ledger (a journal or bank allocation), not entered on the Loans page.
/// OnSchedule marks interest that a rental entry already puts on the property's rental schedule (the loan's bank line was
/// matched to that rental entry), so the schedule doesn't add it a second time.
/// </summary>
public sealed record LoanEntry(int Id, int LoanId, DateOnly Date, string Kind, decimal Amount, string? Comment, bool FromLedger = false, bool OnSchedule = false)
{
    public decimal Signed => LoanEntryKinds.Sign(Kind) * Amount;
}

/// <summary>
/// A loan's figures for a year: interest and fees charged, the deductible part of them, and the balance owed at each end.
/// PrivateRedrawn is what has been redrawn for private use up to the year end.
/// </summary>
public sealed record LoanYear(Loan Loan, decimal OpeningBalance, decimal Drawdowns, decimal Repayments, decimal Interest, decimal Fees, decimal ClosingBalance,
    decimal PrivateRedrawn = 0)
{
    /// <summary>
    /// The deductible part of the balance: the deductible percentage of it, less what was redrawn for private use, so private
    /// redraws make that much of the interest private (a mixed-purpose loan).
    /// </summary>
    public decimal DeductibleShare => PrivateRedrawn <= 0 || ClosingBalance <= 0
        ? Loan.DeductiblePercent / 100m
        : Math.Max(0, ClosingBalance * Loan.DeductiblePercent / 100m - PrivateRedrawn) / ClosingBalance;

    public decimal Deductible => Math.Round((Interest + Fees) * DeductibleShare, 2, MidpointRounding.AwayFromZero);

    /// <summary>Interest a year at the loan's rate on the closing balance, for a check against what was charged.</summary>
    public decimal ExpectedYearInterest => Math.Round(ClosingBalance * Loan.RatePercent / 100m, 2, MidpointRounding.AwayFromZero);
}

public sealed record LoanReport(IReadOnlyList<LoanYear> Loans, decimal MarketValue)
{
    public decimal Owed => Loans.Sum(l => l.ClosingBalance);
    public decimal Interest => Loans.Sum(l => l.Interest + l.Fees);
    public decimal Deductible => Loans.Sum(l => l.Deductible);

    /// <summary>What's owed as a share of the shares' market value; null with nothing held.</summary>
    public decimal? LoanToValue => MarketValue > 0 ? Math.Round(Owed / MarketValue, 4) : null;
}

public static class LoanCalc
{
    public static LoanYear Year(Loan loan, IEnumerable<LoanEntry> entries, DateOnly from, DateOnly to)
    {
        var mine = entries.Where(e => e.LoanId == loan.Id).ToList();
        var opening = mine.Where(e => e.Date < from).Sum(e => e.Signed);
        var year = mine.Where(e => e.Date >= from && e.Date <= to).ToList();
        decimal Sum(string kind) => year.Where(e => e.Kind == kind).Sum(e => e.Amount);
        return new LoanYear(loan, opening, Sum(LoanEntryKinds.Drawdown) + Sum(LoanEntryKinds.Redraw), Sum(LoanEntryKinds.Repayment),
            Sum(LoanEntryKinds.Interest) + Sum(LoanEntryKinds.InterestPaid),
            Sum(LoanEntryKinds.Fee), opening + year.Sum(e => e.Signed), mine.Where(e => e.Kind == LoanEntryKinds.Redraw && e.Date <= to).Sum(e => e.Amount));
    }

    /// <summary>
    /// Interest owed at the date but not yet charged: the balance at the loan's rate for the days since interest was last
    /// charged (or since the loan was opened), actual days over 365.
    /// </summary>
    public static decimal AccruedInterest(Loan loan, IEnumerable<LoanEntry> entries, DateOnly date)
    {
        var mine = entries.Where(e => e.LoanId == loan.Id && e.Date <= date).ToList();
        var balance = mine.Sum(e => e.Signed);
        if (balance <= 0 || loan.RatePercent <= 0)
            return 0;
        var since = mine.Where(e => LoanEntryKinds.IsInterest(e.Kind)).Select(e => (DateOnly?)e.Date).Max() ?? loan.Opened;
        var days = date.DayNumber - since.DayNumber;
        return days <= 0 ? 0 : Math.Round(balance * loan.RatePercent / 100m * days / 365m, 2, MidpointRounding.AwayFromZero);
    }

    public static IReadOnlyList<string> Validate(Loan l)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(l.Name)) errors.Add("Enter a name for the loan.");
        if (!LoanKinds.All.Contains(l.Kind)) errors.Add("Choose the type of loan.");
        if (l.RatePercent is < 0 or > 100) errors.Add("Check the interest rate.");
        if (l.DeductiblePercent is < 0 or > 100) errors.Add("The deductible part is a percentage from 0 to 100.");
        if (l.Limit is < 0) errors.Add("The limit can't be negative.");
        return errors;
    }
}

/// <summary>
/// One ledger journal's effect on a loan: what it added to the loan's liability account (credits less debits) and what
/// it charged to the loan's interest account (debits less credits). OnSchedule: the interest came from a rental entry the
/// loan's bank line was matched to, so it is already on the rental schedule.
/// </summary>
public sealed record LedgerLoanMove(int LoanId, int JournalId, DateOnly Date, string? Description, decimal LoanCredit, decimal Interest, bool OnSchedule = false);

/// <summary>
/// Interest found by following a bank line in a loan's account to what it was coded to: a rental entry's interest
/// (OnSchedule) or the interest expense lines of the allocation journal. BankJournalId is the bank line's journal,
/// AllocationJournalId the journal it was coded with.
/// </summary>
public sealed record CodedLoanInterest(int LoanId, int BankJournalId, int AllocationJournalId, decimal Interest, bool OnSchedule);

/// <summary>A liability or expense account a loan can be read from, with its balance (liabilities: what's owed).</summary>
public sealed record LoanLedgerAccount(int Id, int Number, string Name, string Type, decimal Balance)
{
    public string Display => $"{Number} {Name}";
}

public static class LedgerLoanEntries
{
    /// <summary>
    /// Turns ledger journals into loan entries. Interest charged to the loan in the same journal is interest; the rest of
    /// what the loan went up by is a drawdown, and what it went down by a repayment. Interest paid from elsewhere (the
    /// bank or an offset account) is interest that leaves the balance alone.
    /// </summary>
    public static IReadOnlyList<LoanEntry> From(IEnumerable<LedgerLoanMove> moves)
    {
        var list = new List<LoanEntry>();
        foreach (var m in moves)
        {
            var onLoan = m.LoanCredit > 0 && m.Interest > 0 ? Math.Min(m.LoanCredit, m.Interest) : 0;
            void Add(string kind, decimal amount)
            {
                if (amount != 0)
                    list.Add(new LoanEntry(-m.JournalId, m.LoanId, m.Date, kind, amount, m.Description, FromLedger: true, OnSchedule: m.OnSchedule && LoanEntryKinds.IsInterest(kind)));
            }
            Add(LoanEntryKinds.Interest, onLoan);
            Add(m.LoanCredit > 0 ? LoanEntryKinds.Drawdown : LoanEntryKinds.Repayment, Math.Abs(m.LoanCredit) - onLoan);
            Add(LoanEntryKinds.InterestPaid, m.Interest - onLoan);
        }
        return list;
    }

    /// <summary>
    /// Combines the journals in the loans' accounts with the interest found by following the loans' bank lines, so each charge
    /// is counted once: the coded interest joins the bank line's own journal (so "INTEREST CHARGED" reads as interest, not a
    /// drawdown), and the allocation journal's lines on the interest account aren't counted again. A loan whose interest
    /// account is shared with another loan only counts that account's lines in journals that also touch its own account,
    /// so loans can share one interest account (the bank line tells them apart).
    /// </summary>
    public static IReadOnlyList<LedgerLoanMove> Combine(IReadOnlyList<LedgerLoanMove> moves, IEnumerable<CodedLoanInterest> coded, ISet<int> sharedInterestLoans)
    {
        var codedList = coded.ToList();
        var bankDates = moves.GroupBy(m => m.JournalId).ToDictionary(g => g.Key, g => g.First());
        var allocations = codedList.Select(c => (c.LoanId, c.AllocationJournalId)).ToHashSet();
        var list = new List<LedgerLoanMove>();
        foreach (var m in moves)
        {
            var interest = m.Interest;
            if (allocations.Contains((m.LoanId, m.JournalId)) || (sharedInterestLoans.Contains(m.LoanId) && m.LoanCredit == 0))
                interest = 0;
            if (m.LoanCredit != 0 || interest != 0)
                list.Add(m with { Interest = interest });
        }
        foreach (var c in codedList)
        {
            var i = list.FindIndex(m => m.LoanId == c.LoanId && m.JournalId == c.BankJournalId);
            if (i >= 0)
                list[i] = list[i] with { Interest = list[i].Interest + c.Interest, OnSchedule = list[i].OnSchedule || c.OnSchedule };
            else if (bankDates.TryGetValue(c.BankJournalId, out var d))
                list.Add(new LedgerLoanMove(c.LoanId, c.BankJournalId, d.Date, d.Description, 0, c.Interest, c.OnSchedule));
        }
        return list;
    }
}

/// <summary>tblLoans and tblLoanEntries, written through the procs in 2026-10-21-12-debt-fixed-income.sql.</summary>
public sealed class LoanService(IDbConnectionFactory db)
{
    private sealed record LoanRow(int Id, string Name, string? Lender, string Kind, double RatePercent, double DeductiblePercent, double? Limit, DateTime Opened, string? Comment);
    private sealed record EntryRow(int Id, int LoanId, DateTime Date, string Kind, double Amount, string? Comment);

    /// <summary>Empty until the migration has been run.</summary>
    public async Task<(IReadOnlyList<Loan> Loans, IReadOnlyList<LoanEntry> Entries)> GetAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            using var grid = await con.QueryMultipleAsync("""
                SELECT iLoanID AS Id, strName AS Name, strLender AS Lender, strKind AS Kind, dblRatePercent AS RatePercent,
                       dblDeductiblePercent AS DeductiblePercent, dblLimit AS Limit, CAST(dtmOpened AS datetime) AS Opened, strComment AS Comment
                FROM tblLoans WHERE iUserID = @portfolioId ORDER BY strName;
                SELECT E.iLoanEntryID AS Id, E.iLoanID AS LoanId, CAST(E.dtmDate AS datetime) AS Date, E.strKind AS Kind, E.dblAmount AS Amount, E.strComment AS Comment
                FROM tblLoanEntries E JOIN tblLoans L ON L.iLoanID = E.iLoanID WHERE L.iUserID = @portfolioId ORDER BY E.dtmDate, E.iLoanEntryID;
                """, new { portfolioId });
            var loans = (await grid.ReadAsync<LoanRow>()).Select(r => new Loan(r.Id, r.Name, r.Lender, r.Kind, M(r.RatePercent), M(r.DeductiblePercent),
                r.Limit is { } lim ? M(lim) : null, DateOnly.FromDateTime(r.Opened), r.Comment)).ToList();
            var entries = (await grid.ReadAsync<EntryRow>()).Select(r => new LoanEntry(r.Id, r.LoanId, DateOnly.FromDateTime(r.Date), r.Kind, M(r.Amount), r.Comment)).ToList();
            if (loans.Count == 0)
                return (loans, entries);
            var (linked, moves) = await LedgerAsync(con, portfolioId);
            loans = loans.Select(l => linked.TryGetValue(l.Id, out var a) ? l with { AccountId = a.AccountId, InterestAccountId = a.InterestAccountId } : l).ToList();
            entries.AddRange(LedgerLoanEntries.From(moves));
            var status = await StatusAsync(con, portfolioId);
            loans = loans.Select(l => status.TryGetValue(l.Id, out var st) ? l with { Closed = st.Closed, RefinancedToId = st.RefinancedTo } : l).ToList();
            return (loans, entries.OrderBy(e => e.Date).ThenBy(e => e.FromLedger).ThenBy(e => e.Id).ToList());
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            return ([], []);
        }
    }

    private sealed record StatusRow(int LoanId, DateTime? ClosedAt, int? RefinancedTo)
    {
        public DateOnly? Closed => ClosedAt is { } d ? DateOnly.FromDateTime(d) : null;
    }

    /// <summary>Closed loans. Nothing until 2026-12-26-02-loan-interest-and-status.sql has been run.</summary>
    private static async Task<Dictionary<int, StatusRow>> StatusAsync(DbConnection con, int portfolioId)
    {
        try
        {
            return (await con.QueryAsync<StatusRow>("""
                SELECT iLoanID AS LoanId, CAST(dtmClosed AS datetime) AS ClosedAt, iRefinancedToLoanID AS RefinancedTo
                FROM tblLoans WHERE iUserID = @portfolioId AND dtmClosed IS NOT NULL
                """, new { portfolioId })).ToDictionary(r => r.LoanId);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 207)
        {
            return [];
        }
    }

    /// <summary>Closes (closed date) or reopens (null) a loan, with the loan that replaced it. Changes no figures.</summary>
    public async Task<ProcResult> SetStatusAsync(int portfolioId, int loanId, DateOnly? closed, int? refinancedToId)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspSetLoanStatus", new
        {
            iUserID = portfolioId,
            iLoanID = loanId,
            dtmClosed = closed?.ToDateTime(TimeOnly.MinValue),
            iRefinancedToLoanID = closed is null ? null : refinancedToId,
        }, commandType: CommandType.StoredProcedure), "Success");
    }

    private sealed record LinkRow(int LoanId, int? AccountId, int? InterestAccountId);
    private sealed record MoveRow(int LoanId, int JournalId, DateTime Date, string? Description, decimal LoanCredit, decimal Interest);
    private sealed record CodedRow(int LoanId, int BankJournalId, int AllocationJournalId, decimal Interest, bool OnSchedule);

    /// <summary>
    /// Each loan's accounts, and the ledger journals in them other than the loan's own entries (already in tblLoanEntries)
    /// and year-end interest accruals. Nothing until 2026-11-07-loan-ledger-accounts.sql has been run.
    /// </summary>
    private static async Task<(Dictionary<int, LinkRow> Links, IReadOnlyList<LedgerLoanMove> Moves)> LedgerAsync(DbConnection con, int portfolioId)
    {
        try
        {
            using var grid = await con.QueryMultipleAsync("""
                SELECT iLoanID AS LoanId, iAccountID AS AccountId, iInterestAccountID AS InterestAccountId FROM tblLoans WHERE iUserID = @portfolioId;
                SELECT L.iLoanID AS LoanId, J.iJournalID AS JournalId, CAST(J.dtmTransactionDate AS datetime) AS Date, J.strDescription AS Description,
                       CAST(SUM(CASE WHEN JL.iAccountID = L.iAccountID THEN ISNULL(JL.dblCredit, 0) - ISNULL(JL.dblDebit, 0) ELSE 0 END) AS DECIMAL(19,2)) AS LoanCredit,
                       CAST(SUM(CASE WHEN JL.iAccountID = L.iInterestAccountID THEN ISNULL(JL.dblDebit, 0) - ISNULL(JL.dblCredit, 0) ELSE 0 END) AS DECIMAL(19,2)) AS Interest
                FROM tblLoans L
                JOIN tblJournalLines JL ON JL.iAccountID = L.iAccountID OR JL.iAccountID = L.iInterestAccountID
                JOIN tblJournal J ON J.iJournalID = JL.iJournalID AND J.iUserID = L.iUserID
                WHERE L.iUserID = @portfolioId AND ISNULL(J.strSourceModule, '') NOT IN ('LoanEntry', 'InterestAccrual')
                GROUP BY L.iLoanID, J.iJournalID, J.dtmTransactionDate, J.strDescription;
                -- Bank lines in a loan's account and what they were coded to: a rental entry (its interest is on the schedule
                -- already) or interest expense lines (the loan's interest account, or any expense account named for interest)
                SELECT L.iLoanID AS LoanId, B.iJournalID AS BankJournalId, M.iJournalID AS AllocationJournalId,
                       CAST(ISNULL(P.Interest, X.Interest) AS DECIMAL(19,2)) AS Interest,
                       CAST(CASE WHEN P.Interest IS NULL THEN 0 ELSE 1 END AS BIT) AS OnSchedule
                FROM tblLoans L
                JOIN tblJournalLines LL ON LL.iAccountID = L.iAccountID
                JOIN tblJournal B ON B.iJournalID = LL.iJournalID AND B.iUserID = L.iUserID AND B.strSourceModule = 'BankImport'
                JOIN tblJournalLines S ON S.iJournalID = B.iJournalID AND S.iJournalLineID <> LL.iJournalLineID AND S.iMatchedJournalID IS NOT NULL
                JOIN tblJournal M ON M.iJournalID = S.iMatchedJournalID AND M.iUserID = L.iUserID
                OUTER APPLY (SELECT SUM(CAST(ISNULL(PO.dblInterestOnLoansExpenseAmount, 0) AS DECIMAL(19,4))) AS Interest FROM tblPayouts PO
                             WHERE PO.iUserID = L.iUserID AND M.strDescription LIKE 'Matched to payout ' + CAST(PO.iPayoutID AS VARCHAR(12)) + ':%') P
                OUTER APPLY (SELECT SUM(ISNULL(ML.dblDebit, 0) - ISNULL(ML.dblCredit, 0)) AS Interest
                             FROM tblJournalLines ML JOIN tblChartOfAccounts A ON A.iAccountID = ML.iAccountID
                             WHERE ML.iJournalID = M.iJournalID AND A.strAccountType = 'Expense'
                               AND (ML.iAccountID = L.iInterestAccountID OR A.strAccountName LIKE '%interest%')) X
                WHERE L.iUserID = @portfolioId AND ISNULL(P.Interest, X.Interest) <> 0;
                """, new { portfolioId });
            var links = (await grid.ReadAsync<LinkRow>()).ToDictionary(l => l.LoanId);
            var moves = (await grid.ReadAsync<MoveRow>())
                .Select(m => new LedgerLoanMove(m.LoanId, m.JournalId, DateOnly.FromDateTime(m.Date), m.Description?.Trim(), m.LoanCredit, m.Interest)).ToList();
            var coded = (await grid.ReadAsync<CodedRow>()).Select(c => new CodedLoanInterest(c.LoanId, c.BankJournalId, c.AllocationJournalId, c.Interest, c.OnSchedule));
            var shared = links.Values.Where(l => l.InterestAccountId is { } a && links.Values.Count(o => o.InterestAccountId == a) > 1).Select(l => l.LoanId).ToHashSet();
            return (links, LedgerLoanEntries.Combine(moves, coded, shared));
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
        {
            return ([], []);
        }
    }

    /// <summary>
    /// The portfolio's own postable liability accounts and the postable expense accounts it can use, with balances, for
    /// picking a loan's accounts.
    /// </summary>
    public async Task<IReadOnlyList<LoanLedgerAccount>> GetLedgerAccountsAsync(int portfolioId)
    {
        await using var con = db.Create();
        return (await con.QueryAsync<LoanLedgerAccount>("""
            SELECT A.iAccountID AS Id, A.iAccountNumber AS Number, A.strAccountName AS Name, A.strAccountType AS Type,
                   CAST((CASE WHEN A.strAccountType = 'Liability' THEN -1 ELSE 1 END)
                        * ISNULL((SELECT SUM(ISNULL(JL.dblDebit, 0) - ISNULL(JL.dblCredit, 0))
                                  FROM tblJournalLines JL JOIN tblJournal J ON J.iJournalID = JL.iJournalID
                                  WHERE JL.iAccountID = A.iAccountID AND J.iUserID = @portfolioId), 0) AS DECIMAL(19,2)) AS Balance
            FROM tblChartOfAccounts A
            WHERE ISNULL(A.bIsPostable, 1) = 1
              AND ((A.strAccountType = 'Liability' AND A.iUserID = @portfolioId) OR (A.strAccountType = 'Expense' AND A.iUserID IN (@portfolioId, 0)))
            ORDER BY A.iAccountNumber, A.strAccountName
            """, new { portfolioId })).ToList();
    }

    /// <summary>
    /// Saves the loan. With withAccounts it also sets the account its balance is read from and its interest account
    /// (uspSetLoanAccounts), in the same transaction, so a refused account leaves the loan as it was. A new liability
    /// account re-posts the loan's own entries to it.
    /// </summary>
    public async Task<ProcResult> SaveAsync(int portfolioId, Loan l, bool withAccounts = false)
    {
        await using var con = db.Create();
        await con.OpenAsync();
        await using var tx = await con.BeginTransactionAsync();
        var row = await con.QuerySingleAsync<(string Result, int? Id)>("uspSaveLoan", new
        {
            iUserID = portfolioId, iLoanID = l.Id, strName = l.Name.Trim(), strLender = Clean(l.Lender), strKind = l.Kind,
            dblRatePercent = (double)l.RatePercent, dblDeductiblePercent = (double)l.DeductiblePercent, dblLimit = (double?)l.Limit,
            dtmOpened = l.Opened.ToDateTime(TimeOnly.MinValue), strComment = Clean(l.Comment),
        }, tx, commandType: CommandType.StoredProcedure);
        var result = ProcResult.From(row.Result, "Success", row.Id);
        if (!result.Ok || row.Id is not { } loanId)
            return result;
        if (withAccounts)
        {
            var oldAccountId = await con.ExecuteScalarAsync<int?>(
                "SELECT iAccountID FROM tblLoans WITH (UPDLOCK, HOLDLOCK) WHERE iLoanID = @loanId AND iUserID = @portfolioId", new { loanId, portfolioId }, tx);
            var linked = ProcResult.From(await con.ExecuteScalarAsync<string>("uspSetLoanAccounts",
                new { iUserID = portfolioId, iLoanID = loanId, iAccountID = l.AccountId, iInterestAccountID = l.InterestAccountId }, tx,
                commandType: CommandType.StoredProcedure), "Success");
            if (!linked.Ok)
                return linked;
            // Only a new liability account moves the entries' journals (an interest account change leaves locked periods alone)
            if (oldAccountId != l.AccountId)
                foreach (var id in await con.QueryAsync<int>("SELECT iLoanEntryID FROM tblLoanEntries WHERE iLoanID = @loanId", new { loanId }, tx))
                    await con.ExecuteAsync(PostJournal, new { iUserID = portfolioId, iLoanEntryID = id }, tx);
        }
        await tx.CommitAsync();
        return result;
    }

    // (Re)posts or removes a loan entry's ledger journal, once 2026-10-26-07-loans-in-ledger.sql has been run
    private const string PostJournal = """
        IF OBJECT_ID('dbo.uspPostLoanEntryJournal', 'P') IS NOT NULL
            EXEC dbo.uspPostLoanEntryJournal @iUserID, @iLoanEntryID;
        """;

    /// <summary>Deletes the loan, its entries and their journals, in one transaction.</summary>
    public async Task<ProcResult> DeleteAsync(int portfolioId, int loanId)
    {
        await using var con = db.Create();
        await con.OpenAsync();
        await using var tx = await con.BeginTransactionAsync();
        var entryIds = (await con.QueryAsync<int>(
            "SELECT E.iLoanEntryID FROM tblLoanEntries E JOIN tblLoans L ON L.iLoanID = E.iLoanID WHERE L.iLoanID = @loanId AND L.iUserID = @portfolioId",
            new { loanId, portfolioId }, tx)).ToList();
        var result = ProcResult.From(await con.ExecuteScalarAsync<string>("uspDeleteLoan", new { iUserID = portfolioId, iLoanID = loanId }, tx,
            commandType: CommandType.StoredProcedure), "Success");
        if (!result.Ok)
            return result;
        foreach (var id in entryIds)
            await con.ExecuteAsync(PostJournal, new { iUserID = portfolioId, iLoanEntryID = id }, tx);
        await tx.CommitAsync();
        return result;
    }

    /// <summary>Adds the entry and posts its journal (Hybrid and double-entry portfolios), in one transaction.</summary>
    public async Task<ProcResult> AddEntryAsync(int portfolioId, LoanEntry e)
    {
        await using var con = db.Create();
        await con.OpenAsync();
        await using var tx = await con.BeginTransactionAsync();
        var row = await con.QuerySingleAsync<(string Result, int? Id)>("uspAddLoanEntry", new
        {
            iUserID = portfolioId, iLoanID = e.LoanId, dtmDate = e.Date.ToDateTime(TimeOnly.MinValue), strKind = e.Kind,
            dblAmount = (double)e.Amount, strComment = Clean(e.Comment),
        }, tx, commandType: CommandType.StoredProcedure);
        var result = ProcResult.From(row.Result, "Success", row.Id);
        if (!result.Ok || row.Id is not { } id)
            return result;
        await con.ExecuteAsync(PostJournal, new { iUserID = portfolioId, iLoanEntryID = id }, tx);
        await tx.CommitAsync();
        return result;
    }

    /// <summary>Deletes the entry and its journal, in one transaction.</summary>
    public async Task<ProcResult> DeleteEntryAsync(int portfolioId, int entryId)
    {
        await using var con = db.Create();
        await con.OpenAsync();
        await using var tx = await con.BeginTransactionAsync();
        var result = ProcResult.From(await con.ExecuteScalarAsync<string>("uspDeleteLoanEntry", new { iUserID = portfolioId, iLoanEntryID = entryId }, tx,
            commandType: CommandType.StoredProcedure), "Success");
        if (!result.Ok)
            return result;
        await con.ExecuteAsync(PostJournal, new { iUserID = portfolioId, iLoanEntryID = entryId }, tx);
        await tx.CommitAsync();
        return result;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static decimal M(double d) => Math.Round((decimal)d, 2, MidpointRounding.AwayFromZero);
}
