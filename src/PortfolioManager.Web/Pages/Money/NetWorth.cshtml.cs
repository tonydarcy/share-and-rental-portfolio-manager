using Microsoft.AspNetCore.Mvc;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Dashboard;
using PortfolioManager.Core.Holdings;
using PortfolioManager.Core.Money;
using PortfolioManager.Web.Pages.Shared;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Pages.Money;

/// <summary>
/// Net worth over time: dated snapshots of what's owned and owed. A new snapshot starts from the last one, with the
/// share portfolio's market value and the cash calendar's accounts filled in fresh.
/// </summary>
public class NetWorthModel(CurrentPortfolio current, NetWorthService netWorth, DashboardService dashboard, CashCalendarService cash,
    ChartOfAccountsService chart, HoldingsService holdings, ILogger<NetWorthModel> logger) : BooksPageModel(current, logger)
{
    public sealed class LineInput
    {
        public string? Name { get; set; }
        public string Kind { get; set; } = NetWorthRules.Asset;
        public decimal? Amount { get; set; }
    }

    [BindProperty(SupportsGet = true)] public int? Id { get; set; }
    [BindProperty] public DateOnly? Date { get; set; }
    [BindProperty] public string? Note { get; set; }
    [BindProperty] public List<LineInput> Lines { get; set; } = [];

    public IReadOnlyList<NetWorthSnapshot> Snapshots { get; private set; } = [];
    public NetWorthSnapshot? Editing { get; private set; }

    /// <summary>Held stocks whose price is out of date, so the suggested share value is too.</summary>
    public IReadOnlyList<string> OldPrices { get; private set; } = [];

    public async Task OnGetAsync()
    {
        if (!await LoadPortfolioAsync())
            return;
        Snapshots = await netWorth.GetSnapshotsAsync(PortfolioId);
        Editing = Snapshots.FirstOrDefault(s => s.SnapshotId == Id);
        IReadOnlyList<NetWorthLine> lines;
        if (Editing is not null)
        {
            lines = await netWorth.GetLinesAsync(PortfolioId, Editing.SnapshotId);
            Date = Editing.Date;
            Note = Editing.Note;
        }
        else
        {
            var previous = Snapshots.Count > 0 ? await netWorth.GetLinesAsync(PortfolioId, Snapshots[^1].SnapshotId) : [];
            var value = await dashboard.GetValueAsync(PortfolioId);
            var names = (await chart.GetAccountsAsync(PortfolioId)).ToDictionary(a => a.AccountId, a => a.Name);
            var accounts = new List<(string, decimal)>();
            foreach (var id in await cash.GetAccountIdsAsync(PortfolioId))
                accounts.Add((names.TryGetValue(id, out var n) ? n : $"Account {id}", await cash.BalanceAsync(PortfolioId, [id], Today)));
            lines = NetWorthRules.Suggest(previous, value.TotalShareValue, accounts);
            OldPrices = (await holdings.GetHoldingsAsync(PortfolioId, null, true)).OldPrices;
            Date = Today;
        }
        Lines = [.. lines.Select(l => new LineInput { Name = l.Name, Kind = l.Kind, Amount = l.Amount == 0 ? null : l.Amount }),
            new LineInput(), new LineInput(), new LineInput { Kind = NetWorthRules.Liability }];
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        var lines = Lines.Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Amount is > 0)
            .Select(l => new NetWorthLine(l.Name!.Trim(), l.Kind == NetWorthRules.Liability ? NetWorthRules.Liability : NetWorthRules.Asset, l.Amount!.Value));
        var result = await RunAsync(() => netWorth.SaveAsync(PortfolioId, Date ?? Today, Note, lines));
        current.ForgetMenu(PortfolioId);
        return Done(result, "Snapshot saved.", new { id = (int?)null });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        if (!await LoadPortfolioAsync() || !CanEdit)
            return Forbid();
        return Done(await RunAsync(() => netWorth.DeleteAsync(PortfolioId, id)), "Snapshot deleted.", new { id = (int?)null });
    }
}
