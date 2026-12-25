using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.BankFeeds;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Accounting;

public class BankFeedsModel(CurrentPortfolio current, BankFeedService feeds, ILogger<BankFeedsModel> logger) : PageModel
{
    public PortfolioSummary? Portfolio { get; private set; }
    public BankFeedConnection? Connection { get; private set; }
    public IReadOnlyList<BankFeedAccount> Accounts { get; private set; } = [];
    public IReadOnlyList<BankFeedTarget> BankAccounts { get; private set; } = [];

    /// <summary>False when the database migration hasn't been run yet.</summary>
    public bool Ready { get; private set; } = true;

    [BindProperty]
    public string? ApiKey { get; set; }

    [BindProperty]
    public List<LinkRow> Links { get; set; } = [];

    [BindProperty]
    public bool Daily { get; set; }

    [BindProperty]
    public bool ApplyRules { get; set; }

    /// <summary>Go back to this date (Get transactions back to).</summary>
    [BindProperty]
    public DateOnly? Since { get; set; }

    /// <summary>The Redbark account to go back for; blank = every linked account.</summary>
    [BindProperty]
    public string? SinceAccount { get; set; }

    [TempData]
    public string? Done { get; set; }

    [TempData]
    public string? Problems { get; set; }

    public sealed class LinkRow
    {
        public string ExternalId { get; set; } = "";
        public int? AccountId { get; set; }
        public DateOnly? ImportFrom { get; set; }
    }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostConnectAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            ModelState.AddModelError(nameof(ApiKey), "Paste your Redbark API key.");
            return Page();
        }
        return await RunAsync(async () =>
        {
            var found = await feeds.ConnectAsync(Portfolio!.PortfolioId, ApiKey, HttpContext.RequestAborted);
            return (found.Count == 0
                ? "Key saved, but Redbark has no bank accounts for it yet. Connect your bank in Redbark, then press Check Redbark for accounts."
                : $"Key saved. Redbark has {found.Count} bank account{(found.Count == 1 ? "" : "s")}. Pick the bank account each one feeds below.")
                + (found.SkippedNote is { } note ? " " + note : "");
        });
    }

    public async Task<IActionResult> OnPostRefreshAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        return await RunAsync(async () =>
        {
            var found = await feeds.RefreshAccountsAsync(Portfolio!.PortfolioId, HttpContext.RequestAborted);
            return $"Redbark has {found.Count} bank account{(found.Count == 1 ? "" : "s")}." + (found.SkippedNote is { } note ? " " + note : "");
        });
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        var error = await feeds.SaveLinksAsync(Portfolio!.PortfolioId,
            Links.Select(l => new BankFeedLink(l.ExternalId, l.AccountId, l.ImportFrom)).ToList());
        if (error is not null)
        {
            ModelState.AddModelError(string.Empty, error);
            return Page();
        }
        await feeds.SaveSettingsAsync(Portfolio.PortfolioId, Daily, ApplyRules);
        Done = "Saved.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSyncAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        return await RunAsync(async () => BankFeedLog.Write(logger, Portfolio!.PortfolioId, await feeds.SyncAsync(Portfolio!.PortfolioId, HttpContext.RequestAborted)).Summary);
    }

    public async Task<IActionResult> OnPostSyncBackAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        if (Since is null)
        {
            Problems = "Pick the date to go back to.";
            return RedirectToPage();
        }
        return await RunAsync(async () => BankFeedLog.Write(logger, Portfolio!.PortfolioId, await feeds.SyncAsync(Portfolio!.PortfolioId, Since,
            string.IsNullOrEmpty(SinceAccount) ? null : SinceAccount, HttpContext.RequestAborted)).Summary);
    }

    public async Task<IActionResult> OnPostDisconnectAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        await feeds.DisconnectAsync(Portfolio!.PortfolioId);
        Done = "Disconnected. The saved Redbark key was deleted from this site. Transactions already imported stay.";
        return RedirectToPage();
    }

    private async Task<IActionResult> RunAsync(Func<Task<string>> work)
    {
        try
        {
            Done = await work();
        }
        catch (RedbarkApiException ex)
        {
            Problems = ex.Message;
            await TryRecordAsync(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Couldn't reach Redbark for portfolio {PortfolioId}", Portfolio!.PortfolioId);
            Problems = "Couldn't reach Redbark. Try again in a few minutes.";
        }
        catch (Exception ex)
        {
            var reference = BankFeedFailure.NewReference();
            logger.LogError(ex, "Bank feed failed for portfolio {PortfolioId}, reference {Reference}", Portfolio!.PortfolioId, reference);
            Problems = $"Something went wrong (reference {reference}). Accounts already done before the problem stay imported. Try again, or import a statement file instead.";
        }
        return RedirectToPage();
    }

    private async Task TryRecordAsync(string message)
    {
        try
        {
            if (Connection is not null)
                await feeds.RecordFailureAsync(Portfolio!.PortfolioId, message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't record the bank feed failure");
        }
    }

    private async Task<bool> LoadAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        if (Portfolio is null)
            return false;
        try
        {
            BankAccounts = await feeds.GetTargetsAsync(Portfolio.PortfolioId);
            Connection = await feeds.GetConnectionAsync(Portfolio.PortfolioId);
            Accounts = await feeds.GetAccountsAsync(Portfolio.PortfolioId);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            // Invalid object name: the 2026-12-05-bank-feeds.sql migration hasn't been run
            Ready = false;
        }
        Daily = Connection?.Daily ?? true;
        ApplyRules = Connection?.ApplyRules ?? true;
        return true;
    }
}
