using System.Data;
using Dapper;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Tax;

namespace PortfolioManager.Core.TaxWork;

/// <summary>
/// A rental category's ledger account. ChosenAccountId is the portfolio's own choice; AccountId is what entries post to
/// (the choice, else the usual number when the chart has it, else 5400). UsualNumber is the common Australian layout
/// (6401-6419); any portfolio can choose its own.
/// </summary>
public sealed record RentalCategoryAccount(string Category, string Name, int UsualNumber, int? ChosenAccountId, int? AccountId, string? AccountName);

/// <summary>What moving past rental expenses would do (or did) for one category.</summary>
public sealed record RentalMoveLine(string Category, int Lines, decimal Amount, int Locked, int FromAccountId, int ToAccountId);

/// <summary>A line left on 5400 Rental Property Expenses that no category matched.</summary>
public sealed record RentalUnmapped(string Description, int Lines, decimal Amount);

/// <summary>One account's amount for one property in the profit and loss by property (income and expenses both positive).</summary>
public sealed record PropertyLedgerAmount(int PropertyId, int AccountId, int AccountNumber, string AccountName, string AccountType, string? Category, decimal Amount);

/// <summary>The profit and loss with a column per property, for a date range.</summary>
public sealed record PropertyProfitLoss(DateOnly From, DateOnly To, IReadOnlyList<RentalProperty> Properties, IReadOnlyList<PropertyLedgerAmount> Amounts)
{
    public IEnumerable<(int Id, int Number, string Name)> Accounts(string type) =>
        Amounts.Where(a => a.AccountType == type).Select(a => (a.AccountId, a.AccountNumber, a.AccountName)).Distinct().OrderBy(a => a.AccountNumber);

    public decimal Amount(int accountId, int? propertyId) => Amounts.Where(a => a.AccountId == accountId && (propertyId is null || a.PropertyId == propertyId)).Sum(a => a.Amount);
    public decimal Total(string type, int? propertyId) => Amounts.Where(a => a.AccountType == type && (propertyId is null || a.PropertyId == propertyId)).Sum(a => a.Amount);
    public decimal Profit(int? propertyId) => Total("Revenue", propertyId) - Total("Expense", propertyId);
}

/// <summary>
/// One property and category: the ledger's figure against the rental schedule's (whole property, before ownership share
/// and private use), with the named reasons they differ. Unexplained should be nil.
/// </summary>
public sealed record RentalLedgerCheckLine(int PropertyId, string Address, string Category, string Name, decimal Ledger, decimal Schedule,
    IReadOnlyList<(string Reason, decimal Amount)> Reconciling)
{
    public decimal Unexplained => Math.Round(Ledger - Schedule + Reconciling.Sum(r => r.Amount), 2);
}

/// <summary>Reasons the profit and loss and the schedule can differ, by name.</summary>
public static class RentalLedgerReasons
{
    public const string Typed = "Typed on the property's yearly amounts (not in the ledger)";
    public const string Dated = "From the maintenance log, rent ledger or bills paid by the tenant (not in the ledger)";

    /// <summary>
    /// Why the ledger and the schedule differ for a category: amounts the schedule has that aren't journals. Travel,
    /// ownership share and private use are applied after this whole-property line, so they don't appear here; the page
    /// names them under the table.
    /// </summary>
    public static IReadOnlyList<(string Reason, decimal Amount)> For(RentalPropertyYear y, string category, IEnumerable<RentalDatedAmount> dated)
    {
        var list = new List<(string, decimal)>();
        var typed = y.Amounts.GetValueOrDefault(category);
        if (typed != 0)
            list.Add((Typed, typed));
        var other = dated.Where(d => d.PropertyId == y.Property.Id && d.Category == category && d.Source != "Agent statement").Sum(d => d.Amount);
        if (other != 0)
            list.Add((Dated, other));
        return list;
    }
}

/// <summary>
/// Rental expense categories in the ledger: which account each posts to (migration 2026-12-26-05), moving past entries off
/// 5400, the profit and loss by property and a check of it against the rental schedule. A journal line belongs to a
/// property when it is in a rental entry with the property's payout code, in a bank line of a loan linked to the
/// property coded to an interest account, or tagged with a tracking option named like the property (its address or code).
/// </summary>
public sealed class RentalLedgerService(IDbConnectionFactory db, RentalService rentals)
{
    public async Task<IReadOnlyList<RentalCategoryAccount>> GetAccountsAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            var rows = await con.QueryAsync<(string Category, int UsualNumber, int? Chosen, int? AccountId, string? AccountName)>("""
                SELECT C.strCategory, MIN(C.iAccountNumber), MIN(M.iAccountID), MIN(E.AccountId), MIN(A.strAccountName)
                FROM dbo.fnRentalExpenseCategories() C
                LEFT JOIN tblRentalCategoryAccounts M ON M.iUserID = @portfolioId AND M.strCategory = C.strCategory
                CROSS APPLY (SELECT dbo.fnRentalCategoryAccount(@portfolioId, C.strCategory) AS AccountId) E
                LEFT JOIN tblChartOfAccounts A ON A.iAccountID = E.AccountId
                GROUP BY C.strCategory
                """, new { portfolioId });
            var byKey = rows.ToDictionary(r => r.Category);
            return RentalCategories.Expenses.Where(c => byKey.ContainsKey(c.Key)).Select(c =>
            {
                var r = byKey[c.Key];
                return new RentalCategoryAccount(c.Key, c.Name, r.UsualNumber, r.Chosen, r.AccountId, r.AccountName is { } n ? $"{n.Trim()}" : null);
            }).ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 208 or 4121 or 2812)
        {
            return [];
        }
    }

    public async Task<ProcResult> SaveAccountAsync(int portfolioId, string category, int? accountId)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspSaveRentalCategoryAccount",
            new { iUserID = portfolioId, strCategory = category, iAccountID = accountId }, commandType: CommandType.StoredProcedure), "Success");
    }

    /// <summary>Moves past rental expense lines to their category's account (or back to 5400); preview only counts.</summary>
    public async Task<IReadOnlyList<RentalMoveLine>> MoveAsync(int portfolioId, bool back, bool preview)
    {
        await using var con = db.Create();
        return (await con.QueryAsync<RentalMoveLine>("uspMoveRentalExpenses", new { iUserID = portfolioId, bBack = back, bPreview = preview },
            commandType: CommandType.StoredProcedure)).ToList();
    }

    /// <summary>What is still on 5400 Rental Property Expenses and no category matches (it stays there).</summary>
    public async Task<IReadOnlyList<RentalUnmapped>> UnmappedAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            return (await con.QueryAsync<RentalUnmapped>("""
                SELECT ISNULL(NULLIF(LTRIM(RTRIM(L.strDescription)), ''), J.strDescription) AS Description, COUNT(*) AS Lines,
                       CAST(SUM(ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0)) AS DECIMAL(19,2)) AS Amount
                FROM tblJournalLines L JOIN tblJournal J ON J.iJournalID = L.iJournalID
                JOIN tblChartOfAccounts A ON A.iAccountID = L.iAccountID AND A.iAccountNumber = 5400
                WHERE J.iUserID = @portfolioId
                  AND (NOT EXISTS (SELECT 1 FROM dbo.fnRentalExpenseCategories() C WHERE C.strDescription = L.strDescription)
                       OR dbo.fnRentalCategoryAccount(@portfolioId, (SELECT TOP 1 C.strCategory FROM dbo.fnRentalExpenseCategories() C WHERE C.strDescription = L.strDescription)) IS NULL)
                GROUP BY ISNULL(NULLIF(LTRIM(RTRIM(L.strDescription)), ''), J.strDescription)
                ORDER BY ABS(SUM(ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0))) DESC
                """, new { portfolioId })).ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 208 or 4121)
        {
            return [];
        }
    }

    private sealed record LineRow(int JournalId, int AccountId, int AccountNumber, string AccountName, string AccountType, string? Description, decimal Amount,
        string? PayoutCode, string? Tracking1, string? Tracking2, int? LoanId);

    /// <summary>The profit and loss by property for the dates (only lines that belong to a property).</summary>
    public async Task<PropertyProfitLoss> ProfitByPropertyAsync(int portfolioId, DateOnly from, DateOnly to)
    {
        var properties = (await rentals.GetPropertiesAsync(portfolioId)).ToList();
        if (properties.Count == 0)
            return new PropertyProfitLoss(from, to, [], []);
        var links = await rentals.GetLoanLinksAsync(portfolioId);
        var accounts = (await GetAccountsAsync(portfolioId)).Where(a => a.AccountId is not null).GroupBy(a => a.AccountId!.Value).ToDictionary(g => g.Key, g => g.First().Category);
        await using var con = db.Create();
        // Revenue and expense lines with what can tie them to a property: the rental entry's code, tracking option names,
        // and the loan whose bank line the journal coded (allocation journals of bank lines in a loan's account)
        var rows = await con.QueryAsync<LineRow>("""
            SELECT J.iJournalID AS JournalId, A.iAccountID AS AccountId, A.iAccountNumber AS AccountNumber, A.strAccountName AS AccountName,
                   A.strAccountType AS AccountType, L.strDescription AS Description,
                   CAST(CASE WHEN A.strAccountType = 'Revenue' THEN ISNULL(L.dblCredit, 0) - ISNULL(L.dblDebit, 0)
                             ELSE ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0) END AS DECIMAL(19,2)) AS Amount,
                   CASE WHEN J.strSourceModule = 'Payout' THEN (SELECT UPPER(LTRIM(RTRIM(P.strStockCode))) FROM tblPayouts P WHERE P.iPayoutID = J.iSourceID AND P.iUserID = J.iUserID) END AS PayoutCode,
                   O1.strName AS Tracking1, O2.strName AS Tracking2,
                   CASE WHEN J.strSourceModule = 'LoanEntry' THEN (SELECT E.iLoanID FROM tblLoanEntries E WHERE E.iLoanEntryID = J.iSourceID)
                        ELSE (SELECT TOP 1 LN.iLoanID FROM tblJournalLines S JOIN tblJournalLines LL ON LL.iJournalID = S.iJournalID AND LL.iJournalLineID <> S.iJournalLineID
                              JOIN tblLoans LN ON LN.iAccountID = LL.iAccountID AND LN.iUserID = J.iUserID
                              WHERE S.iMatchedJournalID = J.iJournalID) END AS LoanId
            FROM tblJournal J
            JOIN tblJournalLines L ON L.iJournalID = J.iJournalID
            JOIN tblChartOfAccounts A ON A.iAccountID = L.iAccountID AND A.strAccountType IN ('Revenue', 'Expense')
            LEFT JOIN tblTrackingOptions O1 ON O1.iOptionID = L.iTrackingOption1ID
            LEFT JOIN tblTrackingOptions O2 ON O2.iOptionID = L.iTrackingOption2ID
            WHERE J.iUserID = @portfolioId AND J.dtmTransactionDate BETWEEN @from AND @to
            """, new { portfolioId, from = from.ToDateTime(TimeOnly.MinValue), to = to.ToDateTime(TimeOnly.MinValue) });

        var byCode = properties.Where(p => p.PayoutCode is not null).GroupBy(p => p.PayoutCode!.Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First().Id);
        int? ByName(string? option) => option is null ? null
            : properties.FirstOrDefault(p => string.Equals(p.Address.Trim(), option.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.PayoutCode?.Trim(), option.Trim(), StringComparison.OrdinalIgnoreCase))?.Id;
        var list = new List<PropertyLedgerAmount>();
        foreach (var r in rows)
        {
            var propertyId = r.PayoutCode is { } code && byCode.TryGetValue(code, out var pid) ? pid
                : ByName(r.Tracking1) ?? ByName(r.Tracking2)
                ?? (r.LoanId is { } loan && links.TryGetValue(loan, out var lp) && r.AccountType == "Expense" ? lp : (int?)null);
            if (propertyId is null || r.Amount == 0)
                continue;
            list.Add(new PropertyLedgerAmount(propertyId.Value, r.AccountId, r.AccountNumber, r.AccountName.Trim(), r.AccountType,
                CategoryOf(r.AccountId, r.Description, accounts), r.Amount));
        }
        return new PropertyProfitLoss(from, to, properties, list);
    }

    /// <summary>The rental expense line descriptions uspPostPayoutJournal writes, and their category (as fnRentalExpenseCategories).</summary>
    public static readonly IReadOnlyDictionary<string, string> ExpenseDescriptions = new Dictionary<string, string>
    {
        ["Advertising for tenants"] = "Advertising", ["Body corporate fees"] = "BodyCorporate", ["Borrowing expenses"] = "Borrowing",
        ["Cleaning"] = "Cleaning", ["Council rates"] = "CouncilRates", ["Capital allowances (depreciation)"] = RentalCategories.DeclineInValue,
        ["Gardening and lawn mowing"] = "Gardening", ["Insurance"] = "Insurance", ["Interest on loans"] = RentalCategories.Interest,
        ["Land tax"] = "LandTax", ["Legal fees"] = "Legal", ["Pest control"] = "PestControl", ["Property agent fees and commission"] = "AgentFees",
        ["Repairs and maintenance"] = RentalCategories.Repairs, ["Capital works deductions"] = RentalCategories.CapitalWorksEntered,
        ["Stationery, telephone and postage"] = "Stationery", ["Travel"] = RentalCategories.Travel, ["Water charges"] = "Water",
        ["Sundry expense 1"] = RentalCategories.Sundry, ["Sundry expense 2"] = RentalCategories.Sundry, ["Sundry expense 3"] = RentalCategories.Sundry,
        ["Sundry expense 4"] = RentalCategories.Sundry, ["Sundry expense 5"] = RentalCategories.Sundry, ["Sundry expense 6"] = RentalCategories.Sundry,
        ["Sundry expense 7"] = RentalCategories.Sundry, ["Sundry expense 8"] = RentalCategories.Sundry, ["Sundry expense 9"] = RentalCategories.Sundry,
        ["Sundry expense 10"] = RentalCategories.Sundry,
    };

    /// <summary>A line's rental category: its account's category, else (on 5400 or 4400) the category its description names.</summary>
    public static string? CategoryOf(int accountId, string? description, IReadOnlyDictionary<int, string> accountCategories)
    {
        var d = description?.Trim();
        if (d is "Rental income")
            return RentalCategories.GrossRent;
        if (d is "Other rental related income")
            return RentalCategories.OtherIncome;
        if (d is not null && ExpenseDescriptions.TryGetValue(d, out var c))
            return c;
        return accountCategories.GetValueOrDefault(accountId);
    }

    /// <summary>The profit and loss by property against the rental schedule for a financial year, by category and property.</summary>
    public async Task<IReadOnlyList<RentalLedgerCheckLine>> CheckAsync(int portfolioId, int year)
    {
        var from = FinancialYear.StartDate(year);
        var to = FinancialYear.EndDate(year);
        var pl = await ProfitByPropertyAsync(portfolioId, from, to);
        var schedule = await rentals.GetYearAsync(portfolioId, year, allProperties: true);
        var dated = await rentals.GetDatedAsync(portfolioId, pl.Properties, from, to);
        var lines = new List<RentalLedgerCheckLine>();
        foreach (var y in schedule.Properties)
            foreach (var c in RentalCategories.All.Where(c => c.Key != RentalCategories.Weeks))
            {
                var ledger = pl.Amounts.Where(a => a.PropertyId == y.Property.Id && a.Category == c.Key).Sum(a => a.Amount);
                var whole = c.Key == RentalCategories.Interest ? y.InterestUsed : y.Amount(c.Key);
                if (ledger == 0 && whole == 0)
                    continue;
                lines.Add(new RentalLedgerCheckLine(y.Property.Id, y.Property.Address, c.Key, c.Name, ledger, whole, RentalLedgerReasons.For(y, c.Key, dated)));
            }
        return lines;
    }
}
