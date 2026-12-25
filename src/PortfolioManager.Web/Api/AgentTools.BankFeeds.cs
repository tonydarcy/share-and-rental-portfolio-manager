using PortfolioManager.Web.Services;
using PortfolioManager.Core.BankFeeds;

namespace PortfolioManager.Web.Api;

/// <summary>
/// Bank feed (Redbark) tools, doing what Accounting > Bank > Bank feeds does: connect a Redbark key, link each Redbark
/// account to a ledger account, set the daily run, and get transactions (new ones, or back to a date).
/// </summary>
public sealed partial class AgentTools
{
    private static List<AgentTool> BuildBankFeeds() =>
    [
        new("get_bank_feed", "Show the bank feed setup",
            "The portfolio's Redbark bank feed: whether it's connected (and which key, by its last four characters), the daily "
            + "and allocation-rule settings, the last run, each Redbark account with the ledger account it feeds, its start date "
            + "and newest imported date, and the ledger accounts a feed can go into (bankAccounts): cash accounts, credit cards and "
            + "loans (set allAccounts to also list every other ledger account). Start here when helping someone set up bank feeds.",
            false, new ToolSchema().Portfolio()
                .Bool("allAccounts", "Also list every other ledger account a feed could go into (default false; the list is long)").Build(),
            GetBankFeed),

        new("connect_bank_feed", "Connect a Redbark bank feed",
            "Saves the person's own Redbark API key (encrypted) after checking it with Redbark, and loads their Redbark accounts. "
            + "They need a Redbark plan with the API (Developer or higher), their bank connected in Redbark, and a key made there. "
            + "A key they'd rather not share in chat can be pasted on the site's Bank feeds page instead. Replaces any saved key.",
            true, new ToolSchema().Portfolio()
                .String("apiKey", "The Redbark API key (rbk_live_...)", required: true).Build(),
            ConnectBankFeed),

        new("refresh_bank_feed_accounts", "Check Redbark for accounts",
            "Asks Redbark again for the person's accounts, e.g. after they connect another bank there. Existing links stay.",
            true, new ToolSchema().Portfolio().Build(),
            RefreshBankFeedAccounts),

        new("link_bank_feed_account", "Link a Redbark account",
            "Picks the ledger account a Redbark account feeds (bankAccountId from get_bank_feed's bankAccounts; 0 stops importing "
            + "it). Two Redbark accounts can't feed the same ledger account. startDate is the first date to import; left out on a "
            + "new link it's the day after the newest line already imported into that account, or 90 days back. Nothing is "
            + "imported until sync_bank_feed or the daily run.",
            true, new ToolSchema().Portfolio()
                .String("externalAccountId", "The Redbark account (acct_...), from get_bank_feed", required: true)
                .Int("bankAccountId", "The ledger account it feeds, or 0 for none", required: true)
                .Date("startDate", "First date to import").Build(),
            LinkBankFeedAccount),

        new("save_bank_feed_settings", "Change bank feed settings",
            "daily: get new transactions every day. applyRules: allocate new transactions that match an allocation rule. "
            + "Send only what changes.",
            true, new ToolSchema().Portfolio()
                .Bool("daily", "Run every day")
                .Bool("applyRules", "Apply allocation rules to new transactions").Build(),
            SaveBankFeedSettings),

        new("sync_bank_feed", "Get bank feed transactions",
            "Brings in new transactions for every linked account, or just externalAccountId. With since (a past date) it goes "
            + "back to that date instead, moving the account's start date back if it was later; how far back depends on the bank. "
            + "Lines the feed already brought in are never added twice, and lines already imported from a statement file (same "
            + "day and amount) are skipped. Pending and foreign-currency transactions are left out. Then the allocation rules run "
            + "if that setting is on. Can take a minute for a long catch-up.",
            true, new ToolSchema().Portfolio()
                .Date("since", "Go back to this date")
                .String("externalAccountId", "Only this Redbark account (acct_...), from get_bank_feed").Build(),
            SyncBankFeed),

        new("disconnect_bank_feed", "Disconnect the bank feed",
            "Deletes the saved Redbark key from the site. Links and imported transactions stay, so connecting again carries on "
            + "without repeats.",
            true, new ToolSchema().Portfolio().Build(),
            DisconnectBankFeed),
    ];

    private static async Task<object?> GetBankFeed(AgentCall c) => await Feed(c, async feeds =>
    {
        var connection = await feeds.GetConnectionAsync(c.PortfolioId);
        var targets = await feeds.GetTargetsAsync(c.PortfolioId);
        var names = targets.ToDictionary(t => t.AccountId, t => t.DisplayName);
        var feedAccounts = await feeds.GetAccountsAsync(c.PortfolioId);
        var linkedIds = feedAccounts.Where(a => a.AccountId is not null).Select(a => a.AccountId!.Value).ToHashSet();
        return new
        {
            Connected = connection is not null,
            connection?.Provider,
            connection?.KeyHint,
            Daily = connection?.Daily,
            ApplyRules = connection?.ApplyRules,
            LastRun = connection?.LastChecked,
            connection?.LastResult,
            FeedAccounts = feedAccounts.Select(a => new
            {
                ExternalAccountId = a.ExternalId,
                a.Name,
                a.Currency,
                BankAccountId = a.AccountId,
                BankAccountName = a.AccountId is { } id && names.TryGetValue(id, out var n) ? n : null,
                StartDate = a.ImportFrom,
                NewestImported = a.LastTransaction,
            }),
            BankAccounts = targets.Where(t => t.Kind != FeedTargetKind.Other || c.Bool("allAccounts", false) || linkedIds.Contains(t.AccountId))
                .Select(t => new { BankAccountId = t.AccountId, Name = t.DisplayName, Group = t.KindLabel }),
            OtherAccountsLeftOut = c.Bool("allAccounts", false) ? 0 : targets.Count(t => t.Kind == FeedTargetKind.Other && !linkedIds.Contains(t.AccountId)),
            Setup = connection is null
                ? "Not connected. The person signs up at redbark.com (Developer plan or higher), connects their bank there, makes an API key, then connect_bank_feed."
                : null,
        };
    });

    private static async Task<object?> ConnectBankFeed(AgentCall c) => await Feed(c, async feeds =>
    {
        var key = c.String("apiKey");
        if (string.IsNullOrWhiteSpace(key))
            throw new AgentToolException(400, "apiKey is required.");
        var found = await feeds.ConnectAsync(c.PortfolioId, key);
        return new
        {
            Message = found.Count == 0
                ? "Key saved, but Redbark has no bank accounts for it yet. Connect the bank in Redbark, then refresh_bank_feed_accounts."
                : $"Key saved. Redbark has {found.Count} bank account{(found.Count == 1 ? "" : "s")}; link each with link_bank_feed_account.",
            LeftOut = found.SkippedNote,
            FeedAccounts = found.Accounts.Select(a => new { ExternalAccountId = a.ExternalId, a.Name, a.Currency, BankAccountId = a.AccountId }),
        };
    });

    private static async Task<object?> RefreshBankFeedAccounts(AgentCall c) => await Feed(c, async feeds =>
    {
        var found = await feeds.RefreshAccountsAsync(c.PortfolioId);
        return new
        {
            Message = $"Redbark has {found.Count} bank account{(found.Count == 1 ? "" : "s")}.",
            LeftOut = found.SkippedNote,
            FeedAccounts = found.Accounts.Select(a => new { ExternalAccountId = a.ExternalId, a.Name, a.Currency, BankAccountId = a.AccountId }),
        };
    });

    private static async Task<object?> LinkBankFeedAccount(AgentCall c) => await Feed(c, async feeds =>
    {
        var externalId = c.String("externalAccountId") ?? throw new AgentToolException(400, "externalAccountId is required.");
        var bankAccountId = c.RequiredInt("bankAccountId");
        var accounts = await feeds.GetAccountsAsync(c.PortfolioId);
        if (accounts.All(a => a.ExternalId != externalId))
            throw new AgentToolException(404, "There's no Redbark account with that id here. get_bank_feed lists them.");

        // Send every link, so the check that two feeds don't share a ledger account sees the others too
        var links = accounts.Select(a => a.ExternalId == externalId
            ? new BankFeedLink(a.ExternalId, bankAccountId == 0 ? null : bankAccountId, c.Date("startDate") ?? (bankAccountId == a.AccountId ? a.ImportFrom : null))
            : new BankFeedLink(a.ExternalId, a.AccountId, a.ImportFrom)).ToList();
        if (await feeds.SaveLinksAsync(c.PortfolioId, links) is { } error)
            throw new AgentToolException(400, error);

        var saved = (await feeds.GetAccountsAsync(c.PortfolioId)).First(a => a.ExternalId == externalId);
        return new
        {
            Message = saved.AccountId is null
                ? $"{saved.Name} won't be imported."
                : $"{saved.Name} feeds that account from {saved.ImportFrom:yyyy-MM-dd}. Run sync_bank_feed to bring transactions in.",
            ExternalAccountId = saved.ExternalId,
            BankAccountId = saved.AccountId,
            StartDate = saved.ImportFrom,
        };
    });

    private static async Task<object?> SaveBankFeedSettings(AgentCall c) => await Feed(c, async feeds =>
    {
        var connection = await feeds.GetConnectionAsync(c.PortfolioId)
            ?? throw new AgentToolException(409, "Bank feeds aren't connected for this portfolio. connect_bank_feed first.");
        var daily = c.Bool("daily", connection.Daily);
        var applyRules = c.Bool("applyRules", connection.ApplyRules);
        await feeds.SaveSettingsAsync(c.PortfolioId, daily, applyRules);
        return new { Message = "Saved.", Daily = daily, ApplyRules = applyRules };
    });

    private static async Task<object?> SyncBankFeed(AgentCall c) => await Feed(c, async feeds =>
    {
        var result = BankFeedLog.Write(c.Service<ILogger<BankFeedService>>(), c.PortfolioId,
            await feeds.SyncAsync(c.PortfolioId, c.Date("since"), c.String("externalAccountId")));
        return new
        {
            Message = result.Summary, result.Imported, result.Allocated, SkippedAlreadyInLedger = result.AlreadyInLedger, result.Notes,
            FailedAccounts = result.Failed.Select(f => new { f.Account, f.Reason, f.Reference }),
        };
    });

    private static async Task<object?> DisconnectBankFeed(AgentCall c) => await Feed(c, async feeds =>
    {
        await feeds.DisconnectAsync(c.PortfolioId);
        return new { Message = "Disconnected. The saved Redbark key was deleted. Transactions already imported stay." };
    });

    /// <summary>Runs a bank feed call, turning Redbark's refusals and a missing migration into plain answers.</summary>
    private static async Task<object?> Feed(AgentCall c, Func<BankFeedService, Task<object?>> work)
    {
        try
        {
            return await work(c.Service<BankFeedService>());
        }
        catch (RedbarkApiException ex)
        {
            throw new AgentToolException(400, ex.Message);
        }
        catch (HttpRequestException)
        {
            throw new AgentToolException(502, "Couldn't reach Redbark. Try again in a few minutes.");
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
        {
            throw new AgentToolException(409, "Bank feeds aren't set up on this site yet: its administrator needs to run the database update 2026-12-05-bank-feeds.sql.");
        }
    }
}
