using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.SalesTax;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Accounting;

public class UnallocatedModel(
    CurrentPortfolio current,
    BankImportService imports,
    AllocationRuleService rules,
    ChartOfAccountsService chart,
    SalesTaxService salesTax,
    BankUndoService undo) : PageModel
{
    [BindProperty(SupportsGet = true)] public string Side { get; set; } = "all"; // all, deposits, withdrawals, matched
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }

    public PortfolioSummary? Portfolio { get; private set; }
    public IReadOnlyList<UnallocatedLine> AllLines { get; private set; } = [];
    public IReadOnlyList<UnallocatedLine> Lines { get; private set; } = [];
    public IReadOnlyList<AccountChoice> Accounts { get; private set; } = [];
    public IReadOnlyList<TaxCode> TaxCodes { get; private set; } = [];
    public string TaxName { get; private set; } = "Tax";

    /// <summary>The rule that would allocate each line, by line id.</summary>
    public IReadOnlyDictionary<int, AllocationRule> Suggested { get; private set; } = new Dictionary<int, AllocationRule>();

    public IReadOnlyList<BankUndoBatch> RecentBatches { get; private set; } = [];

    public int DepositCount { get; private set; }
    public int WithdrawalCount { get; private set; }

    public async Task OnGetAsync()
    {
        await LoadAsync();
    }

    public async Task<IActionResult> OnPostApplyAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return Forbid();
        var userId = CurrentPortfolio.UserId(User);
        var applied = await rules.ApplyAsync(Portfolio.PortfolioId, ownerLoginId: userId, actorUserId: userId, source: "Web");
        TempData["Message"] = RulesMessage(applied);
        if (applied.BatchKey is { Length: > 0 } key)
            TempData["UndoBatchKey"] = key;
        if (applied.Errors.Count > 0)
            TempData["Error"] = string.Join(" ", applied.Errors);
        return RedirectToPage(new { Side, Search });
    }

    public async Task<IActionResult> OnPostInlineAsync(int lineId, int accountId, int? taxCodeId)
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return Forbid();

        var userId = CurrentPortfolio.UserId(User);
        var result = await imports.AllocateToAccountAsync(Portfolio.PortfolioId, lineId, accountId, null, taxCodeId, null,
            recordUndo: true, actorUserId: userId, source: "Web");
        if (result.Ok)
        {
            TempData["Message"] = "Transaction allocated.";
            if (result.BatchKey is { Length: > 0 } key)
                TempData["UndoBatchKey"] = key;
        }
        else
        {
            TempData["Error"] = result.Error;
        }
        return RedirectToPage(new { Side, Search });
    }

    public async Task<IActionResult> OnPostBulkAsync(int[] selectedLineIds, int bulkAccountId, int? bulkTaxCodeId, string? bulkDescription)
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return Forbid();
        if (selectedLineIds is null || selectedLineIds.Length == 0)
        {
            TempData["Error"] = "Tick at least one transaction to bulk allocate.";
            return RedirectToPage(new { Side, Search });
        }
        if (bulkAccountId <= 0)
        {
            TempData["Error"] = "Choose an account for the selected transactions.";
            return RedirectToPage(new { Side, Search });
        }

        var userId = CurrentPortfolio.UserId(User);
        var items = selectedLineIds.Distinct()
            .Select(id => new BulkAllocationItem(id, bulkAccountId, bulkDescription, bulkTaxCodeId))
            .ToList();
        var res = await imports.AllocateBulkAsync(Portfolio.PortfolioId, items, actorUserId: userId, source: "Web");

        TempData["Message"] = $"Allocated {res.Allocated} transaction{(res.Allocated == 1 ? "" : "s")}"
            + (res.Skipped > 0 ? $" ({res.Skipped} skipped: locked or already allocated)." : ".");
        if (res.BatchKey is { Length: > 0 } key)
            TempData["UndoBatchKey"] = key;
        if (res.Errors.Count > 0)
            TempData["Error"] = string.Join(" ", res.Errors);

        return RedirectToPage(new { Side, Search });
    }

    public async Task<IActionResult> OnPostUndoAsync(string batchKey)
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return Forbid();

        var res = await undo.UndoBatchAsync(Portfolio.PortfolioId, batchKey);
        if (res.Ok && res.Restored > 0)
            TempData["Message"] = res.SummaryMessage;
        else
            TempData["Error"] = res.SummaryMessage;

        return RedirectToPage(new { Side, Search });
    }

    public static string RulesMessage(RulesApplied applied) =>
        $"Allocation rules allocated {applied.Allocated} transaction{(applied.Allocated == 1 ? "" : "s")}"
        + (applied.Skipped > 0 ? $"; {applied.Skipped} matching a rule couldn't be allocated (in a locked year, or already allocated)." : ".");

    private async Task LoadAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return;

        var userId = CurrentPortfolio.UserId(User);
        AllLines = await imports.GetUnallocatedAsync(Portfolio.PortfolioId);
        Suggested = await rules.SuggestAsync(Portfolio.PortfolioId, AllLines, ownerLoginId: userId);
        Accounts = (await chart.GetJournalAccountsAsync(Portfolio.PortfolioId))
            .Where(a => !a.DisplayName.Contains(BankImportService.SuspenseAccountName))
            .ToList();
        if (await salesTax.GetSetupAsync(Portfolio.PortfolioId) is { } setup)
        {
            TaxName = setup.TaxName;
            TaxCodes = await salesTax.GetActiveCodesAsync(Portfolio.PortfolioId);
        }
        RecentBatches = await undo.GetRecentBatchesAsync(Portfolio.PortfolioId, 15);

        DepositCount = AllLines.Count(l => l.IsDeposit);
        WithdrawalCount = AllLines.Count(l => !l.IsDeposit);

        IEnumerable<UnallocatedLine> filtered = Side switch
        {
            "deposits" => AllLines.Where(l => l.IsDeposit),
            "withdrawals" => AllLines.Where(l => !l.IsDeposit),
            "matched" => AllLines.Where(l => Suggested.ContainsKey(l.LineId)),
            _ => AllLines,
        };

        if (!string.IsNullOrWhiteSpace(Search))
        {
            var q = Search.Trim();
            filtered = filtered.Where(l => l.Description.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        Lines = filtered.ToList();
    }
}
