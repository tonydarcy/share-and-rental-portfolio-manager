using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.SalesTax;

namespace PortfolioManager.Web.Api;

/// <summary>
/// MCP & REST API tools for bank rules v2 (portfolio + practice rules, diagnostics, live tester, preview/apply),
/// preview-first bulk bank coding, recording trades directly from bank lines, and 1-click batch undo.
/// </summary>
public sealed partial class AgentTools
{
    private static List<AgentTool> BuildBankCoding() =>
    [
        new("list_allocation_rules", "List allocation rules",
            "Portfolio and shared practice bank allocation rules, with problem diagnostics (missing accounts, conflicts, duplicates, overrides) and hit counts.",
            false, new ToolSchema().Portfolio().Build(),
            ListAllocationRules),

        new("test_allocation_rules", "Test which allocation rule would fire",
            "Evaluates every portfolio and practice rule against a sample bank narration, amount and direction, returning the winning rule and pass/fail reasons for all rules.",
            false, new ToolSchema().Portfolio()
                .String("description", "Sample bank statement narration", required: true)
                .Number("amount", "Transaction amount (positive number)", required: true)
                .String("direction", "Deposit or Withdrawal", required: true, choices: ["Deposit", "Withdrawal"]).Build(),
            TestAllocationRules),

        new("match_narrations_batch", "Batch-match bank narrations against allocation rules",
            "Matches up to 250 bank narrations in one fast call against active portfolio and practice allocation rules, returning account number, account name, tax code, external GL code, supplier ABN and personal use % for each matched line.",
            false, new ToolSchema().Portfolio()
                .Array("items", "Bank narrations to match (1 to 250 items)", new ToolSchema()
                    .String("id", "Optional caller-supplied row identifier to echo back")
                    .String("description", "Bank statement / feed narration", required: true)
                    .Number("amount", "Transaction amount (positive number)", required: true)
                    .String("direction", "Deposit or Withdrawal", required: true, choices: ["Deposit", "Withdrawal"]), required: true).Build(),
            MatchNarrationsBatch),

        new("lookup_merchant_history", "Look up how a merchant was historically coded",
            "Searches historical posted ledger journals (in this portfolio or across all portfolios you can access) and matching allocation rules for a merchant keyword, ranked by distinct portfolios and transaction count.",
            false, new ToolSchema().Portfolio()
                .String("keyword", "Merchant or narration keyword to search (min 2 chars, e.g. BUNNINGS)", required: true)
                .String("direction", "Any, Deposit or Withdrawal (default Any)", choices: ["Any", "Deposit", "Withdrawal"])
                .Bool("allAccessiblePortfolios", "Search across all portfolios you can access instead of only this portfolio (default true)")
                .Int("yearsBack", "How many years of history to search (default 5, max 20)")
                .Int("limit", "Maximum account summary rows to return (default 8, max 25)").Build(),
            LookupMerchantHistory),

        new("toggle_allocation_rule", "Enable or pause an allocation rule",
            "Switches a portfolio or shared practice allocation rule on or off without deleting it.",
            true, new ToolSchema().Portfolio()
                .Int("ruleId", "Rule id from list_allocation_rules", required: true)
                .Bool("isActive", "true to enable, false to pause", required: true)
                .Bool("isPractice", "true for a shared Practice rule, false for a Portfolio rule (default false)").Build(),
            ToggleAllocationRule),

        new("copy_allocation_rule", "Copy a rule between Portfolio and Practice library",
            "Promotes a portfolio rule to your shared Practice rules library (toPractice=true), or copies a Practice rule into this portfolio as an override (toPractice=false).",
            true, new ToolSchema().Portfolio()
                .Int("ruleId", "Rule id from list_allocation_rules", required: true)
                .Bool("toPractice", "true to copy Portfolio -> Practice, false to copy Practice -> Portfolio", required: true).Build(),
            CopyAllocationRule),

        new("preview_allocation_rules", "Preview allocation rule matches",
            "Dry-run preview showing every unallocated bank transaction that active portfolio and practice rules would allocate, without saving any changes.",
            false, new ToolSchema().Portfolio().Build(),
            PreviewAllocationRules),

        new("save_allocation_rule", "Add or change an allocation rule",
            "Adds or updates a portfolio (or shared practice) bank allocation rule with multi-word include (AND), exclusion (NOT) words, direction, optional amount range, tax code and active flag. "
            + "A portfolio rule can be limited to one bank account (bankAccountId), and can record a rental entry for a property instead of allocating to an account "
            + "(propertyCode plus rentalAmount, e.g. InterestOnLoans or RentalIncome); the whole line goes to that one amount, through the same path as "
            + "allocate_bank_transaction_to_property, and the direction follows the amount (income for deposits, expenses for withdrawals).",
            true, new ToolSchema().Portfolio()
                .Int("ruleId", "Existing rule to change (omit to add a new rule)")
                .String("contains", "Primary phrase to look for", required: true)
                .String("containsAll", "Additional required words/phrases, comma-separated (up to 4 more)")
                .String("notContains", "Excluded words/phrases, comma-separated (up to 5)")
                .String("direction", "Any, Deposit or Withdrawal (default Any)", choices: ["Any", "Deposit", "Withdrawal"])
                .Int("accountId", "Target ledger account, from list_ledger_accounts (not needed with propertyCode)")
                .Int("bankAccountId", "Only lines imported into this bank account (its ledger account id, from list_unallocated or get_bank_feed)")
                .String("propertyCode", "Record a rental entry for the property with this payout code, from list_rental_properties")
                .String("rentalAmount", "With propertyCode: which rental amount the line goes to, as named in allocate_bank_transaction_to_property's amounts")
                .Int("taxCodeId", "Optional tax code, from list_tax_codes")
                .String("description", "Optional description override on allocations")
                .Number("amountMin", "Optional minimum absolute amount")
                .Number("amountMax", "Optional maximum absolute amount")
                .Int("sortOrder", "Priority order (lower runs first)")
                .Bool("isActive", "Whether the rule is active (default true)")
                .Bool("isPractice", "Save to your shared Practice rules library instead of only this portfolio (default false)").Build(),
            SaveAllocationRule),

        new("apply_allocation_rules", "Apply allocation rules",
            "Allocates every unallocated bank line matched by active portfolio and practice rules in one undoable batch. Returns batchKey for undo_batch.",
            true, new ToolSchema().Portfolio().Build(),
            ApplyAllocationRules),

        new("allocate_bank_transactions_bulk", "Bulk allocate bank transactions",
            "Allocates multiple unallocated bank lines in one undoable batch. Set preview true to check the lines and target accounts first without saving.",
            true, new ToolSchema().Portfolio()
                .Bool("preview", "Preview what would be allocated without saving (default false)")
                .Array("items", "Bank lines to allocate", new ToolSchema()
                    .Int("lineId", "Unallocated line id, from list_unallocated", required: true)
                    .Int("accountId", "Target ledger account, from list_ledger_accounts", required: true)
                    .Int("taxCodeId", "Optional tax code, from list_tax_codes")
                    .String("description", "Optional description override")
                    .Number("tax", "Optional tax in the amount, in dollars, when it isn't the code's rate (as allocate_bank_transaction)"), required: true).Build(),
            AllocateBankBulk),

        new("add_trade_from_bank_transaction", "Record a share trade from a bank transaction",
            "Records a Buy (for a withdrawal) or Sell (for a deposit) directly from an unallocated bank line, working out the unit price from units and brokerage, and matches them through Trade Clearing in one step.",
            true, new ToolSchema().Portfolio()
                .Int("lineId", "Unallocated line id, from list_unallocated", required: true)
                .String("market", "Stock exchange, e.g. ASX (default ASX)")
                .String("code", "Stock code, e.g. BHP", required: true)
                .String("name", "Security name (optional)")
                .Number("quantity", "Number of units", required: true)
                .Number("brokerage", "Brokerage in the trade currency (default 0)")
                .String("currency", "Three-letter trade currency (default AUD)")
                .Number("exchangeRate", "Units of trade currency per portfolio currency (default 1)")
                .Date("tradeDate", "Trade date (default: the bank line's date)")
                .String("comment", "Note to keep with the trade").Build(),
            AddTradeFromBank),

        new("list_undo_batches", "List recent coding and rule batches",
            "Recent bank allocation and rule change batches (from both the web site and MCP), with each batchKey for undo_batch.",
            false, new ToolSchema().Portfolio()
                .Int("limit", "Most batches to return (default 20, max 100)").Build(),
            async c => await c.Service<BankUndoService>().GetRecentBatchesAsync(c.PortfolioId, Math.Clamp(c.Int("limit") ?? 20, 1, 100))),

        new("undo_batch", "Undo a bank coding or rule batch",
            "Safely undoes a bank allocation or rule batch by batchKey, restoring bank lines back to Unallocated. Lines that were changed since the batch, ticked on a bank reconciliation, or fall in a locked period are skipped.",
            true, new ToolSchema().Portfolio()
                .String("batchKey", "Batch key from list_undo_batches, allocate_bank_transaction, allocate_bank_transactions_bulk or apply_allocation_rules", required: true).Build(),
            UndoBatch),

        new("export_practice_rules_sync", "Export Practice rules as portable sync JSON",
            "Exports the signed-in user's shared Practice allocation rules (never any client/portfolio data) in the portable bank-allocation-rules-sync JSON format.",
            false, new ToolSchema().Portfolio().Build(),
            ExportPracticeRulesSync),

        new("preview_practice_rules_sync", "Preview importing practice rules JSON",
            "Dry-run preview comparing an incoming bank-allocation-rules-sync JSON bundle against your Practice rules, reporting New, Update, Conflict, Unchanged and Unmapped GL codes.",
            false, new ToolSchema().Portfolio()
                .String("bundleJson", "JSON string in bank-allocation-rules-sync format", required: true).Build(),
            PreviewPracticeRulesSync),

        new("apply_practice_rules_sync", "Apply global/practice rules sync JSON",
            "Imports New and Updated global/practice rules from a bank-allocation-rules-sync JSON bundle into your Practice rules library. Unmapped GL codes are skipped; local conflicts are skipped unless overwriteConflicts is true.",
            true, new ToolSchema().Portfolio()
                .String("bundleJson", "JSON string in bank-allocation-rules-sync format", required: true)
                .Bool("overwriteConflicts", "Overwrite local practice rules that were updated more recently than the incoming bundle (default false)").Build(),
            ApplyPracticeRulesSync),
    ];

    private static async Task<object?> ListAllocationRules(AgentCall c)
    {
        var rules = await c.Service<AllocationRuleService>().GetEffectiveAsync(c.PortfolioId, c.Caller.UserId);
        var validAccounts = (await c.Service<ChartOfAccountsService>().GetJournalAccountsAsync(c.PortfolioId))
            .Where(a => !a.DisplayName.Contains(BankImportService.SuspenseAccountName))
            .Select(a => a.AccountId)
            .ToHashSet();
        var diag = AllocationRuleDiagnostics.Inspect(rules, validAccounts);
        return rules.Select(r =>
        {
            var d = diag.GetValueOrDefault((r.IsPractice, r.RuleId));
            return new
            {
                r.RuleId,
                Scope = r.IsPractice ? "Practice" : "Portfolio",
                r.SortOrder,
                r.IsActive,
                r.Contains,
                r.ContainsAll,
                r.NotContains,
                r.Direction,
                r.AccountId,
                r.AccountName,
                r.TaxCodeId,
                r.TaxCode,
                r.AmountMin,
                r.AmountMax,
                r.Description,
                r.BankAccountId,
                r.PropertyCode,
                RentalAmount = r.RentalField is { } rf && RentalRule.Field(rf) is { } field ? PortfolioManager.Core.Payouts.RentalPayoutInput.Key(field) : null,
                r.HitCount,
                r.LastUsed,
                ProblemLevel = d?.Level ?? 0,
                Problems = d?.Messages ?? [],
            };
        }).ToList();
    }

    private static async Task<object?> TestAllocationRules(AgentCall c)
    {
        var desc = c.String("description") ?? throw new AgentToolException(400, "description is required.");
        var amt = c.Decimal("amount") ?? throw new AgentToolException(400, "amount is required.");
        var dir = c.String("direction") ?? RuleDirection.Withdrawal;
        var signed = string.Equals(dir, RuleDirection.Deposit, StringComparison.OrdinalIgnoreCase) ? Math.Abs(amt) : -Math.Abs(amt);
        var sample = new UnallocatedLine(0, DateOnly.FromDateTime(DateTime.Today), desc, signed);
        var rules = await c.Service<AllocationRuleService>().GetEffectiveAsync(c.PortfolioId, c.Caller.UserId);
        var res = AllocationRule.Evaluate(rules, sample);
        return new
        {
            Winner = res.Winner is { } w
                ? new { w.RuleId, Scope = w.IsPractice ? "Practice" : "Portfolio", w.Contains, w.AccountId, w.AccountName, w.TaxCode }
                : null,
            Evaluations = res.Evaluations.Select(e => new
            {
                e.Rule.RuleId,
                Scope = e.Rule.IsPractice ? "Practice" : "Portfolio",
                e.Rule.Contains,
                e.Rule.AccountName,
                e.Matched,
                e.IsWinner,
                e.Status,
            }).ToList(),
        };
    }

    private static async Task<object?> PreviewAllocationRules(AgentCall c)
    {
        var matches = await c.Service<AllocationRuleService>().PreviewApplyAsync(c.PortfolioId, c.Caller.UserId);
        return new
        {
            MatchCount = matches.Count,
            Matches = matches.Select(m => new
            {
                m.Line.LineId,
                m.Line.Date,
                m.Line.Description,
                m.Line.Amount,
                RuleId = m.Rule.RuleId,
                RuleScope = m.Rule.IsPractice ? "Practice" : "Portfolio",
                RuleContains = m.Rule.Contains,
                m.Rule.AccountId,
                m.Rule.AccountName,
                m.Rule.TaxCode,
            }).ToList(),
        };
    }

    private static async Task<object?> SaveAllocationRule(AgentCall c)
    {
        var isPractice = c.Bool("isPractice", false);
        var accountId = c.Int("accountId") ?? (string.IsNullOrWhiteSpace(c.String("propertyCode"))
            ? throw new AgentToolException(400, "accountId is required (or propertyCode and rentalAmount for a property rule).")
            : 0);
        var input = new AllocationRuleInput
        {
            RuleId = c.Int("ruleId"),
            Contains = c.String("contains") ?? throw new AgentToolException(400, "contains is required."),
            ContainsAll = c.String("containsAll"),
            NotContains = c.String("notContains"),
            Direction = c.String("direction") ?? RuleDirection.Any,
            AccountId = accountId,
            TaxCodeId = c.Int("taxCodeId"),
            Description = c.String("description"),
            AmountMin = c.Decimal("amountMin"),
            AmountMax = c.Decimal("amountMax"),
            SortOrder = c.Int("sortOrder"),
            IsActive = c.Bool("isActive", true),
            IsPractice = isPractice,
            BankAccountId = c.Int("bankAccountId"),
            PropertyCode = c.String("propertyCode"),
            RentalField = c.String("rentalAmount"),
        };

        var svc = c.Service<AllocationRuleService>();
        if (isPractice)
        {
            var acct = (await c.Service<ChartOfAccountsService>().GetJournalAccountsAsync(c.PortfolioId))
                .FirstOrDefault(a => a.AccountId == accountId)
                ?? throw new AgentToolException(400, "Choose an account from list_ledger_accounts.");
            var num = AllocationRuleService.TryParseAccountNumber(acct.DisplayName)
                ?? throw new AgentToolException(400, "That account doesn't have an account number for a practice rule.");
            var acctName = acct.DisplayName.Contains(" - ") ? acct.DisplayName[(acct.DisplayName.IndexOf(" - ") + 3)..] : acct.DisplayName;
            string? taxCode = null;
            if (input.TaxCodeId is { } tid)
                taxCode = (await c.Service<SalesTaxService>().GetActiveCodesAsync(c.PortfolioId)).FirstOrDefault(t => t.TaxCodeId == tid)?.Code;
            var pr = await svc.SavePracticeRuleAsync(c.Caller.UserId, input, num, acctName, taxCode);
            if (!pr.Ok)
                throw new AgentToolException(400, pr.Error!);
            return new { Message = "Practice rule saved.", RuleId = pr.Id, Scope = "Practice" };
        }

        var res = await svc.SaveAsync(c.PortfolioId, input, actorUserId: c.Caller.UserId, source: "MCP");
        if (!res.Ok)
            throw new AgentToolException(400, res.Error!);
        return new { Message = "Rule saved.", RuleId = res.Id, Scope = "Portfolio" };
    }

    private static async Task<object?> ApplyAllocationRules(AgentCall c)
    {
        var applied = await c.Service<AllocationRuleService>().ApplyAsync(c.PortfolioId,
            ownerLoginId: c.Caller.UserId, actorUserId: c.Caller.UserId, source: "MCP");
        return new
        {
            Message = $"Allocated {applied.Allocated} transaction{(applied.Allocated == 1 ? "" : "s")}"
                + (applied.Skipped > 0 ? $" ({applied.Skipped} skipped)." : "."),
            applied.Allocated,
            applied.Skipped,
            applied.BatchKey,
            applied.Errors,
        };
    }

    private sealed class BulkAllocateRequest
    {
        public List<BulkItemDto> Items { get; set; } = [];
    }

    private sealed class BulkItemDto
    {
        public int? LineId { get; set; }
        public int? AccountId { get; set; }
        public int? TaxCodeId { get; set; }
        public string? Description { get; set; }
        public decimal? Tax { get; set; }
    }

    private static async Task<object?> AllocateBankBulk(AgentCall c)
    {
        var req = c.Bind<BulkAllocateRequest>();
        if (req.Items.Count == 0)
            throw new AgentToolException(400, "Send at least one item to allocate.");
        if (req.Items.Count > MaxImportLines)
            throw new AgentToolException(400, $"Send at most {MaxImportLines} items at a time.");

        var items = new List<BulkAllocationItem>(req.Items.Count);
        foreach (var it in req.Items)
        {
            if (it.LineId is not { } lid || it.AccountId is not { } aid)
                throw new AgentToolException(400, "Every item needs lineId and accountId.");
            items.Add(new BulkAllocationItem(lid, aid, it.Description, it.TaxCodeId, it.Tax));
        }

        if (c.Bool("preview", false))
        {
            var unallocated = (await c.Service<BankImportService>().GetUnallocatedAsync(c.PortfolioId)).ToDictionary(l => l.LineId);
            var accounts = (await c.Service<ChartOfAccountsService>().GetJournalAccountsAsync(c.PortfolioId)).ToDictionary(a => a.AccountId);
            return new
            {
                Preview = true,
                Count = items.Count,
                Items = items.Select(i => new
                {
                    i.LineId,
                    Found = unallocated.ContainsKey(i.LineId),
                    Date = unallocated.TryGetValue(i.LineId, out var ul) ? (DateOnly?)ul.Date : null,
                    LineDescription = ul?.Description,
                    Amount = ul?.Amount,
                    i.AccountId,
                    AccountName = accounts.TryGetValue(i.AccountId, out var ac) ? ac.DisplayName : "(not found)",
                    i.TaxCodeId,
                    i.Description,
                }).ToList(),
            };
        }

        var res = await c.Service<BankImportService>().AllocateBulkAsync(c.PortfolioId, items, actorUserId: c.Caller.UserId, source: "MCP");
        return new
        {
            Message = $"Allocated {res.Allocated} transaction{(res.Allocated == 1 ? "" : "s")}"
                + (res.Skipped > 0 ? $" ({res.Skipped} skipped)." : "."),
            res.Allocated,
            res.Skipped,
            res.BatchKey,
            res.Errors,
        };
    }

    private static async Task<object?> AddTradeFromBank(AgentCall c)
    {
        var lineId = c.RequiredInt("lineId");
        var input = new BankTradeInput
        {
            Market = c.String("market") ?? "ASX",
            Code = c.String("code") ?? throw new AgentToolException(400, "code is required."),
            Name = c.String("name"),
            Quantity = c.Decimal("quantity") ?? throw new AgentToolException(400, "quantity is required."),
            Brokerage = c.Decimal("brokerage") ?? 0m,
            Currency = c.String("currency") ?? "AUD",
            ExchangeRate = c.Decimal("exchangeRate") ?? 1m,
            TradeDate = c.Date("tradeDate"),
            Comment = c.String("comment"),
        };

        var (result, tradeId) = await c.Service<BankImportService>()
            .AddTradeAndMatchAsync(c.PortfolioId, lineId, input, DateOnly.FromDateTime(DateTime.Today));
        if (!result.Ok)
            throw new AgentToolException(400, result.Error!);
        return new { Message = "Trade recorded and matched to the bank line.", TradeId = tradeId, result.JournalId };
    }

    private static async Task<object?> UndoBatch(AgentCall c)
    {
        var key = c.String("batchKey") ?? throw new AgentToolException(400, "batchKey is required.");
        var res = await c.Service<BankUndoService>().UndoBatchAsync(c.PortfolioId, key);
        if (!res.Ok)
            throw new AgentToolException(400, res.Error!);
        return new
        {
            Message = res.SummaryMessage,
            res.BatchKey,
            res.Restored,
            res.Skipped,
        };
    }

    private static async Task<object?> ExportPracticeRulesSync(AgentCall c)
    {
        var bundle = await c.Service<GlobalRuleSyncService>().ExportAsync(c.Caller.UserId, c.PortfolioId);
        return new
        {
            bundle.Format,
            bundle.SchemaVersion,
            bundle.SourceApp,
            bundle.ExportedAtUtc,
            Count = bundle.Rules.Count,
            Json = GlobalRuleSyncService.SerializeBundle(bundle),
        };
    }

    private static async Task<object?> PreviewPracticeRulesSync(AgentCall c)
    {
        var json = c.String("bundleJson") ?? throw new AgentToolException(400, "bundleJson is required.");
        var (bundle, error) = GlobalRuleSyncService.ParseBundle(json);
        if (bundle is null)
            throw new AgentToolException(400, error!);
        return await c.Service<GlobalRuleSyncService>().PreviewImportAsync(c.Caller.UserId, c.PortfolioId, bundle);
    }

    private static async Task<object?> ApplyPracticeRulesSync(AgentCall c)
    {
        var json = c.String("bundleJson") ?? throw new AgentToolException(400, "bundleJson is required.");
        var (bundle, error) = GlobalRuleSyncService.ParseBundle(json);
        if (bundle is null)
            throw new AgentToolException(400, error!);
        var overwrite = c.Bool("overwriteConflicts", false);
        return await c.Service<GlobalRuleSyncService>().ApplyImportAsync(c.Caller.UserId, c.PortfolioId, bundle, overwrite);
    }

    private sealed class BatchMatchRequest
    {
        public List<BatchMatchItemDto> Items { get; set; } = [];
    }

    private sealed class BatchMatchItemDto
    {
        public string? Id { get; set; }
        public string? Description { get; set; }
        public decimal? Amount { get; set; }
        public string? Direction { get; set; }
    }

    private static async Task<object?> MatchNarrationsBatch(AgentCall c)
    {
        var req = c.Bind<BatchMatchRequest>();
        if (req.Items.Count == 0)
            throw new AgentToolException(400, "Send at least one item to match.");
        if (req.Items.Count > 250)
            throw new AgentToolException(400, "Send at most 250 items per call.");

        var inputs = req.Items.Select(i => new BatchNarrationInput(
            i.Id,
            i.Description ?? "",
            i.Amount ?? 0m,
            i.Direction ?? RuleDirection.Withdrawal)).ToList();

        return await c.Service<AllocationRuleService>().MatchBatchAsync(c.PortfolioId, inputs, c.Caller.UserId);
    }

    private static async Task<object?> LookupMerchantHistory(AgentCall c)
    {
        var kw = c.String("keyword") ?? throw new AgentToolException(400, "keyword is required.");
        if (kw.Length < 2)
            throw new AgentToolException(400, "keyword must be at least 2 characters.");
        var query = new MerchantHistoryQuery(
            kw,
            c.String("direction") ?? RuleDirection.Any,
            c.Bool("allAccessiblePortfolios", true) && c.Caller.PortfolioId is null, // a one-portfolio key never searches the others
            c.Int("yearsBack") ?? 5,
            c.Int("limit") ?? 8);
        return await c.Service<MerchantHistoryService>().LookupAsync(c.PortfolioId, c.Caller.UserId, query);
    }

    private static async Task<object?> ToggleAllocationRule(AgentCall c)
    {
        var ruleId = c.RequiredInt("ruleId");
        var isActive = c.Bool("isActive", true);
        var isPractice = c.Bool("isPractice", false);
        var svc = c.Service<AllocationRuleService>();
        var res = isPractice
            ? await svc.TogglePracticeRuleAsync(c.Caller.UserId, ruleId, isActive)
            : await svc.ToggleActiveAsync(c.PortfolioId, ruleId, isActive, actorUserId: c.Caller.UserId, source: "MCP");
        if (!res.Ok)
            throw new AgentToolException(400, res.Error!);
        return new { Message = isActive ? "Rule enabled." : "Rule paused.", RuleId = ruleId, IsPractice = isPractice, IsActive = isActive };
    }

    private static async Task<object?> CopyAllocationRule(AgentCall c)
    {
        var ruleId = c.RequiredInt("ruleId");
        var toPractice = c.Bool("toPractice", true);
        var svc = c.Service<AllocationRuleService>();
        var res = toPractice
            ? await svc.PromoteToPracticeAsync(c.PortfolioId, c.Caller.UserId, ruleId)
            : await svc.CopyPracticeToPortfolioAsync(c.PortfolioId, c.Caller.UserId, ruleId, c.Caller.UserId);
        if (!res.Ok)
            throw new AgentToolException(400, res.Error!);
        return new
        {
            Message = toPractice ? "Copied rule to Practice library." : "Copied Practice rule into this portfolio.",
            NewRuleId = res.Id,
            Scope = toPractice ? "Practice" : "Portfolio",
        };
    }
}
