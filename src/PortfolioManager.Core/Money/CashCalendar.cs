using System.Data;
using System.Xml.Linq;
using Dapper;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Money;

/// <summary>One amount on a day of the cash calendar: money in is positive, a bill negative.</summary>
public sealed record CashEvent(DateOnly Date, string Name, decimal Amount, bool IsIncome);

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

    /// <summary>Every due date of an item from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    public static IEnumerable<DateOnly> Occurrences(PersonalBill item, DateOnly from, DateOnly to)
    {
        if (item.Frequency == BillFrequency.Once)
        {
            if (item.DueDate >= from && item.DueDate <= to)
                yield return item.DueDate;
            yield break;
        }
        var first = PersonalBillRules.NextDue(item.DueDate, item.Frequency, from);
        // Step from the saved date so month ends stay put
        var n = 0;
        while (PersonalBillRules.Step(item.DueDate, item.Frequency, n) < first) n++;
        while (PersonalBillRules.Step(item.DueDate, item.Frequency, n) > first) n--;
        for (var d = PersonalBillRules.Step(item.DueDate, item.Frequency, n); d <= to; d = PersonalBillRules.Step(item.DueDate, item.Frequency, ++n))
            yield return d;
    }

    /// <summary>
    /// The calendar from today for <paramref name="days"/> days. Sinking funds aren't spent on a date, so they're left out;
    /// switched-off items too.
    /// </summary>
    public static CashCalendarReport Build(decimal opening, IEnumerable<PersonalBill> items, DateOnly today, int days = DefaultDays)
    {
        var to = today.AddDays(days - 1);
        var events = items.Where(i => i.IsActive && !i.IsSinkingFund)
            .SelectMany(i => Occurrences(i, today, to).Select(d => new CashEvent(d, i.Name, i.IsIncome ? i.Amount : -i.Amount, i.IsIncome)))
            .GroupBy(e => e.Date).OrderBy(g => g.Key);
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
        var opening = await BalanceAsync(portfolioId, await GetAccountIdsAsync(portfolioId), today);
        return CashCalendarRules.Build(opening, await bills.GetBillsAsync(portfolioId), today, days);
    }

    public async Task<ProcResult> SaveAccountsAsync(int portfolioId, IEnumerable<int> accountIds)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspSaveCashCalendarAccounts",
            new { iUserId = portfolioId, xmlAccounts = CashCalendarRules.AccountsXml(accountIds) }, commandType: CommandType.StoredProcedure), "Success");
    }
}
