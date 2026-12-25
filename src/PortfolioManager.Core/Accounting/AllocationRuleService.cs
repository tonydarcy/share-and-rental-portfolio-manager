using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.SalesTax;

namespace PortfolioManager.Core.Accounting;

public static class RuleDirection
{
    public const string Any = "Any";
    public const string Deposit = "Deposit";
    public const string Withdrawal = "Withdrawal";

    public static readonly IReadOnlyList<string> All = [Any, Deposit, Withdrawal];

    public static string Label(string direction) => direction switch
    {
        Deposit => "Deposits",
        Withdrawal => "Withdrawals",
        _ => "Deposits and withdrawals",
    };
}

/// <summary>
/// "Bank lines matching Contains (+ optional ContainsAll, excluding NotContains, optional amount range)
/// go to AccountId" (with an optional tax code), tried in SortOrder. Portfolio rules take priority over
/// practice rules.
/// </summary>
public sealed record AllocationRule(
    int RuleId,
    string Contains,
    string Direction,
    int AccountId,
    string AccountName,
    string? Description,
    int SortOrder,
    int? TaxCodeId = null,
    string? TaxCode = null,
    string? ContainsAll = null,
    string? NotContains = null,
    decimal? AmountMin = null,
    decimal? AmountMax = null,
    bool IsActive = true,
    int HitCount = 0,
    DateTime? LastUsed = null,
    bool IsPractice = false,
    int? AccountNumber = null,
    string? RuleUid = null,
    string? ExternalGlCode = null,
    string? SupplierAbn = null,
    decimal PersonalUsePct = 0m,
    DateTime? UpdatedUtc = null,
    int? BankAccountId = null,
    string? PropertyCode = null,
    string? RentalField = null)
{
    public const int MaxWords = 5;

    /// <summary>The rule records a rental entry for a property instead of allocating to an account.</summary>
    public bool IsRental => !string.IsNullOrWhiteSpace(PropertyCode) && RentalField is not null;

    /// <summary>All required phrases/words (Contains plus up to 4 extra terms from ContainsAll).</summary>
    public IReadOnlyList<string> IncludeWords => ParseTerms(Contains, ContainsAll, MaxWords);

    /// <summary>Exclusion phrases/words (up to 5 terms from NotContains); if any appears, the rule does not match.</summary>
    public IReadOnlyList<string> ExcludeWords => ParseTerms(null, NotContains, MaxWords);

    /// <summary>True when the rule is active, has a valid target account, and every condition matches the line.</summary>
    public bool Matches(UnallocatedLine line) => MatchReason(line) is null;

    /// <summary>Returns null when the rule matches, or a plain-English reason why it did not match.</summary>
    public string? MatchReason(UnallocatedLine line)
    {
        if (!IsActive)
            return "Inactive";
        if (AccountId <= 0 && !IsRental)
            return AccountNumber is { } num ? $"Account #{num} is not in this portfolio" : "Target account missing";
        if (BankAccountId is { } bank && line.BankAccountId is { } lineBank && lineBank != bank)
            return "Different bank account";
        if (BankAccountId is not null && line.BankAccountId is null && line.LineId > 0)
            return "Bank account not known for this line";
        if (Direction == RuleDirection.Deposit && !line.IsDeposit)
            return "Deposits only";
        if (Direction == RuleDirection.Withdrawal && line.IsDeposit)
            return "Withdrawals only";

        var absAmount = Math.Abs(line.Amount);
        if (AmountMin is { } min && AmountMax is { } max && min > max)
            return "Amount range is inverted";
        if (AmountMin is { } lo && absAmount < lo)
            return $"Amount {absAmount:C} is below minimum {lo:C}";
        if (AmountMax is { } hi && absAmount > hi)
            return $"Amount {absAmount:C} exceeds maximum {hi:C}";

        var includes = IncludeWords;
        if (includes.Count == 0)
            return "Rule text is blank";

        var desc = Normalise(line.Description);
        foreach (var word in includes)
        {
            if (!desc.Contains(word, StringComparison.OrdinalIgnoreCase))
                return $"Missing \"{word}\"";
        }

        foreach (var excluded in ExcludeWords)
        {
            if (desc.Contains(excluded, StringComparison.OrdinalIgnoreCase))
                return $"Excluded by NOT word \"{excluded}\"";
        }

        return null;
    }

    /// <summary>The first rule that matches the line (portfolio rules before practice rules, then SortOrder, then RuleId).</summary>
    public static AllocationRule? FirstMatch(IEnumerable<AllocationRule> rules, UnallocatedLine line) =>
        Ordered(rules).FirstOrDefault(r => r.Matches(line));

    /// <summary>Evaluates every rule against a sample bank line, returning the winning rule and pass/fail reasons for all rules.</summary>
    public static RuleTestResult Evaluate(IEnumerable<AllocationRule> rules, UnallocatedLine sample)
    {
        var ordered = Ordered(rules).ToList();
        var evaluations = new List<RuleEvaluation>(ordered.Count);
        AllocationRule? winner = null;
        foreach (var rule in ordered)
        {
            var reason = rule.MatchReason(sample);
            var matched = reason is null;
            var isWinner = matched && winner is null;
            if (isWinner)
                winner = rule;
            evaluations.Add(new RuleEvaluation(rule, matched, isWinner, matched ? (isWinner ? "Winner" : "Matched (lower priority)") : reason!));
        }
        return new RuleTestResult(winner, evaluations);
    }

    public static IEnumerable<AllocationRule> Ordered(IEnumerable<AllocationRule> rules) =>
        rules.OrderBy(r => r.IsPractice ? 1 : 0).ThenBy(r => r.SortOrder).ThenBy(r => r.RuleId);

    public static string Normalise(string? text) =>
        string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static IReadOnlyList<string> ParseTerms(string? primary, string? extra, int maxCount = MaxWords)
    {
        var result = new List<string>(maxCount);
        var p = Normalise(primary);
        if (p.Length > 0)
            result.Add(p);

        if (!string.IsNullOrWhiteSpace(extra))
        {
            foreach (var part in extra.Split([',', ';', '|', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var term = Normalise(part);
                if (term.Length > 0 && !result.Any(r => r.Equals(term, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(term);
                    if (result.Count >= maxCount)
                        break;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// A starting point for a rule made from a bank line: its description without the digits that
    /// change each time (dates, receipt and card numbers), trimmed to the words before them.
    /// </summary>
    public static string Suggest(string description)
    {
        var words = Normalise(description).Split(' ');
        var kept = words.TakeWhile(w => !w.Any(char.IsDigit)).ToList();
        var text = string.Join(' ', kept.Count > 0 ? kept : words.Take(3));
        return text.Length > 200 ? text[..200] : text;
    }

    /// <summary>Canonical keyword signature used for duplicate/override diagnostics.</summary>
    public string SignatureKey()
    {
        var inc = string.Join("|", IncludeWords.Select(w => w.ToUpperInvariant()).OrderBy(w => w, StringComparer.Ordinal));
        var exc = string.Join("|", ExcludeWords.Select(w => w.ToUpperInvariant()).OrderBy(w => w, StringComparer.Ordinal));
        return $"{Direction}:{inc}::NOT:{exc}";
    }
}

public sealed record RuleEvaluation(AllocationRule Rule, bool Matched, bool IsWinner, string Status);

public sealed record RuleTestResult(AllocationRule? Winner, IReadOnlyList<RuleEvaluation> Evaluations);

public sealed record RuleDiagnostic(int Level, IReadOnlyList<string> Messages)
{
    public const int Ok = 0;
    public const int Warning = 1;
    public const int Error = 2;

    public string Summary => string.Join(" ", Messages);
}

public static class AllocationRuleDiagnostics
{
    /// <summary>
    /// Inspects portfolio and practice rules for broken configurations, inactive rules, duplicate
    /// keyword sets, conflicting target accounts, and portfolio overrides of practice rules.
    /// </summary>
    public static IReadOnlyDictionary<(bool IsPractice, int RuleId), RuleDiagnostic> Inspect(
        IReadOnlyList<AllocationRule> rules,
        IReadOnlySet<int>? validAccountIds = null)
    {
        var result = new Dictionary<(bool IsPractice, int RuleId), RuleDiagnostic>();
        var bySig = rules
            .Where(r => r.IncludeWords.Count > 0)
            .GroupBy(r => r.SignatureKey(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        foreach (var r in rules)
        {
            var level = RuleDiagnostic.Ok;
            var msgs = new List<string>();

            if (r.IncludeWords.Count == 0)
            {
                level = RuleDiagnostic.Error;
                msgs.Add("Never fires: text to look for is blank.");
            }
            if (r.AccountId <= 0 || (validAccountIds is not null && !validAccountIds.Contains(r.AccountId)))
            {
                level = RuleDiagnostic.Error;
                msgs.Add(r.IsPractice && r.AccountNumber is { } num
                    ? $"Never fires in this portfolio: account #{num} is not in its chart of accounts."
                    : "Never fires: target account is missing or not postable.");
            }
            if (r.AmountMin is { } min && r.AmountMax is { } max && min > max)
            {
                level = RuleDiagnostic.Error;
                msgs.Add("Never fires: minimum amount is greater than maximum amount.");
            }
            if (!r.IsActive)
            {
                level = Math.Max(level, RuleDiagnostic.Warning);
                msgs.Add("Inactive (will not fire).");
            }

            if (r.IncludeWords.Count > 0 && bySig.TryGetValue(r.SignatureKey(), out var peers) && peers.Count > 1)
            {
                foreach (var other in peers)
                {
                    if (other.IsPractice == r.IsPractice && other.RuleId == r.RuleId)
                        continue;

                    if (!r.IsPractice && other.IsPractice)
                    {
                        level = Math.Max(level, RuleDiagnostic.Warning);
                        msgs.Add($"Overrides practice rule #{other.RuleId} ({other.AccountName}).");
                    }
                    else if (r.IsPractice && !other.IsPractice)
                    {
                        level = Math.Max(level, RuleDiagnostic.Warning);
                        msgs.Add($"Overridden by portfolio rule #{other.RuleId} ({other.AccountName}).");
                    }
                    else
                    {
                        level = Math.Max(level, RuleDiagnostic.Warning);
                        var diff = other.AccountId != r.AccountId ? $" → {other.AccountName}" : "";
                        msgs.Add($"Duplicate keywords with {(other.IsPractice ? "practice " : "")}rule #{other.RuleId}{diff}.");
                    }
                }
            }

            result[(r.IsPractice, r.RuleId)] = new RuleDiagnostic(level, msgs);
        }

        return result;
    }
}

/// <summary>Raw practice-wide rule stored per login (tblPracticeAllocationRule), resolved per portfolio by account number.</summary>
public sealed record PracticeAllocationRule(
    int RuleId,
    int OwnerLoginId,
    string Contains,
    string? ContainsAll,
    string? NotContains,
    string Direction,
    int AccountNumber,
    string? AccountName,
    string? TaxCode,
    string? Description,
    decimal? AmountMin,
    decimal? AmountMax,
    int SortOrder,
    bool IsActive,
    int HitCount,
    DateTime? LastUsed,
    string? RuleUid = null,
    string? ExternalGlCode = null,
    string? SupplierAbn = null,
    decimal PersonalUsePct = 0m,
    DateTime? UpdatedUtc = null);

public sealed class AllocationRuleInput
{
    public int? RuleId { get; set; }
    public string Contains { get; set; } = "";
    public string? ContainsAll { get; set; }
    public string? NotContains { get; set; }
    public string Direction { get; set; } = RuleDirection.Any;
    public int AccountId { get; set; }
    public string? Description { get; set; }
    public int? SortOrder { get; set; }
    public int? TaxCodeId { get; set; }
    public decimal? AmountMin { get; set; }
    public decimal? AmountMax { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsPractice { get; set; }
    public string? ExternalGlCode { get; set; }
    public string? SupplierAbn { get; set; }
    public decimal PersonalUsePct { get; set; }
    public string? RuleUid { get; set; }
    public DateTime? UpdatedUtc { get; set; }

    /// <summary>Only lines imported into this ledger bank account (portfolio rules only).</summary>
    public int? BankAccountId { get; set; }

    /// <summary>With <see cref="RentalField"/>: record a rental entry for the property with this payout code instead.</summary>
    public string? PropertyCode { get; set; }

    /// <summary>The rental amount (a RentalPayoutInput.Fields column, e.g. dblInterestOnLoansExpenseAmount) the whole line goes to.</summary>
    public string? RentalField { get; set; }
}

public sealed record RulePreviewMatch(UnallocatedLine Line, AllocationRule Rule);

public sealed record BatchNarrationInput(
    string? Id,
    string Description,
    decimal Amount,
    string Direction); // Withdrawal | Deposit

public sealed record BatchNarrationMatch(
    string? Id,
    string Description,
    decimal Amount,
    string Direction,
    bool Matched,
    int? RuleId,
    bool IsPractice,
    string? Scope,
    int? AccountId,
    int? AccountNumber,
    string? AccountName,
    string? TaxCode,
    string? ExternalGlCode,
    string? SupplierAbn,
    decimal PersonalUsePct,
    string? DescriptionOverride);

public sealed record BatchNarrationResult(
    int Total,
    int MatchedCount,
    int UnmatchedCount,
    IReadOnlyList<BatchNarrationMatch> Results);

public sealed record RulesApplied(int Allocated, int Skipped, IReadOnlyList<string> Errors, string? BatchKey = null);

/// <summary>Allocation rules (portfolio + practice-wide) for imported bank lines, diagnostics, preview and batch apply.</summary>
public sealed class AllocationRuleService(
    IDbConnectionFactory db,
    BankImportService imports,
    ChartOfAccountsService? chart = null,
    SalesTaxService? salesTax = null,
    BankUndoService? undo = null)
{
    public async Task<IReadOnlyList<AllocationRule>> GetAsync(int portfolioId)
    {
        await using var con = db.Create();
        var rows = await con.QueryAsync("uspGetAllocationRules", new { iUserId = portfolioId }, commandType: CommandType.StoredProcedure);
        var rules = Map(rows.Cast<IDictionary<string, object?>>());
        try
        {
            var extra = (await con.QueryAsync<(int RuleId, int? BankAccountId, string? PropertyCode, string? RentalField)>("""
                SELECT iRuleID, iBankAccountID, strPropertyCode, strRentalField FROM tblAllocationRule
                WHERE iUserID = @portfolioId AND (iBankAccountID IS NOT NULL OR strPropertyCode IS NOT NULL)
                """, new { portfolioId })).ToDictionary(r => r.RuleId);
            if (extra.Count == 0)
                return rules;
            return rules.Select(r => extra.TryGetValue(r.RuleId, out var e)
                ? r with { BankAccountId = e.BankAccountId, PropertyCode = e.PropertyCode, RentalField = e.RentalField }
                : r).ToList();
        }
        catch (SqlException ex) when (ex.Number == 207)
        {
            // 2026-12-25-05-bank-rule-conditions.sql not run yet
            return rules;
        }
    }

    /// <summary>
    /// Checks a rule's bank account and property conditions, and for a property rule sets its direction from the rental
    /// amount and fills in a placeholder account (the rule posts through the rental entry, not to the account). Null when fine.
    /// </summary>
    private async Task<string?> PrepareConditionsAsync(int portfolioId, AllocationRuleInput input)
    {
        if (input.IsPractice && (input.BankAccountId is not null || !string.IsNullOrWhiteSpace(input.PropertyCode)))
            return "Practice rules are shared across portfolios, so they can't name a bank account or property.";
        await using var con = db.Create();
        if (input.BankAccountId is { } bank
            && await con.ExecuteScalarAsync<int?>("SELECT 1 FROM tblChartOfAccounts WHERE iAccountID = @bank AND (iUserID = @portfolioId OR iUserID = 0)",
                new { bank, portfolioId }) is null)
            return "Choose a bank account from this portfolio.";
        if (string.IsNullOrWhiteSpace(input.PropertyCode))
        {
            input.PropertyCode = null;
            input.RentalField = null;
            return null;
        }
        input.PropertyCode = input.PropertyCode.Trim().ToUpperInvariant();
        if (RentalRule.Field(input.RentalField) is not { } field)
            return "Choose which rental amount the line goes to (e.g. rent received, interest on loans).";
        input.RentalField = field.Column;
        if (await con.ExecuteScalarAsync<int?>("SELECT 1 FROM tblRentalProperties WHERE iUserID = @portfolioId AND UPPER(LTRIM(RTRIM(strPayoutCode))) = @code",
                new { portfolioId, code = input.PropertyCode }) is null)
            return $"No rental property has the code {input.PropertyCode}. Set the property's code on the Rental properties page first.";
        input.Direction = field.IsIncome ? RuleDirection.Deposit : RuleDirection.Withdrawal;
        if (input.AccountId <= 0 && chart is not null)
        {
            var name = field.IsIncome ? "Rental Income" : "Rental Property Expenses";
            var accounts = await chart.GetJournalAccountsAsync(portfolioId);
            input.AccountId = accounts.FirstOrDefault(a => a.DisplayName.EndsWith(name, StringComparison.OrdinalIgnoreCase))?.AccountId ?? 0;
        }
        return null;
    }

    private async Task<string?> SaveConditionsAsync(int portfolioId, int ruleId, AllocationRuleInput input)
    {
        await using var con = db.Create();
        try
        {
            await con.ExecuteAsync("""
                UPDATE tblAllocationRule SET iBankAccountID = @BankAccountId, strPropertyCode = @PropertyCode, strRentalField = @RentalField
                WHERE iRuleID = @ruleId AND iUserID = @portfolioId
                """, new { portfolioId, ruleId, input.BankAccountId, input.PropertyCode, input.RentalField });
            return null;
        }
        catch (SqlException ex) when (ex.Number == 207)
        {
            return input.BankAccountId is null && input.PropertyCode is null
                ? null
                : "The rule was saved, but run database migration 2026-12-25-05-bank-rule-conditions.sql to keep its bank account or property.";
        }
    }

    public static IReadOnlyList<AllocationRule> Map(IEnumerable<IDictionary<string, object?>> rows) =>
        rows.Select(r => new AllocationRule(
                Db.Int(r, "iRuleID") ?? 0,
                Db.Str(r, "strContains"),
                Db.Str(r, "strDirection") is { Length: > 0 } d ? d : RuleDirection.Any,
                Db.Int(r, "iAccountID") ?? 0,
                Db.Int(r, "iAccountNumber") is { } n ? $"{n} - {Db.Str(r, "strAccountName")}" : Db.Str(r, "strAccountName"),
                Db.Str(r, "strDescription") is { Length: > 0 } t ? t : null,
                Db.Int(r, "iSortOrder") ?? 0,
                Db.Int(r, "iTaxCodeID"),
                Db.Str(r, "strTaxCode") is { Length: > 0 } c ? c : null,
                Db.Str(r, "strContainsAll") is { Length: > 0 } ca ? ca : null,
                Db.Str(r, "strNotContains") is { Length: > 0 } nc ? nc : null,
                Db.Dec(r, "dblAmountMin"),
                Db.Dec(r, "dblAmountMax"),
                Db.Bool(r, "bIsActive") ?? true,
                Db.Int(r, "iHitCount") ?? 0,
                Db.Timestamp(r, "dtmLastUsed"),
                false,
                Db.Int(r, "iAccountNumber"),
                Db.Str(r, "strRuleUid") is { Length: > 0 } uid ? uid : null,
                null,
                Db.Str(r, "strSupplierAbn") is { Length: > 0 } abn ? abn : null,
                Db.Dec(r, "dblPersonalUsePct") ?? 0m,
                Db.Timestamp(r, "dtmUpdatedUtc")))
            .Where(r => r.RuleId > 0)
            .ToList();

    public async Task<IReadOnlyList<PracticeAllocationRule>> GetPracticeRulesAsync(int ownerLoginId)
    {
        await using var con = db.Create();
        try
        {
            var rows = await con.QueryAsync("uspGetPracticeAllocationRules", new { iOwnerLoginID = ownerLoginId }, commandType: CommandType.StoredProcedure);
            return MapPractice(rows.Cast<IDictionary<string, object?>>());
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return [];
        }
    }

    public static IReadOnlyList<PracticeAllocationRule> MapPractice(IEnumerable<IDictionary<string, object?>> rows) =>
        rows.Select(r => new PracticeAllocationRule(
                Db.Int(r, "iPracticeRuleID") ?? 0,
                Db.Int(r, "iOwnerLoginID") ?? 0,
                Db.Str(r, "strContains"),
                Db.Str(r, "strContainsAll") is { Length: > 0 } ca ? ca : null,
                Db.Str(r, "strNotContains") is { Length: > 0 } nc ? nc : null,
                Db.Str(r, "strDirection") is { Length: > 0 } d ? d : RuleDirection.Any,
                Db.Int(r, "iAccountNumber") ?? 0,
                Db.Str(r, "strAccountName") is { Length: > 0 } an ? an : null,
                Db.Str(r, "strTaxCode") is { Length: > 0 } tc ? tc : null,
                Db.Str(r, "strDescription") is { Length: > 0 } desc ? desc : null,
                Db.Dec(r, "dblAmountMin"),
                Db.Dec(r, "dblAmountMax"),
                Db.Int(r, "iSortOrder") ?? 100,
                Db.Bool(r, "bIsActive") ?? true,
                Db.Int(r, "iHitCount") ?? 0,
                Db.Timestamp(r, "dtmLastUsed"),
                Db.Str(r, "strRuleUid") is { Length: > 0 } uid ? uid : null,
                Db.Str(r, "strExternalGlCode") is { Length: > 0 } gl ? gl : null,
                Db.Str(r, "strSupplierAbn") is { Length: > 0 } abn ? abn : null,
                Db.Dec(r, "dblPersonalUsePct") ?? 0m,
                Db.Timestamp(r, "dtmUpdatedUtc")))
            .Where(r => r.RuleId > 0)
            .ToList();

    /// <summary>
    /// Resolves practice rules to a specific portfolio's Chart of Accounts (by account number) and active tax codes.
    /// Rules whose account number doesn't exist in the portfolio resolve with AccountId = 0 (flagged in diagnostics, never fire).
    /// </summary>
    public static IReadOnlyList<AllocationRule> ResolvePracticeRules(
        IEnumerable<PracticeAllocationRule> practiceRules,
        IReadOnlyList<AccountChoice> portfolioAccounts,
        IReadOnlyList<TaxCode> portfolioTaxCodes)
    {
        var byNumber = new Dictionary<int, AccountChoice>();
        foreach (var a in portfolioAccounts)
        {
            if (a.DisplayName.Contains(BankImportService.SuspenseAccountName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (TryParseAccountNumber(a.DisplayName) is { } num && !byNumber.ContainsKey(num))
                byNumber[num] = a;
        }
        var taxByCode = portfolioTaxCodes
            .GroupBy(t => t.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var resolved = new List<AllocationRule>();
        foreach (var p in practiceRules)
        {
            byNumber.TryGetValue(p.AccountNumber, out var acct);
            TaxCode? tax = p.TaxCode is { Length: > 0 } tc && taxByCode.TryGetValue(tc, out var foundTax) ? foundTax : null;
            var acctLabel = acct?.DisplayName ?? (p.AccountName is { Length: > 0 } n ? $"{p.AccountNumber} - {n}" : $"#{p.AccountNumber}");
            resolved.Add(new AllocationRule(
                p.RuleId,
                p.Contains,
                p.Direction,
                acct?.AccountId ?? 0,
                acctLabel,
                p.Description,
                p.SortOrder,
                tax?.TaxCodeId,
                tax?.Code ?? p.TaxCode,
                p.ContainsAll,
                p.NotContains,
                p.AmountMin,
                p.AmountMax,
                p.IsActive,
                p.HitCount,
                p.LastUsed,
                IsPractice: true,
                AccountNumber: p.AccountNumber,
                RuleUid: p.RuleUid,
                ExternalGlCode: p.ExternalGlCode,
                SupplierAbn: p.SupplierAbn,
                PersonalUsePct: p.PersonalUsePct,
                UpdatedUtc: p.UpdatedUtc));
        }
        return resolved;
    }

    public static int? TryParseAccountNumber(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return null;
        var sep = displayName.IndexOf(' ');
        var head = sep > 0 ? displayName[..sep] : displayName;
        return int.TryParse(head.Trim().TrimEnd('-'), out var num) ? num : null;
    }

    /// <summary>Portfolio rules plus (when ownerLoginId is given) the login's shared practice rules resolved to this portfolio.</summary>
    public async Task<IReadOnlyList<AllocationRule>> GetEffectiveAsync(int portfolioId, int? ownerLoginId = null)
    {
        var portfolioRules = await GetAsync(portfolioId);
        if (ownerLoginId is not { } loginId || chart is null)
            return portfolioRules;

        var practiceRaw = await GetPracticeRulesAsync(loginId);
        if (practiceRaw.Count == 0)
            return portfolioRules;

        var accounts = await chart.GetJournalAccountsAsync(portfolioId);
        var taxCodes = salesTax is not null ? await salesTax.GetActiveCodesAsync(portfolioId) : [];
        var practiceResolved = ResolvePracticeRules(practiceRaw, accounts, taxCodes);
        return [.. AllocationRule.Ordered([.. portfolioRules, .. practiceResolved])];
    }

    public async Task<ProcResult> SaveAsync(int portfolioId, AllocationRuleInput input, int? actorUserId = null, string source = "Web")
    {
        if (await PrepareConditionsAsync(portfolioId, input) is { } conditionError)
            return ProcResult.Failed(conditionError);
        AllocationRule? previous = null;
        if (input.RuleId is { } id && undo is not null)
            previous = (await GetAsync(portfolioId)).FirstOrDefault(r => r.RuleId == id);

        await using var con = db.Create();
        (string? Result, int? RuleId) row;
        try
        {
            row = await con.QuerySingleOrDefaultAsync<(string? Result, int? RuleId)>("uspSaveAllocationRule",
                SaveParameters(portfolioId, input), commandType: CommandType.StoredProcedure);
        }
        catch (SqlException ex) when (ex.Number == 8144) // Too many args on pre-sync or pre-v2 proc
        {
            try
            {
                row = await con.QuerySingleOrDefaultAsync<(string? Result, int? RuleId)>("uspSaveAllocationRule",
                    SaveParametersV2(portfolioId, input), commandType: CommandType.StoredProcedure);
            }
            catch (SqlException ex2) when (ex2.Number == 8144)
            {
                row = await con.QuerySingleOrDefaultAsync<(string? Result, int? RuleId)>("uspSaveAllocationRule",
                    SaveParametersLegacy(portfolioId, input), commandType: CommandType.StoredProcedure);
            }
        }

        var res = ProcResult.From(row.Result, "Success", row.RuleId);
        if (res.Ok && res.Id is { } ruleId && await SaveConditionsAsync(portfolioId, ruleId, input) is { } conditionsError)
            return ProcResult.Failed(conditionsError);
        if (res.Ok && res.Id is { } savedId && undo is not null)
        {
            var action = previous is null ? "RuleAdd" : "RuleEdit";
            var summary = previous is null ? $"Added rule \"{input.Contains.Trim()}\"" : $"Edited rule #{savedId} \"{input.Contains.Trim()}\"";
            var (batchId, _) = await undo.CreateBatchAsync(portfolioId, actorUserId, action, source, summary, "RULE");
            var newSnap = new AllocationRuleSnapshot(savedId, input.Contains.Trim(), input.Direction, input.AccountId,
                input.Description, input.SortOrder ?? previous?.SortOrder ?? 0, input.TaxCodeId,
                input.ContainsAll, input.NotContains, input.AmountMin, input.AmountMax, input.IsActive);
            await undo.AddRuleItemAsync(batchId, portfolioId, savedId, previous is null ? null : AllocationRuleSnapshot.From(previous), newSnap);
        }
        return res;
    }

    /// <summary>The tax code and v2 fields are sent cleanly; calling SaveParameters works with the upgraded uspSaveAllocationRule.</summary>
    public static DynamicParameters SaveParameters(int portfolioId, AllocationRuleInput input)
    {
        var p = new DynamicParameters(new
        {
            iUserId = portfolioId,
            iRuleID = input.RuleId,
            strContains = input.Contains?.Trim() ?? "",
            strDirection = RuleDirection.All.Contains(input.Direction) ? input.Direction : RuleDirection.Any,
            iAccountID = input.AccountId,
            strDescription = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
            iSortOrder = input.SortOrder,
            strContainsAll = string.IsNullOrWhiteSpace(input.ContainsAll) ? null : input.ContainsAll.Trim(),
            strNotContains = string.IsNullOrWhiteSpace(input.NotContains) ? null : input.NotContains.Trim(),
            dblAmountMin = input.AmountMin,
            dblAmountMax = input.AmountMax,
            bIsActive = input.IsActive,
            strSupplierAbn = string.IsNullOrWhiteSpace(input.SupplierAbn) ? null : input.SupplierAbn.Trim(),
            dblPersonalUsePct = Math.Clamp(input.PersonalUsePct, 0m, 100m),
            strRuleUid = string.IsNullOrWhiteSpace(input.RuleUid) ? null : input.RuleUid.Trim().ToLowerInvariant(),
        });
        if (input.TaxCodeId is > 0)
            p.Add("iTaxCodeID", input.TaxCodeId);
        return p;
    }

    private static DynamicParameters SaveParametersV2(int portfolioId, AllocationRuleInput input)
    {
        var p = new DynamicParameters(new
        {
            iUserId = portfolioId,
            iRuleID = input.RuleId,
            strContains = input.Contains?.Trim() ?? "",
            strDirection = RuleDirection.All.Contains(input.Direction) ? input.Direction : RuleDirection.Any,
            iAccountID = input.AccountId,
            strDescription = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
            iSortOrder = input.SortOrder,
            strContainsAll = string.IsNullOrWhiteSpace(input.ContainsAll) ? null : input.ContainsAll.Trim(),
            strNotContains = string.IsNullOrWhiteSpace(input.NotContains) ? null : input.NotContains.Trim(),
            dblAmountMin = input.AmountMin,
            dblAmountMax = input.AmountMax,
            bIsActive = input.IsActive,
        });
        if (input.TaxCodeId is > 0)
            p.Add("iTaxCodeID", input.TaxCodeId);
        return p;
    }

    private static DynamicParameters SaveParametersLegacy(int portfolioId, AllocationRuleInput input)
    {
        var p = new DynamicParameters(new
        {
            iUserId = portfolioId,
            iRuleID = input.RuleId,
            strContains = input.Contains?.Trim() ?? "",
            strDirection = RuleDirection.All.Contains(input.Direction) ? input.Direction : RuleDirection.Any,
            iAccountID = input.AccountId,
            strDescription = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
            iSortOrder = input.SortOrder,
        });
        if (input.TaxCodeId is > 0)
            p.Add("iTaxCodeID", input.TaxCodeId);
        return p;
    }

    public async Task<ProcResult> ToggleActiveAsync(int portfolioId, int ruleId, bool isActive, int? actorUserId = null, string source = "Web")
    {
        var previous = undo is not null ? (await GetAsync(portfolioId)).FirstOrDefault(r => r.RuleId == ruleId) : null;
        await using var con = db.Create();
        try
        {
            var result = await con.QuerySingleOrDefaultAsync<string?>("uspToggleAllocationRule",
                new { iUserId = portfolioId, iRuleID = ruleId, bIsActive = isActive }, commandType: CommandType.StoredProcedure);
            var parsed = ProcResult.From(result, "Success");
            if (parsed.Ok && previous is not null && undo is not null)
            {
                var (batchId, _) = await undo.CreateBatchAsync(portfolioId, actorUserId, "RuleToggle", source,
                    $"{(isActive ? "Enabled" : "Disabled")} rule #{ruleId} \"{previous.Contains}\"", "RULE");
                var oldSnap = AllocationRuleSnapshot.From(previous);
                await undo.AddRuleItemAsync(batchId, portfolioId, ruleId, oldSnap, oldSnap with { IsActive = isActive });
            }
            return parsed;
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return ProcResult.Failed("Run database migration 2026-12-08-03-allocation-rules-v2.sql first.");
        }
    }

    public async Task<ProcResult> DeleteAsync(int portfolioId, int ruleId, int? actorUserId = null, string source = "Web")
    {
        var previous = undo is not null ? (await GetAsync(portfolioId)).FirstOrDefault(r => r.RuleId == ruleId) : null;
        await using var con = db.Create();
        var result = await con.QuerySingleOrDefaultAsync<string?>("uspDeleteAllocationRule",
            new { iUserId = portfolioId, iRuleID = ruleId }, commandType: CommandType.StoredProcedure);
        var parsed = ProcResult.From(result, "Success");
        if (parsed.Ok && previous is not null && undo is not null)
        {
            var (batchId, _) = await undo.CreateBatchAsync(portfolioId, actorUserId, "RuleDelete", source,
                $"Deleted rule #{ruleId} \"{previous.Contains}\"", "RULE");
            await undo.AddRuleItemAsync(batchId, portfolioId, ruleId, AllocationRuleSnapshot.From(previous), null);
        }
        return parsed;
    }

    public async Task<ProcResult> SavePracticeRuleAsync(
        int ownerLoginId,
        AllocationRuleInput input,
        int accountNumber,
        string? accountName,
        string? taxCode)
    {
        await using var con = db.Create();
        try
        {
            (string? Result, int? RuleId) row;
            try
            {
                row = await con.QuerySingleOrDefaultAsync<(string? Result, int? RuleId)>("uspSavePracticeAllocationRule", new
                {
                    iOwnerLoginID = ownerLoginId,
                    iPracticeRuleID = input.RuleId,
                    strContains = input.Contains?.Trim() ?? "",
                    strDirection = RuleDirection.All.Contains(input.Direction) ? input.Direction : RuleDirection.Any,
                    iAccountNumber = accountNumber,
                    strAccountName = accountName,
                    strTaxCode = string.IsNullOrWhiteSpace(taxCode) ? null : taxCode.Trim().ToUpperInvariant(),
                    strDescription = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
                    iSortOrder = input.SortOrder,
                    strContainsAll = string.IsNullOrWhiteSpace(input.ContainsAll) ? null : input.ContainsAll.Trim(),
                    strNotContains = string.IsNullOrWhiteSpace(input.NotContains) ? null : input.NotContains.Trim(),
                    dblAmountMin = input.AmountMin,
                    dblAmountMax = input.AmountMax,
                    bIsActive = input.IsActive,
                    strExternalGlCode = string.IsNullOrWhiteSpace(input.ExternalGlCode) ? null : input.ExternalGlCode.Trim(),
                    strSupplierAbn = string.IsNullOrWhiteSpace(input.SupplierAbn) ? null : input.SupplierAbn.Trim(),
                    dblPersonalUsePct = Math.Clamp(input.PersonalUsePct, 0m, 100m),
                    strRuleUid = string.IsNullOrWhiteSpace(input.RuleUid) ? null : input.RuleUid.Trim().ToLowerInvariant(),
                    dtmUpdatedUtc = input.UpdatedUtc,
                }, commandType: CommandType.StoredProcedure);
            }
            catch (SqlException ex) when (ex.Number == 8144)
            {
                row = await con.QuerySingleOrDefaultAsync<(string? Result, int? RuleId)>("uspSavePracticeAllocationRule", new
                {
                    iOwnerLoginID = ownerLoginId,
                    iPracticeRuleID = input.RuleId,
                    strContains = input.Contains?.Trim() ?? "",
                    strDirection = RuleDirection.All.Contains(input.Direction) ? input.Direction : RuleDirection.Any,
                    iAccountNumber = accountNumber,
                    strAccountName = accountName,
                    strTaxCode = string.IsNullOrWhiteSpace(taxCode) ? null : taxCode.Trim().ToUpperInvariant(),
                    strDescription = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
                    iSortOrder = input.SortOrder,
                    strContainsAll = string.IsNullOrWhiteSpace(input.ContainsAll) ? null : input.ContainsAll.Trim(),
                    strNotContains = string.IsNullOrWhiteSpace(input.NotContains) ? null : input.NotContains.Trim(),
                    dblAmountMin = input.AmountMin,
                    dblAmountMax = input.AmountMax,
                    bIsActive = input.IsActive,
                }, commandType: CommandType.StoredProcedure);
            }
            return ProcResult.From(row.Result, "Success", row.RuleId);
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return ProcResult.Failed("Run database migration 2026-12-08-03-allocation-rules-v2.sql before saving practice rules.");
        }
    }

    public async Task<ProcResult> TogglePracticeRuleAsync(int ownerLoginId, int practiceRuleId, bool isActive)
    {
        await using var con = db.Create();
        try
        {
            var result = await con.QuerySingleOrDefaultAsync<string?>("uspTogglePracticeAllocationRule",
                new { iOwnerLoginID = ownerLoginId, iPracticeRuleID = practiceRuleId, bIsActive = isActive }, commandType: CommandType.StoredProcedure);
            return ProcResult.From(result, "Success");
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return ProcResult.Failed("Run database migration 2026-12-08-03-allocation-rules-v2.sql first.");
        }
    }

    public async Task<ProcResult> DeletePracticeRuleAsync(int ownerLoginId, int practiceRuleId)
    {
        await using var con = db.Create();
        try
        {
            var result = await con.QuerySingleOrDefaultAsync<string?>("uspDeletePracticeAllocationRule",
                new { iOwnerLoginID = ownerLoginId, iPracticeRuleID = practiceRuleId }, commandType: CommandType.StoredProcedure);
            return ProcResult.From(result, "Success");
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            return ProcResult.Failed("Run database migration 2026-12-08-03-allocation-rules-v2.sql first.");
        }
    }

    /// <summary>Copies a portfolio rule to the signed-in login's Practice rules library.</summary>
    public async Task<ProcResult> PromoteToPracticeAsync(int portfolioId, int ownerLoginId, int ruleId)
    {
        var rule = (await GetAsync(portfolioId)).FirstOrDefault(r => r.RuleId == ruleId);
        if (rule is null)
            return ProcResult.Failed("That rule was not found in this portfolio.");
        var acctNum = rule.AccountNumber ?? TryParseAccountNumber(rule.AccountName);
        if (acctNum is not { } num || num <= 0)
            return ProcResult.Failed("Could not determine the account number for that rule.");
        var nameOnly = rule.AccountName.Contains(" - ") ? rule.AccountName[(rule.AccountName.IndexOf(" - ") + 3)..] : rule.AccountName;
        var input = new AllocationRuleInput
        {
            Contains = rule.Contains,
            ContainsAll = rule.ContainsAll,
            NotContains = rule.NotContains,
            Direction = rule.Direction,
            Description = rule.Description,
            AmountMin = rule.AmountMin,
            AmountMax = rule.AmountMax,
            IsActive = rule.IsActive,
            IsPractice = true,
            SupplierAbn = rule.SupplierAbn,
            PersonalUsePct = rule.PersonalUsePct,
        };
        return await SavePracticeRuleAsync(ownerLoginId, input, num, nameOnly, rule.TaxCode);
    }

    /// <summary>Copies a Practice rule into the current portfolio as a client-specific override.</summary>
    public async Task<ProcResult> CopyPracticeToPortfolioAsync(int portfolioId, int ownerLoginId, int practiceRuleId, int? actorUserId = null)
    {
        var effective = await GetEffectiveAsync(portfolioId, ownerLoginId);
        var rule = effective.FirstOrDefault(r => r.IsPractice && r.RuleId == practiceRuleId);
        if (rule is null)
            return ProcResult.Failed("That practice rule was not found.");
        if (rule.AccountId <= 0)
            return ProcResult.Failed($"Account #{rule.AccountNumber} is not in this portfolio's chart of accounts.");

        var input = new AllocationRuleInput
        {
            Contains = rule.Contains,
            ContainsAll = rule.ContainsAll,
            NotContains = rule.NotContains,
            Direction = rule.Direction,
            AccountId = rule.AccountId,
            TaxCodeId = rule.TaxCodeId,
            Description = rule.Description,
            AmountMin = rule.AmountMin,
            AmountMax = rule.AmountMax,
            IsActive = rule.IsActive,
            SupplierAbn = rule.SupplierAbn,
            PersonalUsePct = rule.PersonalUsePct,
        };
        return await SaveAsync(portfolioId, input, actorUserId);
    }

    /// <summary>
    /// Matches up to 250 bank narrations against the given rules in one fast pass (useful for
    /// batch coding bank feeds or reviewing statement imports).
    /// </summary>
    public static BatchNarrationResult MatchBatch(
        IEnumerable<AllocationRule> rules,
        IEnumerable<BatchNarrationInput> items)
    {
        var ordered = AllocationRule.Ordered(rules).ToList();
        var results = new List<BatchNarrationMatch>();
        var matchedCount = 0;

        foreach (var it in items)
        {
            var isDeposit = string.Equals(it.Direction?.Trim(), RuleDirection.Deposit, StringComparison.OrdinalIgnoreCase);
            var abs = Math.Abs(it.Amount);
            var signed = isDeposit ? abs : -abs;
            var sample = new UnallocatedLine(0, DateOnly.FromDateTime(DateTime.Today), it.Description ?? "", signed);
            var winner = AllocationRule.FirstMatch(ordered, sample);
            if (winner is not null)
            {
                matchedCount++;
                results.Add(new BatchNarrationMatch(
                    it.Id, it.Description ?? "", abs, isDeposit ? RuleDirection.Deposit : RuleDirection.Withdrawal,
                    true, winner.RuleId, winner.IsPractice, winner.IsPractice ? "Practice" : "Portfolio",
                    winner.AccountId, winner.AccountNumber, winner.AccountName, winner.TaxCode,
                    winner.ExternalGlCode, winner.SupplierAbn, winner.PersonalUsePct, winner.Description));
            }
            else
            {
                results.Add(new BatchNarrationMatch(
                    it.Id, it.Description ?? "", abs, isDeposit ? RuleDirection.Deposit : RuleDirection.Withdrawal,
                    false, null, false, null, null, null, null, null, null, null, 0m, null));
            }
        }

        return new BatchNarrationResult(results.Count, matchedCount, results.Count - matchedCount, results);
    }

    public async Task<BatchNarrationResult> MatchBatchAsync(
        int portfolioId,
        IEnumerable<BatchNarrationInput> items,
        int? ownerLoginId = null)
    {
        var effective = await GetEffectiveAsync(portfolioId, ownerLoginId);
        return MatchBatch(effective, items);
    }

    /// <summary>Each unallocated line and the rule that would allocate it, if any.</summary>
    public async Task<IReadOnlyDictionary<int, AllocationRule>> SuggestAsync(
        int portfolioId,
        IEnumerable<UnallocatedLine> lines,
        int? ownerLoginId = null)
    {
        var rules = await GetEffectiveAsync(portfolioId, ownerLoginId);
        return lines.Select(l => (l.LineId, Rule: AllocationRule.FirstMatch(rules, l)))
            .Where(x => x.Rule is not null)
            .ToDictionary(x => x.LineId, x => x.Rule!);
    }

    /// <summary>Dry-run preview of which unallocated lines would be matched by active portfolio & practice rules.</summary>
    public async Task<IReadOnlyList<RulePreviewMatch>> PreviewApplyAsync(int portfolioId, int? ownerLoginId = null)
    {
        var rules = await GetEffectiveAsync(portfolioId, ownerLoginId);
        if (rules.Count == 0)
            return [];
        var lines = await imports.GetUnallocatedAsync(portfolioId);
        return lines
            .Select(l => (Line: l, Rule: AllocationRule.FirstMatch(rules, l)))
            .Where(x => x.Rule is not null)
            .Select(x => new RulePreviewMatch(x.Line, x.Rule!))
            .ToList();
    }

    /// <summary>
    /// Allocates every unallocated line a rule matches, recording all allocations into one undoable batch.
    /// A line in a locked year, or one another session allocated first, is skipped.
    /// </summary>
    /// <remarks>
    /// <paramref name="onlyBatches"/> limits it to lines from those import batches (a bank feed sync passes the batches it
    /// just imported, so lines left uncoded on purpose stay uncoded). Lines read before the 2026-12-25-05 migration have no
    /// batch, and then every line is considered as before.
    /// A property rule records a rental entry and matches the line to it (as allocate_bank_transaction_to_property does);
    /// undoing the batch deletes that entry again.
    /// </remarks>
    public async Task<RulesApplied> ApplyAsync(int portfolioId, int? ownerLoginId = null, int? actorUserId = null, string source = "Web",
        IReadOnlyCollection<string>? onlyBatches = null)
    {
        var rules = await GetEffectiveAsync(portfolioId, ownerLoginId);
        if (rules.Count == 0)
            return new RulesApplied(0, 0, []);

        var lines = await imports.GetUnallocatedAsync(portfolioId);
        if (onlyBatches is not null && lines.Any(l => l.BatchId is not null))
            lines = lines.Where(l => l.BatchId is { } b && onlyBatches.Contains(b)).ToList();
        var matched = lines
            .Select(l => (Line: l, Rule: AllocationRule.FirstMatch(rules, l)))
            .Where(x => x.Rule is not null)
            .ToList();
        if (matched.Count == 0)
            return new RulesApplied(0, 0, []);

        int batchId = 0;
        string? batchKey = null;
        if (undo is not null)
        {
            (batchId, var key) = await undo.CreateBatchAsync(portfolioId, actorUserId, "ApplyRules", source,
                $"Applied allocation rules ({matched.Count} matched)", "RULES");
            if (batchId > 0)
                batchKey = key;
        }

        int allocated = 0, skipped = 0;
        var errors = new List<string>();
        foreach (var (line, rule) in matched)
        {
            AllocationResult result;
            try
            {
                if (rule!.IsRental)
                {
                    var (entry, why) = RentalRule.Entry(rule, line);
                    result = entry is null ? new AllocationResult(why) : await imports.AddRentalAndMatchAsync(portfolioId, line.LineId, entry);
                }
                else
                    result = await imports.AllocateToAccountAsync(portfolioId, line.LineId, rule.AccountId, rule.Description, rule.TaxCodeId);
            }
            catch (Exception ex) when (LockedPeriodService.IsLockError(ex))
            {
                skipped++;
                continue;
            }
            if (result.Ok)
            {
                allocated++;
                if (batchId > 0 && result.JournalId is { } jid && undo is not null)
                    await undo.AddAllocationItemAsync(batchId, portfolioId, line.LineId, jid, rule.Description ?? line.Description, result.PayoutId);
                await TryRecordHitAsync(rule.IsPractice, rule.IsPractice ? (ownerLoginId ?? 0) : portfolioId, rule.RuleId);
            }
            else if (result.Error!.Contains("already been allocated", StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
            }
            else
            {
                errors.Add($"{line.Date:d} ({line.Description}): {result.Error}");
            }
        }
        return new RulesApplied(allocated, skipped, errors, allocated > 0 ? batchKey : null);
    }

    private async Task TryRecordHitAsync(bool isPractice, int ownerId, int ruleId)
    {
        if (ownerId <= 0 || ruleId <= 0)
            return;
        try
        {
            await using var con = db.Create();
            await con.ExecuteAsync("uspRecordAllocationRuleHit",
                new { bIsPractice = isPractice, iOwnerId = ownerId, iRuleID = ruleId }, commandType: CommandType.StoredProcedure);
        }
        catch (SqlException ex) when (ex.Number is 208 or 2812)
        {
            // Migration not yet run
        }
    }
}
