using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Debt;
using PortfolioManager.Core.Tax;
using PortfolioManager.Core.TaxWork;

namespace PortfolioManager.Web.Api;

/// <summary>
/// Tools found missing while coding bank feeds by connector: one account's transactions, recoding chosen lines, deleting
/// and bulk-saving rules, loans linked to properties, the lock date and a books health check.
/// </summary>
public sealed partial class AgentTools
{
    private const int MaxRulesAtOnce = 100;

    private static List<AgentTool> BuildLedgerTools() =>
    [
        new("list_account_transactions", "List one ledger account's transactions",
            "Every journal line in one ledger account between two dates, oldest first, with the opening balance, a running balance "
            + "after each line (debits less credits, so a bank account in credit is positive and a loan or card owed is negative) and "
            + $"the closing balance. Works for bank feed accounts. At most {AccountTransactionsService.MaxLines} lines; narrow the dates if truncated.",
            false, new ToolSchema().Portfolio()
                .Int("accountId", "The ledger account, from list_ledger_accounts", required: true)
                .Date("from", "First date (default: start of the current financial year)")
                .Date("to", "Last date (default: today)").Build(),
            ListAccountTransactions),

        new("unallocate_bank_transactions", "Put chosen bank lines back to unallocated",
            "Undoes the coding of the chosen bank lines only (the rest of their batch stays), so they can be coded again. Lines in a "
            + "locked period or ticked on a bank reconciliation are skipped. A payout or rental entry a line was matched to stays and is named, "
            + "so it can be deleted too if it was made only for that line.",
            true, new ToolSchema().Portfolio()
                .Array("lineIds", "Bank line ids (the lineId list_unallocated gave when the line was uncoded)", new ToolSchema().Int("lineId", "Line id"), required: true).Build(),
            UnallocateBank),

        new("delete_allocation_rule", "Delete an allocation rule",
            "Deletes a portfolio rule (undoable with undo_batch) or one of your shared practice rules. Lines it already coded stay coded.",
            true, new ToolSchema().Portfolio()
                .Int("ruleId", "Rule id from list_allocation_rules", required: true)
                .Bool("isPractice", "true for a shared practice rule (default false)").Build(),
            DeleteAllocationRule),

        new("save_allocation_rules", "Add or change many allocation rules",
            $"Saves up to {MaxRulesAtOnce} portfolio rules in one call; each item takes the same fields as save_allocation_rule (not isPractice). "
            + "Each is saved on its own, so one bad item doesn't stop the rest; the result lists each item's rule id or error.",
            true, new ToolSchema().Portfolio()
                .Array("rules", "The rules", new ToolSchema()
                    .Int("ruleId", "Existing rule to change (omit to add)")
                    .String("contains", "Primary phrase to look for", required: true)
                    .String("containsAll", "More required words, comma-separated")
                    .String("notContains", "Excluded words, comma-separated")
                    .String("direction", "Any, Deposit or Withdrawal", choices: ["Any", "Deposit", "Withdrawal"])
                    .Int("accountId", "Target ledger account (not needed with propertyCode)")
                    .Int("bankAccountId", "Only lines from this bank account")
                    .String("propertyCode", "Record a rental entry for this property instead")
                    .String("rentalAmount", "With propertyCode: the rental amount, e.g. InterestOnLoans")
                    .Int("taxCodeId", "Tax code")
                    .String("description", "Description override")
                    .Number("amountMin", "Minimum absolute amount")
                    .Number("amountMax", "Maximum absolute amount")
                    .Int("sortOrder", "Priority (lower runs first)")
                    .Bool("isActive", "Active (default true)"), required: true).Build(),
            SaveAllocationRules),

        new("list_loans", "List loans",
            "Loans on the Debt > Loans page: lender, kind, rate, deductible %, status (Open or Closed, closed date, refinanced to), the ledger liability "
            + "and interest accounts they read from, the rental property each is linked to, and for the chosen financial year the opening and closing "
            + "balance, interest, fees and deductible interest. Interest is read from the loan's entries, its interest account, and bank lines in its "
            + "account coded to an interest account or matched to a rental entry. Loans closed before the year are left out unless includeClosed is true.",
            false, new ToolSchema().Portfolio()
                .Int("financialYear", "Year ending, e.g. 2026 for 2025-26 (default: the current year)")
                .Bool("includeClosed", "Also list loans closed before the year (default false)").Build(),
            ListLoans),

        new("link_loan_to_property", "Link or unlink a loan and a rental property",
            "Links a loan to a rental property, so its deductible interest is added to the property's interest on the rental schedule. Interest a "
            + "rental entry already records (the loan's bank line was matched to it) is counted once. Leave out propertyId to unlink.",
            true, new ToolSchema().Portfolio()
                .Int("loanId", "From list_loans", required: true)
                .Int("propertyId", "From list_rental_properties (leave out to unlink)").Build(),
            LinkLoan),

        new("get_lock_date", "Show the locked period",
            "The date the books are locked to (nothing on or before it can be changed), when it was set and by whom.",
            false, new ToolSchema().Portfolio().Build(),
            async c => await c.Service<LockedPeriodService>().GetAsync(c.PortfolioId)),

        new("get_books_health_check", "Check the books for gaps",
            "Things worth a review, each with what's wrong, the amount, a link to the page that fixes it, whether it's serious, and a key: rental "
            + "schedules (interest, weeks rented, depreciation, capital works or borrowing expenses claimed last year but not this year), loans "
            + "(nothing recorded, no interest for 45 days, paid out and could be closed, closed but active), clearing and suspense accounts not at nil, "
            + "unamortised borrowing costs after a loan closed, broken or overdue bank reconciliations, bank accounts with no feed or reconciliation, "
            + "no lock date after a finished year, uncoded bank lines, failed feeds, and registers that differ from the ledger. Dismissed items are "
            + "listed apart with their reason; they come back when their amount changes. Read only.",
            false, new ToolSchema().Portfolio().Build(),
            async c =>
            {
                var r = await c.Service<BooksHealthCheckService>().ReportAsync(c.PortfolioId, DateOnly.FromDateTime(DateTime.Today));
                return new
                {
                    Issues = r.Issues.Select(i => new { i.Area, i.Message, i.Link, i.Serious, i.Amount, Key = i.DismissKey }),
                    Dismissed = r.Dismissed.Select(x => new { x.Issue.Area, x.Issue.Message, x.Issue.Amount, Key = x.Issue.DismissKey, x.Dismissal.Reason, x.Dismissal.By, x.Dismissal.When }),
                };
            }),

        new("dismiss_health_check_item", "Dismiss or bring back a health check item",
            "Dismisses an item on get_books_health_check with a reason (it comes back if its amount changes), or brings a dismissed one back "
            + "with restore true. Only dismiss what the person has said is fine.",
            true, new ToolSchema().Portfolio()
                .String("key", "The item's key, from get_books_health_check", required: true)
                .String("reason", "Why it's fine (required to dismiss)")
                .Bool("restore", "Bring a dismissed item back instead (default false)").Build(),
            async c =>
            {
                var service = c.Service<BooksHealthCheckService>();
                var key = c.String("key") ?? throw new AgentToolException(400, "key is required.");
                if (c.Bool("restore", false))
                    return Done(await service.RestoreAsync(c.PortfolioId, key), "Brought back.");
                return Done(await service.DismissAsync(c.PortfolioId, key, c.String("reason") ?? "",
                    string.IsNullOrWhiteSpace(c.Caller.Email) ? c.Caller.KeyName : c.Caller.Email, DateOnly.FromDateTime(DateTime.Today)),
                    "Dismissed. It comes back if its amount changes.");
            }),
    ];

    private static async Task<object?> ListAccountTransactions(AgentCall c)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var from = c.Date("from") ?? FinancialYear.StartDate(FinancialYear.EndYearFor(today));
        var to = c.Date("to") ?? today;
        if (to < from)
            throw new AgentToolException(400, "to must be on or after from.");
        return await c.Service<AccountTransactionsService>().GetAsync(c.PortfolioId, c.RequiredInt("accountId"), from, to)
            ?? throw new AgentToolException(404, "That account isn't one of this portfolio's. list_ledger_accounts gives the ids.");
    }

    private sealed class LineIdsRequest
    {
        public List<int> LineIds { get; set; } = [];
    }

    private static async Task<object?> UnallocateBank(AgentCall c)
    {
        var ids = c.Bind<LineIdsRequest>().LineIds;
        if (ids.Count == 0)
            throw new AgentToolException(400, "Send at least one lineId.");
        if (ids.Count > MaxImportLines)
            throw new AgentToolException(400, $"Send at most {MaxImportLines} lines at a time.");
        var result = await c.Service<BankUndoService>().UnallocateLinesAsync(c.PortfolioId, ids);
        return new
        {
            Message = $"{result.Restored} line{(result.Restored == 1 ? " is" : "s are")} unallocated again.",
            result.Restored,
            Notes = result.Skipped.Select(s => new { LineId = s.RecordId, s.Reason }),
        };
    }

    private static async Task<object?> DeleteAllocationRule(AgentCall c)
    {
        var ruleId = c.RequiredInt("ruleId");
        var svc = c.Service<AllocationRuleService>();
        var res = c.Bool("isPractice", false)
            ? await svc.DeletePracticeRuleAsync(c.Caller.UserId, ruleId)
            : await svc.DeleteAsync(c.PortfolioId, ruleId, actorUserId: c.Caller.UserId, source: "MCP");
        return res.Ok ? new { Message = "Rule deleted.", RuleId = ruleId } : throw new AgentToolException(400, res.Error!);
    }

    private sealed class RulesRequest
    {
        public List<RuleDto> Rules { get; set; } = [];
    }

    private sealed class RuleDto
    {
        public int? RuleId { get; set; }
        public string? Contains { get; set; }
        public string? ContainsAll { get; set; }
        public string? NotContains { get; set; }
        public string? Direction { get; set; }
        public int? AccountId { get; set; }
        public int? BankAccountId { get; set; }
        public string? PropertyCode { get; set; }
        public string? RentalAmount { get; set; }
        public int? TaxCodeId { get; set; }
        public string? Description { get; set; }
        public decimal? AmountMin { get; set; }
        public decimal? AmountMax { get; set; }
        public int? SortOrder { get; set; }
        public bool? IsActive { get; set; }
    }

    private static async Task<object?> SaveAllocationRules(AgentCall c)
    {
        var rules = c.Bind<RulesRequest>().Rules;
        if (rules.Count == 0)
            throw new AgentToolException(400, "Send at least one rule.");
        if (rules.Count > MaxRulesAtOnce)
            throw new AgentToolException(400, $"Send at most {MaxRulesAtOnce} rules at a time.");
        var svc = c.Service<AllocationRuleService>();
        var results = new List<object>();
        var saved = 0;
        for (var i = 0; i < rules.Count; i++)
        {
            var r = rules[i];
            if (string.IsNullOrWhiteSpace(r.Contains) || r.AccountId is null && string.IsNullOrWhiteSpace(r.PropertyCode))
            {
                results.Add(new { Item = i + 1, Error = "Each rule needs contains, and accountId or propertyCode." });
                continue;
            }
            var res = await svc.SaveAsync(c.PortfolioId, new AllocationRuleInput
            {
                RuleId = r.RuleId,
                Contains = r.Contains,
                ContainsAll = r.ContainsAll,
                NotContains = r.NotContains,
                Direction = r.Direction ?? RuleDirection.Any,
                AccountId = r.AccountId ?? 0,
                BankAccountId = r.BankAccountId,
                PropertyCode = r.PropertyCode,
                RentalField = r.RentalAmount,
                TaxCodeId = r.TaxCodeId,
                Description = r.Description,
                AmountMin = r.AmountMin,
                AmountMax = r.AmountMax,
                SortOrder = r.SortOrder,
                IsActive = r.IsActive ?? true,
            }, actorUserId: c.Caller.UserId, source: "MCP");
            if (res.Ok)
                saved++;
            results.Add(res.Ok ? new { Item = i + 1, RuleId = res.Id } : new { Item = i + 1, Error = res.Error });
        }
        return new { Message = $"Saved {saved} of {rules.Count} rules.", Saved = saved, Results = results };
    }

    private static async Task<object?> ListLoans(AgentCall c)
    {
        var year = c.Int("financialYear") ?? FinancialYear.EndYearFor(DateOnly.FromDateTime(DateTime.Today));
        var (loans, entries) = await c.Service<LoanService>().GetAsync(c.PortfolioId);
        var rentals = c.Service<RentalService>();
        var links = await rentals.GetLoanLinksAsync(c.PortfolioId);
        var properties = (await rentals.GetPropertiesAsync(c.PortfolioId)).ToDictionary(p => p.Id);
        var from = FinancialYear.StartDate(year);
        var to = FinancialYear.EndDate(year);
        return new
        {
            FinancialYear = FinancialYear.Label(year),
            Loans = loans.Where(l => c.Bool("includeClosed", false) || !l.ClosedBefore(from)).Select(l =>
            {
                var y = LoanCalc.Year(l, entries, from, to);
                var propertyId = links.TryGetValue(l.Id, out var pid) ? (int?)pid : null;
                return new
                {
                    LoanId = l.Id,
                    l.Name,
                    l.Lender,
                    l.Kind,
                    l.RatePercent,
                    l.DeductiblePercent,
                    l.Status,
                    ClosedDate = l.Closed,
                    RefinancedToLoanId = l.RefinancedToId,
                    SuggestClosing = LoanStatusCheck.SuggestClose(l, entries, DateOnly.FromDateTime(DateTime.Today)),
                    Warning = LoanStatusCheck.ClosedWarning(l, entries, DateOnly.FromDateTime(DateTime.Today)),
                    LedgerAccountId = l.AccountId,
                    InterestAccountId = l.InterestAccountId,
                    PropertyId = propertyId,
                    PropertyAddress = propertyId is { } p && properties.TryGetValue(p, out var prop) ? prop.Address : null,
                    Entries = entries.Count(e => e.LoanId == l.Id),
                    y.OpeningBalance,
                    y.ClosingBalance,
                    y.Interest,
                    y.Fees,
                    DeductibleInterest = y.Deductible,
                };
            }),
        };
    }

    private static async Task<object?> LinkLoan(AgentCall c)
    {
        var loanId = c.RequiredInt("loanId");
        var propertyId = c.Int("propertyId") ?? 0;
        var res = await c.Service<RentalService>().LinkLoanAsync(c.PortfolioId, loanId, propertyId);
        return res.Ok
            ? new { Message = propertyId == 0 ? "Loan unlinked." : "Loan linked. Its interest is used on the property's schedule when it shows any." }
            : throw new AgentToolException(400, res.Error!);
    }
}
