using System.Data;
using Dapper;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Money;

/// <summary>How often a bill comes. Stored by name in tblPersonalBills.strFrequency. Once is a one-off cash calendar item.</summary>
public enum BillFrequency { Weekly, Fortnightly, Monthly, Quarterly, HalfYearly, Yearly, Once }

/// <summary>One regular bill or sinking fund, or (IsIncome) money coming in such as net pay or rent (tblPersonalBills).</summary>
public sealed record PersonalBill(int BillId, string Name, decimal Amount, BillFrequency Frequency, DateOnly DueDate,
    int? AccountId, bool IsSinkingFund, bool IsActive, bool IsIncome = false);

/// <summary>When a bill was last paid, found in the ledger on its account.</summary>
public sealed record BillPayment(DateOnly Date, decimal Amount);

/// <summary>A bill's figures as at a day.</summary>
public sealed record BillStatus(PersonalBill Bill, DateOnly NextDue, DateOnly PreviousDue, int DaysUntilDue, decimal SetAsideNow, BillPayment? LastPaid)
{
    public decimal PerYear => PersonalBillRules.PerYear(Bill.Amount, Bill.Frequency);
    public decimal PerWeek => Math.Round(PerYear / 52m, 2, MidpointRounding.AwayFromZero);
    public decimal PerMonth => Math.Round(PerYear / 12m, 2, MidpointRounding.AwayFromZero);

    /// <summary>Paid since a week before the last due date (bills are often taken a few days early).</summary>
    public bool PaidThisCycle => LastPaid is { } p && p.Date >= PreviousDue.AddDays(-7);
}

/// <summary>The sums behind the Bills and sinking funds page. Pure, so tested without a database.</summary>
public static class PersonalBillRules
{
    public static string Label(BillFrequency f) => f switch
    {
        BillFrequency.HalfYearly => "Half-yearly",
        BillFrequency.Once => "Once only",
        _ => f.ToString(),
    };

    /// <summary>The frequencies a regular bill can have (everything but Once).</summary>
    public static readonly IReadOnlyList<BillFrequency> Regular = [.. Enum.GetValues<BillFrequency>().Where(f => f != BillFrequency.Once)];

    public static decimal PerYear(decimal amount, BillFrequency f) => amount * f switch
    {
        BillFrequency.Once => 0m,
        BillFrequency.Weekly => 52m,
        BillFrequency.Fortnightly => 26m,
        BillFrequency.Monthly => 12m,
        BillFrequency.Quarterly => 4m,
        BillFrequency.HalfYearly => 2m,
        _ => 1m,
    };

    /// <summary>The due date <paramref name="steps"/> periods after (or before, when negative) the given one.</summary>
    public static DateOnly Step(DateOnly date, BillFrequency f, int steps) => f switch
    {
        BillFrequency.Weekly => date.AddDays(7 * steps),
        BillFrequency.Fortnightly => date.AddDays(14 * steps),
        BillFrequency.Monthly => date.AddMonths(steps),
        BillFrequency.Quarterly => date.AddMonths(3 * steps),
        BillFrequency.HalfYearly => date.AddMonths(6 * steps),
        BillFrequency.Once => date,
        _ => date.AddYears(steps),
    };

    /// <summary>The first due date on or after today, stepping from the saved one (forwards or back).</summary>
    public static DateOnly NextDue(DateOnly dueDate, BillFrequency f, DateOnly today)
    {
        if (f == BillFrequency.Once)
            return dueDate;
        // Step from the saved date each time (not from the last result) so a 31st stays the 31st where the month has one
        var n = 0;
        if (dueDate < today)
            while (Step(dueDate, f, n) < today)
                n++;
        else
            while (Step(dueDate, f, n - 1) >= today)
                n--;
        return Step(dueDate, f, n);
    }

    /// <summary>
    /// How much should be put aside by today so the next bill is covered: the bill spread evenly over the days since
    /// the last one was due. Matches the "Current Amount Provisioned" idea of a bills account.
    /// </summary>
    public static decimal SetAsideNow(decimal amount, DateOnly previousDue, DateOnly nextDue, DateOnly today)
    {
        var days = nextDue.DayNumber - previousDue.DayNumber;
        if (days <= 0)
            return amount;
        var gone = Math.Clamp(today.DayNumber - previousDue.DayNumber, 0, days);
        return Math.Round(amount * gone / days, 2, MidpointRounding.AwayFromZero);
    }

    public static BillStatus Status(PersonalBill bill, DateOnly today, BillPayment? lastPaid = null)
    {
        if (bill.Frequency == BillFrequency.Once)
            return new BillStatus(bill, bill.DueDate, bill.DueDate, bill.DueDate.DayNumber - today.DayNumber, bill.Amount, lastPaid);
        var next = NextDue(bill.DueDate, bill.Frequency, today);
        // Find the step back from the saved date too, so month ends stay put
        var n = 0;
        while (Step(bill.DueDate, bill.Frequency, n) < next) n++;
        while (Step(bill.DueDate, bill.Frequency, n) > next) n--;
        var previous = Step(bill.DueDate, bill.Frequency, n - 1);
        return new BillStatus(bill, next, previous, next.DayNumber - today.DayNumber, SetAsideNow(bill.Amount, previous, next, today), lastPaid);
    }

    /// <summary>Whether a ledger amount looks like this bill: within 5% or a dollar of it.</summary>
    public static bool Matches(decimal billAmount, decimal paid) =>
        Math.Abs(paid - billAmount) <= Math.Max(1m, billAmount * 0.05m);
}

/// <summary>Reads and saves personal bills (2026-12-25-02-personal-bills.sql).</summary>
public sealed class PersonalBillService(IDbConnectionFactory db)
{
    /// <summary>A class read with SELECT *, so a database without 2026-12-25-03 (no bIsIncome) still reads.</summary>
    private sealed class Row
    {
        public int iBillID { get; init; }
        public string strName { get; init; } = "";
        public decimal dblAmount { get; init; }
        public string strFrequency { get; init; } = "";
        public DateTime dtmDueDate { get; init; }
        public int? iAccountID { get; init; }
        public bool bIsSinkingFund { get; init; }
        public bool bIsActive { get; init; }
        public bool bIsIncome { get; init; }
    }

    public async Task<IReadOnlyList<PersonalBill>> GetBillsAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            var rows = await con.QueryAsync<Row>("""
                SELECT * FROM tblPersonalBills WHERE iUserID = @portfolioId ORDER BY bIsSinkingFund, strName
                """, new { portfolioId });
            return rows.Select(r => new PersonalBill(r.iBillID, r.strName, r.dblAmount,
                    Enum.TryParse<BillFrequency>(r.strFrequency, out var f) ? f : BillFrequency.Monthly,
                    DateOnly.FromDateTime(r.dtmDueDate), r.iAccountID, r.bIsSinkingFund, r.bIsActive, r.bIsIncome))
                .ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            return []; // the migration hasn't run yet
        }
    }

    /// <summary>Each active bill with an account, and the latest ledger amount on that account that looks like it (last 400 days).</summary>
    public async Task<IReadOnlyList<BillStatus>> GetStatusAsync(int portfolioId, DateOnly today)
    {
        var bills = await GetBillsAsync(portfolioId);
        var accounts = bills.Where(b => b.IsActive && b.AccountId is not null).Select(b => b.AccountId!.Value).Distinct().ToList();
        var lines = new List<(int AccountId, DateTime Date, decimal Amount)>();
        if (accounts.Count > 0)
        {
            await using var con = db.Create();
            lines = (await con.QueryAsync<(int AccountId, DateTime Date, decimal Amount)>("""
                SELECT L.iAccountID, J.dtmTransactionDate, ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0)
                FROM tblJournalLines L JOIN tblJournal J ON J.iJournalID = L.iJournalID
                WHERE J.iUserID = @portfolioId AND L.iAccountID IN @accounts AND J.dtmTransactionDate >= @from
                """, new { portfolioId, accounts, from = today.AddDays(-400).ToDateTime(TimeOnly.MinValue) })).ToList();
        }
        return bills.Where(b => b.IsActive).Select(b =>
        {
            var paid = lines.Where(l => l.AccountId == b.AccountId && PersonalBillRules.Matches(b.Amount, l.Amount))
                .OrderByDescending(l => l.Date).Select(l => new BillPayment(DateOnly.FromDateTime(l.Date), l.Amount)).FirstOrDefault();
            return PersonalBillRules.Status(b, today, paid);
        }).OrderBy(s => s.Bill.IsSinkingFund).ThenBy(s => s.NextDue).ThenBy(s => s.Bill.Name).ToList();
    }

    public async Task<ProcResult> SaveAsync(int portfolioId, PersonalBill bill)
    {
        if (string.IsNullOrWhiteSpace(bill.Name) || bill.Name.Trim().Length > 100)
            return ProcResult.Failed("Enter a name for the bill, up to 100 characters.");
        if (bill.Amount <= 0)
            return ProcResult.Failed("Enter the amount, more than zero.");
        await using var con = db.Create();
        var p = new DynamicParameters(new
        {
            iUserId = portfolioId,
            iBillID = bill.BillId,
            strName = bill.Name.Trim(),
            dblAmount = bill.Amount,
            strFrequency = bill.Frequency.ToString(),
            dtmDueDate = bill.DueDate.ToDateTime(TimeOnly.MinValue),
            iAccountID = bill.AccountId,
            bIsSinkingFund = bill.IsSinkingFund,
            bIsActive = bill.IsActive,
        });
        if (bill.IsIncome)
            p.Add("bIsIncome", true); // only income needs 2026-12-25-03; bills still save before it runs
        var row = await con.QuerySingleAsync<(string Result, int? Id)>("uspSavePersonalBill", p, commandType: CommandType.StoredProcedure);
        return ProcResult.From(row.Result, "Success", row.Id);
    }

    public async Task<ProcResult> DeleteAsync(int portfolioId, int billId)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspDeletePersonalBill",
            new { iUserId = portfolioId, iBillID = billId }, commandType: CommandType.StoredProcedure), "Success");
    }
}
