using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.SalesTax;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Accounting;

/// <summary>
/// Allocation rules for imported bank lines: portfolio rules + shared practice rules,
/// problem diagnostics, active toggle, Client <-> Practice copy, and live rule tester.
/// </summary>
public class RulesModel(
    CurrentPortfolio current,
    AllocationRuleService rules,
    ChartOfAccountsService chart,
    SalesTaxService salesTax,
    BankUndoService undo) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? Id { get; set; }
    [BindProperty(SupportsGet = true)] public bool Practice { get; set; }
    [BindProperty(SupportsGet = true)] public string Scope { get; set; } = "all"; // all, portfolio, practice, problems
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }

    [BindProperty(SupportsGet = true)] public string? TestDescription { get; set; }
    [BindProperty(SupportsGet = true)] public decimal? TestAmount { get; set; }
    [BindProperty(SupportsGet = true)] public string TestDirection { get; set; } = RuleDirection.Withdrawal;

    [BindProperty] public AllocationRuleInput Input { get; set; } = new();

    public PortfolioSummary? Portfolio { get; private set; }
    public IReadOnlyList<AllocationRule> AllRules { get; private set; } = [];
    public IReadOnlyList<AllocationRule> VisibleRules { get; private set; } = [];
    public IReadOnlyDictionary<(bool IsPractice, int RuleId), RuleDiagnostic> Diagnostics { get; private set; }
        = new Dictionary<(bool, int), RuleDiagnostic>();
    public IReadOnlyList<AccountChoice> Accounts { get; private set; } = [];
    public IReadOnlyList<TaxCode> TaxCodes { get; private set; } = [];
    public string TaxName { get; private set; } = "Tax";
    public RuleTestResult? TestResult { get; private set; }
    public int ProblemCount { get; private set; }
    public int PracticeRuleCount { get; private set; }
    public int PortfolioRuleCount { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? contains)
    {
        if (await LoadAsync() is { } refusal)
            return refusal;

        if (Id is { } id && AllRules.FirstOrDefault(r => r.RuleId == id && r.IsPractice == Practice) is { } rule)
        {
            Input = new AllocationRuleInput
            {
                RuleId = rule.RuleId,
                Contains = rule.Contains,
                ContainsAll = rule.ContainsAll,
                NotContains = rule.NotContains,
                Direction = rule.Direction,
                AccountId = rule.AccountId,
                Description = rule.Description,
                SortOrder = rule.SortOrder,
                TaxCodeId = rule.TaxCodeId,
                AmountMin = rule.AmountMin,
                AmountMax = rule.AmountMax,
                IsActive = rule.IsActive,
                IsPractice = rule.IsPractice,
            };
        }
        else if (!string.IsNullOrWhiteSpace(contains))
        {
            Input.Contains = contains.Trim();
        }

        if (!string.IsNullOrWhiteSpace(TestDescription))
        {
            var abs = Math.Abs(TestAmount ?? 50m);
            var signed = TestDirection == RuleDirection.Deposit ? abs : -abs;
            var sample = new UnallocatedLine(0, DateOnly.FromDateTime(DateTime.Today), TestDescription, signed);
            TestResult = AllocationRule.Evaluate(AllRules, sample);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (await LoadAsync() is { } refusal)
            return refusal;

        var loginId = CurrentPortfolio.UserId(User);
        ProcResult result;
        if (Input.IsPractice)
        {
            var acct = Accounts.FirstOrDefault(a => a.AccountId == Input.AccountId);
            var acctNum = AllocationRuleService.TryParseAccountNumber(acct?.DisplayName);
            if (acct is null || acctNum is not { } num || num <= 0)
            {
                ModelState.AddModelError(string.Empty, "Choose an account with an account number from the list.");
                return Page();
            }
            var acctName = acct.DisplayName.Contains(" - ") ? acct.DisplayName[(acct.DisplayName.IndexOf(" - ") + 3)..] : acct.DisplayName;
            var taxCode = Input.TaxCodeId is { } tid ? TaxCodes.FirstOrDefault(t => t.TaxCodeId == tid)?.Code : null;
            result = await rules.SavePracticeRuleAsync(loginId, Input, num, acctName, taxCode);
        }
        else
        {
            result = await rules.SaveAsync(Portfolio!.PortfolioId, Input, actorUserId: loginId);
        }

        if (!result.Ok)
        {
            ModelState.AddModelError(string.Empty, result.Error!);
            return Page();
        }
        TempData["Message"] = (Input.IsPractice ? "Practice rule " : "Rule ") + (Input.RuleId is null ? "added." : "saved.");
        return RedirectToPage(new { Scope, Search });
    }

    public async Task<IActionResult> OnPostToggleAsync(int ruleId, bool isPractice, bool active)
    {
        if (await LoadAsync() is { } refusal)
            return refusal;
        var loginId = CurrentPortfolio.UserId(User);
        var result = isPractice
            ? await rules.TogglePracticeRuleAsync(loginId, ruleId, active)
            : await rules.ToggleActiveAsync(Portfolio!.PortfolioId, ruleId, active, actorUserId: loginId);
        TempData[result.Ok ? "Message" : "Error"] = result.Ok ? (active ? "Rule enabled." : "Rule disabled.") : result.Error;
        return RedirectToPage(new { Scope, Search });
    }

    public async Task<IActionResult> OnPostPromoteAsync(int ruleId)
    {
        if (await LoadAsync() is { } refusal)
            return refusal;
        var result = await rules.PromoteToPracticeAsync(Portfolio!.PortfolioId, CurrentPortfolio.UserId(User), ruleId);
        TempData[result.Ok ? "Message" : "Error"] = result.Ok
            ? "Copied to your Practice rules library — it will now match across your other portfolios too."
            : result.Error;
        return RedirectToPage(new { Scope, Search });
    }

    public async Task<IActionResult> OnPostCopyToPortfolioAsync(int ruleId)
    {
        if (await LoadAsync() is { } refusal)
            return refusal;
        var result = await rules.CopyPracticeToPortfolioAsync(Portfolio!.PortfolioId, CurrentPortfolio.UserId(User), ruleId, CurrentPortfolio.UserId(User));
        TempData[result.Ok ? "Message" : "Error"] = result.Ok
            ? "Copied to this portfolio's rules (overrides the practice rule here)."
            : result.Error;
        return RedirectToPage(new { Scope, Search });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int ruleId, bool isPractice)
    {
        if (await LoadAsync() is { } refusal)
            return refusal;
        var loginId = CurrentPortfolio.UserId(User);
        var result = isPractice
            ? await rules.DeletePracticeRuleAsync(loginId, ruleId)
            : await rules.DeleteAsync(Portfolio!.PortfolioId, ruleId, actorUserId: loginId);
        if (result.Ok)
            TempData["Message"] = isPractice ? "Practice rule deleted." : "Rule deleted.";
        else
            TempData["Error"] = result.Error;
        return RedirectToPage(new { Scope, Search });
    }

    public async Task<IActionResult> OnPostUndoAsync(string batchKey)
    {
        var portfolio = await current.GetSelectedAsync();
        if (portfolio is null)
            return Forbid();
        var res = await undo.UndoBatchAsync(portfolio.PortfolioId, batchKey);
        TempData[res.Ok && res.Restored > 0 ? "Message" : "Error"] = res.SummaryMessage;
        return RedirectToPage(new { Scope, Search });
    }

    private async Task<IActionResult?> LoadAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return HttpMethods.IsGet(Request.Method) ? Page() : Forbid();

        var loginId = CurrentPortfolio.UserId(User);
        Accounts = (await chart.GetJournalAccountsAsync(Portfolio.PortfolioId))
            .Where(a => !a.DisplayName.Contains(BankImportService.SuspenseAccountName))
            .ToList();
        if (await salesTax.GetSetupAsync(Portfolio.PortfolioId) is { } setup)
        {
            TaxName = setup.TaxName;
            TaxCodes = await salesTax.GetActiveCodesAsync(Portfolio.PortfolioId);
        }

        AllRules = await rules.GetEffectiveAsync(Portfolio.PortfolioId, loginId);
        var validAccountIds = Accounts.Select(a => a.AccountId).ToHashSet();
        Diagnostics = AllocationRuleDiagnostics.Inspect(AllRules, validAccountIds);

        PortfolioRuleCount = AllRules.Count(r => !r.IsPractice);
        PracticeRuleCount = AllRules.Count(r => r.IsPractice);
        ProblemCount = AllRules.Count(r => Diagnostics.TryGetValue((r.IsPractice, r.RuleId), out var d) && d.Level > RuleDiagnostic.Ok);

        IEnumerable<AllocationRule> filtered = Scope switch
        {
            "portfolio" => AllRules.Where(r => !r.IsPractice),
            "practice" => AllRules.Where(r => r.IsPractice),
            "problems" => AllRules.Where(r => Diagnostics.TryGetValue((r.IsPractice, r.RuleId), out var d) && d.Level > RuleDiagnostic.Ok),
            _ => AllRules,
        };

        if (!string.IsNullOrWhiteSpace(Search))
        {
            var q = Search.Trim();
            filtered = filtered.Where(r =>
                r.Contains.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (r.ContainsAll?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || (r.NotContains?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || r.AccountName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (r.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        }

        VisibleRules = filtered.ToList();
        return null;
    }
}
