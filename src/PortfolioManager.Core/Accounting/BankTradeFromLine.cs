using PortfolioManager.Core.Trades;
using PortfolioManager.Core.Validation;

namespace PortfolioManager.Core.Accounting;

/// <summary>Input for recording a share Buy or Sell directly from an unallocated bank transaction.</summary>
public sealed class BankTradeInput
{
    public string Market { get; set; } = "ASX";
    public string Code { get; set; } = "";
    public string? Name { get; set; }
    public decimal? Quantity { get; set; }
    public decimal Brokerage { get; set; }
    public string Currency { get; set; } = "AUD";
    public decimal ExchangeRate { get; set; } = 1m;
    public DateOnly? TradeDate { get; set; }
    public string? Comment { get; set; }
}

/// <summary>
/// Calculates and validates a share trade from an imported bank line:
/// Withdrawal = Buy, Deposit = Sell. Back-calculates the unit price from the bank settlement total,
/// brokerage, units, and FX rate so the trade's order total matches the bank line cleanly.
/// </summary>
public static class BankTradeCalculator
{
    /// <summary>
    /// Implied price per unit in the trade currency, or null when inputs can't produce a positive price.
    /// ExchangeRate is trade currency per 1 unit of portfolio currency (1 when the same).
    /// </summary>
    public static decimal? ImpliedUnitPrice(bool isDeposit, decimal bankAmountAbs, decimal quantity, decimal brokerage, decimal exchangeRate)
    {
        if (bankAmountAbs <= 0 || quantity <= 0 || brokerage < 0 || exchangeRate <= 0)
            return null;

        var tradeTotal = bankAmountAbs * exchangeRate;
        var tradeValue = isDeposit ? tradeTotal + brokerage : tradeTotal - brokerage;
        if (tradeValue <= 0)
            return null;

        return Math.Round(tradeValue / quantity, 6, MidpointRounding.AwayFromZero);
    }

    public static Validated<NewTrade> Build(UnallocatedLine line, BankTradeInput input, DateOnly today)
    {
        var errors = new List<FieldError>();
        var absAmount = Math.Abs(line.Amount);
        var type = line.IsDeposit ? TradeType.Sell : TradeType.Buy;
        var date = input.TradeDate ?? line.Date;

        var market = FormRules.Clean(input.Market)?.ToUpperInvariant();
        if (market is null)
            errors.Add(new(nameof(input.Market), "Enter the stock exchange, e.g. ASX."));

        var code = FormRules.Clean(input.Code)?.ToUpperInvariant();
        if (code is null)
            errors.Add(new(nameof(input.Code), "Enter the stock code, e.g. BHP."));

        if (input.Quantity is not { } qty || qty <= 0)
            errors.Add(new(nameof(input.Quantity), "Enter the number of units (more than zero)."));
        else if (FormRules.UnitsProblem(qty) is { } unitProblem)
            errors.Add(new(nameof(input.Quantity), unitProblem));

        if (input.Brokerage < 0)
            errors.Add(new(nameof(input.Brokerage), "Brokerage can't be negative."));

        var currency = FormRules.Clean(input.Currency)?.ToUpperInvariant() ?? "AUD";
        if (!FormRules.IsCurrencyCode(currency))
            errors.Add(new(nameof(input.Currency), "Currency must be a three-letter code such as AUD or USD."));

        var rate = input.ExchangeRate > 0 ? input.ExchangeRate : 0m;
        if (rate <= 0)
            errors.Add(new(nameof(input.ExchangeRate), "Exchange rate must be more than zero (use 1 for portfolio currency)."));

        decimal? price = null;
        if (input.Quantity is > 0 && input.Brokerage >= 0 && rate > 0)
        {
            price = ImpliedUnitPrice(line.IsDeposit, absAmount, input.Quantity.Value, input.Brokerage, rate);
            if (price is null or <= 0)
                errors.Add(new(nameof(input.Brokerage), "Brokerage is too high for the settlement amount."));
        }

        if (errors.Count > 0)
            return new(null, errors);

        var form = new TradeForm
        {
            Date = date,
            Type = type == TradeType.Buy ? "Buy" : "Sell",
            Market = market,
            Code = code,
            Name = input.Name,
            Quantity = input.Quantity,
            Price = price,
            Brokerage = input.Brokerage,
            Currency = currency,
            ExchangeRate = rate,
            Comment = string.IsNullOrWhiteSpace(input.Comment) ? line.Description : input.Comment,
            RecordCash = false, // Cleared via Trade Clearing when matched to the imported bank line
        };
        return TradeEntry.Validate(form, today);
    }

    /// <summary>
    /// Guesses a stock code from a bank narration by matching uppercase alphanumeric tokens against
    /// known portfolio tickers (3+ chars), e.g. "BHP GROUP DIVIDEND" -> "BHP".
    /// </summary>
    public static string? SuggestTicker(string? description, IEnumerable<string> knownCodes)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        var tokens = description
            .ToUpperInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : ' ')
            .Aggregate(new System.Text.StringBuilder(), (sb, c) => sb.Append(c))
            .ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var code in knownCodes)
        {
            var c = code.Trim().ToUpperInvariant();
            if (c.Length >= 3 && tokens.Contains(c))
                return c;
        }
        return null;
    }
}
