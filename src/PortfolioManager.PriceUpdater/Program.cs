using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PortfolioManager.Core.Data;
using PortfolioManager.Core.Prices;

// Daily end-of-day price update, run by Windows Task Scheduler (see README-razor-pages.md).
// Exit codes: 0 all updated, 1 some symbols or trends failed, 2 not configured, could not run or updated nothing.
// Each run is saved in tblPriceUpdateRuns, shown to the site admin on Import > Prices.

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-AU");

// Settings are read from the exe's folder, whatever folder Task Scheduler starts it in
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
using var host = builder.Build();
var config = host.Services.GetRequiredService<IConfiguration>();
var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("PriceUpdater");

var connectionString = config.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
{
    logger.LogError("ConnectionStrings:Default is not set. Put it in appsettings.Production.json next to the exe or set ConnectionStrings__Default.");
    return 2;
}

var started = DateTime.Now;
PriceUpdateSummary? summary = null;
string? problem = null;
var exitCode = 2;
try
{
    exitCode = await RunAsync();
}
catch (Exception ex)
{
    logger.LogError(ex, "Price update failed.");
    problem = $"Price update failed: {ex.Message}";
}

// Saved for the site admin (Import > Prices) and the "prices have stopped" email
try
{
    await new PriceUpdateRunStore(new SqlConnectionFactory(connectionString)).RecordAsync(new PriceUpdateRun(
        started, DateTime.Now, exitCode, summary?.Symbols.Count ?? 0, summary?.Failed ?? 0, summary?.PricesSaved ?? 0,
        summary?.Symbols.Max(s => s.LatestDate)?.ToDateTime(TimeOnly.MinValue), PriceUpdateRunRules.Summarise(summary, problem)));
}
catch (Exception ex)
{
    // Usually migration 2026-12-25-10-price-update-runs.sql hasn't been run yet
    logger.LogWarning("Couldn't record this run in tblPriceUpdateRuns: {Message}", ex.Message);
}
return exitCode;

async Task<int> RunAsync()
{
    var providerName = config["Prices:Provider"] ?? "Eodhd";
    if (!providerName.Equals("Eodhd", StringComparison.OrdinalIgnoreCase))
    {
        problem = $"Unknown Prices:Provider '{providerName}'. Supported: Eodhd.";
        logger.LogError("{Problem}", problem);
        return 2;
    }

    var eodhd = config.GetSection("Prices:Eodhd").Get<EodhdOptions>() ?? new EodhdOptions();
    if (string.IsNullOrWhiteSpace(eodhd.ApiKey))
    {
        problem = "Prices:Eodhd:ApiKey is not set. Put it in appsettings.Production.json next to the exe or set Prices__Eodhd__ApiKey.";
        logger.LogError("{Problem}", problem);
        return 2;
    }

    // --from yyyy-MM-dd fetches further back, e.g. to fill in history for a new holding's 200-day average
    var to = DateOnly.FromDateTime(DateTime.Now);
    var from = to.AddDays(-config.GetValue("Prices:LookbackDays", 10));
    if (config["from"] is { Length: > 0 } fromArg
        && (!DateOnly.TryParseExact(fromArg, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out from) || from > to))
    {
        problem = "--from must be a past date written yyyy-MM-dd.";
        logger.LogError("{Problem}", problem);
        return 2;
    }

    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    var service = new PriceUpdateService(
        // Prices:AlwaysUpdate lists symbols to fetch even when nobody holds them, e.g. "ASX:STW" for the performance comparison
        new PriceStore(new SqlConnectionFactory(connectionString), PriceStore.ParseSymbols(config.GetSection("Prices:AlwaysUpdate").Get<string[]>())),
        new EodhdPriceProvider(http, eodhd));

    // A symbol whose latest price is older than the look-back window is fetched from the day after it, so a gap
    // (the updater stopped, the key ran out) fills itself. Prices:MaxCatchUpDays limits how far back; 0 turns it off.
    summary = await service.RunAsync(from, to, message => logger.LogInformation("{Message}", message),
        maxCatchUpDays: config.GetValue("Prices:MaxCatchUpDays", 1000));
    foreach (var error in summary.TrendErrors)
        logger.LogWarning("{Error}", error);

    // Announced dividends and splits for held stocks, offered on Corporate actions > Announced (two API calls per stock)
    var announcementsFailed = false;
    if (config.GetValue("Prices:Announcements:Enabled", true))
    {
        var announcementsFrom = to.AddDays(-config.GetValue("Prices:Announcements:LookbackDays", 60));
        if (config["from"] is { Length: > 0 } && from < announcementsFrom)
            announcementsFrom = from;
        var announcements = await new AnnouncementUpdateService(
            new AnnouncementStore(new SqlConnectionFactory(connectionString)),
            new EodhdPriceProvider(http, eodhd)).RunAsync(announcementsFrom, message => logger.LogInformation("{Message}", message));
        announcementsFailed = announcements.HasErrors;
    }
    // What is inside held ETFs, for the look-through on Reports > Diversity. Off unless the EODHD plan includes
    // fundamentals (each call counts as 10); each stock is asked at most once every 30 days.
    var lookThroughFailed = false;
    if (config.GetValue("Prices:LookThrough:Enabled", false))
    {
        var lookThrough = await new PortfolioManager.Core.Reports.FundExposureUpdateService(
            new SqlConnectionFactory(connectionString), new EodhdPriceProvider(http, eodhd))
            .RunAsync(to, message => logger.LogInformation("{Message}", message));
        lookThroughFailed = lookThrough.Errors.Count > 0;
    }
    if (summary.Symbols.Count > 0 && summary.Succeeded == 0)
        return 2; // nothing updated at all: a bad key or a used-up allowance
    return summary.HasErrors || announcementsFailed || lookThroughFailed ? 1 : 0;
}
