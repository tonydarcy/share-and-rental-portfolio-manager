using System.Data;
using System.Xml.Linq;
using Dapper;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Money;

/// <summary>One amount on a day of the cash calendar: money in is positive, a bill negative.</summary>
/// <remarks>AccountId is the bank account it's paid from or into, when one is set (a transfer gives one event per account).</remarks>
public sealed record CashEvent(DateOnly Date, string Name, decimal Amount, bool IsIncome, int? AccountId = null, bool IsTransfer = false);

/// <summary>A day with something on it, and the cash left at the end of it.</summary>
public sealed record CashDay(DateOnly Date, IReadOnlyList<CashEvent> Events, decimal Balance)
{
    public decimal Net => Events.Sum(e => e.Amount);
}

/// <summary>The calendar: opening cash today, then each day with money in or out.</summary>
public sealed record CashCalendarReport(DateOnly From, DateOnly To, decimal Opening, IReadOnlyList<CashDay> Days)
{
    public decimal Closing => Days.Count == 0 ? Opening : Days[^1].Balance;
    public decimal MoneyIn => Days.SelectMany(d => d.Events).Where(e => e.Amount > 0).Sum(e => e.Amount);
    public decimal MoneyOut => -Days.SelectMany(d => d.Events).Where(e => e.Amount < 0).Sum(e => e.Amount);

    /// <summary>The day the balance is lowest (null when nothing happens), and that balance.</summary>
    public CashDay? Lowest => Days.Count == 0 ? null : Days.MinBy(d => d.Balance);
    public DateOnly? FirstShort => Days.FirstOrDefault(d => d.Balance < 0)?.Date;
}

/// <summary>Projects pay, rent and bills forward from today's cash. Pure, so tested without a database.</summary>
public static class CashCalendarRules
{
    public const int DefaultDays = 60;

    /// <summary>The forecast lengths the page offers (up to about six months, to catch rego and council rates).</summary>
    public static readonly IReadOnlyList<int> DayChoices = [30, 60, 90, 120, 183];

    /// <summary>Every due date of an item from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    public static IEnumerable<DateOnly> Occurrences(PersonalBill item, DateOnly from, DateOnly to)
    {
        if (item.Frequency == BillFrequency.Once)
        {
            if (item.DueDate >= from && item.DueDate <= to)
                yield return item.DueDate;
            yield break;
        }
        var m = item.Months;
        var first = PersonalBillRules.NextDue(item.DueDate, item.Frequency, from, m);
        // Step from the saved date so month ends stay put
        var n = 0;
        while (PersonalBillRules.Step(item.DueDate, item.Frequency, n, m) < first) n++;
        while (PersonalBillRules.Step(item.DueDate, item.Frequency, n, m) > first) n--;
        for (var d = PersonalBillRules.Step(item.DueDate, item.Frequency, n, m); d <= to; d = PersonalBillRules.Step(item.DueDate, item.Frequency, ++n, m))
        {
            if (item.EndDate is { } end && d > end)
                yield break;
            if (item.Runs(d))
                yield return d;
        }
    }

    /// <summary>
    /// The calendar from today for <paramref name="days"/> days. Sinking funds aren't spent on a date, so they're left out;
    /// switched-off items too.
    /// </summary>
    /// <param name="accounts">The accounts in the opening balance. A transfer counts only for the side in this list, so one
    /// between two of them changes nothing and one out to another account is money gone.</param>
    public static CashCalendarReport Build(decimal opening, IEnumerable<PersonalBill> items, DateOnly today, int days = DefaultDays,
        IReadOnlyCollection<int>? accounts = null)
    {
        var to = today.AddDays(days - 1);
        return FromEvents(opening, Events(items, today, to)
            .Where(e => !e.IsTransfer || (e.AccountId is { } a && accounts?.Contains(a) == true)), today, to);
    }

    /// <summary>Each item's amounts from today to the last day; a transfer gives an amount out of one account and into the other.</summary>
    public static IEnumerable<CashEvent> Events(IEnumerable<PersonalBill> items, DateOnly today, DateOnly to) =>
        items.Where(i => i.IsActive && !i.IsSinkingFund).SelectMany(i => Occurrences(i, today, to).SelectMany(d => i.IsTransfer
            ? new[]
            {
                new CashEvent(d, i.Name, -i.Amount, false, i.CashAccountId, true),
                new CashEvent(d, i.Name, i.Amount, true, i.ToAccountId, true),
            }
            : [new CashEvent(d, i.Name, i.IsIncome ? i.Amount : -i.Amount, i.IsIncome, i.CashAccountId)]));

    /// <summary>
    /// One calendar per account, from its own balance today: pay, bills and one-offs paid from or into it, and transfers
    /// in and out. Items with no account (or one not in the list) go in a last calendar keyed 0, "Not linked to an account",
    /// when there are any. Together the accounts can look fine while one runs short; this shows which.
    /// </summary>
    public static IReadOnlyList<(int AccountId, CashCalendarReport Report)> BuildByAccount(IReadOnlyDictionary<int, decimal> openings,
        IEnumerable<PersonalBill> items, DateOnly today, int days = DefaultDays)
    {
        var to = today.AddDays(days - 1);
        var events = Events(items, today, to).ToList();
        var list = openings.Select(o => (o.Key, FromEvents(o.Value, events.Where(e => e.AccountId == o.Key), today, to))).ToList();
        var loose = events.Where(e => e.AccountId is not { } a || !openings.ContainsKey(a)).ToList();
        if (loose.Count > 0)
            list.Add((0, FromEvents(0, loose, today, to)));
        return list;
    }

    private static CashCalendarReport FromEvents(decimal opening, IEnumerable<CashEvent> all, DateOnly today, DateOnly to)
    {
        var events = all.GroupBy(e => e.Date).OrderBy(g => g.Key);
        var balance = opening;
        var list = new List<CashDay>();
        foreach (var g in events)
        {
            var dayEvents = g.OrderByDescending(e => e.IsIncome).ThenBy(e => e.Name).ToList();
            balance += dayEvents.Sum(e => e.Amount);
            list.Add(new CashDay(g.Key, dayEvents, balance));
        }
        return new CashCalendarReport(today, to, opening, list);
    }

    /// <summary>
    /// Whether an account looks like money in the bank (or a card): an asset numbered 1000 to 1199 or under 1100 Cash at
    /// Bank, or a liability with "card" in its name. Others are offered behind "Show all accounts".
    /// </summary>
    public static bool LooksLikeCash(LedgerAccount a, IReadOnlyDictionary<int, LedgerAccount> byId) =>
        !a.IsInactive && (
            (a.Type == "Asset" && (a.Number is >= 1000 and <= 1199 || (a.ParentId is { } p && byId.TryGetValue(p, out var parent) && parent.Number == 1100)))
            || (a.Type == "Liability" && a.Name.Contains("card", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Balance sheet accounts for a picker: likely cash accounts first, then every other active asset or liability.</summary>
    public static (IReadOnlyList<LedgerAccount> Likely, IReadOnlyList<LedgerAccount> Others) CashChoices(IReadOnlyList<LedgerAccount> accounts)
    {
        var byId = accounts.ToDictionary(a => a.AccountId);
        var sheet = accounts.Where(a => a.Type is "Asset" or "Liability" && !a.IsInactive && a.Postable != false).OrderBy(a => a.Number).ToList();
        return (sheet.Where(a => LooksLikeCash(a, byId)).ToList(), sheet.Where(a => !LooksLikeCash(a, byId)).ToList());
    }

    public static string AccountsXml(IEnumerable<int> accountIds) =>
        new XElement("accounts", accountIds.Distinct().Select(id => new XElement("a", new XAttribute("id", id)))).ToString(SaveOptions.DisableFormatting);
}

/// <summary>Opening cash accounts and their balance (2026-12-25-03-cash-calendar.sql).</summary>
public sealed class CashCalendarService(IDbConnectionFactory db, PersonalBillService bills)
{
    public async Task<IReadOnlyList<int>> GetAccountIdsAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            return (await con.QueryAsync<int>("SELECT iAccountID FROM tblCashCalendarAccounts WHERE iUserID = @portfolioId", new { portfolioId })).ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            return [];
        }
    }

    /// <summary>The accounts' total balance at the end of the day (debits less credits, so a card owed is negative).</summary>
    public async Task<decimal> BalanceAsync(int portfolioId, IReadOnlyList<int> accountIds, DateOnly asAt)
    {
        if (accountIds.Count == 0)
            return 0;
        await using var con = db.Create();
        return await con.ExecuteScalarAsync<decimal?>("""
            SELECT SUM(ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0))
            FROM tblJournalLines L JOIN tblJournal J ON J.iJournalID = L.iJournalID
            WHERE J.iUserID = @portfolioId AND L.iAccountID IN @accountIds AND J.dtmTransactionDate <= @asAt
            """, new { portfolioId, accountIds, asAt = asAt.ToDateTime(TimeOnly.MinValue) }) ?? 0;
    }

    public async Task<CashCalendarReport> BuildAsync(int portfolioId, DateOnly today, int days = CashCalendarRules.DefaultDays)
    {
        var accounts = await GetAccountIdsAsync(portfolioId);
        var opening = await BalanceAsync(portfolioId, accounts, today);
        return CashCalendarRules.Build(opening, await bills.GetBillsAsync(portfolioId), today, days, accounts);
    }

    /// <summary>The calendar for each chosen account on its own (see <see cref="CashCalendarRules.BuildByAccount"/>).</summary>
    public async Task<IReadOnlyList<(int AccountId, CashCalendarReport Report)>> BuildByAccountAsync(int portfolioId, DateOnly today, int days = CashCalendarRules.DefaultDays)
    {
        var openings = new Dictionary<int, decimal>();
        foreach (var id in await GetAccountIdsAsync(portfolioId))
            openings[id] = await BalanceAsync(portfolioId, [id], today);
        return CashCalendarRules.BuildByAccount(openings, await bills.GetBillsAsync(portfolioId), today, days);
    }

    public async Task<ProcResult> SaveAccountsAsync(int portfolioId, IEnumerable<int> accountIds)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspSaveCashCalendarAccounts",
            new { iUserId = portfolioId, xmlAccounts = CashCalendarRules.AccountsXml(accountIds) }, commandType: CommandType.StoredProcedure), "Success");
    }
}
