using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.Imports;
using PortfolioManager.Core.Prices;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Import;

/// <summary>End-of-day market prices, shared by every portfolio, so only the site admin may upload them.</summary>
[RequestSizeLimit(CsvUpload.RequestLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = CsvUpload.RequestLimit)]
// Prices are shared by every portfolio and only site admins can upload them
[AllowViewOnly]
public class PricesModel(
    SiteAdmin admin,
    ImportService imports,
    MarketReferenceSyncService refSync,
    PriceUpdateRunStore runs,
    ILogger<PricesModel> logger) : PageModel
{
    [BindProperty]
    public IFormFile? Upload { get; set; }

    [BindProperty]
    public string ExchangeCode { get; set; } = "ASX";

    [BindProperty]
    public string? Data { get; set; }

    [BindProperty]
    public DateOnly? RefFrom { get; set; }

    [BindProperty]
    public DateOnly? RefTo { get; set; }

    [BindProperty]
    public string? RefSymbols { get; set; }

    [BindProperty]
    public bool RefIncludePrices { get; set; } = true;

    [BindProperty]
    public bool RefIncludeSecurities { get; set; } = true;

    [BindProperty]
    public bool RefIncludeCpi { get; set; } = true;

    [BindProperty]
    public bool RefIncludeTransitional { get; set; } = true;

    [BindProperty]
    public IFormFile? RefUpload { get; set; }

    public ImportPreview<SharePriceRow>? Preview { get; private set; }

    /// <summary>The daily price updater's recent runs, newest first; null when they couldn't be read (shown on the first visit only).</summary>
    public IReadOnlyList<PriceUpdateRun>? Runs { get; private set; }

    public bool UpdaterOverdue => Runs is not null && PriceUpdateRunRules.IsOverdue(Runs, DateTime.Now);

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (!admin.IsAdmin(User))
            return Forbid();
        try
        {
            Runs = await runs.GetRecentAsync(10, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Usually migration 2026-12-25-10-price-update-runs.sql hasn't been run yet
            logger.LogWarning(ex, "Couldn't read the price updater's runs");
        }
        return Page();
    }

    public async Task<IActionResult> OnPostPreviewAsync()
    {
        if (!admin.IsAdmin(User))
            return Forbid();
        if (!CheckExchange())
            return Page();

        var (text, error) = await CsvUpload.ReadAsync(Upload);
        if (error is not null)
        {
            ModelState.AddModelError(string.Empty, error);
            return Page();
        }

        Preview = SharePriceCsv.Parse(text!);
        Data = CsvUpload.Encode(text!);
        return Page();
    }

    public async Task<IActionResult> OnPostImportAsync()
    {
        if (!admin.IsAdmin(User))
            return Forbid();
        if (!CheckExchange())
            return Page();
        if (CsvUpload.Decode(Data) is not { } text)
        {
            ModelState.AddModelError(string.Empty, "The preview couldn't be read back. Upload the file again.");
            return Page();
        }

        Preview = SharePriceCsv.Parse(text);
        if (Preview.FileError is not null || Preview.ValidCount == 0)
        {
            ModelState.AddModelError(string.Empty, "There are no valid prices to import.");
            return Page();
        }

        // Like the legacy upload, lines with errors are left out and the rest go in
        var prices = Preview.ValidRows.ToList();
        try
        {
            await imports.ImportSharePricesAsync(ExchangeCode, prices);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Share price import failed for {ExchangeCode}", ExchangeCode);
            ModelState.AddModelError(string.Empty, "The import failed and nothing was saved. Check the file and try again.");
            return Page();
        }

        TempData["Message"] = $"Imported {prices.Count:N0} {ExchangeCode.Trim().ToUpperInvariant()} prices"
            + (Preview.ErrorCount > 0 ? $" ({Preview.ErrorCount:N0} lines with errors were skipped)." : ".");
        return RedirectToPage();
    }

    private bool CheckExchange()
    {
        if (SharePriceCsv.CheckExchangeCode(ExchangeCode) is { } error)
        {
            ModelState.AddModelError(string.Empty, error);
            return false;
        }
        return true;
    }

    public async Task<IActionResult> OnPostExportReferenceAsync(CancellationToken ct)
    {
        if (!admin.IsAdmin(User))
            return Forbid();

        var symbols = string.IsNullOrWhiteSpace(RefSymbols)
            ? null
            : RefSymbols.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var bundle = await refSync.ExportAsync(new MarketReferenceExportOptions
        {
            PricesFrom = RefFrom,
            PricesTo = RefTo,
            Symbols = symbols,
            IncludePrices = RefIncludePrices,
            IncludeSecurities = RefIncludeSecurities,
            IncludeCpi = RefIncludeCpi,
            IncludeTransitionalValuations = RefIncludeTransitional,
        }, ct);

        var json = MarketReferenceSyncService.SerializeBundle(bundle, indented: false);
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        return File(bytes, "application/json", $"market-reference-{DateTime.Today:yyyy-MM-dd}.json");
    }

    public async Task<IActionResult> OnPostImportReferenceAsync(CancellationToken ct)
    {
        if (!admin.IsAdmin(User))
            return Forbid();

        if (RefUpload is null || RefUpload.Length == 0)
        {
            ModelState.AddModelError(string.Empty, "Choose a market reference JSON file to import.");
            return Page();
        }
        if (RefUpload.Length > 25 * 1024 * 1024)
        {
            ModelState.AddModelError(string.Empty, "That file is larger than 25 MB.");
            return Page();
        }

        using var reader = new StreamReader(RefUpload.OpenReadStream());
        var text = await reader.ReadToEndAsync(ct);
        var (bundle, error) = MarketReferenceSyncService.ParseBundle(text);
        if (bundle is null)
        {
            ModelState.AddModelError(string.Empty, error!);
            return Page();
        }

        var res = await refSync.ImportAsync(bundle, ct);
        var summary = $"Imported {res.PricesSaved:N0} prices, {res.SecuritiesSaved:N0} securities, {res.CpiSaved:N0} CPI quarters and {res.TransitionalValuationsSaved:N0} shared 30 Jun 2027 valuations.";
        if (res.Errors.Count > 0)
            TempData["Error"] = $"{summary} Warnings: {string.Join(" | ", res.Errors.Take(3))}";
        else
            TempData["Message"] = summary;
        return RedirectToPage();
    }
}
