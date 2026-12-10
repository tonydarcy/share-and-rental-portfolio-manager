using System.Text;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Exports;
using PortfolioManager.Core.Regions;
using PortfolioManager.Core.SalesTax;

namespace PortfolioManager.Web.Api;

/// <summary>
/// MCP & REST API tools for BAS / Sales Tax reporting, pre-flight compliance checks,
/// saved BAS snapshots (bas-snapshot v1.0), and HandiLedger 12-column CSV export preview.
/// </summary>
public sealed partial class AgentTools
{
    private static List<AgentTool> BuildBasAndExport() =>
    [
        new("get_bas_report", "BAS / sales tax report and compliance checks",
            "Computes the GST / sales tax report and (for Australian portfolios) full Activity Statement for a date range, "
            + "along with pre-flight compliance issues (uncoded bank lines, open period, and prior-BAS omission warnings) and the prior saved BAS snapshot.",
            false, new ToolSchema().Portfolio()
                .Date("from", "Period start date (yyyy-mm-dd). Defaults to the last completed reporting period.")
                .Date("to", "Period end date (yyyy-mm-dd). Defaults to the last completed reporting period.").Build(),
            GetBasReport),

        new("list_bas_snapshots", "List saved BAS snapshots",
            "Lists saved BAS snapshots for this portfolio (ATO Document ID A1, revision number, summary boxes, and portable bas-snapshot v1.0 bundle).",
            false, new ToolSchema().Portfolio().Build(),
            ListBasSnapshots),

        new("save_bas_snapshot", "Save a BAS snapshot to history",
            "Calculates the Australian Activity Statement for the chosen period and saves a timestamped revision snapshot (with optional ATO Document ID A1 and notes) for future omission checks.",
            true, new ToolSchema().Portfolio()
                .Date("from", "Period start date (yyyy-mm-dd)", required: true)
                .Date("to", "Period end date (yyyy-mm-dd)", required: true)
                .String("documentId", "Optional ATO Document ID (A1), e.g. 12345678901")
                .String("notes", "Optional note, e.g. Lodged via ATO portal").Build(),
            SaveBasSnapshot),

        new("preview_handiledger_export", "Preview HandiLedger 12-column CSV export",
            "Builds a HandiLedger 12-column double-entry CSV export summary for a date range, reporting journal/line counts, debits/credits, GST totals, any >4-digit truncated account codes, and unallocated bank lines. Set includeCsv=true to return the CSV text as well.",
            false, new ToolSchema().Portfolio()
                .Date("from", "Start date (yyyy-mm-dd). Ignored when shape is Balances.")
                .Date("to", "End date (yyyy-mm-dd). Defaults to today.")
                .String("shape", "Journals (default), Monthly, or Balances", choices: [ExportShapes.Journals, ExportShapes.Monthly, ExportShapes.Balances])
                .Bool("includeCsv", "Include the generated 12-column HandiLedger CSV text in the response (default false)").Build(),
            PreviewHandiLedgerExport),
    ];

    private static async Task<object?> GetBasReport(AgentCall c)
    {
        var salesTax = c.Service<SalesTaxService>();
        var bas = c.Service<ActivityStatementService>();
        var bankImports = c.Service<BankImportService>();

        var setup = await salesTax.GetSetupAsync(c.PortfolioId)
            ?? throw new AgentToolException(400, "Sales tax / GST is not set up for this portfolio yet.");

        var today = DateOnly.FromDateTime(DateTime.Today);
        var region = RegionSettings.Current;
        var periods = TaxPeriods.Recent(today, setup.ReportingMonths, region.YearStart);
        var (from, to, periodWarning) = TaxPeriods.Resolve(
            null, c.Date("from"), c.Date("to"), periods,
            TaxPeriods.LastCompleted(today, setup.ReportingMonths, region.YearStart));

        var settings = await bas.GetSettingsAsync(c.PortfolioId);
        var report = await bas.GetGstAsync(c.PortfolioId, setup.TaxName, from, to, settings.CashBasis);
        var unallocated = await bankImports.GetUnallocatedAsync(c.PortfolioId);

        ActivityStatement? statement = null;
        BasSnapshot? prior = null;
        if (region.IsAustralia)
        {
            var entered = await bas.GetLabelsAsync(c.PortfolioId, from);
            var suggestedT1 = settings.PaygMethod == PaygMethods.Rate
                ? await bas.SuggestInstalmentIncomeAsync(c.PortfolioId, from, to)
                : 0m;
            statement = ActivityStatementBuilder.Build(report, settings, entered, suggestedT1);
            var snapshots = await bas.GetSnapshotsAsync(c.PortfolioId);
            prior = BasComplianceChecker.FindPriorSnapshot(snapshots, from);
        }

        var complianceIssues = BasComplianceChecker.Evaluate(from, to, today, statement, unallocated, prior);

        return new
        {
            from,
            to,
            taxName = setup.TaxName,
            cashBasis = settings.CashBasis,
            isAustralianBas = region.IsAustralia,
            periodWarning,
            netTax = report.NetTax,
            taxOnSales = report.TaxOnSales,
            taxOnPurchases = report.TaxOnPurchases,
            boxes = report.Boxes,
            statement,
            priorSnapshot = prior is null ? null : BasSnapshotInterchange.ToItem(prior),
            complianceIssues,
        };
    }

    private static async Task<object?> ListBasSnapshots(AgentCall c)
    {
        var snapshots = await c.Service<ActivityStatementService>().GetSnapshotsAsync(c.PortfolioId);
        return BasSnapshotInterchange.Export(c.Portfolio.Name, snapshots);
    }

    private static async Task<object?> SaveBasSnapshot(AgentCall c)
    {
        if (!RegionSettings.Current.IsAustralia)
            throw new AgentToolException(400, "BAS snapshots apply only to Australian portfolios.");

        var from = c.Date("from") ?? throw new AgentToolException(400, "from is required (yyyy-mm-dd).");
        var to = c.Date("to") ?? throw new AgentToolException(400, "to is required (yyyy-mm-dd).");
        if (to < from)
            throw new AgentToolException(400, "to date must be on or after from date.");

        var salesTax = c.Service<SalesTaxService>();
        var bas = c.Service<ActivityStatementService>();
        var setup = await salesTax.GetSetupAsync(c.PortfolioId)
            ?? throw new AgentToolException(400, "Sales tax / GST is not set up for this portfolio yet.");

        var settings = await bas.GetSettingsAsync(c.PortfolioId);
        var report = await bas.GetGstAsync(c.PortfolioId, setup.TaxName, from, to, settings.CashBasis);
        var entered = await bas.GetLabelsAsync(c.PortfolioId, from);
        var suggestedT1 = settings.PaygMethod == PaygMethods.Rate
            ? await bas.SuggestInstalmentIncomeAsync(c.PortfolioId, from, to)
            : 0m;
        var statement = ActivityStatementBuilder.Build(report, settings, entered, suggestedT1);

        var result = await bas.SaveSnapshotAsync(
            c.PortfolioId,
            from,
            to,
            settings.CashBasis,
            statement,
            c.String("documentId"),
            c.String("notes"),
            c.Caller.Email);

        if (!result.Ok)
            throw new AgentToolException(400, result.Error ?? "Could not save BAS snapshot.");

        var saved = (await bas.GetSnapshotsAsync(c.PortfolioId))
            .FirstOrDefault(s => s.SnapshotId == result.Id);

        return new
        {
            snapshotId = result.Id,
            snapshot = saved is null ? null : BasSnapshotInterchange.ToItem(saved),
        };
    }

    private static async Task<object?> PreviewHandiLedgerExport(AgentCall c)
    {
        var export = c.Service<LedgerExportService>();
        var bankImports = c.Service<BankImportService>();

        var shape = c.String("shape") ?? ExportShapes.Journals;
        if (shape is not (ExportShapes.Journals or ExportShapes.Monthly or ExportShapes.Balances))
            throw new AgentToolException(400, "shape must be Journals, Monthly, or Balances.");

        var to = c.Date("to") ?? DateOnly.FromDateTime(DateTime.Today);
        var from = shape == ExportShapes.Balances ? null : c.Date("from");
        if (from is { } f && f > to)
            throw new AgentToolException(400, "from date must be on or before to date.");

        var lines = await export.GetLinesAsync(c.PortfolioId, from, to);
        var map = await export.GetMapAsync(c.PortfolioId, ExportSystems.HandiLedger);
        var unallocated = (await bankImports.GetUnallocatedAsync(c.PortfolioId))
            .Count(u => (from is null || u.Date >= from.Value) && u.Date <= to);

        var hl = LedgerExportFiles.HandiLedger(lines, shape, to, map, unallocated);
        var includeCsv = c.Bool("includeCsv", false);

        return new
        {
            from,
            to,
            shape,
            summary = hl.Summary,
            csv = includeCsv ? Encoding.UTF8.GetString(hl.Csv) : null,
        };
    }
}
