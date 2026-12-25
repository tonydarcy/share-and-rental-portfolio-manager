namespace PortfolioManager.Core.Prices;

/// <summary>
/// When a market price is too old to trust. Weekdays are counted as trading days (public holidays are not known, so the
/// limit leaves room for them). Hand-entered prices (funds, property, unlisted) and currency rates are never flagged:
/// a valuation is meant to last until the next one.
/// </summary>
public static class PriceAge
{
    public const int MaxTradingDays = 5;

    /// <summary>Weekdays after <paramref name="priceDate"/> up to and including <paramref name="today"/>.</summary>
    public static int TradingDaysSince(DateOnly priceDate, DateOnly today)
    {
        if (today <= priceDate)
            return 0;
        var days = today.DayNumber - priceDate.DayNumber;
        var count = days / 7 * 5;
        for (var d = priceDate.AddDays(days / 7 * 7 + 1); d <= today; d = d.AddDays(1))
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                count++;
        return count;
    }

    /// <summary>True when a market price is missing or more than <see cref="MaxTradingDays"/> trading days old.</summary>
    public static bool IsOld(string exchangeCode, DateOnly? priceDate, DateOnly today)
    {
        var exchange = (exchangeCode ?? "").Trim();
        if (AssetTypes.IsManual(exchange) || exchange.Equals("FOREX", StringComparison.OrdinalIgnoreCase))
            return false;
        return priceDate is not { } date || TradingDaysSince(date, today) > MaxTradingDays;
    }

    /// <summary>
    /// The first day to fetch for one symbol. Normally the run's own start, but when the latest price on file is older
    /// (the updater stopped for a while) it goes back to the day after that price, at most <paramref name="maxCatchUpDays"/>
    /// before <paramref name="to"/>, so a long gap fills itself once the updater works again.
    /// </summary>
    public static DateOnly FetchFrom(DateOnly from, DateOnly to, DateOnly? latestOnFile, int maxCatchUpDays)
    {
        if (latestOnFile is not { } latest || maxCatchUpDays <= 0 || latest.AddDays(1) >= from)
            return from;
        var earliest = to.AddDays(-maxCatchUpDays);
        var start = latest.AddDays(1);
        return start < earliest ? (earliest < from ? earliest : from) : start;
    }
}
