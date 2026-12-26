using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.Cash;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.Validation;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Cash;

public class AddModel(CurrentPortfolio current, CashService cash) : PageModel
{
    [BindProperty]
    public CashForm Input { get; set; } = new();

    /// <summary>The cash transaction being changed, when the page was opened from Edit on the Cash page.</summary>
    [BindProperty(SupportsGet = true)]
    public int? Id { get; set; }

    [TempData]
    public string? Success { get; set; }

    [TempData]
    public string? Problem { get; set; }

    public PortfolioSummary? Portfolio { get; private set; }
    public string PortfolioCurrency { get; private set; } = "AUD";
    public IReadOnlyList<BankAccount> BankAccounts { get; private set; } = [];

    public async Task OnGetAsync()
    {
        if (!await LoadAsync())
            return;
        Input = new CashForm { Date = DateOnly.FromDateTime(DateTime.Now), Direction = "Deposit" };
        if (Id is { } id)
        {
            if (await cash.GetTransactionAsync(Portfolio!.PortfolioId, id) is not { } stored)
            {
                Problem = "That cash transaction wasn't found in this portfolio.";
                Id = null;
            }
            else if (stored.TradeId is > 0)
            {
                Problem = $"That is the cash side of trade #{stored.TradeId}. Change it by editing the trade.";
                Id = null;
            }
            else
                Input = CashService.ToForm(stored);
        }
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadAsync() || Id is not { } id)
            return RedirectToPage("/Cash/Index");
        var result = await cash.DeleteAsync(Portfolio!.PortfolioId, id);
        TempData["CashMessage"] = result.Ok ? "Cash transaction deleted, with its journal." : result.Error;
        return RedirectToPage("/Cash/Index");
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAsync())
            return Page();

        var result = CashEntry.Validate(Input, FormRules.LatestToday(DateTime.UtcNow));
        foreach (var e in result.Errors)
        {
            // Keep the binder's own message (e.g. "not a number") rather than adding a second one
            var key = $"{nameof(Input)}.{e.Field}";
            if (ModelState[key] is not { Errors.Count: > 0 })
                ModelState.AddModelError(key, e.Message);
        }
        if (!ModelState.IsValid || result.Value is not { } entry)
            return Page();

        entry = entry with { Currency = CashEntry.ResolveCurrency(entry.Currency, entry.BankAccount, BankAccounts) };
        if (Id is { } id)
        {
            var replaced = await cash.ReplaceAsync(Portfolio!.PortfolioId, id, entry);
            if (!replaced.Ok)
            {
                ModelState.AddModelError(string.Empty, $"The cash transaction wasn't changed. {replaced.Error}");
                return Page();
            }
            TempData["CashMessage"] = $"Cash transaction changed: {entry.Direction.ToString().ToLowerInvariant()} of {entry.Amount:N2} on {entry.Date:d}. Its journal was posted again.";
            return RedirectToPage("/Cash/Index");
        }
        await cash.AddAsync(Portfolio!.PortfolioId, entry);

        var currency = entry.Currency ?? PortfolioCurrency;
        Success = $"{entry.Direction} of {entry.Amount:N2} {currency} on {entry.Date:d} recorded"
            + (entry.BankAccount is null ? "." : $" in {entry.BankAccount}.");
        return RedirectToPage();
    }

    private async Task<bool> LoadAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return false;
        PortfolioCurrency = await cash.GetPortfolioCurrencyAsync(Portfolio.PortfolioId);
        BankAccounts = await cash.GetBankAccountsAsync(Portfolio.PortfolioId);
        return true;
    }
}
