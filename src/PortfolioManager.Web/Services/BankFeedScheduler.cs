using PortfolioManager.Core.BankFeeds;

namespace PortfolioManager.Web.Services;

/// <summary>
/// Runs the daily bank feeds people have left on (Bank feeds page). It looks for due portfolios every hour while the
/// site is running; each run only adds transactions it hasn't seen before.
/// </summary>
public sealed class BankFeedScheduler(IServiceScopeFactory scopes, ILogger<BankFeedScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstCheck, stoppingToken);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                await RunDueAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunDueAsync(CancellationToken ct)
    {
        IReadOnlyList<int> due;
        try
        {
            using var scope = scopes.CreateScope();
            due = await scope.ServiceProvider.GetRequiredService<BankFeedService>().GetDueAsync(DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            // Usually the database migration hasn't been run yet
            logger.LogWarning(ex, "Couldn't look for due bank feeds");
            return;
        }

        foreach (var portfolioId in due)
        {
            using var scope = scopes.CreateScope();
            var feeds = scope.ServiceProvider.GetRequiredService<BankFeedService>();
            try
            {
                var result = BankFeedLog.Write(logger, portfolioId, await feeds.SyncAsync(portfolioId, ct));
                logger.LogInformation("Daily bank feed for portfolio {PortfolioId}: {Summary}", portfolioId, result.Summary);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily bank feed for portfolio {PortfolioId} failed", portfolioId);
                var message = ex is RedbarkApiException ? ex.Message : "something went wrong on this site. Try Get new transactions to see the error.";
                try
                {
                    await feeds.RecordFailureAsync(portfolioId, message);
                }
                catch (Exception inner)
                {
                    logger.LogError(inner, "Couldn't record the failed bank feed for portfolio {PortfolioId}", portfolioId);
                }
            }
        }
    }
}
