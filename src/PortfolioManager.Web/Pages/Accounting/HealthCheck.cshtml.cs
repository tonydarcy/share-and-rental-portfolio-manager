using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Accounting;

/// <summary>Lists gaps that make the books look complete when they aren't (read only).</summary>
public class HealthCheckModel(CurrentPortfolio current, BooksHealthCheckService health) : PageModel
{
    public PortfolioSummary? Portfolio { get; private set; }
    public IReadOnlyList<HealthIssue> Issues { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return Page();
        Issues = (await health.CheckAsync(Portfolio.PortfolioId, StatementsModel.Today)).OrderByDescending(i => i.Serious).ToList();
        return Page();
    }
}
