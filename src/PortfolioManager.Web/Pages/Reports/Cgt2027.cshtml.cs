using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.Tax;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Reports;

public class Cgt2027Model(CurrentPortfolio current, Cgt2027SettingsService settings, SiteAdmin admin) : PageModel
{
    public PortfolioSummary? Portfolio { get; private set; }
    public bool IsMigrated { get; private set; }
    public bool IsAdmin { get; private set; }
    public PortfolioCgtLossSettings LossSettings { get; private set; } = new(0);
    public IReadOnlyList<TransitionalValuationRecord> Valuations { get; private set; } = [];
    public IReadOnlyList<CpiEntry> CpiEntries { get; private set; } = [];

    [BindProperty]
    public decimal OpeningCapitalLoss { get; set; }

    [BindProperty]
    public int? OpeningLossFy { get; set; }

    [BindProperty]
    public string ExchangeCode { get; set; } = "ASX";

    [BindProperty]
    public string StockCode { get; set; } = "";

    [BindProperty]
    public decimal MarketValuePerUnit { get; set; }

    [BindProperty]
    public string ValuationSource { get; set; } = "MANUAL";

    [BindProperty]
    public string? ValuationComment { get; set; }

    [BindProperty]
    public bool ValuationShared { get; set; }

    [BindProperty]
    public int CpiYear { get; set; } = 2027;

    [BindProperty]
    public int CpiQuarter { get; set; } = 2;

    [BindProperty]
    public decimal CpiValue { get; set; }

    [BindProperty]
    public string? CpiNote { get; set; } = "ABS All Groups CPI";

    public async Task<IActionResult> OnGetAsync()
    {
        await LoadAsync();
        OpeningCapitalLoss = LossSettings.OpeningCapitalLoss;
        OpeningLossFy = LossSettings.OpeningLossFy;
        return Page();
    }

    public async Task<IActionResult> OnPostSaveLossAsync()
    {
        await LoadAsync();
        if (Portfolio is null || !Portfolio.CanEdit)
            return Forbid();
        if (!IsMigrated)
        {
            TempData["Error"] = "Run Database/Migrations/2026-12-07-cgt-2027-reforms.sql before saving settings.";
            return RedirectToPage();
        }
        if (OpeningCapitalLoss < 0)
        {
            TempData["Error"] = "Opening capital loss cannot be negative.";
            return RedirectToPage();
        }
        if (OpeningLossFy is < 1986 or > 2100)
        {
            TempData["Error"] = "Opening loss financial year must be between 1986 and 2100 (or leave blank).";
            return RedirectToPage();
        }

        await settings.SaveSettingsAsync(new PortfolioCgtLossSettings(Portfolio.PortfolioId, OpeningCapitalLoss, OpeningLossFy));
        TempData["Message"] = "Opening capital loss settings saved.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveValuationAsync()
    {
        await LoadAsync();
        if (Portfolio is null || !Portfolio.CanEdit)
            return Forbid();
        if (!IsMigrated)
        {
            TempData["Error"] = "Run Database/Migrations/2026-12-07-cgt-2027-reforms.sql before saving valuations.";
            return RedirectToPage();
        }
        if (string.IsNullOrWhiteSpace(ExchangeCode) || string.IsNullOrWhiteSpace(StockCode) || MarketValuePerUnit <= 0)
        {
            TempData["Error"] = "Enter exchange, stock code and a positive 30 June 2027 market value per unit.";
            return RedirectToPage();
        }

        var targetUserId = ValuationShared && IsAdmin ? 0 : Portfolio.PortfolioId;
        var source = string.IsNullOrWhiteSpace(ValuationSource) ? "MANUAL" : ValuationSource.Trim().ToUpperInvariant();
        await settings.UpsertTransitionalValuationAsync(targetUserId, ExchangeCode, StockCode, MarketValuePerUnit, source, ValuationComment);
        TempData["Message"] = $"Saved 30 June 2027 valuation for {ExchangeCode.Trim().ToUpperInvariant()}:{StockCode.Trim().ToUpperInvariant()}.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteValuationAsync(int valuationId)
    {
        await LoadAsync();
        if (Portfolio is null || !Portfolio.CanEdit)
            return Forbid();
        if (!IsMigrated)
            return RedirectToPage();

        await settings.DeleteTransitionalValuationAsync(Portfolio.PortfolioId, valuationId, IsAdmin);
        TempData["Message"] = "Transitional valuation removed.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSnapshotAsync(bool shared = false)
    {
        await LoadAsync();
        if (Portfolio is null || !Portfolio.CanEdit)
            return Forbid();
        if (!IsMigrated)
        {
            TempData["Error"] = "Run Database/Migrations/2026-12-07-cgt-2027-reforms.sql before snapshotting valuations.";
            return RedirectToPage();
        }

        var count = await settings.SnapshotTransitionalValuationsAsync(Portfolio.PortfolioId, shared && IsAdmin);
        TempData["Message"] = count > 0
            ? $"Snapshotted {count} closing price(s) on or before 30 June 2027."
            : "No closing prices on or before 30 June 2027 were found for securities held in this portfolio.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveCpiAsync()
    {
        await LoadAsync();
        if (Portfolio is null || !IsAdmin)
            return Forbid();
        if (!IsMigrated)
        {
            TempData["Error"] = "Run Database/Migrations/2026-12-07-cgt-2027-reforms.sql before editing CPI quarters.";
            return RedirectToPage();
        }
        if (CpiYear < 1980 || CpiYear > 2100 || CpiQuarter < 1 || CpiQuarter > 4 || CpiValue <= 0)
        {
            TempData["Error"] = "Enter a valid year, quarter (1-4) and positive ABS CPI index value.";
            return RedirectToPage();
        }

        await settings.UpsertCpiAsync(CpiYear, CpiQuarter, CpiValue, CpiNote);
        TempData["Message"] = $"Saved ABS CPI for {CpiYear}-Q{CpiQuarter} ({CpiValue:0.##}).";
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        Portfolio = await current.GetSelectedAsync();
        IsAdmin = admin.IsAdmin(User);
        IsMigrated = await settings.IsMigratedAsync();
        CpiEntries = await settings.GetCpiSeriesAsync();
        if (Portfolio is null)
            return;

        LossSettings = await settings.GetSettingsAsync(Portfolio.PortfolioId);
        Valuations = await settings.GetTransitionalValuationsAsync(Portfolio.PortfolioId);
    }
}
