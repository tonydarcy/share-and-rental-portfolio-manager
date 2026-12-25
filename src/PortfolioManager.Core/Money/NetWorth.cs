using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Dapper;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Dashboard;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Debt;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Core.Money;

/// <summary>One thing owned (Asset) or owed (Liability) in a net worth snapshot. Amounts are positive.</summary>
public sealed record NetWorthLine(string Name, string Kind, decimal Amount)
{
    public bool IsLiability => Kind == NetWorthRules.Liability;
}

/// <summary>A dated net worth snapshot (tblNetWorthSnapshots) and its totals.</summary>
public sealed record NetWorthSnapshot(int SnapshotId, DateOnly Date, string? Note, decimal Assets, decimal Liabilities)
{
    public decimal NetWorth => Assets - Liabilities;
}

/// <summary>The sums and suggestions behind the Net worth page. Pure, so tested without a database.</summary>
public static class NetWorthRules
{
    public const string Asset = "Asset", Liability = "Liability";
    public const string SharesLine = "Shares and funds (market value)";

    /// <summary>Lines offered for a first snapshot, for things the site can't see.</summary>
    public static readonly IReadOnlyList<NetWorthLine> Starters =
    [
        new("Home", Asset, 0), new("Super", Asset, 0), new("Car", Asset, 0),
        new("Home loan", Liability, 0), new("Credit cards", Liability, 0), new("HECS-HELP debt", Liability, 0), new("Buy now pay later", Liability, 0),
    ];

    /// <summary>
    /// The lines to start a new snapshot from: the last snapshot's lines (or the starters), with the figures the site
    /// knows (the share portfolio and each cash account) put in fresh. An account owed on (negative) is a liability.
    /// </summary>
    /// <param name="ledger">Other figures the site knows (rental properties, loans, cards): see <see cref="LedgerLines"/>.</param>
    public static IReadOnlyList<NetWorthLine> Suggest(IReadOnlyList<NetWorthLine> previous, decimal shareValue, IEnumerable<(string Name, decimal Balance)> accounts,
        IEnumerable<NetWorthLine>? ledger = null)
    {
        var live = new List<NetWorthLine>();
        if (shareValue != 0)
            live.Add(new NetWorthLine(SharesLine, Asset, Math.Abs(shareValue)));
        live.AddRange(accounts.Where(a => a.Balance != 0)
            .Select(a => new NetWorthLine(a.Name, a.Balance < 0 ? Liability : Asset, Math.Abs(a.Balance))));
        foreach (var l in ledger ?? [])
            if (l.Amount != 0 && !live.Any(x => x.Name.Equals(l.Name, StringComparison.OrdinalIgnoreCase)))
                live.Add(l);
        var names = live.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The last snapshot's other lines keep their amounts; starters it didn't use come back blank, as a reminder
        var rest = previous.Where(l => !names.Contains(l.Name)).ToList();
        var used = names.Concat(rest.Select(l => l.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. live, .. rest, .. Starters.Where(l => !used.Contains(l.Name))];
    }

    /// <summary>
    /// Figures from elsewhere in the site for a new snapshot: each active rental property with a value (the owner's share),
    /// and each owned liability account with money owed that is a loan's account (Debt > Loans) or is named like a loan,
    /// mortgage or card. Accounts already on the cash calendar are left out (they're added with the cash accounts).
    /// </summary>
    public static IReadOnlyList<NetWorthLine> LedgerLines(IEnumerable<RentalProperty> properties, IEnumerable<int> loanAccountIds,
        IEnumerable<LoanLedgerAccount> accounts, IEnumerable<int> cashAccountIds)
    {
        var lines = properties.Where(p => p.Active && p.Value is > 0)
            .Select(p => new NetWorthLine(p.Address, Asset, Math.Round(p.Value!.Value * p.OwnershipPct / 100m, 2, MidpointRounding.AwayFromZero)))
            .Where(l => l.Amount > 0).ToList();
        var loans = loanAccountIds.ToHashSet();
        var cash = cashAccountIds.ToHashSet();
        string[] words = ["loan", "mortgage", "card"];
        lines.AddRange(accounts.Where(a => a.Type == "Liability" && a.Balance > 0 && !cash.Contains(a.Id)
                && (loans.Contains(a.Id) || words.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .Select(a => new NetWorthLine(a.Name, Liability, a.Balance)));
        return lines;
    }

    public static (decimal Assets, decimal Liabilities) Totals(IEnumerable<NetWorthLine> lines)
    {
        var list = lines.ToList();
        return (list.Where(l => !l.IsLiability).Sum(l => l.Amount), list.Where(l => l.IsLiability).Sum(l => l.Amount));
    }

    public static string LinesXml(IEnumerable<NetWorthLine> lines) =>
        new XElement("lines", lines.Where(l => l.Amount != 0 && !string.IsNullOrWhiteSpace(l.Name)).Select(l => new XElement("l",
            new XAttribute("n", l.Name.Trim()), new XAttribute("k", l.Kind == Liability ? Liability : Asset),
            new XAttribute("v", Math.Abs(l.Amount).ToString(CultureInfo.InvariantCulture))))).ToString(SaveOptions.DisableFormatting);
}

/// <summary>Reads and saves net worth snapshots (2026-12-25-04-money-goals-net-worth.sql).</summary>
public sealed class NetWorthService(IDbConnectionFactory db)
{
    public async Task<IReadOnlyList<NetWorthSnapshot>> GetSnapshotsAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            return (await con.QueryAsync<(int Id, DateTime Date, string? Note, decimal Assets, decimal Liabilities)>("""
                    SELECT S.iSnapshotID, S.dtmDate, S.strNote,
                           ISNULL(SUM(CASE WHEN L.strKind = 'Asset' THEN L.dblAmount END), 0),
                           ISNULL(SUM(CASE WHEN L.strKind = 'Liability' THEN L.dblAmount END), 0)
                    FROM tblNetWorthSnapshots S LEFT JOIN tblNetWorthLines L ON L.iSnapshotID = S.iSnapshotID
                    WHERE S.iUserID = @portfolioId
                    GROUP BY S.iSnapshotID, S.dtmDate, S.strNote
                    ORDER BY S.dtmDate
                    """, new { portfolioId }))
                .Select(r => new NetWorthSnapshot(r.Id, DateOnly.FromDateTime(r.Date), r.Note, r.Assets, r.Liabilities)).ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<NetWorthLine>> GetLinesAsync(int portfolioId, int snapshotId)
    {
        await using var con = db.Create();
        return (await con.QueryAsync<(string Name, string Kind, decimal Amount)>("""
                SELECT L.strName, L.strKind, L.dblAmount FROM tblNetWorthLines L JOIN tblNetWorthSnapshots S ON S.iSnapshotID = L.iSnapshotID
                WHERE S.iSnapshotID = @snapshotId AND S.iUserID = @portfolioId ORDER BY L.iLine
                """, new { portfolioId, snapshotId }))
            .Select(r => new NetWorthLine(r.Name, r.Kind, r.Amount)).ToList();
    }

    public async Task<ProcResult> SaveAsync(int portfolioId, DateOnly date, string? note, IEnumerable<NetWorthLine> lines)
    {
        await using var con = db.Create();
        var row = await con.QuerySingleAsync<(string Result, int? Id)>("uspSaveNetWorthSnapshot", new
        {
            iUserId = portfolioId,
            dtmDate = date.ToDateTime(TimeOnly.MinValue),
            strNote = note?.Trim() is { Length: > 0 } n ? n[..Math.Min(200, n.Length)] : null,
            xmlLines = NetWorthRules.LinesXml(lines),
        }, commandType: CommandType.StoredProcedure);
        return ProcResult.From(row.Result, "Success", row.Id);
    }

    public async Task<ProcResult> DeleteAsync(int portfolioId, int snapshotId)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspDeleteNetWorthSnapshot",
            new { iUserId = portfolioId, iSnapshotID = snapshotId }, commandType: CommandType.StoredProcedure), "Success");
    }
}

/// <summary>Financial independence (FIRE) sums. General information only.</summary>
public static class FireRules
{
    /// <summary>How much invested is enough: a year's spending divided by the safe withdrawal rate (4% means 25 years' spending).</summary>
    public static decimal Target(decimal yearlySpending, decimal withdrawalRatePercent) =>
        withdrawalRatePercent <= 0 ? 0 : Math.Round(yearlySpending / (withdrawalRatePercent / 100m), 0);

    /// <summary>
    /// The balance at the end of each year, growing at the real (after inflation) return with the year's saving added at
    /// the end, until it reaches the target or <paramref name="maxYears"/> pass.
    /// </summary>
    public static IReadOnlyList<decimal> Path(decimal invested, decimal yearlySaving, decimal realReturnPercent, decimal target, int maxYears = 60)
    {
        var list = new List<decimal> { Math.Round(invested, 0) };
        var balance = invested;
        for (var y = 1; y <= maxYears && balance < target; y++)
        {
            balance = balance * (1 + realReturnPercent / 100m) + yearlySaving;
            list.Add(Math.Round(balance, 0));
        }
        return list;
    }

    /// <summary>Years until the target is reached, or null if it isn't within the path.</summary>
    public static int? YearsToTarget(IReadOnlyList<decimal> path, decimal target)
    {
        for (var i = 0; i < path.Count; i++)
            if (path[i] >= target)
                return i;
        return null;
    }
}

/// <summary>The lines a new net worth snapshot starts from, gathered from the rest of the site.</summary>
public sealed class NetWorthStarter(NetWorthService netWorth, DashboardService dashboard, CashCalendarService cash,
    ChartOfAccountsService chart, RentalService rentals, LoanService loans)
{
    public async Task<IReadOnlyList<NetWorthLine>> SuggestAsync(int portfolioId, DateOnly today)
    {
        var snapshots = await netWorth.GetSnapshotsAsync(portfolioId);
        var previous = snapshots.Count > 0 ? await netWorth.GetLinesAsync(portfolioId, snapshots[^1].SnapshotId) : [];
        var value = await dashboard.GetValueAsync(portfolioId);
        var names = (await chart.GetAccountsAsync(portfolioId)).ToDictionary(a => a.AccountId, a => a.Name);
        var cashIds = await cash.GetAccountIdsAsync(portfolioId);
        var accounts = new List<(string, decimal)>();
        foreach (var id in cashIds)
            accounts.Add((names.TryGetValue(id, out var n) ? n : $"Account {id}", await cash.BalanceAsync(portfolioId, [id], today)));
        var (loanList, _) = await loans.GetAsync(portfolioId);
        var ledger = NetWorthRules.LedgerLines(await rentals.GetPropertiesAsync(portfolioId),
            loanList.Where(l => l.AccountId is not null).Select(l => l.AccountId!.Value),
            await loans.GetLedgerAccountsAsync(portfolioId), cashIds);
        return NetWorthRules.Suggest(previous, value.TotalShareValue, accounts, ledger);
    }
}
