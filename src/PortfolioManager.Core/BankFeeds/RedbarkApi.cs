using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using PortfolioManager.Core.Accounting;

namespace PortfolioManager.Core.BankFeeds;

/// <summary>A bank account the user has connected in Redbark.</summary>
public sealed record RedbarkAccount(string Id, string Name, string Currency, string Category);

/// <summary>One Redbark transaction, read into what the bank import needs.</summary>
public sealed record RedbarkTransaction(string Id, DateOnly Date, string Description, decimal Amount, string Currency, bool Posted)
{
    public BankTransaction ToBankTransaction() => new(Date, Description, Amount);
}

/// <summary>Redbark's banking accounts, and the accounts left out because their category isn't banking.</summary>
public sealed record RedbarkAccountList(IReadOnlyList<RedbarkAccount> Banking, IReadOnlyList<RedbarkAccount> Skipped)
{
    /// <summary>A sentence naming the accounts left out, or null when none were.</summary>
    public string? SkippedNote => Skipped.Count == 0 ? null
        : "Left out because Redbark doesn't class them as bank accounts: "
          + string.Join("; ", Skipped.Select(a => $"{a.Name} ({a.Category})")) + ".";
}

public sealed class RedbarkApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>
/// Reads bank accounts and transactions through Redbark's API v2 (https://redbark.com/docs) with the user's own
/// Redbark API key. Read-only. Redbark gets the data from the banks under the Consumer Data Right (through Fiskil).
/// </summary>
public sealed class RedbarkApiClient(HttpClient http)
{
    public static readonly Uri DefaultBaseAddress = new("https://api.redbark.com/");

    /// <summary>The API version this code was written against; Redbark keeps old versions working.</summary>
    public const string ApiVersion = "2026-10-01.wattle";

    private const int MaxPages = 200;

    /// <summary>
    /// Every banking account in every connection, and the accounts left out (brokerage, documents or any other category)
    /// so the user can be told about them rather than wondering where an account went.
    /// </summary>
    public async Task<RedbarkAccountList> GetBankAccountsAsync(string apiKey, CancellationToken ct = default)
    {
        var accounts = new List<RedbarkAccount>();
        var skipped = new List<RedbarkAccount>();
        foreach (var connection in await GetListAsync(apiKey, "v2/connections?limit=100", ct))
        {
            if (Str(connection, "id") is not { Length: > 0 } connectionId)
                continue;
            foreach (var a in await GetListAsync(apiKey, $"v2/accounts?connection={Uri.EscapeDataString(connectionId)}&limit=100", ct))
                if (ReadAccount(a) is { } account)
                    (account.Category == "banking" ? accounts : skipped).Add(account);
        }
        return new RedbarkAccountList(accounts, skipped);
    }

    /// <summary>Transactions in one account between the dates (inclusive), oldest first. Pending ones are included but marked.</summary>
    public async Task<IReadOnlyList<RedbarkTransaction>> GetTransactionsAsync(string apiKey, string accountId, DateOnly from, DateOnly to,
        CancellationToken ct = default)
    {
        var path = $"v2/transactions?account={Uri.EscapeDataString(accountId)}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&limit=100";
        return (await GetListAsync(apiKey, path, ct))
            .Select(ReadTransaction)
            .OfType<RedbarkTransaction>()
            .OrderBy(t => t.Date)
            .ToList();
    }

    private async Task<List<JsonElement>> GetListAsync(string apiKey, string path, CancellationToken ct)
    {
        var items = new List<JsonElement>();
        string? next = path;
        for (var page = 0; next is not null && page < MaxPages; page++)
        {
            var body = await SendAsync(apiKey, next, ct);
            if (body.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                items.AddRange(data.EnumerateArray().Select(e => e.Clone()));
            next = Str(body, "next_page_url");
        }
        return items;
    }

    private async Task<JsonElement> SendAsync(string apiKey, string pathOrUrl, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, pathOrUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            request.Headers.Add("Redbark-Version", ApiVersion);
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
                return JsonDocument.Parse(text).RootElement.Clone();

            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
            if ((response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                && attempt < 2 && wait <= TimeSpan.FromSeconds(30))
            {
                await Task.Delay(wait, ct);
                continue;
            }
            throw new RedbarkApiException(ErrorMessage(response.StatusCode, text), response.StatusCode);
        }
    }

    /// <summary>A plain-English message from Redbark's error body { error: { code, message } }.</summary>
    public static string ErrorMessage(HttpStatusCode status, string body)
    {
        string? code = null, message = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
            {
                code = Str(e, "code");
                message = Str(e, "message");
            }
        }
        catch (JsonException)
        {
        }

        return (status, code) switch
        {
            (HttpStatusCode.Unauthorized, _) => "Redbark didn't accept the API key. Check it, or make a new one in Redbark.",
            (_, "subscription_required") => "Your Redbark trial or subscription has ended. Renew it in Redbark to keep the feed going.",
            (HttpStatusCode.Forbidden, _) => "Redbark refused: " + (message ?? "the key may be missing the read scopes (connections, accounts, transactions)."),
            (HttpStatusCode.TooManyRequests, _) => "Redbark is limiting requests just now. Try again in a few minutes.",
            (HttpStatusCode.ServiceUnavailable, _) => "Redbark or the bank is unavailable just now. Try again later.",
            _ => $"Redbark answered {(int)status}" + (message is { Length: > 0 } ? ": " + message : "."),
        };
    }

    public static RedbarkAccount? ReadAccount(JsonElement a)
    {
        if (Str(a, "id") is not { Length: > 0 } id)
            return null;
        var bank = a.TryGetProperty("institution", out var inst) && inst.ValueKind == JsonValueKind.Object ? Str(inst, "name") : null;
        var name = Str(a, "nickname") is { Length: > 0 } nick ? nick : Str(a, "name");
        var label = string.Join(" ", new[] { bank, name, Str(a, "account_number") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new RedbarkAccount(id, label.Length > 0 ? label : id, (Str(a, "currency") ?? "aud").ToUpperInvariant(), Str(a, "category") ?? "banking");
    }

    /// <summary>
    /// Money is an integer in minor units (cents) with a currency; withdrawals are negative.
    /// The description falls back to the merchant, payee or reference when the bank sends none.
    /// </summary>
    public static RedbarkTransaction? ReadTransaction(JsonElement t)
    {
        if (Str(t, "id") is not { Length: > 0 } id
            || !DateOnly.TryParseExact(Str(t, "date") ?? Str(t, "post_date") ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || !t.TryGetProperty("amount", out var money) || money.ValueKind != JsonValueKind.Object
            || !money.TryGetProperty("amount", out var minor) || !minor.TryGetInt64(out var cents))
            return null;

        var currency = (Str(money, "currency") ?? "aud").ToUpperInvariant();
        var amount = cents / (decimal)Math.Pow(10, MinorDigits(currency));
        var direction = Str(t, "direction");
        if (direction == "debit" && amount > 0 || direction == "credit" && amount < 0)
            amount = -amount;

        var description = new[] { Str(t, "description"), Str(t, "merchant_name"), Str(t, "payee"), Str(t, "payer"), Str(t, "reference") }
            .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) is { } text ? Decode(text) : "Bank transaction";
        return new RedbarkTransaction(id, date, description, amount, currency, Str(t, "status") != "pending");
    }

    /// <summary>
    /// Banks sometimes send HTML codes in descriptions, even doubled ("&amp;amp;"); decoded until nothing changes (at most 3 times),
    /// with runs of spaces closed up.
    /// </summary>
    public static string Decode(string text)
    {
        for (var i = 0; i < 3; i++)
        {
            var next = WebUtility.HtmlDecode(text);
            if (next == text)
                break;
            text = next;
        }
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
    }

    /// <summary>Digits after the point in the currency's minor unit (ISO 4217); 2 for nearly all.</summary>
    public static int MinorDigits(string currency) => currency.ToUpperInvariant() switch
    {
        "JPY" or "KRW" or "VND" or "CLP" or "ISK" or "UGX" or "XAF" or "XOF" or "XPF" or "PYG" or "RWF" or "KMF" or "GNF" or "DJF" or "VUV" => 0,
        "BHD" or "KWD" or "OMR" or "JOD" or "TND" or "LYD" or "IQD" => 3,
        _ => 2,
    };

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
