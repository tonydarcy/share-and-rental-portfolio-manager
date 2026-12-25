using Dapper;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Prices;

/// <summary>One run of the daily price updater, as it saved it in tblPriceUpdateRuns.</summary>
public sealed record PriceUpdateRun(
    DateTime Started, DateTime Finished, int ExitCode, int Symbols, int Failed, int PricesSaved, DateTime? LatestPrice, string? Message)
{
    /// <summary>It ran to the end and updated at least one symbol (or had none to update).</summary>
    public bool Worked => ExitCode < 2 && (Symbols == 0 || Failed < Symbols);
}

public static class PriceUpdateRunRules
{
    /// <summary>The updater runs daily; after this long without a run that worked, the site admin is told.</summary>
    public static readonly TimeSpan Overdue = TimeSpan.FromHours(50);

    /// <summary>True when the updater has run on this site before but not worked lately. A site that never ran it isn't nagged.</summary>
    public static bool IsOverdue(IReadOnlyList<PriceUpdateRun> recent, DateTime now) =>
        recent.Count > 0 && (LastWorked(recent) is not { } last || now - last.Finished > Overdue);

    public static PriceUpdateRun? LastWorked(IEnumerable<PriceUpdateRun> runs) =>
        runs.Where(r => r.Worked).MaxBy(r => r.Finished);

    /// <summary>Keeps the message short enough for the table, putting the failures first.</summary>
    public static string? Summarise(PriceUpdateSummary? summary, string? error, int max = 2000)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(error))
            parts.Add(error.Trim());
        if (summary is not null)
        {
            parts.AddRange(summary.Symbols.Where(s => !s.Succeeded).Select(s => $"{s.Symbol}: {s.Message ?? s.Status.ToString()}"));
            parts.AddRange(summary.TrendErrors);
        }
        if (parts.Count == 0)
            return null;
        var text = string.Join("; ", parts);
        return text.Length <= max ? text : text[..(max - 3)] + "...";
    }
}

/// <summary>Reads and writes tblPriceUpdateRuns (migration 2026-12-25-10-price-update-runs.sql). Shared by the whole site.</summary>
public sealed class PriceUpdateRunStore(IDbConnectionFactory db)
{
    public async Task RecordAsync(PriceUpdateRun run, CancellationToken ct = default)
    {
        await using var con = db.Create();
        await con.ExecuteAsync(new CommandDefinition("""
            INSERT INTO tblPriceUpdateRuns (dtmStarted, dtmFinished, iExitCode, iSymbols, iFailed, iPricesSaved, dtmLatestPrice, strMessage)
            VALUES (@Started, @Finished, @ExitCode, @Symbols, @Failed, @PricesSaved, @LatestPrice, @Message)
            """, run, cancellationToken: ct));
    }

    /// <summary>The newest runs, newest first, plus the last one that worked if it is older than those.</summary>
    public async Task<IReadOnlyList<PriceUpdateRun>> GetRecentAsync(int count = 10, CancellationToken ct = default)
    {
        await using var con = db.Create();
        var rows = await con.QueryAsync<PriceUpdateRun>(new CommandDefinition("""
            SELECT TOP (@count) dtmStarted AS Started, dtmFinished AS Finished, iExitCode AS ExitCode, iSymbols AS Symbols, iFailed AS Failed,
                   iPricesSaved AS PricesSaved, dtmLatestPrice AS LatestPrice, strMessage AS Message
            FROM tblPriceUpdateRuns ORDER BY iRunID DESC
            """, new { count }, cancellationToken: ct));
        var list = rows.ToList();
        if (list.Count > 0 && PriceUpdateRunRules.LastWorked(list) is null)
        {
            var worked = await con.QueryFirstOrDefaultAsync<PriceUpdateRun>(new CommandDefinition("""
                SELECT TOP 1 dtmStarted AS Started, dtmFinished AS Finished, iExitCode AS ExitCode, iSymbols AS Symbols, iFailed AS Failed,
                       iPricesSaved AS PricesSaved, dtmLatestPrice AS LatestPrice, strMessage AS Message
                FROM tblPriceUpdateRuns WHERE iExitCode < 2 AND (iSymbols = 0 OR iFailed < iSymbols) ORDER BY iRunID DESC
                """, cancellationToken: ct));
            if (worked is not null)
                list.Add(worked);
        }
        return list;
    }

    /// <summary>The sign-in emails of these logins (the site admins), for the "prices have stopped" email.</summary>
    public async Task<IReadOnlyList<string>> GetLoginEmailsAsync(IReadOnlyCollection<int> loginIds, CancellationToken ct = default)
    {
        if (loginIds.Count == 0)
            return [];
        await using var con = db.Create();
        var emails = await con.QueryAsync<string>(new CommandDefinition(
            "SELECT DISTINCT strLoginEmail FROM tblUsers WHERE iUserId IN @loginIds AND ISNULL(strLoginEmail, '') LIKE '%@%'",
            new { loginIds }, cancellationToken: ct));
        return emails.ToList();
    }
}
