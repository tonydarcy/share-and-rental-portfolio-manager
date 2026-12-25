using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.Accounting;

/// <summary>One undoable bank coding or rule-change batch (tblBankUndoBatch).</summary>
public sealed record BankUndoBatch(
    int BatchId,
    string BatchKey,
    int PortfolioId,
    int? ActorUserId,
    string Action,
    string Source,
    string Summary,
    int ItemCount,
    bool Undone,
    DateTime CreatedDate,
    DateTime? UndoneDate);

/// <summary>One item recorded inside an undo batch (tblBankUndoItem).</summary>
public sealed record BankUndoItem(
    int ItemId,
    int BatchId,
    string BatchKey,
    string Action,
    bool BatchUndone,
    string EntityType,
    int RecordId,
    int? RelatedId,
    string? OldJson,
    string? NewJson,
    bool Undone);

/// <summary>Snapshot of a portfolio allocation rule stored in undo JSON for edit/delete/toggle rollback.</summary>
public sealed record AllocationRuleSnapshot(
    int RuleId,
    string Contains,
    string Direction,
    int AccountId,
    string? Description,
    int SortOrder,
    int? TaxCodeId,
    string? ContainsAll,
    string? NotContains,
    decimal? AmountMin,
    decimal? AmountMax,
    bool IsActive)
{
    public static AllocationRuleSnapshot From(AllocationRule r) => new(
        r.RuleId, r.Contains, r.Direction, r.AccountId, r.Description, r.SortOrder,
        r.TaxCodeId, r.ContainsAll, r.NotContains, r.AmountMin, r.AmountMax, r.IsActive);
}

public sealed record UndoSkippedItem(int RecordId, string Reason);

public sealed record UndoBatchResult(string BatchKey, int Restored, IReadOnlyList<UndoSkippedItem> Skipped, string? Error = null)
{
    public bool Ok => Error is null;

    public string SummaryMessage =>
        Error is not null
            ? Error
            : $"Undid {Restored} item{(Restored == 1 ? "" : "s")}"
              + (Skipped.Count > 0 ? $" ({Skipped.Count} skipped: {string.Join("; ", Skipped.Select(s => s.Reason).Distinct())})." : ".");
}

/// <summary>
/// Unified audit & 1-click safe Undo for bank allocations (inline, bulk, rules, MCP) and rule changes
/// (2026-12-08-04-bank-undo-batches.sql).
/// </summary>
public sealed class BankUndoService(IDbConnectionFactory db)
{
    public const string EntityBankAllocation = "BankAllocation";
    public const string EntityAllocationRule = "AllocationRule";

    public static string NewBatchKey(string prefix) =>
        $"{prefix.ToUpperInvariant()}-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Creates a new undo batch header. Returns (0, "") gracefully if the undo migration hasn't run yet.</summary>
    public async Task<(int BatchId, string BatchKey)> CreateBatchAsync(
        int portfolioId,
        int? actorUserId,
        string action,
        string source,
        string summary,
        string prefix = "BATCH")
    {
        var key = NewBatchKey(prefix);
        await using var con = db.Create();
        try
        {
            var id = await con.ExecuteScalarAsync<int>("uspCreateBankUndoBatch", new
            {
                strBatchKey = key,
                iUserID = portfolioId,
                iActorUserID = actorUserId,
                strAction = action,
                strSource = source,
                strSummary = summary.Length > 300 ? summary[..300] : summary,
            }, commandType: CommandType.StoredProcedure);
            return (id, key);
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return (0, "");
        }
    }

    /// <summary>
    /// Records one allocation in a batch. <paramref name="rentalPayoutId"/> is the rental entry a property rule made for the
    /// line: undoing the batch deletes it too, so the property's schedule doesn't keep an entry for a line that's uncoded again.
    /// </summary>
    public async Task AddAllocationItemAsync(int batchId, int portfolioId, int suspenseLineId, int allocationJournalId, string? description = null,
        int? rentalPayoutId = null)
    {
        if (batchId <= 0 || allocationJournalId <= 0)
            return;
        await using var con = db.Create();
        try
        {
            var newJson = JsonSerializer.Serialize(new { suspenseLineId, allocationJournalId, description, rentalPayoutId });
            await con.ExecuteAsync("uspAddBankUndoItem", new
            {
                iBatchID = batchId,
                iUserID = portfolioId,
                strEntityType = EntityBankAllocation,
                iRecordID = suspenseLineId,
                iRelatedID = allocationJournalId,
                strOldJson = (string?)null,
                strNewJson = newJson,
            }, commandType: CommandType.StoredProcedure);
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            // Migration not yet run; allocation itself already succeeded
        }
    }

    public async Task AddRuleItemAsync(int batchId, int portfolioId, int ruleId, AllocationRuleSnapshot? oldState, AllocationRuleSnapshot? newState)
    {
        if (batchId <= 0 || ruleId <= 0)
            return;
        await using var con = db.Create();
        try
        {
            await con.ExecuteAsync("uspAddBankUndoItem", new
            {
                iBatchID = batchId,
                iUserID = portfolioId,
                strEntityType = EntityAllocationRule,
                iRecordID = ruleId,
                iRelatedID = (int?)null,
                strOldJson = oldState is null ? null : JsonSerializer.Serialize(oldState),
                strNewJson = newState is null ? null : JsonSerializer.Serialize(newState),
            }, commandType: CommandType.StoredProcedure);
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            // Migration not yet run
        }
    }

    public async Task<IReadOnlyList<BankUndoBatch>> GetRecentBatchesAsync(int portfolioId, int limit = 20)
    {
        await using var con = db.Create();
        try
        {
            var rows = await con.QueryAsync("uspGetBankUndoBatches",
                new { iUserID = portfolioId, iLimit = limit }, commandType: CommandType.StoredProcedure);
            return MapBatches(rows.Cast<IDictionary<string, object?>>());
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return [];
        }
    }

    public static IReadOnlyList<BankUndoBatch> MapBatches(IEnumerable<IDictionary<string, object?>> rows) =>
        rows.Select(r => new BankUndoBatch(
                Db.Int(r, "iBatchID") ?? 0,
                Db.Str(r, "strBatchKey"),
                Db.Int(r, "iUserID") ?? 0,
                Db.Int(r, "iActorUserID"),
                Db.Str(r, "strAction"),
                Db.Str(r, "strSource") is { Length: > 0 } s ? s : "Web",
                Db.Str(r, "strSummary"),
                Db.Int(r, "iItemCount") ?? 0,
                Db.Bool(r, "bUndone") ?? false,
                Db.Timestamp(r, "dtmCreatedDate") ?? default,
                Db.Timestamp(r, "dtmUndoneDate")))
            .Where(b => b.BatchId > 0)
            .ToList();

    /// <summary>
    /// Reverts every undoable item in the batch (newest item first) with optimistic concurrency,
    /// locked-period, and bank-reconciliation checks.
    /// </summary>
    public async Task<UndoBatchResult> UndoBatchAsync(int portfolioId, string batchKey)
    {
        if (string.IsNullOrWhiteSpace(batchKey))
            return new UndoBatchResult("", 0, [], "Choose a batch to undo.");

        await using var con = db.Create();
        List<BankUndoItem> items;
        try
        {
            var rows = await con.QueryAsync("uspGetBankUndoItems",
                new { iUserID = portfolioId, strBatchKey = batchKey.Trim() }, commandType: CommandType.StoredProcedure);
            items = rows.Cast<IDictionary<string, object?>>().Select(r => new BankUndoItem(
                Db.Int(r, "iItemID") ?? 0,
                Db.Int(r, "iBatchID") ?? 0,
                Db.Str(r, "strBatchKey"),
                Db.Str(r, "strAction"),
                Db.Bool(r, "bBatchUndone") ?? false,
                Db.Str(r, "strEntityType"),
                Db.Int(r, "iRecordID") ?? 0,
                Db.Int(r, "iRelatedID"),
                Db.Str(r, "strOldJson") is { Length: > 0 } o ? o : null,
                Db.Str(r, "strNewJson") is { Length: > 0 } n ? n : null,
                Db.Bool(r, "bUndone") ?? false)).ToList();
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return new UndoBatchResult(batchKey, 0, [], "Run database migration 2026-12-08-04-bank-undo-batches.sql first.");
        }

        if (items.Count == 0)
            return new UndoBatchResult(batchKey, 0, [], "That batch was not found in this portfolio.");
        if (items.All(i => i.Undone) || items[0].BatchUndone)
            return new UndoBatchResult(batchKey, 0, [], "That batch has already been undone.");

        var restored = 0;
        var skipped = new List<UndoSkippedItem>();

        foreach (var item in items)
        {
            if (item.Undone)
                continue;

            if (item.EntityType == EntityBankAllocation)
            {
                if (item.RelatedId is not { } journalId)
                {
                    skipped.Add(new(item.RecordId, "No allocation journal recorded."));
                    continue;
                }
                var res = await con.QuerySingleOrDefaultAsync<string?>("uspUndoBankAllocation",
                    new { iUserID = portfolioId, iSuspenseLineID = item.RecordId, iExpectedJournalID = journalId },
                    commandType: CommandType.StoredProcedure);
                var parsed = ProcResult.From(res, "Success");
                if (parsed.Ok && RentalPayoutId(item.NewJson) is { } payoutId)
                {
                    // The rental entry a property rule made for this line goes too
                    var deleted = await new Payouts.PayoutService(db).DeleteAsync(portfolioId, payoutId);
                    if (deleted is { Ok: false })
                        skipped.Add(new(item.RecordId, $"The line is uncoded again, but its rental entry {payoutId} couldn't be deleted: {deleted.Error}"));
                }
                if (parsed.Ok)
                {
                    restored++;
                    await con.ExecuteAsync("uspMarkBankUndoItemUndone",
                        new { iUserID = portfolioId, iItemID = item.ItemId }, commandType: CommandType.StoredProcedure);
                }
                else
                {
                    skipped.Add(new(item.RecordId, parsed.Error ?? "Could not undo allocation."));
                }
            }
            else if (item.EntityType == EntityAllocationRule)
            {
                var ok = await UndoRuleItemAsync(con, portfolioId, item);
                if (ok.Ok)
                {
                    restored++;
                    await con.ExecuteAsync("uspMarkBankUndoItemUndone",
                        new { iUserID = portfolioId, iItemID = item.ItemId }, commandType: CommandType.StoredProcedure);
                }
                else
                {
                    skipped.Add(new(item.RecordId, ok.Error ?? "Could not undo rule change."));
                }
            }
            else
            {
                skipped.Add(new(item.RecordId, $"Undo is not supported for {item.EntityType}."));
            }
        }

        if (restored > 0)
        {
            await con.ExecuteAsync("uspMarkBankUndoBatchUndone",
                new { iUserID = portfolioId, strBatchKey = batchKey.Trim() }, commandType: CommandType.StoredProcedure);
        }

        return new UndoBatchResult(batchKey.Trim(), restored, skipped);
    }

    /// <summary>
    /// Puts chosen bank lines back in Unallocated, one by one (the rest of their batch stays coded). Each line's allocation
    /// journal is removed with uspUndoBankAllocation, which refuses lines in a locked period or ticked on a reconciliation.
    /// A rental entry the line was matched to stays: it may have been entered separately, so it is named for the user to delete.
    /// </summary>
    public async Task<UndoBatchResult> UnallocateLinesAsync(int portfolioId, IReadOnlyCollection<int> suspenseLineIds)
    {
        await using var con = db.Create();
        var matched = (await con.QueryAsync<(int LineId, int? JournalId, string? Description)>("""
            SELECT JL.iJournalLineID, JL.iMatchedJournalID, M.strDescription
            FROM tblJournalLines JL
            JOIN tblJournal J ON J.iJournalID = JL.iJournalID AND J.iUserID = @portfolioId
            LEFT JOIN tblJournal M ON M.iJournalID = JL.iMatchedJournalID
            WHERE JL.iJournalLineID IN @suspenseLineIds AND J.strSourceModule = 'BankImport'
            """, new { portfolioId, suspenseLineIds })).ToDictionary(r => r.LineId);
        var restored = 0;
        var skipped = new List<UndoSkippedItem>();
        foreach (var lineId in suspenseLineIds.Distinct())
        {
            if (!matched.TryGetValue(lineId, out var m))
            {
                skipped.Add(new(lineId, "That bank line wasn't found in this portfolio."));
                continue;
            }
            if (m.JournalId is not { } journalId)
            {
                skipped.Add(new(lineId, "That line is already unallocated."));
                continue;
            }
            var res = await con.QuerySingleOrDefaultAsync<string?>("uspUndoBankAllocation",
                new { iUserID = portfolioId, iSuspenseLineID = lineId, iExpectedJournalID = journalId }, commandType: CommandType.StoredProcedure);
            var parsed = ProcResult.From(res, "Success");
            if (!parsed.Ok)
            {
                skipped.Add(new(lineId, parsed.Error ?? "Could not unallocate."));
                continue;
            }
            restored++;
            if (m.Description is { } d && d.StartsWith("Matched to payout ", StringComparison.Ordinal))
                skipped.Add(new(lineId, $"Unallocated. It was matched to a payout or rental entry ({d}), which stays; delete it too if it was made only for this line."));
        }
        return new UndoBatchResult("", restored, skipped);
    }

    /// <summary>The rental entry recorded with an allocation item, if any.</summary>
    public static int? RentalPayoutId(string? json)
    {
        if (json is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("rentalPayoutId", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<ProcResult> UndoRuleItemAsync(IDbConnection con, int portfolioId, BankUndoItem item)
    {
        var oldSnap = item.OldJson is not null ? JsonSerializer.Deserialize<AllocationRuleSnapshot>(item.OldJson) : null;
        var newSnap = item.NewJson is not null ? JsonSerializer.Deserialize<AllocationRuleSnapshot>(item.NewJson) : null;

        // Created rule -> delete it
        if (oldSnap is null && newSnap is not null)
        {
            var res = await con.QuerySingleOrDefaultAsync<string?>("uspDeleteAllocationRule",
                new { iUserId = portfolioId, iRuleID = item.RecordId }, commandType: CommandType.StoredProcedure);
            return ProcResult.From(res, "Success");
        }

        // Edited, toggled, or deleted rule -> restore previous fields
        if (oldSnap is not null)
        {
            var restoreId = newSnap is null ? (int?)null : item.RecordId;
            var input = new AllocationRuleInput
            {
                RuleId = restoreId,
                Contains = oldSnap.Contains,
                ContainsAll = oldSnap.ContainsAll,
                NotContains = oldSnap.NotContains,
                Direction = oldSnap.Direction,
                AccountId = oldSnap.AccountId,
                Description = oldSnap.Description,
                SortOrder = oldSnap.SortOrder,
                TaxCodeId = oldSnap.TaxCodeId,
                AmountMin = oldSnap.AmountMin,
                AmountMax = oldSnap.AmountMax,
                IsActive = oldSnap.IsActive,
            };
            var row = await con.QuerySingleOrDefaultAsync<(string? Result, int? RuleId)>("uspSaveAllocationRule",
                AllocationRuleService.SaveParameters(portfolioId, input), commandType: CommandType.StoredProcedure);
            return ProcResult.From(row.Result, "Success", row.RuleId);
        }

        return ProcResult.Failed("Rule undo snapshot was empty.");
    }
}
