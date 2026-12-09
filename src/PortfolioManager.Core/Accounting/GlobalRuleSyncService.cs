using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.Data.SqlClient;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Exports;

namespace PortfolioManager.Core.Accounting;

/// <summary>
/// Portable JSON sync format shared between Share Portfolio Manager (Practice rules)
/// and EzyAcc (Global rules, iCompanyId = 0). Strictly contains generic merchant rules —
/// never any client/portfolio-specific data.
/// </summary>
public sealed record GlobalRuleSyncBundle(
    string Format,
    string SchemaVersion,
    string SourceApp,
    DateTime ExportedAtUtc,
    IReadOnlyList<GlobalRuleSyncEntry> Rules);

public sealed record GlobalRuleSyncEntry(
    string RuleUid,
    IReadOnlyList<string> Words,
    IReadOnlyList<string> NotWords,
    string Direction,
    string? ExternalGlCode,
    int? AccountNumber,
    string? AccountName,
    string? TaxCode,
    decimal? AmountMin,
    decimal? AmountMax,
    int Weight,
    string? Comment,
    string? SupplierAbn,
    decimal PersonalUsePct,
    bool Active,
    DateTime? UpdatedAtUtc);

/// <summary>Saved mapping from an external GL code (e.g. EzyAcc / HandiLedger) to an SPM account number and tax code.</summary>
public sealed record PracticeRuleAccountMap(
    int MapId,
    int OwnerLoginId,
    string ExternalGlCode,
    int AccountNumber,
    string? AccountName,
    string? TaxCode,
    DateTime UpdatedUtc);

public static class RuleSyncAction
{
    public const string New = "New";
    public const string Update = "Update";
    public const string Conflict = "Conflict";
    public const string Unchanged = "Unchanged";
    public const string Unmapped = "Unmapped";
}

public sealed record RuleSyncPreviewItem(
    string Action,
    GlobalRuleSyncEntry Incoming,
    int? ExistingRuleId,
    int? ResolvedAccountNumber,
    string? ResolvedAccountName,
    string? ResolvedTaxCode,
    string? ResolvedVia,
    IReadOnlyList<string> Changes,
    string? Reason);

public sealed record UnmappedGlCodeSummary(
    string ExternalGlCode,
    string? SampleAccountName,
    int RuleCount);

public sealed record RuleSyncPreview(
    string SourceApp,
    DateTime ExportedAtUtc,
    int NewCount,
    int UpdateCount,
    int ConflictCount,
    int UnchangedCount,
    int UnmappedCount,
    IReadOnlyList<RuleSyncPreviewItem> Items,
    IReadOnlyList<UnmappedGlCodeSummary> UnmappedGlCodes);

public sealed record RuleSyncApplyResult(
    int Created,
    int Updated,
    int ConflictsSkipped,
    int ConflictsOverwritten,
    int Unchanged,
    int UnmappedSkipped,
    IReadOnlyList<string> Errors);

/// <summary>
/// Exports, previews and imports shared global/practice bank allocation rules between
/// Share Portfolio Manager and EzyAcc using a stable ruleUid + canonical keyword signature
/// and a saved GL-code-to-account-number mapping table.
/// </summary>
public sealed class GlobalRuleSyncService(
    IDbConnectionFactory db,
    AllocationRuleService rules,
    ChartOfAccountsService? chart = null,
    LedgerExportService? ledgerExport = null)
{
    public const string SyncFormat = "bank-allocation-rules-sync";
    public const string CurrentSchemaVersion = "1.0";
    public const string AppName = "SharePortfolioManager";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>EzyAcc stores unbounded amounts using sentinel values (-9999999.99 / 99999999.99).</summary>
    public static decimal? NormaliseBound(decimal? value, bool isMin)
    {
        if (value is null)
            return null;
        if (isMin && value.Value <= -9_999_000m)
            return null;
        if (!isMin && value.Value >= 99_999_000m)
            return null;
        if (isMin && value.Value < 0m)
            return null;
        return Math.Round(value.Value, 2);
    }

    public static string NormaliseDirection(string? direction) =>
        direction?.Trim() switch
        {
            var d when string.Equals(d, RuleDirection.Deposit, StringComparison.OrdinalIgnoreCase) => RuleDirection.Deposit,
            var d when string.Equals(d, RuleDirection.Withdrawal, StringComparison.OrdinalIgnoreCase) => RuleDirection.Withdrawal,
            _ => RuleDirection.Any,
        };

    public static IReadOnlyList<string> NormaliseTerms(IEnumerable<string>? terms, int maxCount = AllocationRule.MaxWords)
    {
        if (terms is null)
            return [];
        var result = new List<string>(maxCount);
        foreach (var raw in terms)
        {
            var cleaned = AllocationRule.Normalise(raw);
            if (cleaned.Length > 0 && !result.Any(x => x.Equals(cleaned, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(cleaned);
                if (result.Count >= maxCount)
                    break;
            }
        }
        return result;
    }

    /// <summary>
    /// Canonical keyword + amount + direction signature identical to EzyAcc's rulesSync.ts,
    /// used as a fallback match when syncing pre-existing rules that don't share a ruleUid yet.
    /// </summary>
    public static string BuildSignature(
        string direction,
        IEnumerable<string> words,
        IEnumerable<string> notWords,
        decimal? amountMin,
        decimal? amountMax)
    {
        var dir = NormaliseDirection(direction);
        var inc = string.Join("|", NormaliseTerms(words).Select(w => w.ToUpperInvariant()).OrderBy(w => w, StringComparer.Ordinal));
        var exc = string.Join("|", NormaliseTerms(notWords).Select(w => w.ToUpperInvariant()).OrderBy(w => w, StringComparer.Ordinal));
        var min = NormaliseBound(amountMin, isMin: true)?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        var max = NormaliseBound(amountMax, isMin: false)?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        return $"{dir}:{inc}::NOT:{exc}::AMT:{min}..{max}";
    }

    public static GlobalRuleSyncBundle BuildExportBundle(
        IReadOnlyList<PracticeAllocationRule> practiceRules,
        IReadOnlyList<PracticeRuleAccountMap> accountMaps,
        IReadOnlyDictionary<int, string>? handiLedgerCodeByAccountNumber = null,
        DateTime? exportedAtUtc = null)
    {
        var glByAccount = accountMaps
            .GroupBy(m => m.AccountNumber)
            .ToDictionary(g => g.Key, g => g.OrderBy(m => m.ExternalGlCode, StringComparer.Ordinal).First().ExternalGlCode);

        var entries = new List<GlobalRuleSyncEntry>(practiceRules.Count);
        foreach (var r in practiceRules)
        {
            var words = AllocationRule.ParseTerms(r.Contains, r.ContainsAll);
            if (words.Count == 0)
                continue;
            var notWords = AllocationRule.ParseTerms(null, r.NotContains);
            var extGl = !string.IsNullOrWhiteSpace(r.ExternalGlCode)
                ? r.ExternalGlCode.Trim()
                : glByAccount.TryGetValue(r.AccountNumber, out var mappedGl)
                    ? mappedGl
                    : handiLedgerCodeByAccountNumber is not null && handiLedgerCodeByAccountNumber.TryGetValue(r.AccountNumber, out var hl)
                        ? hl
                        : null;

            entries.Add(new GlobalRuleSyncEntry(
                RuleUid: string.IsNullOrWhiteSpace(r.RuleUid) ? Guid.NewGuid().ToString("D") : r.RuleUid.Trim().ToLowerInvariant(),
                Words: words,
                NotWords: notWords,
                Direction: NormaliseDirection(r.Direction),
                ExternalGlCode: extGl,
                AccountNumber: r.AccountNumber > 0 ? r.AccountNumber : null,
                AccountName: r.AccountName,
                TaxCode: r.TaxCode,
                AmountMin: NormaliseBound(r.AmountMin, isMin: true),
                AmountMax: NormaliseBound(r.AmountMax, isMin: false),
                Weight: r.SortOrder,
                Comment: r.Description,
                SupplierAbn: r.SupplierAbn,
                PersonalUsePct: Math.Clamp(r.PersonalUsePct, 0m, 100m),
                Active: r.IsActive,
                UpdatedAtUtc: r.UpdatedUtc is { } u ? DateTime.SpecifyKind(u, DateTimeKind.Utc) : null));
        }

        return new GlobalRuleSyncBundle(
            SyncFormat,
            CurrentSchemaVersion,
            AppName,
            exportedAtUtc ?? DateTime.UtcNow,
            entries);
    }

    public static string SerializeBundle(GlobalRuleSyncBundle bundle) =>
        JsonSerializer.Serialize(bundle, JsonOpts);

    public static (GlobalRuleSyncBundle? Bundle, string? Error) ParseBundle(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, "Upload or paste a rules sync JSON file first.");
        try
        {
            var raw = JsonSerializer.Deserialize<GlobalRuleSyncBundle>(json, JsonOpts);
            if (raw is null)
                return (null, "The JSON file was empty.");
            if (!string.IsNullOrWhiteSpace(raw.Format) && !string.Equals(raw.Format, SyncFormat, StringComparison.OrdinalIgnoreCase))
                return (null, $"Unexpected file format \"{raw.Format}\". Expected \"{SyncFormat}\".");
            if (raw.Rules is null || raw.Rules.Count == 0)
                return (null, "No rules were found in the sync file.");

            var cleaned = new List<GlobalRuleSyncEntry>(raw.Rules.Count);
            foreach (var r in raw.Rules)
            {
                var words = NormaliseTerms(r.Words);
                if (words.Count == 0)
                    continue;
                var notWords = NormaliseTerms(r.NotWords);
                var uid = string.IsNullOrWhiteSpace(r.RuleUid) ? Guid.NewGuid().ToString("D") : r.RuleUid.Trim().ToLowerInvariant();
                if (uid.Length > 36)
                    uid = uid[..36];

                cleaned.Add(new GlobalRuleSyncEntry(
                    RuleUid: uid,
                    Words: words,
                    NotWords: notWords,
                    Direction: NormaliseDirection(r.Direction),
                    ExternalGlCode: string.IsNullOrWhiteSpace(r.ExternalGlCode) ? null : r.ExternalGlCode.Trim(),
                    AccountNumber: r.AccountNumber is > 0 ? r.AccountNumber : null,
                    AccountName: string.IsNullOrWhiteSpace(r.AccountName) ? null : r.AccountName.Trim(),
                    TaxCode: string.IsNullOrWhiteSpace(r.TaxCode) ? null : r.TaxCode.Trim().ToUpperInvariant(),
                    AmountMin: NormaliseBound(r.AmountMin, isMin: true),
                    AmountMax: NormaliseBound(r.AmountMax, isMin: false),
                    Weight: r.Weight,
                    Comment: string.IsNullOrWhiteSpace(r.Comment) ? null : r.Comment.Trim(),
                    SupplierAbn: string.IsNullOrWhiteSpace(r.SupplierAbn) ? null : r.SupplierAbn.Trim(),
                    PersonalUsePct: Math.Clamp(r.PersonalUsePct, 0m, 100m),
                    Active: r.Active,
                    UpdatedAtUtc: r.UpdatedAtUtc is { } u ? DateTime.SpecifyKind(u, DateTimeKind.Utc) : null));
            }

            if (cleaned.Count == 0)
                return (null, "None of the rules in the sync file had valid match words.");

            return (new GlobalRuleSyncBundle(
                SyncFormat,
                string.IsNullOrWhiteSpace(raw.SchemaVersion) ? CurrentSchemaVersion : raw.SchemaVersion,
                string.IsNullOrWhiteSpace(raw.SourceApp) ? "External" : raw.SourceApp,
                raw.ExportedAtUtc == default ? DateTime.UtcNow : DateTime.SpecifyKind(raw.ExportedAtUtc, DateTimeKind.Utc),
                cleaned), null);
        }
        catch (JsonException ex)
        {
            return (null, $"Could not read the JSON file: {ex.Message}");
        }
    }

    /// <summary>Pure dry-run preview of importing a sync bundle into SPM practice rules.</summary>
    public static RuleSyncPreview PreviewImport(
        GlobalRuleSyncBundle bundle,
        IReadOnlyList<PracticeAllocationRule> existingRules,
        IReadOnlyList<PracticeRuleAccountMap> accountMaps,
        IReadOnlyList<AccountChoice>? portfolioAccounts = null,
        IReadOnlyDictionary<string, (int AccountNumber, string? AccountName, string? TaxCode)>? handiLedgerFallback = null)
    {
        var existingByUid = new Dictionary<string, PracticeAllocationRule>(StringComparer.OrdinalIgnoreCase);
        var existingBySig = new Dictionary<string, PracticeAllocationRule>(StringComparer.Ordinal);
        foreach (var r in existingRules)
        {
            if (!string.IsNullOrWhiteSpace(r.RuleUid) && !existingByUid.ContainsKey(r.RuleUid))
                existingByUid[r.RuleUid.Trim()] = r;
            var sig = BuildSignature(
                r.Direction,
                AllocationRule.ParseTerms(r.Contains, r.ContainsAll),
                AllocationRule.ParseTerms(null, r.NotContains),
                r.AmountMin,
                r.AmountMax);
            if (!existingBySig.ContainsKey(sig))
                existingBySig[sig] = r;
        }

        var mapByGl = accountMaps
            .GroupBy(m => m.ExternalGlCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var portfolioByNumber = new Dictionary<int, string>();
        if (portfolioAccounts is not null)
        {
            foreach (var a in portfolioAccounts)
            {
                if (AllocationRuleService.TryParseAccountNumber(a.DisplayName) is { } num && !portfolioByNumber.ContainsKey(num))
                {
                    var name = a.DisplayName.Contains(" - ") ? a.DisplayName[(a.DisplayName.IndexOf(" - ") + 3)..] : a.DisplayName;
                    portfolioByNumber[num] = name;
                }
            }
        }

        var items = new List<RuleSyncPreviewItem>(bundle.Rules.Count);
        var unmappedTracker = new Dictionary<string, (string? SampleName, int Count)>(StringComparer.OrdinalIgnoreCase);

        foreach (var inc in bundle.Rules)
        {
            var (acctNum, acctName, taxCode, via) = ResolveAccount(inc, mapByGl, portfolioByNumber, handiLedgerFallback);

            PracticeAllocationRule? match = null;
            if (!string.IsNullOrWhiteSpace(inc.RuleUid) && existingByUid.TryGetValue(inc.RuleUid, out var byUid))
                match = byUid;
            else
            {
                var sig = BuildSignature(inc.Direction, inc.Words, inc.NotWords, inc.AmountMin, inc.AmountMax);
                if (existingBySig.TryGetValue(sig, out var bySig))
                    match = bySig;
            }

            if (acctNum is null or <= 0)
            {
                var codeKey = !string.IsNullOrWhiteSpace(inc.ExternalGlCode) ? inc.ExternalGlCode.Trim() : "(no GL code)";
                if (unmappedTracker.TryGetValue(codeKey, out var cur))
                    unmappedTracker[codeKey] = (cur.SampleName ?? inc.AccountName, cur.Count + 1);
                else
                    unmappedTracker[codeKey] = (inc.AccountName, 1);

                items.Add(new RuleSyncPreviewItem(
                    RuleSyncAction.Unmapped,
                    inc,
                    match?.RuleId,
                    null,
                    null,
                    null,
                    null,
                    [],
                    $"Map external GL code \"{codeKey}\" to an SPM account number first."));
                continue;
            }

            if (match is null)
            {
                items.Add(new RuleSyncPreviewItem(
                    RuleSyncAction.New,
                    inc,
                    null,
                    acctNum,
                    acctName,
                    taxCode,
                    via,
                    ["New rule"],
                    null));
                continue;
            }

            var changes = DescribeDifferences(match, inc, acctNum.Value, taxCode);
            if (changes.Count == 0)
            {
                items.Add(new RuleSyncPreviewItem(
                    RuleSyncAction.Unchanged,
                    inc,
                    match.RuleId,
                    acctNum,
                    acctName,
                    taxCode,
                    via,
                    [],
                    "Already up to date."));
                continue;
            }

            var isConflict = match.UpdatedUtc is { } localUtc
                && inc.UpdatedAtUtc is { } incUtc
                && localUtc > incUtc.AddSeconds(2);

            items.Add(new RuleSyncPreviewItem(
                isConflict ? RuleSyncAction.Conflict : RuleSyncAction.Update,
                inc,
                match.RuleId,
                acctNum,
                acctName,
                taxCode,
                via,
                changes,
                isConflict
                    ? $"Local rule #{match.RuleId} was updated more recently ({match.UpdatedUtc:yyyy-MM-dd HH:mm} UTC vs {inc.UpdatedAtUtc:yyyy-MM-dd HH:mm} UTC)."
                    : $"Updates practice rule #{match.RuleId}."));
        }

        var unmappedList = unmappedTracker
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new UnmappedGlCodeSummary(kv.Key, kv.Value.SampleName, kv.Value.Count))
            .ToList();

        return new RuleSyncPreview(
            bundle.SourceApp,
            bundle.ExportedAtUtc,
            items.Count(i => i.Action == RuleSyncAction.New),
            items.Count(i => i.Action == RuleSyncAction.Update),
            items.Count(i => i.Action == RuleSyncAction.Conflict),
            items.Count(i => i.Action == RuleSyncAction.Unchanged),
            items.Count(i => i.Action == RuleSyncAction.Unmapped),
            items,
            unmappedList);
    }

    private static (int? AccountNumber, string? AccountName, string? TaxCode, string? Via) ResolveAccount(
        GlobalRuleSyncEntry inc,
        IReadOnlyDictionary<string, PracticeRuleAccountMap> mapByGl,
        IReadOnlyDictionary<int, string> portfolioByNumber,
        IReadOnlyDictionary<string, (int AccountNumber, string? AccountName, string? TaxCode)>? handiLedgerFallback)
    {
        var ext = inc.ExternalGlCode?.Trim();
        if (!string.IsNullOrEmpty(ext))
        {
            if (mapByGl.TryGetValue(ext, out var exactMap))
                return (exactMap.AccountNumber, exactMap.AccountName ?? inc.AccountName, exactMap.TaxCode ?? inc.TaxCode, $"Saved map ({ext})");

            if (ext.Length > 4 && mapByGl.TryGetValue(ext[..4], out var prefixMap))
                return (prefixMap.AccountNumber, prefixMap.AccountName ?? inc.AccountName, prefixMap.TaxCode ?? inc.TaxCode, $"Saved 4-digit map ({ext[..4]})");
        }

        if (inc.AccountNumber is { } num and > 0)
        {
            var name = portfolioByNumber.TryGetValue(num, out var pn) ? pn : inc.AccountName;
            return (num, name, inc.TaxCode, "Direct account number");
        }

        if (!string.IsNullOrEmpty(ext) && handiLedgerFallback is not null)
        {
            if (handiLedgerFallback.TryGetValue(ext, out var hl))
                return (hl.AccountNumber, hl.AccountName ?? inc.AccountName, hl.TaxCode ?? inc.TaxCode, $"HandiLedger export map ({ext})");
            if (ext.Length > 4 && handiLedgerFallback.TryGetValue(ext[..4], out var hl4))
                return (hl4.AccountNumber, hl4.AccountName ?? inc.AccountName, hl4.TaxCode ?? inc.TaxCode, $"HandiLedger 4-digit map ({ext[..4]})");
        }

        if (!string.IsNullOrEmpty(ext) && int.TryParse(ext, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && portfolioByNumber.TryGetValue(parsed, out var directName))
        {
            return (parsed, directName, inc.TaxCode, "Matching portfolio account number");
        }

        return (null, null, null, null);
    }

    private static IReadOnlyList<string> DescribeDifferences(
        PracticeAllocationRule existing,
        GlobalRuleSyncEntry incoming,
        int resolvedAccountNumber,
        string? resolvedTaxCode)
    {
        var diffs = new List<string>();
        var exInc = AllocationRule.ParseTerms(existing.Contains, existing.ContainsAll);
        var inInc = NormaliseTerms(incoming.Words);
        if (!TermsEqual(exInc, inInc))
            diffs.Add($"Words: {string.Join(" + ", exInc)} → {string.Join(" + ", inInc)}");

        var exExc = AllocationRule.ParseTerms(null, existing.NotContains);
        var inExc = NormaliseTerms(incoming.NotWords);
        if (!TermsEqual(exExc, inExc))
            diffs.Add($"NOT words: {(exExc.Count == 0 ? "(none)" : string.Join(", ", exExc))} → {(inExc.Count == 0 ? "(none)" : string.Join(", ", inExc))}");

        if (!string.Equals(NormaliseDirection(existing.Direction), NormaliseDirection(incoming.Direction), StringComparison.OrdinalIgnoreCase))
            diffs.Add($"Direction: {existing.Direction} → {incoming.Direction}");

        if (existing.AccountNumber != resolvedAccountNumber)
            diffs.Add($"Account: #{existing.AccountNumber} → #{resolvedAccountNumber}");

        if (!string.Equals(existing.TaxCode ?? "", resolvedTaxCode ?? "", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(resolvedTaxCode))
            diffs.Add($"Tax: {existing.TaxCode ?? "(none)"} → {resolvedTaxCode}");

        if (NormaliseBound(existing.AmountMin, true) != NormaliseBound(incoming.AmountMin, true)
            || NormaliseBound(existing.AmountMax, false) != NormaliseBound(incoming.AmountMax, false))
            diffs.Add("Amount range");

        if (existing.IsActive != incoming.Active)
            diffs.Add(incoming.Active ? "Status: Paused → Active" : "Status: Active → Paused");

        if (!string.Equals(existing.SupplierAbn ?? "", incoming.SupplierAbn ?? "", StringComparison.OrdinalIgnoreCase))
            diffs.Add("Supplier ABN");

        if (existing.PersonalUsePct != incoming.PersonalUsePct)
            diffs.Add($"Personal use: {existing.PersonalUsePct:0.##}% → {incoming.PersonalUsePct:0.##}%");

        if (!string.Equals(existing.Description ?? "", incoming.Comment ?? "", StringComparison.Ordinal))
            diffs.Add("Description");

        return diffs;
    }

    private static bool TermsEqual(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Count == b.Count
        && a.Select(x => x.ToUpperInvariant()).OrderBy(x => x, StringComparer.Ordinal)
            .SequenceEqual(b.Select(x => x.ToUpperInvariant()).OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal);

    public async Task<IReadOnlyList<PracticeRuleAccountMap>> GetAccountMapsAsync(int ownerLoginId)
    {
        await using var con = db.Create();
        try
        {
            var rows = await con.QueryAsync("uspGetPracticeRuleAccountMaps",
                new { iOwnerLoginID = ownerLoginId }, commandType: CommandType.StoredProcedure);
            return rows.Cast<IDictionary<string, object?>>()
                .Select(r => new PracticeRuleAccountMap(
                    Db.Int(r, "iMapID") ?? 0,
                    Db.Int(r, "iOwnerLoginID") ?? ownerLoginId,
                    Db.Str(r, "strExternalGlCode"),
                    Db.Int(r, "iAccountNumber") ?? 0,
                    Db.Str(r, "strAccountName") is { Length: > 0 } n ? n : null,
                    Db.Str(r, "strTaxCode") is { Length: > 0 } t ? t : null,
                    Db.Timestamp(r, "dtmUpdatedUtc") ?? DateTime.UtcNow))
                .Where(m => m.ExternalGlCode.Length > 0 && m.AccountNumber > 0)
                .ToList();
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return [];
        }
    }

    public async Task<ProcResult> SaveAccountMapAsync(
        int ownerLoginId,
        string externalGlCode,
        int accountNumber,
        string? accountName,
        string? taxCode)
    {
        await using var con = db.Create();
        try
        {
            var res = await con.QuerySingleOrDefaultAsync<string?>("uspSavePracticeRuleAccountMap", new
            {
                iOwnerLoginID = ownerLoginId,
                strExternalGlCode = externalGlCode.Trim(),
                iAccountNumber = accountNumber,
                strAccountName = string.IsNullOrWhiteSpace(accountName) ? null : accountName.Trim(),
                strTaxCode = string.IsNullOrWhiteSpace(taxCode) ? null : taxCode.Trim().ToUpperInvariant(),
            }, commandType: CommandType.StoredProcedure);
            return ProcResult.From(res, "Success");
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return ProcResult.Failed("Run database migration 2026-12-10-01-global-rules-sync.sql first.");
        }
    }

    public async Task<ProcResult> DeleteAccountMapAsync(int ownerLoginId, string externalGlCode)
    {
        await using var con = db.Create();
        try
        {
            var res = await con.QuerySingleOrDefaultAsync<string?>("uspDeletePracticeRuleAccountMap", new
            {
                iOwnerLoginID = ownerLoginId,
                strExternalGlCode = externalGlCode.Trim(),
            }, commandType: CommandType.StoredProcedure);
            return ProcResult.From(res, "Success");
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return ProcResult.Failed("Run database migration 2026-12-10-01-global-rules-sync.sql first.");
        }
    }

    public async Task<GlobalRuleSyncBundle> ExportAsync(int ownerLoginId, int? portfolioId = null)
    {
        var practiceRules = await rules.GetPracticeRulesAsync(ownerLoginId);
        var maps = await GetAccountMapsAsync(ownerLoginId);
        Dictionary<int, string>? handiLedgerByAccount = null;

        if (portfolioId is { } pid && chart is not null && ledgerExport is not null)
        {
            var accounts = await chart.GetAccountsAsync(pid);
            var hlMap = await ledgerExport.GetMapAsync(pid, ExportSystems.HandiLedger);
            handiLedgerByAccount = new Dictionary<int, string>();
            foreach (var a in accounts)
            {
                if (hlMap.TryGetValue(a.AccountId, out var m) && !string.IsNullOrWhiteSpace(m.Code) && !handiLedgerByAccount.ContainsKey(a.Number))
                    handiLedgerByAccount[a.Number] = m.Code.Trim();
            }
        }

        return BuildExportBundle(practiceRules, maps, handiLedgerByAccount);
    }

    public async Task<RuleSyncPreview> PreviewImportAsync(int ownerLoginId, int? portfolioId, GlobalRuleSyncBundle bundle)
    {
        var existing = await rules.GetPracticeRulesAsync(ownerLoginId);
        var maps = await GetAccountMapsAsync(ownerLoginId);
        IReadOnlyList<AccountChoice>? portfolioAccounts = null;
        Dictionary<string, (int AccountNumber, string? AccountName, string? TaxCode)>? hlFallback = null;

        if (portfolioId is { } pid && chart is not null)
        {
            portfolioAccounts = await chart.GetJournalAccountsAsync(pid);
            if (ledgerExport is not null)
            {
                var fullAccounts = (await chart.GetAccountsAsync(pid)).ToDictionary(a => a.AccountId);
                var hlMaps = await ledgerExport.GetMapAsync(pid, ExportSystems.HandiLedger);
                hlFallback = new Dictionary<string, (int, string?, string?)>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in hlMaps)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Value.Code)
                        && fullAccounts.TryGetValue(kv.Key, out var acct)
                        && !hlFallback.ContainsKey(kv.Value.Code.Trim()))
                    {
                        hlFallback[kv.Value.Code.Trim()] = (acct.Number, acct.Name, kv.Value.TaxCode);
                    }
                }
            }
        }

        return PreviewImport(bundle, existing, maps, portfolioAccounts, hlFallback);
    }

    public async Task<RuleSyncApplyResult> ApplyImportAsync(
        int ownerLoginId,
        int? portfolioId,
        GlobalRuleSyncBundle bundle,
        bool overwriteConflicts = false)
    {
        var preview = await PreviewImportAsync(ownerLoginId, portfolioId, bundle);
        int created = 0, updated = 0, conflictsSkipped = 0, conflictsOverwritten = 0, unchanged = 0, unmappedSkipped = 0;
        var errors = new List<string>();

        foreach (var item in preview.Items)
        {
            if (item.Action == RuleSyncAction.Unmapped)
            {
                unmappedSkipped++;
                continue;
            }
            if (item.Action == RuleSyncAction.Unchanged)
            {
                unchanged++;
                continue;
            }
            if (item.Action == RuleSyncAction.Conflict && !overwriteConflicts)
            {
                conflictsSkipped++;
                continue;
            }

            var inc = item.Incoming;
            var primary = inc.Words[0];
            var extra = inc.Words.Count > 1 ? string.Join(", ", inc.Words.Skip(1)) : null;
            var notStr = inc.NotWords.Count > 0 ? string.Join(", ", inc.NotWords) : null;

            var input = new AllocationRuleInput
            {
                RuleId = item.ExistingRuleId,
                Contains = primary,
                ContainsAll = extra,
                NotContains = notStr,
                Direction = inc.Direction,
                Description = inc.Comment,
                SortOrder = inc.Weight > 0 ? inc.Weight : null,
                AmountMin = inc.AmountMin,
                AmountMax = inc.AmountMax,
                IsActive = inc.Active,
                IsPractice = true,
                ExternalGlCode = inc.ExternalGlCode,
                SupplierAbn = inc.SupplierAbn,
                PersonalUsePct = inc.PersonalUsePct,
                RuleUid = inc.RuleUid,
                UpdatedUtc = inc.UpdatedAtUtc ?? DateTime.UtcNow,
            };

            var res = await rules.SavePracticeRuleAsync(
                ownerLoginId,
                input,
                item.ResolvedAccountNumber!.Value,
                item.ResolvedAccountName,
                item.ResolvedTaxCode);

            if (!res.Ok)
            {
                errors.Add($"{string.Join(" + ", inc.Words)}: {res.Error}");
            }
            else if (item.Action == RuleSyncAction.New)
            {
                created++;
            }
            else if (item.Action == RuleSyncAction.Conflict)
            {
                conflictsOverwritten++;
            }
            else
            {
                updated++;
            }
        }

        return new RuleSyncApplyResult(created, updated, conflictsSkipped, conflictsOverwritten, unchanged, unmappedSkipped, errors);
    }
}
