using Dapper;
using PortfolioManager.Core.Assets;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Debt;
using PortfolioManager.Core.Inventory;
using PortfolioManager.Core.Tax;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Core.Accounting;

/// <summary>A register's total next to the ledger account it should agree with.</summary>
public sealed record RegisterBalance(string Register, string AccountName, decimal RegisterAmount, decimal LedgerAmount)
{
    public decimal Difference => RegisterAmount - LedgerAmount;
}

/// <summary>
/// Compares the lists kept beside the ledger (the Cash page, fixed assets, stock, term deposits, the rent ledger) with the
/// ledger accounts they describe, and finds amounts that reach one but not the other. Read only. Each difference
/// becomes a Health check line with a link to where it is fixed; nothing is changed.
/// </summary>
public sealed class LedgerCrossCheckService(IDbConnectionFactory db, FixedAssetService assets, InventoryService stock,
    FixedIncomeService fixedIncome, RentalService rentals)
{
    /// <summary>Differences smaller than this are rounding and aren't reported.</summary>
    public const decimal Tolerance = 1m;

    private sealed record AccountRow(int AccountId, string Name, decimal Balance);
    private sealed record CashRow(string Name, decimal Balance);
    private sealed record IncomeRow(string Name, int Lines, decimal Amount);

    public async Task<IReadOnlyList<HealthIssue>> CheckAsync(int portfolioId, DateOnly today)
    {
        await using var con = db.Create();
        var ledger = (await con.QueryAsync<AccountRow>("""
            SELECT C.iAccountID AS AccountId, C.strAccountName AS Name,
                   CAST(ISNULL(SUM(ISNULL(JL.dblDebit, 0) - ISNULL(JL.dblCredit, 0)), 0) AS DECIMAL(19,2)) AS Balance
            FROM tblChartOfAccounts C
            LEFT JOIN tblJournalLines JL ON JL.iAccountID = C.iAccountID
                AND EXISTS (SELECT 1 FROM tblJournal J WHERE J.iJournalID = JL.iJournalID AND J.iUserID = @portfolioId AND J.dtmTransactionDate < @before)
            WHERE C.iUserID IN (0, @portfolioId)
            GROUP BY C.iAccountID, C.strAccountName
            """, new { portfolioId, before = today.AddDays(1).ToDateTime(TimeOnly.MinValue) })).ToList();
        var byId = ledger.GroupBy(a => a.AccountId).ToDictionary(g => g.Key, g => g.First());

        var issues = new List<HealthIssue>();

        // The Cash page keeps its own running balance per account name; its journals go to the ledger account of that name
        var cash = await con.QueryAsync<CashRow>("""
            SELECT strBankAccountName AS Name, CAST(SUM(ISNULL(dblDepositAmount, 0) - ISNULL(dblWithdrawalAmount, 0)) AS DECIMAL(19,2)) AS Balance
            FROM tblBankStatement WHERE iUserId = @portfolioId AND dtmDateOfTransaction < @before AND strBankAccountName IS NOT NULL
            GROUP BY strBankAccountName
            """, new { portfolioId, before = today.AddDays(1).ToDateTime(TimeOnly.MinValue) });
        var ownByName = ledger.Where(a => byId.ContainsKey(a.AccountId)).GroupBy(a => a.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Balance), StringComparer.OrdinalIgnoreCase);
        issues.AddRange(CashIssues(cash.Select(c => new RegisterBalance("Cash page", c.Name.Trim(),
            c.Balance, ownByName.GetValueOrDefault(c.Name.Trim())))));

        var registers = new List<RegisterBalance>();
        var held = (await assets.GetAsync(portfolioId)).Where(a => !a.IsDisposed && a.Purchased <= today).ToList();
        foreach (var g in held.GroupBy(a => a.AssetAccountId))
            if (byId.TryGetValue(g.Key, out var acc))
                registers.Add(new RegisterBalance("Fixed assets (cost)", acc.Name, g.Sum(a => a.Cost), acc.Balance));
        foreach (var g in held.GroupBy(a => a.AccumAccountId))
            if (byId.TryGetValue(g.Key, out var acc))
                registers.Add(new RegisterBalance("Fixed assets (depreciation)", acc.Name, g.Sum(a => a.Accumulated), -acc.Balance));

        foreach (var g in (await stock.GetItemsAsync(portfolioId)).Where(i => i.Tracked && i.InventoryAccountId is not null).GroupBy(i => i.InventoryAccountId!.Value))
            if (byId.TryGetValue(g.Key, out var acc))
                registers.Add(new RegisterBalance("Stock on hand", acc.Name, g.Sum(i => i.TotalCost), acc.Balance));

        foreach (var g in (await fixedIncome.GetAsync(portfolioId)).Where(h => h.AccountId is not null && h.HeldOn(today)).GroupBy(h => h.AccountId!.Value))
            if (byId.TryGetValue(g.Key, out var acc))
                registers.Add(new RegisterBalance("Term deposits and bonds", acc.Name, g.Sum(h => h.FaceValue), acc.Balance));
        issues.AddRange(RegisterIssues(registers));

        // Rent counted twice: the same month's rent in the rent ledger and on an agent statement
        var current = FinancialYear.EndYearFor(today);
        var properties = await rentals.GetPropertiesAsync(portfolioId);
        if (properties.Count > 0)
        {
            var dated = await rentals.GetDatedAsync(portfolioId, properties, FinancialYear.StartDate(current - 1), today);
            issues.AddRange(DoubleRentIssues(dated, properties.ToDictionary(p => p.Id, p => p.Address)));
        }

        // Bank lines coded straight to dividend or distribution income skip the payout records the tax reports read
        var income = await con.QueryAsync<IncomeRow>("""
            SELECT C.strAccountName AS Name, COUNT(*) AS Lines, CAST(SUM(ISNULL(JL.dblCredit, 0) - ISNULL(JL.dblDebit, 0)) AS DECIMAL(19,2)) AS Amount
            FROM tblJournal J
            JOIN tblJournalLines JL ON JL.iJournalID = J.iJournalID
            JOIN tblChartOfAccounts C ON C.iAccountID = JL.iAccountID
            WHERE J.iUserID = @portfolioId AND J.dtmTransactionDate >= @from
              AND J.strSourceModule IN ('BankImport', 'BankTransaction', 'ManualAllocation')
              AND C.strAccountType IN ('Income', 'Revenue')
              AND (C.strAccountName LIKE '%dividend%' OR C.strAccountName LIKE '%distribution%' OR C.strAccountName LIKE '%franked%')
            GROUP BY C.strAccountName
            """, new { portfolioId, from = FinancialYear.StartDate(current - 1).ToDateTime(TimeOnly.MinValue) });
        issues.AddRange(income.Where(i => i.Lines > 0).Select(i => new HealthIssue("Income",
            $"{i.Lines} bank line{(i.Lines == 1 ? " was" : "s were")} coded straight to {i.Name} ({i.Amount:C}) since {FinancialYear.Label(current - 1)} began. "
            + "They're in the profit and loss but not on Dividends and distributions, so franking credits and the taxable income report miss them. "
            + "Record them as a dividend or distribution instead (Code bank lines > Payout).",
            "/Accounting/Unallocated")));
        return issues;
    }

    /// <summary>A line for each Cash page account whose balance differs from its ledger account.</summary>
    public static IEnumerable<HealthIssue> CashIssues(IEnumerable<RegisterBalance> rows) =>
        rows.Where(r => Math.Abs(r.Difference) >= Tolerance).Select(r => new HealthIssue("Ledger",
            $"{r.AccountName}: the Cash page shows {r.RegisterAmount:C} but the ledger account shows {r.LedgerAmount:C} (difference {r.Difference:C}). "
            + "Bank statement lines coded in Accounting change the ledger only, and cash added before switching to double entry may have no journal.",
            $"/Cash/Index?account={Uri.EscapeDataString(r.AccountName)}"));

    /// <summary>A line for each register total that differs from its ledger account.</summary>
    public static IEnumerable<HealthIssue> RegisterIssues(IEnumerable<RegisterBalance> rows) =>
        rows.Where(r => Math.Abs(r.Difference) >= Tolerance).Select(r => new HealthIssue("Ledger",
            $"{r.Register} total {r.RegisterAmount:C}, but the ledger account {r.AccountName} shows {r.LedgerAmount:C} (difference {r.Difference:C}). "
            + "Look for journals or bank lines coded to that account that aren't in the register, or register items with no journal.",
            r.Register switch
            {
                "Stock on hand" => "/Inventory/Index",
                "Term deposits and bonds" => "/Debt/FixedIncome",
                _ => "/Assets/Index",
            }));

    /// <summary>Months where a property's rent is in both the rent ledger and an agent statement, so the schedule counts it twice.</summary>
    public static IEnumerable<HealthIssue> DoubleRentIssues(IEnumerable<RentalDatedAmount> dated, IReadOnlyDictionary<int, string> addresses) =>
        dated.Where(d => d.Category == RentalCategories.GrossRent && d.Amount > 0)
            .GroupBy(d => (d.PropertyId, d.Date.Year, d.Date.Month))
            .Where(g => g.Any(d => d.Source == "Rent ledger") && g.Any(d => d.Source == "Agent statement"))
            .Select(g => new HealthIssue("Rental",
                $"{addresses.GetValueOrDefault(g.Key.PropertyId, "A property")}, {new DateOnly(g.Key.Year, g.Key.Month, 1):MMM yyyy}: rent is recorded as received "
                + $"from the tenant ({g.Where(d => d.Source == "Rent ledger").Sum(d => d.Amount):C}) and on an agent statement "
                + $"({g.Where(d => d.Source == "Agent statement").Sum(d => d.Amount):C}). The rental schedule adds both; delete one.",
                $"/Rentals/Property?id={g.Key.PropertyId}", Serious: true));
}
