using System.Globalization;
using System.Text.Json;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Api;
using PortfolioManager.Core.Portfolios;
using PortfolioManager.Core.Regions;
using PortfolioManager.Web.Services;

namespace PortfolioManager.Web.Api;

/// <summary>What a tool call returned: Data on success, otherwise the HTTP status and why.</summary>
public sealed record AgentResult(int Status, object? Data, ApiError? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Runs a tool for an API key: checks the key's login can open the portfolio, that a change is
/// allowed (edit access and a key that isn't read only), sets the portfolio's region, and writes
/// every change, or refused change, to the agent change log.
/// </summary>
public sealed class AgentToolRunner(AgentTools tools, PortfolioService portfolios, ApiAuditService audit, IServiceProvider services, ILogger<AgentToolRunner> logger)
{
    public const string ReadOnlyKeyMessage = "This API key is read only. Make a key without \"Read only\" ticked to make changes.";
    public const string OnePortfolioKeyMessage = "This API key only works on one portfolio, so it can't do things that reach your other portfolios. Use a key for all portfolios.";
    public const string NoPortfolioMessage = "There is no portfolio with that id that this key can open.";

    /// <summary>
    /// Tools that work across the login rather than in one portfolio (phone alerts cover every portfolio; practice rules are
    /// shared by them all). A key limited to one portfolio can't run them.
    /// </summary>
    public static readonly IReadOnlySet<string> LoginWideTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "register_push_device", "list_push_devices", "unregister_push_device",
        "export_practice_rules_sync", "preview_practice_rules_sync", "apply_practice_rules_sync",
    };

    public async Task<AgentResult> RunAsync(ApiCaller caller, string toolName, JsonElement args)
    {
        if (tools.Find(toolName) is not { } tool)
            return Fail(404, $"There is no tool called {toolName}.");

        PortfolioSummary? portfolio = null;
        int? portfolioId = null;
        try
        {
            if (LimitRefusal(tool, caller, args) is { } limit)
                throw new AgentToolException(403, limit);
            if (tool.NeedsPortfolio)
            {
                var probe = new AgentCall(caller, null, args, services);
                portfolioId = probe.Int("portfolioId") ?? throw new AgentToolException(400, "portfolioId is required. list_portfolios gives the ids.");
                portfolio = Reachable(caller, await portfolios.GetAccessibleAsync(caller.UserId)).FirstOrDefault(p => p.PortfolioId == portfolioId);
                if (portfolio is null)
                    throw new AgentToolException(404, NoPortfolioMessage);
                if (Refusal(tool, caller, portfolio) is { } refusal)
                    throw new AgentToolException(403, refusal);

                var region = await portfolios.GetRegionAsync(portfolio.PortfolioId);
                RegionSettings.Current = region;
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = region.Culture();
            }

            var data = await tool.Run(new AgentCall(caller, portfolio, args, services));
            await LogAsync(tool, caller, portfolioId, args, true, "Done");
            return new AgentResult(200, data, null);
        }
        catch (AgentToolException ex)
        {
            await LogAsync(tool, caller, portfolioId, args, false, ex.Message);
            return new AgentResult(ex.Status, null, new ApiError(ex.Message, ex.Fields));
        }
        catch (Exception ex) when (LockedPeriodService.IsLockError(ex))
        {
            var message = LockedPeriodFilter.Message(ex);
            await LogAsync(tool, caller, portfolioId, args, false, message);
            return Fail(409, message);
        }
        catch (Exception ex)
        {
            var reference = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            logger.LogError(ex, "API tool {Tool} failed for key {KeyId}, portfolio {PortfolioId}, reference {Reference}", tool.Name, caller.ApiKeyId, portfolioId, reference);
            var message = tool.Writes
                ? $"Something went wrong (reference {reference}). Part of it may already be saved, so check before trying again, or do it on the web site."
                : $"Something went wrong (reference {reference}). Try again, or look on the web site.";
            await LogAsync(tool, caller, portfolioId, args, false, message);
            return Fail(500, message);
        }
    }

    /// <summary>Why the key may not run the tool on the portfolio, or null when it may.</summary>
    public static string? Refusal(AgentTool tool, ApiCaller caller, PortfolioSummary portfolio)
    {
        if (!tool.Writes)
            return null;
        if (caller.ReadOnly)
            return ReadOnlyKeyMessage;
        if (!portfolio.CanEdit)
            return ViewOnlyFilter.Message;
        return null;
    }

    /// <summary>The login's portfolios this key may open: all of them, or only the one it is limited to.</summary>
    public static IEnumerable<PortfolioSummary> Reachable(ApiCaller caller, IEnumerable<PortfolioSummary> accessible) =>
        accessible.Where(p => caller.Reaches(p.PortfolioId));

    /// <summary>
    /// Why a key limited to one portfolio may not run the tool at all, or null: login-wide tools, and saving to or copying into
    /// the shared practice rules library (which every portfolio of the login uses).
    /// </summary>
    public static string? LimitRefusal(AgentTool tool, ApiCaller caller, JsonElement args)
    {
        if (caller.PortfolioId is null)
            return null;
        if (LoginWideTools.Contains(tool.Name))
            return OnePortfolioKeyMessage;
        if (tool.Writes && (IsTrue(args, "isPractice") || IsTrue(args, "toPractice")))
            return OnePortfolioKeyMessage;
        // copy_allocation_rule copies into the practice library unless toPractice is false
        if (tool.Name == "copy_allocation_rule" && !IsFalse(args, "toPractice"))
            return OnePortfolioKeyMessage;
        return null;
    }

    private static bool IsTrue(JsonElement args, string name) => Flag(args, name) == true;

    private static bool IsFalse(JsonElement args, string name) => Flag(args, name) == false;

    private static bool? Flag(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var p in args.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            if (p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return p.Value.GetBoolean();
            if (p.Value.ValueKind == JsonValueKind.String && bool.TryParse(p.Value.GetString(), out var b))
                return b;
        }
        return null;
    }

    /// <summary>Whether the key may change this portfolio at all (shown in list_portfolios).</summary>
    public static bool CanEdit(ApiCaller caller, PortfolioSummary portfolio) => !caller.ReadOnly && portfolio.CanEdit;

    /// <summary>
    /// What a call sent, for the change log. A file's base64 (add_attachment) is replaced by its length, so it doesn't fill
    /// the log's 4,000 characters and push out the fields that say what it was for. An API key is cut to its last four characters.
    /// </summary>
    public static string? AuditDetail(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Undefined)
            return null;
        var hasFile = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("contentBase64", out _);
        var hasKey = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("apiKey", out _);
        if (!hasFile && !hasKey)
            return args.GetRawText();
        var node = System.Text.Json.Nodes.JsonNode.Parse(args.GetRawText())!.AsObject();
        if (hasFile)
        {
            var content = args.GetProperty("contentBase64");
            node["contentBase64"] = $"({(content.ValueKind == JsonValueKind.String ? content.GetString()!.Length : 0)} characters)";
        }
        if (hasKey)
        {
            // A Redbark key (connect_bank_feed) is never written to the log; its last four characters say which one it was
            var key = args.GetProperty("apiKey");
            node["apiKey"] = key.ValueKind == JsonValueKind.String ? PortfolioManager.Core.BankFeeds.BankFeedService.KeyHint(key.GetString()!.Trim()) : "(hidden)";
        }
        return node.ToJsonString();
    }

    private async Task LogAsync(AgentTool tool, ApiCaller caller, int? portfolioId, JsonElement args, bool ok, string result)
    {
        // Reads aren't logged; a change (or an attempt at one) always is
        if (!tool.Writes || portfolioId is not { } id)
            return;
        try
        {
            await audit.LogAsync(caller, id, tool.Name, AuditDetail(args), ok, result);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Couldn't write the agent change log for {Tool}, key {KeyId}, portfolio {PortfolioId}", tool.Name, caller.ApiKeyId, id);
        }
    }

    private static AgentResult Fail(int status, string message) => new(status, null, new ApiError(message));
}
