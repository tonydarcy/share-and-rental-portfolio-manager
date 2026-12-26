using PortfolioManager.Core.BankFeeds;
using PortfolioManager.Core.Tax;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Core.Accounting;

/// <summary>One thing in the books that doesn't add up. Link is the page to fix it on.</summary>
public sealed record HealthIssue(string Area, string Message, string Link, bool Serious = false);

/// <summary>
/// Looks for gaps that make the books look complete when they aren't: rental schedules that disagree with linked loans,
/// weeks rented not entered, loans with nothing recorded, old uncoded bank lines, bank feeds that didn't sync, and
/// registers that disagree with their ledger accounts (<see cref="LedgerCrossCheckService"/>).
/// Read only.
/// </summary>
public sealed class BooksHealthCheckService(RentalService rentals, Debt.LoanService loans, BankImportService imports, BankFeedService feeds,
    LedgerCrossCheckService ledger)
{
    /// <summary>Uncoded bank lines older than this many days are reported.</summary>
    public const int OldLineDays = 30;

    public async Task<IReadOnlyList<HealthIssue>> CheckAsync(int portfolioId, DateOnly today)
    {
        var issues = new List<HealthIssue>();
        var current = FinancialYear.EndYearFor(today);
        foreach (var year in new[] { current - 1, current })
        {
            var schedule = await rentals.GetYearAsync(portfolioId, year);
            issues.AddRange(RentalIssues(schedule, FinancialYear.Label(year)));
        }

        var (allLoans, entries) = await loans.GetAsync(portfolioId);
        var links = await rentals.GetLoanLinksAsync(portfolioId);
        issues.AddRange(LoanIssues(allLoans, entries, links, today));

        issues.AddRange(BankLineIssues(await imports.GetUnallocatedAsync(portfolioId), today));

        if (await feeds.GetConnectionAsync(portfolioId) is { } feed)
            issues.AddRange(FeedIssues(feed));
        issues.AddRange(await ledger.CheckAsync(portfolioId, today));
        return issues;
    }

    public static IEnumerable<HealthIssue> RentalIssues(RentalSchedule schedule, string yearLabel)
    {
        foreach (var p in schedule.Properties)
        {
            if (p.InterestWarning is { } warn)
                yield return new HealthIssue("Rental", $"{p.Property.Address}, {yearLabel}: {warn}", "/Rentals/Schedule", Serious: true);
            if (p.WeeksMissing)
                yield return new HealthIssue("Rental", $"{p.Property.Address}, {yearLabel}: rent came in but weeks rented isn't entered.", "/Rentals/Schedule");
        }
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
