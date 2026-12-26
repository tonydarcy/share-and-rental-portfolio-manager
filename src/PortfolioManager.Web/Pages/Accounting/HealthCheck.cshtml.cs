using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Accounting;

/// <summary>Lists things worth a review in the books; items can be dismissed with a reason and come back when their amount changes.</summary>
public class HealthCheckModel(CurrentPortfolio current, BooksHealthCheckService health) : PageModel
{
    public PortfolioSummary? Portfolio { get; private set; }
    public IReadOnlyList<HealthIssue> Issues { get; private set; } = [];
    public IReadOnlyList<(HealthIssue Issue, HealthDismissal Dismissal)> Dismissed { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public bool ShowDismissed { get; set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return Page();
        var report = await health.ReportAsync(Portfolio.PortfolioId, StatementsModel.Today);
        (Issues, Dismissed) = (report.Issues, report.Dismissed);
        return Page();
    }

    public async Task<IActionResult> OnPostDismissAsync(string key, string? reason)
    {
        if (await current.GetSelectedAsync() is not { } p)
            return RedirectToPage();
        var r = await health.DismissAsync(p.PortfolioId, key, reason ?? "", User.Identity?.Name, StatementsModel.Today);
        Message = r.Ok ? "Dismissed. It comes back if its amount changes." : r.Error;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRestoreAsync(string key)
    {
        if (await current.GetSelectedAsync() is not { } p)
            return RedirectToPage();
        var r = await health.RestoreAsync(p.PortfolioId, key);
        Message = r.Ok ? "Brought back." : r.Error;
        return RedirectToPage(new { showDismissed = true });
    }
}
