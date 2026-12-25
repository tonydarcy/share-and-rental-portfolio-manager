using PortfolioManager.Core.Email;
using PortfolioManager.Core.Prices;

namespace PortfolioManager.Web.Services;

/// <summary>
/// Emails the site admins (SiteAdminUserIds) when the daily price updater has stopped working, so out-of-date prices
/// are noticed. Checks every 6 hours while the site runs and emails once for each stop (once more if the site restarts).
/// Needs the Email settings; a site that has never recorded an updater run is left alone.
/// </summary>
public sealed class PriceUpdaterWatch(IServiceScopeFactory scopes, IEmailSender email, SiteAdmin admin, SiteBranding site,
    ILogger<PriceUpdaterWatch> logger) : BackgroundService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    // The last good run already emailed about (DateTime.MinValue when no run ever worked)
    private DateTime? _emailedFor;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!email.IsConfigured || admin.UserIds.Count == 0)
            return;
        try
        {
            await Task.Delay(FirstCheck, stoppingToken);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                await CheckAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<PriceUpdateRunStore>();
            var runs = await store.GetRecentAsync(5, ct);
            if (!PriceUpdateRunRules.IsOverdue(runs, DateTime.Now))
            {
                _emailedFor = null;
                return;
            }
            var last = PriceUpdateRunRules.LastWorked(runs);
            var key = last?.Finished ?? DateTime.MinValue;
            if (_emailedFor == key)
                return;

            var newest = runs.MaxBy(r => r.Finished)!;
            var text = (last is null ? "None of the price updater's recent runs worked." : $"The price updater last worked on {last.Finished:d MMM yyyy h:mm tt}.")
                + $"\n\nIts newest run finished {newest.Finished:d MMM yyyy h:mm tt}"
                + (string.IsNullOrWhiteSpace(newest.Message) ? "." : $" and said: {newest.Message}")
                + "\n\nUntil it works again, share values on the site use old prices. Check the task in Task Scheduler on the server, "
                + "its log file and the EODHD key. The next run that works fills in the missing days by itself."
                + (string.IsNullOrWhiteSpace(site.BaseUrl) ? "" : $"\n\n{site.BaseUrl.TrimEnd('/')}/Import/Prices");
            foreach (var to in await store.GetLoginEmailsAsync(admin.UserIds, ct))
                await email.SendAsync(new EmailMessage(to, $"{site.Name}: share prices have stopped updating", text), ct);
            _emailedFor = key;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Usually the price update runs migration hasn't been run yet; try again next time
            logger.LogDebug(ex, "Couldn't check the price updater's runs");
        }
    }
}
