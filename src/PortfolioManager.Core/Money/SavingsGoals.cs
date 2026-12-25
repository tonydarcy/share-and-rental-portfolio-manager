using System.Data;
using Dapper;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Money;

/// <summary>One savings goal (tblSavingsGoals). With an account, the account's balance is the amount saved.</summary>
public sealed record SavingsGoal(int GoalId, string Name, decimal Target, decimal Saved, int? AccountId, decimal Weekly, DateOnly? TargetDate);

/// <summary>A goal's progress as at a day.</summary>
public sealed record GoalProgress(SavingsGoal Goal, decimal Saved, DateOnly Today)
{
    public decimal Remaining => Math.Max(0, Goal.Target - Saved);
    public bool Reached => Remaining == 0;
    public int Percent => Goal.Target <= 0 ? 0 : (int)Math.Min(100, Math.Floor(Saved / Goal.Target * 100));

    /// <summary>Weeks left at the weekly amount; null when nothing is put in each week.</summary>
    public int? WeeksToGo => Reached ? 0 : Goal.Weekly > 0 ? (int)Math.Ceiling(Remaining / Goal.Weekly) : null;
    public DateOnly? FinishDate => WeeksToGo is { } w ? Today.AddDays(7 * w) : null;

    /// <summary>What has to go in each week to reach the target by its date (null with no date or when it's passed).</summary>
    public decimal? NeededPerWeek
    {
        get
        {
            if (Goal.TargetDate is not { } date || Reached)
                return Reached ? 0 : null;
            var weeks = (date.DayNumber - Today.DayNumber) / 7m;
            return weeks <= 0 ? null : Math.Round(Remaining / Math.Max(1, weeks), 2, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>On track when the weekly amount finishes it by the target date.</summary>
    public bool? OnTrack => Goal.TargetDate is not { } date ? null : Reached || (FinishDate is { } f && f <= date);
}

/// <summary>Reads and saves savings goals (2026-12-25-04-money-goals-net-worth.sql).</summary>
public sealed class SavingsGoalService(IDbConnectionFactory db, CashCalendarService cash)
{
    private sealed class Row
    {
        public int iGoalID { get; init; }
        public string strName { get; init; } = "";
        public decimal dblTarget { get; init; }
        public decimal dblSaved { get; init; }
        public int? iAccountID { get; init; }
        public decimal dblWeekly { get; init; }
        public DateTime? dtmTargetDate { get; init; }
    }

    public async Task<IReadOnlyList<SavingsGoal>> GetGoalsAsync(int portfolioId)
    {
        await using var con = db.Create();
        try
        {
            return (await con.QueryAsync<Row>("SELECT * FROM tblSavingsGoals WHERE iUserID = @portfolioId ORDER BY iSortOrder, dtmTargetDate, strName", new { portfolioId }))
                .Select(r => new SavingsGoal(r.iGoalID, r.strName, r.dblTarget, r.dblSaved, r.iAccountID, r.dblWeekly,
                    r.dtmTargetDate is { } d ? DateOnly.FromDateTime(d) : null))
                .ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<GoalProgress>> GetProgressAsync(int portfolioId, DateOnly today)
    {
        var list = new List<GoalProgress>();
        foreach (var g in await GetGoalsAsync(portfolioId))
            list.Add(new GoalProgress(g, g.AccountId is { } a ? await cash.BalanceAsync(portfolioId, [a], today) : g.Saved, today));
        return list;
    }

    public async Task<ProcResult> SaveAsync(int portfolioId, SavingsGoal goal)
    {
        if (string.IsNullOrWhiteSpace(goal.Name) || goal.Name.Trim().Length > 100)
            return ProcResult.Failed("Enter a name for the goal, up to 100 characters.");
        await using var con = db.Create();
        var row = await con.QuerySingleAsync<(string Result, int? Id)>("uspSaveSavingsGoal", new
        {
            iUserId = portfolioId,
            iGoalID = goal.GoalId,
            strName = goal.Name.Trim(),
            dblTarget = goal.Target,
            dblSaved = goal.Saved,
            iAccountID = goal.AccountId,
            dblWeekly = goal.Weekly,
            dtmTargetDate = goal.TargetDate?.ToDateTime(TimeOnly.MinValue),
        }, commandType: CommandType.StoredProcedure);
        return ProcResult.From(row.Result, "Success", row.Id);
    }

    public async Task<ProcResult> DeleteAsync(int portfolioId, int goalId)
    {
        await using var con = db.Create();
        return ProcResult.From(await con.ExecuteScalarAsync<string>("uspDeleteSavingsGoal",
            new { iUserId = portfolioId, iGoalID = goalId }, commandType: CommandType.StoredProcedure), "Success");
    }
}
