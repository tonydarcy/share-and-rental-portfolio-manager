using Dapper;
using PortfolioManager.Core.BankFeeds;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Tax;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Core.Accounting;

/// <summary>
/// One thing in the books worth a review. Link is the page to fix it on; Amount is what it's about, when it has one.
/// Key names the issue for dismissing it; a dismissed issue comes back when its amount (or, without a key, its wording) changes.
/// </summary>
public sealed record HealthIssue(string Area, string Message, string Link, bool Serious = false, decimal? Amount = null, string? Key = null)
{
    public string DismissKey => Key ?? $"{Area}|{Message}";
}

/// <summary>An issue someone set aside, with why. It stays hidden while its key and amount are the same.</summary>
public sealed record HealthDismissal(string Key, decimal? Amount, string Reason, string? By, DateTime When);

/// <summary>The issues still to look at, and the ones dismissed (with the dismissal).</summary>
public sealed record HealthReport(IReadOnlyList<HealthIssue> Issues, IReadOnlyList<(HealthIssue Issue, HealthDismissal Dismissal)> Dismissed);

/// <summary>
/// Looks for gaps that make the books look complete when they aren't: rental schedules that disagree with linked loans,
/// weeks rented not entered, loans with nothing recorded, old uncoded bank lines, bank feeds that didn't sync, and
/// registers that disagree with their ledger accounts (<see cref="LedgerCrossCheckService"/>).
/// Read only.
/// </summary>
public sealed class BooksHealthCheckService(RentalService rentals, Debt.LoanService loans, BankImportService imports, BankFeedService feeds,
    LedgerCrossCheckService ledger, BankRecCheckService reconciliations, LockedPeriodService locks, IDbConnectionFactory db)
{
    /// <summary>Uncoded bank lines older than this many days are reported.</summary>
    public const int OldLineDays = 30;

    public async Task<IReadOnlyList<HealthIssue>> CheckAsync(int portfolioId, DateOnly today)
    {
        var issues = new List<HealthIssue>();
        var current = FinancialYear.EndYearFor(today);
        var lastYear = await rentals.GetYearAsync(portfolioId, current - 1);
        var thisYear = await rentals.GetYearAsync(portfolioId, current);
        issues.AddRange(RentalIssues(lastYear, FinancialYear.Label(current - 1)));
        issues.AddRange(RentalIssues(thisYear, FinancialYear.Label(current)));
        issues.AddRange(DeductionGapIssues(lastYear, thisYear));

        var (allLoans, entries) = await loans.GetAsync(portfolioId);
        var links = await rentals.GetLoanLinksAsync(portfolioId);
        issues.AddRange(LoanIssues(allLoans, entries, links, today));

        var uncoded = await imports.GetUnallocatedAsync(portfolioId);
        issues.AddRange(BankLineIssues(uncoded, today));

        var feed = await feeds.GetConnectionAsync(portfolioId);
        if (feed is not null)
            issues.AddRange(FeedIssues(feed));

        var balances = await SpecialBalancesAsync(portfolioId);
        issues.AddRange(ClearingIssues(balances, uncoded));
        if (allLoans.Any(l => l.IsClosed))
            issues.AddRange(BorrowingCostIssues(balances));

        var statuses = await reconciliations.GetStatusAsync(portfolioId, today);
        var fed = feed is null ? new HashSet<int>()
            : (await feeds.GetAccountsAsync(portfolioId)).Where(a => a.AccountId is not null).Select(a => a.AccountId!.Value).ToHashSet();
        issues.AddRange(ReconciliationIssues(statuses, fed, today));

        issues.AddRange(LockIssues((await locks.GetAsync(portfolioId)).LockedTo, today));
        issues.AddRange(await ledger.CheckAsync(portfolioId, today));
        return issues;
    }

    public static IEnumerable<HealthIssue> RentalIssues(RentalSchedule schedule, string yearLabel)
    {
        foreach (var p in schedule.Properties)
            if (p.InterestWarning is { } warn)
                yield return new HealthIssue("Rental", $"{p.Property.Address}, {yearLabel}: {warn}", "/Rentals/Schedule", Serious: true,
                    Key: $"rental-interest|{p.Property.Id}|{schedule.Year}");
        // One line a year for weeks rented, however many properties
        var missing = schedule.Properties.Where(p => p.WeeksMissing).Select(p => p.Property.Address).ToList();
        if (missing.Count > 0)
            yield return new HealthIssue("Rental", $"{yearLabel}: rent came in but weeks rented isn't entered for {string.Join(", ", missing)}.",
                "/Rentals/Schedule", Key: $"weeks|{schedule.Year}|{string.Join(",", missing)}");
    }

    /// <summary>The deductions that carry on from year to year (decline in value, capital works, borrowing expenses) for a property.</summary>
    public static decimal CarriedDeductions(RentalPropertyYear p) =>
        p.CapitalAllowances + p.CapitalWorks + p.Amount(RentalCategories.DeclineInValue) + p.Amount(RentalCategories.CapitalWorksEntered) + p.Amount("Borrowing");

    /// <summary>Depreciation, capital works or borrowing expenses claimed last year but nothing yet this year.</summary>
    public static IEnumerable<HealthIssue> DeductionGapIssues(RentalSchedule lastYear, RentalSchedule thisYear)
    {
        foreach (var before in lastYear.Properties)
        {
            var claimed = CarriedDeductions(before);
            var now = thisYear.Properties.FirstOrDefault(p => p.Property.Id == before.Property.Id);
            if (claimed > 0 && (now is null || CarriedDeductions(now) == 0))
                yield return new HealthIssue("Rental", $"{before.Property.Address}: {claimed:C} of depreciation, capital works or borrowing expenses was claimed in "
                    + $"{FinancialYear.Label(lastYear.Year)} but none is recorded for {FinancialYear.Label(thisYear.Year)}. Worth checking whether they continue.",
                    $"/Rentals/Property?id={before.Property.Id}", Serious: true, Amount: claimed, Key: $"carried|{before.Property.Id}|{thisYear.Year}");
        }
    }

    /// <summary>A balance sheet account's balance (debits less credits) for the special-account checks.</summary>
    public sealed record SpecialBalance(int AccountId, int Number, string Name, string Type, decimal Balance)
    {
        public string Display => $"{Number} {Name}";
    }

    public const decimal ClearingSeriousOver = 1000m;

    /// <summary>
    /// Clearing and suspense accounts that aren't at nil. When a suspense balance is exactly the uncoded bank lines, it's
    /// explained (and minor): coding them clears it.
    /// </summary>
    public static IEnumerable<HealthIssue> ClearingIssues(IReadOnlyList<SpecialBalance> balances, IReadOnlyList<UnallocatedLine> uncoded)
    {
        var uncodedTotal = uncoded.Sum(l => l.Amount);
        foreach (var a in balances.Where(a => IsClearing(a.Name) && a.Balance != 0))
        {
            var side = a.Balance > 0 ? "debit" : "credit";
            var amount = Math.Abs(a.Balance);
            if (uncoded.Count > 0 && Math.Abs(uncodedTotal) == amount)
                yield return new HealthIssue("Ledger", $"{a.Display} has a {side} balance of {amount:C}, the same as the {uncoded.Count} uncoded bank line"
                    + $"{(uncoded.Count == 1 ? "" : "s")}. Coding them should clear it.", "/Accounting/Unallocated", Amount: amount, Key: $"clearing|{a.AccountId}");
            else
                yield return new HealthIssue("Ledger", $"{a.Display} has a {side} balance of {amount:C}. A clearing or suspense account normally comes back to nil; "
                    + "worth reviewing what's left in it.", "/Accounting/Journals", Serious: amount > ClearingSeriousOver, Amount: amount,
                    Key: $"clearing|{a.AccountId}");
        }
    }

    public static bool IsClearing(string name) =>
        name.Contains("clearing", StringComparison.OrdinalIgnoreCase) || name.Contains("suspense", StringComparison.OrdinalIgnoreCase);

    /// <summary>Unamortised borrowing costs still on the balance sheet when a loan has been closed.</summary>
    public static IEnumerable<HealthIssue> BorrowingCostIssues(IReadOnlyList<SpecialBalance> balances)
    {
        var left = balances.Where(a => a.Type == "Asset" && a.Name.Contains("borrowing", StringComparison.OrdinalIgnoreCase) && a.Balance > 0).ToList();
        if (left.Count > 0)
            yield return new HealthIssue("Loans", $"{left.Sum(a => a.Balance):C} of borrowing costs is still unamortised ({string.Join(", ", left.Select(a => a.Display))}) "
                + "and a loan has been closed. Worth reviewing which loan the costs belong to and how the rest is treated.", "/Debt/Loans?showClosed=true",
                Amount: left.Sum(a => a.Balance), Key: "borrowing-unamortised");
    }

    /// <summary>Broken or overdue reconciliations, and bank accounts with money in them but no feed and no recent reconciliation.</summary>
    public static IEnumerable<HealthIssue> ReconciliationIssues(IReadOnlyList<BankRecStatus> statuses, IReadOnlySet<int> fedAccounts, DateOnly today)
    {
        foreach (var s in statuses)
        {
            var link = $"/Accounting/Reconcile?accountId={s.AccountId}";
            if (s.Broken)
                yield return new HealthIssue("Bank", $"{s.Name}: the reconciliation to {s.LastStatementDate:d MMM yyyy} is broken. {s.Changes[0].Text}"
                    + (s.Changes.Count > 1 ? $" ({s.Changes.Count - 1} more change{(s.Changes.Count == 2 ? "" : "s")})" : ""), link, Serious: true,
                    Amount: s.Changes.Sum(c => c.Amount), Key: $"rec-broken|{s.AccountId}|{s.Changes.Count}");
            else if (s.Overdue(today))
                yield return new HealthIssue("Bank", $"{s.Name} was last reconciled to {s.LastStatementDate:d MMM yyyy}. Worth reconciling it to a recent statement.",
                    link, Key: $"rec-overdue|{s.AccountId}|{s.LastStatementDate:yyyyMMdd}");
            else if (s.Kind == AccountBalanceService.Cash && s.LedgerBalance != 0 && s.LastStatementDate is null && !fedAccounts.Contains(s.AccountId))
                yield return new HealthIssue("Bank", $"{s.Name} shows {s.ShownBalance:C} but has no bank feed and has never been reconciled. Worth checking it against a statement.",
                    link, Amount: s.LedgerBalance, Key: $"no-feed|{s.AccountId}");
        }
    }

    /// <summary>Months after a financial year ends before the books are expected to be locked.</summary>
    public const int LockAfterMonths = 4;

    /// <summary>A financial year that finished more than four months ago and isn't locked.</summary>
    public static IEnumerable<HealthIssue> LockIssues(DateOnly? lockedTo, DateOnly today)
    {
        var lastEnded = FinancialYear.EndDate(FinancialYear.EndYearFor(today) - 1);
        if (today > lastEnded.AddMonths(LockAfterMonths) && (lockedTo is null || lockedTo < lastEnded))
            yield return new HealthIssue("Ledger", $"{FinancialYear.Label(FinancialYear.EndYearFor(today) - 1)} has finished but the books aren't locked to "
                + $"{lastEnded:d MMM yyyy}{(lockedTo is { } l ? $" (locked to {l:d MMM yyyy})" : "")}. Once it's final, a lock date stops accidental changes.",
                "/Accounting/Lock", Key: $"lock|{lastEnded:yyyy}");
    }

    /// <summary>The check with dismissed items set aside: an item stays dismissed while its key and amount are unchanged.</summary>
    public async Task<HealthReport> ReportAsync(int portfolioId, DateOnly today)
    {
        var issues = await CheckAsync(portfolioId, today);
        var dismissals = await DismissalsAsync(portfolioId);
        return Split(issues, dismissals);
    }

    public static HealthReport Split(IReadOnlyList<HealthIssue> issues, IReadOnlyList<HealthDismissal> dismissals)
    {
        var byKey = dismissals.GroupBy(d => d.Key).ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.When).First());
        var open = new List<HealthIssue>();
        var dismissed = new List<(HealthIssue, HealthDismissal)>();
        foreach (var i in issues.OrderByDescending(i => i.Serious))
        {
            if (byKey.TryGetValue(i.DismissKey, out var d) && d.Amount == (i.Amount is { } a ? Math.Round(a, 2) : null))
                dismissed.Add((i, d));
            else
                open.Add(i);
        }
        return new HealthReport(open, dismissed);
    }

    public async Task<IReadOnlyList<HealthDismissal>> DismissalsAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            return (await con.QueryAsync<DismissalRow>(
                "SELECT strKey AS [Key], dblAmount AS Amount, strReason AS Reason, strBy AS [By], dtmDismissed AS [When] FROM tblHealthCheckDismissals WHERE iUserID = @portfolioId",
                new { portfolioId })).Select(r => new HealthDismissal(r.Key, r.Amount, r.Reason, r.By, r.When)).ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            return [];
        }
    }

    private sealed record DismissalRow(string Key, decimal? Amount, string Reason, string? By, DateTime When);

    /// <summary>Dismisses an item that is on the check now (found by its key), with a reason.</summary>
    public async Task<ProcResult> DismissAsync(int portfolioId, string key, string reason, string? by, DateOnly today)
    {
        var issue = (await CheckAsync(portfolioId, today)).FirstOrDefault(i => i.DismissKey == key);
        if (issue is null)
            return ProcResult.Failed("That item isn't on the health check any more.");
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspDismissHealthIssue", new
        {
            iUserID = portfolioId,
            strKey = key,
            dblAmount = issue.Amount is { } a ? Math.Round(a, 2) : (decimal?)null,
            strReason = reason,
            strBy = by,
        }, commandType: System.Data.CommandType.StoredProcedure), "Success");
    }

    public async Task<ProcResult> RestoreAsync(int portfolioId, string key)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspRestoreHealthIssue", new { iUserID = portfolioId, strKey = key },
            commandType: System.Data.CommandType.StoredProcedure), "Success");
    }

    /// <summary>Clearing, suspense and borrowing-cost accounts with their balances.</summary>
    private async Task<IReadOnlyList<SpecialBalance>> SpecialBalancesAsync(int portfolioId)
    {
        await using var con = db.Create();
        return (await con.QueryAsync<SpecialBalance>("""
            SELECT A.iAccountID AS AccountId, A.iAccountNumber AS Number, A.strAccountName AS Name, A.strAccountType AS Type,
                   CAST(ISNULL((SELECT SUM(ISNULL(JL.dblDebit, 0) - ISNULL(JL.dblCredit, 0))
                                FROM tblJournalLines JL JOIN tblJournal J ON J.iJournalID = JL.iJournalID
                                WHERE JL.iAccountID = A.iAccountID AND J.iUserID = @portfolioId), 0) AS DECIMAL(19,2)) AS Balance
            FROM tblChartOfAccounts A
            WHERE A.iUserID IN (@portfolioId, 0) AND A.strAccountType IN ('Asset', 'Liability')
              AND (A.strAccountName LIKE '%clearing%' OR A.strAccountName LIKE '%suspense%' OR A.strAccountName LIKE '%borrowing%')
            """, new { portfolioId })).ToList();
    }

    /// <summary>An open loan that owes money but has had no interest for this many days is reported.</summary>
    public const int NoInterestDays = 45;

    public static IEnumerable<HealthIssue> LoanIssues(IReadOnlyList<Debt.Loan> allLoans, IReadOnlyList<Debt.LoanEntry> entries, IReadOnlyDictionary<int, int> links,
        DateOnly today)
    {
        foreach (var l in allLoans)
        {
            // Closed loans are only checked for activity after they closed
            if (l.IsClosed)
            {
                if (Debt.LoanStatusCheck.ClosedWarning(l, entries, today) is { } warn)
                    yield return new HealthIssue("Loans", $"{l.Name} {warn}", "/Debt/Loans?showClosed=true");
                continue;
            }
            var mine = entries.Where(e => e.LoanId == l.Id).ToList();
            if (mine.Count == 0)
            {
                yield return new HealthIssue("Loans", $"{l.Name}: nothing is recorded on this loan (no drawdown, interest or repayments)"
                    + (links.ContainsKey(l.Id) ? ", but it is linked to a rental property." : "."), "/Debt/Loans", Serious: links.ContainsKey(l.Id));
                continue;
            }
            if (Debt.LoanStatusCheck.SuggestClose(l, entries, today))
            {
                yield return new HealthIssue("Loans", $"{l.Name}: nothing is owed and nothing has happened on it since "
                    + $"{Debt.LoanStatusCheck.LastActivity(l, entries):d MMM yyyy}. If it has been paid out or refinanced, close it on the Loans page.", $"/Debt/Loans?edit={l.Id}");
                continue;
            }
            var owed = Debt.LoanStatusCheck.Balance(l, entries, today);
            var lastInterest = mine.Where(e => Debt.LoanEntryKinds.IsInterest(e.Kind) && e.Amount > 0).Select(e => (DateOnly?)e.Date).Max();
            var since = lastInterest ?? mine.Min(e => e.Date);
            if (owed != 0 && since < today.AddDays(-NoInterestDays))
                yield return new HealthIssue("Loans", $"{l.Name}: {owed:C} is owed but no interest has been recorded on it "
                    + (lastInterest is null ? $"since its first entry on {since:d MMM yyyy}" : $"since {since:d MMM yyyy}")
                    + ". Check the interest lines in its account are coded.", "/Accounting/Unallocated", Serious: true);
        }
    }

    public static IEnumerable<HealthIssue> BankLineIssues(IReadOnlyList<UnallocatedLine> lines, DateOnly today)
    {
        var old = lines.Where(l => l.Date < today.AddDays(-OldLineDays)).ToList();
        if (old.Count > 0)
            yield return new HealthIssue("Bank", $"{old.Count} bank line{(old.Count == 1 ? " is" : "s are")} still uncoded after {OldLineDays} days (oldest {old.Min(l => l.Date):d MMM yyyy}).",
                "/Accounting/Unallocated");
    }

    public static IEnumerable<HealthIssue> FeedIssues(BankFeedConnection feed)
    {
        if (feed.LastResult is { } r && (r.StartsWith("Failed", StringComparison.Ordinal) || r.Contains("not synced", StringComparison.Ordinal)))
            yield return new HealthIssue("Bank feeds", $"The last bank feed sync had a problem: {r}", "/Accounting/BankFeeds", Serious: true);
        else if (feed.Daily && feed.LastChecked is { } at && at < DateTime.UtcNow.AddDays(-3))
            yield return new HealthIssue("Bank feeds", $"The daily bank feed hasn't run since {at:d MMM yyyy}.", "/Accounting/BankFeeds");
    }
}
