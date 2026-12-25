using Dapper;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;

namespace PortfolioManager.Core.BankFeeds;

/// <summary>Encrypts the saved Redbark key (the web app uses ASP.NET Data Protection).</summary>
public interface IBankFeedKeyProtector
{
    string Protect(string apiKey);

    /// <summary>Null when the key can't be read back (e.g. the server's encryption keys were lost).</summary>
    string? Unprotect(string protectedKey);
}

public sealed record BankFeedConnection(string Provider, string? KeyHint, bool Daily, bool ApplyRules, DateTime? LastChecked, string? LastResult);

/// <summary>A Redbark account and the ledger bank account it feeds (null = not linked).</summary>
public sealed record BankFeedAccount(string ExternalId, string Name, string? Currency, int? AccountId, DateOnly? ImportFrom, DateOnly? LastTransaction);

public sealed record BankFeedLink(string ExternalId, int? AccountId, DateOnly? ImportFrom);

public sealed record BankFeedResult(int Imported, int Allocated, IReadOnlyList<string> Notes, int AlreadyInLedger = 0,
    IReadOnlyList<BankFeedFailure>? Failures = null)
{
    public IReadOnlyList<BankFeedFailure> Failed => Failures ?? [];

    public string Summary =>
        (Imported == 0 ? "No new transactions." : $"Imported {Imported} new transaction{(Imported == 1 ? "" : "s")}" +
            (Allocated > 0 ? $", {Allocated} allocated by your rules." : "."))
        + (AlreadyInLedger > 0 ? $" Skipped {AlreadyInLedger} already in your ledger from a statement import." : "")
        + (Notes.Count > 0 ? " " + string.Join(" ", Notes) : "")
        + string.Concat(Failed.Select(f => " " + f.Sentence));
}

/// <summary>
/// One account that couldn't be synced. Reference is a short code that is also written to the site's error log with the
/// details (the exception itself is kept for that log, not shown).
/// </summary>
public sealed record BankFeedFailure(string Account, string Reason, string Reference, Exception? Error = null)
{
    public string Sentence => $"{Account}: not synced, {Reason} (reference {Reference}). Other accounts carried on.";

    public static string NewReference() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    /// <summary>A reason safe to show: Redbark's own message, or a plain one for anything else.</summary>
    public static string ReasonFor(Exception ex) => ex switch
    {
        RedbarkApiException r => r.Message.TrimEnd('.'),
        HttpRequestException => "Redbark couldn't be reached",
        TaskCanceledException => "Redbark took too long to answer",
        _ => "something went wrong on this site",
    };
}

/// <summary>Redbark's bank accounts as saved here, and a note on any accounts it has that were left out.</summary>
public sealed record BankFeedAccountsFound(IReadOnlyList<BankFeedAccount> Accounts, string? SkippedNote)
{
    public int Count => Accounts.Count;
}

/// <summary>
/// Bank feeds through Redbark: the user brings their own Redbark subscription and API key, links each Redbark
/// account to one of the portfolio's bank accounts, and new transactions come in through the same bank import as
/// a statement file (uspAddBankImportJournal), so allocation rules, matching and reconciliation work as usual.
/// Each Redbark transaction id is remembered, so a line is never imported twice.
/// </summary>
public sealed class BankFeedService(IDbConnectionFactory db, RedbarkApiClient api, IBankFeedKeyProtector protector,
    BankImportService imports, AllocationRuleService rules, ChartOfAccountsService chart)
{
    /// <summary>Days looked back past the newest imported transaction, for ones the bank posts late (ids stop repeats).</summary>
    public const int Overlap = 7;

    /// <summary>When nothing has been imported into the account, the feed starts this many days back.</summary>
    public const int DefaultHistoryDays = 90;

    public async Task<BankFeedConnection?> GetConnectionAsync(int portfolioId)
    {
        await using var con = db.Create();
        return await con.QuerySingleOrDefaultAsync<BankFeedConnection>("""
            SELECT strProvider AS Provider, strApiKeyHint AS KeyHint, bDaily AS Daily, bApplyRules AS ApplyRules,
                   dtmLastChecked AS LastChecked, strLastResult AS LastResult
            FROM tblBankFeedConnection WHERE iUserId = @portfolioId
            """, new { portfolioId });
    }

    /// <summary>Checks the key with Redbark, saves it encrypted and loads the accounts. Throws RedbarkApiException if Redbark refuses it.</summary>
    public async Task<BankFeedAccountsFound> ConnectAsync(int portfolioId, string apiKey, CancellationToken ct = default)
    {
        apiKey = apiKey.Trim();
        var found = await api.GetBankAccountsAsync(apiKey, ct);
        await using (var con = db.Create())
        {
            await con.ExecuteAsync("""
                IF EXISTS (SELECT 1 FROM tblBankFeedConnection WHERE iUserId = @portfolioId)
                    UPDATE tblBankFeedConnection SET strApiKeyProtected = @key, strApiKeyHint = @hint, strLastResult = NULL
                    WHERE iUserId = @portfolioId
                ELSE
                    INSERT INTO tblBankFeedConnection (iUserId, strApiKeyProtected, strApiKeyHint) VALUES (@portfolioId, @key, @hint)
                """, new { portfolioId, key = protector.Protect(apiKey), hint = KeyHint(apiKey) });
        }
        await SaveFoundAsync(portfolioId, found.Banking);
        return new BankFeedAccountsFound(await GetAccountsAsync(portfolioId), found.SkippedNote);
    }

    /// <summary>Asks Redbark again for the accounts, e.g. after linking another bank there.</summary>
    public async Task<BankFeedAccountsFound> RefreshAccountsAsync(int portfolioId, CancellationToken ct = default)
    {
        var key = await GetKeyAsync(portfolioId);
        var found = await api.GetBankAccountsAsync(key, ct);
        await SaveFoundAsync(portfolioId, found.Banking);
        return new BankFeedAccountsFound(await GetAccountsAsync(portfolioId), found.SkippedNote);
    }

    public async Task DisconnectAsync(int portfolioId)
    {
        await using var con = db.Create();
        // Linked accounts and the remembered transaction ids stay, so connecting again carries on without repeats
        await con.ExecuteAsync("DELETE FROM tblBankFeedConnection WHERE iUserId = @portfolioId", new { portfolioId });
    }

    public async Task SaveSettingsAsync(int portfolioId, bool daily, bool applyRules)
    {
        await using var con = db.Create();
        await con.ExecuteAsync("UPDATE tblBankFeedConnection SET bDaily = @daily, bApplyRules = @applyRules WHERE iUserId = @portfolioId",
            new { portfolioId, daily, applyRules });
    }

    public async Task<IReadOnlyList<BankFeedAccount>> GetAccountsAsync(int portfolioId)
    {
        await using var con = db.Create();
        var rows = await con.QueryAsync<AccountRow>("""
            SELECT strExternalAccountId AS ExternalId, strName AS Name, strCurrency AS Currency, iAccountID AS AccountId,
                   dtmImportFrom AS ImportFrom, dtmLastTransaction AS LastTransaction
            FROM tblBankFeedAccount WHERE iUserId = @portfolioId ORDER BY strName
            """, new { portfolioId });
        return rows.Select(r => new BankFeedAccount(r.ExternalId, r.Name ?? r.ExternalId, r.Currency, r.AccountId,
            r.ImportFrom is { } f ? DateOnly.FromDateTime(f) : null, r.LastTransaction is { } l ? DateOnly.FromDateTime(l) : null)).ToList();
    }

    /// <summary>
    /// The ledger accounts a feed can go into, cash accounts first, then credit cards, then loans, then the rest
    /// (see <see cref="BankFeedTargets"/>).
    /// </summary>
    public async Task<IReadOnlyList<BankFeedTarget>> GetTargetsAsync(int portfolioId)
    {
        var choices = await chart.GetImportAccountsAsync(portfolioId);
        var accounts = await chart.GetAccountsAsync(portfolioId);
        HashSet<int> loans;
        try
        {
            await using var con = db.Create();
            loans = (await con.QueryAsync<int>(
                "SELECT iAccountID FROM tblLoans WHERE iUserID = @portfolioId AND iAccountID IS NOT NULL", new { portfolioId })).ToHashSet();
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
        {
            loans = []; // the loans-in-ledger migrations haven't been run
        }
        return BankFeedTargets.Order(choices, accounts, loans);
    }

    /// <summary>Saves which ledger bank account each Redbark account feeds. Returns an error, or null.</summary>
    public async Task<string?> SaveLinksAsync(int portfolioId, IReadOnlyList<BankFeedLink> links)
    {
        var allowed = (await chart.GetImportAccountsAsync(portfolioId)).Select(a => a.AccountId).ToHashSet();
        var known = (await GetAccountsAsync(portfolioId)).ToDictionary(a => a.ExternalId);
        if (links.Any(l => l.AccountId is { } id && !allowed.Contains(id)))
            return "Pick one of this portfolio's bank accounts.";
        if (links.Where(l => l.AccountId is not null).GroupBy(l => l.AccountId).Any(g => g.Count() > 1))
            return "Two Redbark accounts can't feed the same bank account.";

        await using var con = db.Create();
        foreach (var link in links.Where(l => known.ContainsKey(l.ExternalId)))
        {
            var from = link.AccountId is { } id ? link.ImportFrom ?? await DefaultStartAsync(portfolioId, id) : link.ImportFrom;
            await con.ExecuteAsync("""
                UPDATE tblBankFeedAccount SET iAccountID = @AccountId, dtmImportFrom = @from
                WHERE iUserId = @portfolioId AND strExternalAccountId = @ExternalId
                """, new { portfolioId, link.ExternalId, link.AccountId, from = from?.ToDateTime(TimeOnly.MinValue) });
        }
        return null;
    }

    /// <summary>The day after the newest line already imported into the bank account, or 90 days back if there is none.</summary>
    public async Task<DateOnly> DefaultStartAsync(int portfolioId, int bankAccountId)
    {
        await using var con = db.Create();
        var newest = await con.QuerySingleOrDefaultAsync<DateTime?>("""
            SELECT MAX(J.dtmTransactionDate) FROM tblJournal J
            JOIN tblJournalLines JL ON JL.iJournalID = J.iJournalID
            WHERE J.iUserID = @portfolioId AND J.strSourceModule = 'BankImport' AND JL.iAccountID = @bankAccountId
            """, new { portfolioId, bankAccountId });
        return StartDate(newest is { } d ? DateOnly.FromDateTime(d) : null, DateOnly.FromDateTime(DateTime.Today));
    }

    public static DateOnly StartDate(DateOnly? newestImported, DateOnly today) =>
        newestImported is { } d ? d.AddDays(1) : today.AddDays(-DefaultHistoryDays);

    /// <summary>The date range to ask Redbark for: from the start date, or a week before the newest line already fed in.</summary>
    public static (DateOnly From, DateOnly To) Window(DateOnly importFrom, DateOnly? lastTransaction, DateOnly today)
    {
        var from = lastTransaction is { } last && last.AddDays(-Overlap) > importFrom ? last.AddDays(-Overlap) : importFrom;
        return (from > today ? today : from, today);
    }

    /// <summary>
    /// What to import: posted transactions on or after the start date, in the account's currency, not seen before.
    /// Returns the lines and a count of foreign-currency ones left out (those need entering by hand).
    /// </summary>
    public static (List<RedbarkTransaction> New, int Foreign) PickNew(IEnumerable<RedbarkTransaction> fetched, DateOnly importFrom,
        string? accountCurrency, IReadOnlySet<string> seen)
    {
        var picked = new List<RedbarkTransaction>();
        var foreign = 0;
        foreach (var t in fetched)
        {
            // Banks put $0 notices (e.g. a rate change) on loan accounts; there's nothing to post, and the import refuses them
            if (t.Amount == 0)
                continue;
            if (!t.Posted || t.Date < importFrom || seen.Contains(t.Id) || picked.Any(p => p.Id == t.Id))
                continue;
            if (accountCurrency is { Length: > 0 } && !string.Equals(t.Currency, accountCurrency, StringComparison.OrdinalIgnoreCase))
            {
                foreign++;
                continue;
            }
            picked.Add(t);
        }
        return (picked, foreign);
    }

    /// <summary>Longest date range asked of Redbark in one go, so a long catch-up stays under its 5,000-row cap.</summary>
    public const int ChunkDays = 90;

    /// <summary>
    /// Pulls new transactions for every linked account (or just <paramref name="externalAccountId"/>) into the bank import,
    /// then runs the allocation rules. With <paramref name="since"/>, it goes back to that date instead of carrying on from
    /// the newest line, and moves an account's start date back to it if it was later. Lines already fed in are never
    /// imported again, and lines already in the ledger from a statement file (same day and amount) are skipped.
    /// </summary>
    public async Task<BankFeedResult> SyncAsync(int portfolioId, CancellationToken ct = default) => await SyncAsync(portfolioId, null, null, ct);

    public async Task<BankFeedResult> SyncAsync(int portfolioId, DateOnly? since, string? externalAccountId, CancellationToken ct = default)
    {
        var connection = await GetConnectionAsync(portfolioId) ?? throw new RedbarkApiException("Bank feeds aren't connected for this portfolio.");
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (since > today)
            throw new RedbarkApiException("The date to go back to can't be in the future.");
        var linked = (await GetAccountsAsync(portfolioId)).Where(a => a.AccountId is not null).ToList();
        if (externalAccountId is not null)
        {
            linked = linked.Where(a => a.ExternalId == externalAccountId).ToList();
            if (linked.Count == 0)
                throw new RedbarkApiException("That Redbark account isn't linked to a bank account here. Link it first.");
        }
        var key = await GetKeyAsync(portfolioId);
        var notes = new List<string>();
        var imported = 0;
        var skipped = 0;

        await using (var con = db.Create())
        {
            // Forget transactions whose import batch was deleted, so they come in again
            await con.ExecuteAsync("""
                DELETE F FROM tblBankFeedTransaction F
                WHERE F.iUserId = @portfolioId
                  AND NOT EXISTS (SELECT 1 FROM tblJournal J WHERE J.iUserID = @portfolioId AND J.strBatchID = F.strBatchID)
                """, new { portfolioId });
        }

        var failures = new List<BankFeedFailure>();
        var batches = new List<string>();
        foreach (var account in linked)
        {
            try
            {
                imported += await SyncAccountAsync(account);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (LockedPeriodService.IsLockError(ex))
            {
                notes.Add($"{account.Name}: some transactions fall in a locked period, so none were imported. Move the start date or unlock the period.");
            }
            catch (Exception ex)
            {
                // One account's problem doesn't stop the others; each account's import is its own transaction
                failures.Add(new BankFeedFailure(account.Name, BankFeedFailure.ReasonFor(ex), BankFeedFailure.NewReference(), ex));
            }
        }

        async Task<int> SyncAccountAsync(BankFeedAccount account)
        {
            var importFrom = account.ImportFrom ?? await DefaultStartAsync(portfolioId, account.AccountId!.Value);
            if (since is { } back && back < importFrom)
            {
                importFrom = back;
                await using var con = db.Create();
                await con.ExecuteAsync("""
                    UPDATE tblBankFeedAccount SET dtmImportFrom = @back
                    WHERE iUserId = @portfolioId AND strExternalAccountId = @ExternalId
                    """, new { portfolioId, account.ExternalId, back = back.ToDateTime(TimeOnly.MinValue) });
            }
            var (from, to) = since is { } s ? (s, today) : Window(importFrom, account.LastTransaction, today);
            var fetched = new List<RedbarkTransaction>();
            foreach (var (f, t) in Chunks(from, to, ChunkDays))
                fetched.AddRange(await api.GetTransactionsAsync(key, account.ExternalId, f, t, ct));

            HashSet<string> seen;
            await using (var con = db.Create())
                seen = (await con.QueryAsync<string>("""
                    SELECT strExternalId FROM tblBankFeedTransaction
                    WHERE iUserId = @portfolioId AND strExternalAccountId = @ExternalId AND dtmDate >= @from
                    """, new { portfolioId, account.ExternalId, from = from.ToDateTime(TimeOnly.MinValue) })).ToHashSet();

            var (fresh, foreign) = PickNew(fetched, importFrom, account.Currency, seen);
            if (fresh.Count > 0)
            {
                var before = fresh.Count;
                fresh = SkipAlreadyInLedger(fresh, await GetStatementLinesAsync(portfolioId, account.AccountId!.Value, fresh.Min(t => t.Date), to));
                skipped += before - fresh.Count;
            }
            if (foreign > 0)
                notes.Add($"{account.Name}: {foreign} foreign-currency transaction{(foreign == 1 ? " was" : "s were")} left out; enter {(foreign == 1 ? "it" : "them")} by hand.");
            if (fresh.Count == 0)
                return 0;

            {
                await imports.ImportAsync(portfolioId, account.AccountId!.Value, fresh.Select(t => t.ToBankTransaction()).ToList(),
                    async (c, tx, batchId) =>
                    {
                        batches.Add(batchId);
                        foreach (var t in fresh)
                            await c.ExecuteAsync("""
                                INSERT INTO tblBankFeedTransaction (iUserId, strExternalId, strExternalAccountId, dtmDate, strBatchID)
                                VALUES (@portfolioId, @Id, @ExternalId, @date, @batchId)
                                """, new { portfolioId, t.Id, account.ExternalId, date = t.Date.ToDateTime(TimeOnly.MinValue), batchId }, tx);
                        await c.ExecuteAsync("""
                            UPDATE tblBankFeedAccount SET dtmLastTransaction = @last
                            WHERE iUserId = @portfolioId AND strExternalAccountId = @ExternalId
                              AND (dtmLastTransaction IS NULL OR dtmLastTransaction < @last)
                            """, new { portfolioId, account.ExternalId, last = fresh.Max(t => t.Date).ToDateTime(TimeOnly.MinValue) }, tx);
                    });
                return fresh.Count;
            }
        }

        var allocated = 0;
        if (imported > 0 && connection.ApplyRules)
        {
            try
            {
                // Only this sync's new lines: lines left uncoded on purpose stay uncoded
                allocated = (await rules.ApplyAsync(portfolioId, source: "BankFeed", onlyBatches: batches)).Allocated;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(new BankFeedFailure("Rules", "the new transactions were imported but your rules couldn't be applied; apply them from the Rules page",
                    BankFeedFailure.NewReference(), ex));
            }
        }

        var result = new BankFeedResult(imported, allocated, notes, skipped, failures);
        await RecordAsync(portfolioId, result.Summary);
        return result;
    }

    /// <summary>The range split into pieces of at most <paramref name="days"/> days, oldest first.</summary>
    public static IEnumerable<(DateOnly From, DateOnly To)> Chunks(DateOnly from, DateOnly to, int days)
    {
        for (var start = from; start <= to; start = start.AddDays(days))
        {
            var end = start.AddDays(days - 1);
            yield return (start, end > to ? to : end);
        }
    }

    /// <summary>
    /// Leaves out feed lines whose day and amount match a line already in the account from a statement file, one for one
    /// (two identical coffees on a day need two lines in the ledger to both be skipped).
    /// </summary>
    public static List<RedbarkTransaction> SkipAlreadyInLedger(IEnumerable<RedbarkTransaction> fresh, IEnumerable<(DateOnly Date, decimal Amount)> existing)
    {
        var left = existing.GroupBy(e => e).ToDictionary(g => g.Key, g => g.Count());
        var keep = new List<RedbarkTransaction>();
        foreach (var t in fresh)
        {
            var k = (t.Date, t.Amount);
            if (left.TryGetValue(k, out var n) && n > 0)
                left[k] = n - 1;
            else
                keep.Add(t);
        }
        return keep;
    }

    /// <summary>Bank-import lines in the account between the dates that didn't come from the feed (i.e. from statement files).</summary>
    private async Task<IReadOnlyList<(DateOnly Date, decimal Amount)>> GetStatementLinesAsync(int portfolioId, int bankAccountId, DateOnly from, DateOnly to)
    {
        await using var con = db.Create();
        var rows = await con.QueryAsync<(DateTime Date, decimal Amount)>("""
            SELECT J.dtmTransactionDate, CAST(JL.dblDebit - JL.dblCredit AS DECIMAL(19,4))
            FROM tblJournal J
            JOIN tblJournalLines JL ON JL.iJournalID = J.iJournalID
            WHERE J.iUserID = @portfolioId AND J.strSourceModule = 'BankImport' AND JL.iAccountID = @bankAccountId
              AND J.dtmTransactionDate >= @from AND J.dtmTransactionDate < DATEADD(DAY, 1, @to)
              AND NOT EXISTS (SELECT 1 FROM tblBankFeedTransaction F WHERE F.iUserId = @portfolioId AND F.strBatchID = J.strBatchID)
            """, new { portfolioId, bankAccountId, from = from.ToDateTime(TimeOnly.MinValue), to = to.ToDateTime(TimeOnly.MinValue) });
        return rows.Select(r => (DateOnly.FromDateTime(r.Date), r.Amount)).ToList();
    }

    /// <summary>Portfolios with the daily feed on whose last run was 20 hours or more ago (or never).</summary>
    public async Task<IReadOnlyList<int>> GetDueAsync(DateTime utcNow)
    {
        await using var con = db.Create();
        return (await con.QueryAsync<int>("""
            SELECT C.iUserId FROM tblBankFeedConnection C
            WHERE C.bDaily = 1 AND (C.dtmLastChecked IS NULL OR C.dtmLastChecked <= @due)
              AND EXISTS (SELECT 1 FROM tblBankFeedAccount A WHERE A.iUserId = C.iUserId AND A.iAccountID IS NOT NULL)
            """, new { due = utcNow.AddHours(-20) })).ToList();
    }

    public Task RecordFailureAsync(int portfolioId, string message) => RecordAsync(portfolioId, "Failed: " + message);

    private async Task RecordAsync(int portfolioId, string result)
    {
        await using var con = db.Create();
        await con.ExecuteAsync("UPDATE tblBankFeedConnection SET dtmLastChecked = SYSUTCDATETIME(), strLastResult = @result WHERE iUserId = @portfolioId",
            new { portfolioId, result = result.Length > 1000 ? result[..1000] : result });
    }

    private async Task<string> GetKeyAsync(int portfolioId)
    {
        await using var con = db.Create();
        var stored = await con.QuerySingleOrDefaultAsync<string?>(
            "SELECT strApiKeyProtected FROM tblBankFeedConnection WHERE iUserId = @portfolioId", new { portfolioId });
        return (stored is null ? null : protector.Unprotect(stored))
               ?? throw new RedbarkApiException("The saved Redbark key can't be read on this server. Paste it again.");
    }

    private async Task SaveFoundAsync(int portfolioId, IReadOnlyList<RedbarkAccount> found)
    {
        await using var con = db.Create();
        foreach (var a in found)
            await con.ExecuteAsync("""
                IF EXISTS (SELECT 1 FROM tblBankFeedAccount WHERE iUserId = @portfolioId AND strExternalAccountId = @Id)
                    UPDATE tblBankFeedAccount SET strName = @Name, strCurrency = @Currency
                    WHERE iUserId = @portfolioId AND strExternalAccountId = @Id
                ELSE
                    INSERT INTO tblBankFeedAccount (iUserId, strExternalAccountId, strName, strCurrency) VALUES (@portfolioId, @Id, @Name, @Currency)
                """, new { portfolioId, a.Id, Name = a.Name.Length > 300 ? a.Name[..300] : a.Name, a.Currency });
    }

    public static string KeyHint(string apiKey) => apiKey.Length > 4 ? "…" + apiKey[^4..] : "…";

    private sealed class AccountRow
    {
        public string ExternalId { get; set; } = "";
        public string? Name { get; set; }
        public string? Currency { get; set; }
        public int? AccountId { get; set; }
        public DateTime? ImportFrom { get; set; }
        public DateTime? LastTransaction { get; set; }
    }
}
