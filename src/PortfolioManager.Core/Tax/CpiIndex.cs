namespace PortfolioManager.Core.Tax;

public sealed record CpiEntry(string Quarter, int Year, int QuarterNum, decimal Value, string Note = "ABS All Groups CPI");

/// <summary>
/// ABS All Groups CPI quarterly lookup and 3-decimal-place ATO indexation factor helper
/// for the Australian 1 July 2027 CGT reforms (Treasury Laws Amendment (Tax Reform No. 1) Act 2026).
/// </summary>
public static class CpiIndex
{
    public static readonly DateOnly ReformDate = new(2027, 7, 1);
    public static readonly DateOnly TransitionValuationDate = new(2027, 6, 30);
    public static readonly DateOnly PreCgtCutoff = new(1985, 9, 20);
    public const string TransitionBaseQuarter = "2027-Q2";

    public static string QuarterKey(DateOnly date) => $"{date.Year}-Q{(date.Month - 1) / 3 + 1}";

    public static int CompareQuarterKeys(string a, string b)
    {
        var pa = ParseQuarter(a);
        var pb = ParseQuarter(b);
        return pa.Year != pb.Year ? pa.Year.CompareTo(pb.Year) : pa.Quarter.CompareTo(pb.Quarter);
    }

    private static (int Year, int Quarter) ParseQuarter(string key)
    {
        var parts = key.Split("-Q", StringSplitOptions.TrimEntries);
        return parts.Length == 2 && int.TryParse(parts[0], out var y) && int.TryParse(parts[1], out var q)
            ? (y, q)
            : (0, 0);
    }

    /// <summary>ATO CPI indexation factor rounded to 3 decimal places and floored at 1.000.</summary>
    public static decimal Factor(decimal disposalCpi, decimal baseCpi)
    {
        if (baseCpi <= 0 || disposalCpi <= 0)
            return 1m;
        var f = Math.Round(disposalCpi / baseCpi, 3, MidpointRounding.AwayFromZero);
        return f < 1m ? 1m : f;
    }

    public static (decimal? Value, bool Exact, string? UsedQuarter) Lookup(string quarterKey, IReadOnlyDictionary<string, decimal>? cpiByQuarter)
    {
        if (cpiByQuarter is null || cpiByQuarter.Count == 0)
            return (null, false, null);
        if (cpiByQuarter.TryGetValue(quarterKey, out var exact))
            return (exact, true, quarterKey);

        string? best = null;
        foreach (var k in cpiByQuarter.Keys)
        {
            if (CompareQuarterKeys(k, quarterKey) <= 0 && (best is null || CompareQuarterKeys(k, best) > 0))
                best = k;
        }
        return best is not null ? (cpiByQuarter[best], false, best) : (null, false, null);
    }

    /// <summary>Built-in ABS All Groups CPI fallback series (2015-Q1 through 2026-Q3).</summary>
    public static IReadOnlyDictionary<string, decimal> DefaultSeries { get; } = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
    {
        ["2015-Q1"] = 106.8m, ["2015-Q2"] = 107.5m, ["2015-Q3"] = 108.0m, ["2015-Q4"] = 108.4m,
        ["2016-Q1"] = 108.2m, ["2016-Q2"] = 108.6m, ["2016-Q3"] = 109.4m, ["2016-Q4"] = 110.0m,
        ["2017-Q1"] = 110.5m, ["2017-Q2"] = 110.7m, ["2017-Q3"] = 111.4m, ["2017-Q4"] = 112.1m,
        ["2018-Q1"] = 112.6m, ["2018-Q2"] = 113.0m, ["2018-Q3"] = 113.5m, ["2018-Q4"] = 114.1m,
        ["2019-Q1"] = 114.1m, ["2019-Q2"] = 114.8m, ["2019-Q3"] = 115.4m, ["2019-Q4"] = 116.2m,
        ["2020-Q1"] = 116.6m, ["2020-Q2"] = 114.4m, ["2020-Q3"] = 116.2m, ["2020-Q4"] = 117.2m,
        ["2021-Q1"] = 117.9m, ["2021-Q2"] = 118.8m, ["2021-Q3"] = 119.7m, ["2021-Q4"] = 121.3m,
        ["2022-Q1"] = 123.9m, ["2022-Q2"] = 126.1m, ["2022-Q3"] = 128.4m, ["2022-Q4"] = 130.8m,
        ["2023-Q1"] = 132.6m, ["2023-Q2"] = 133.7m, ["2023-Q3"] = 135.3m, ["2023-Q4"] = 136.1m,
        ["2024-Q1"] = 137.4m, ["2024-Q2"] = 138.8m, ["2024-Q3"] = 139.1m, ["2024-Q4"] = 139.4m,
        ["2025-Q1"] = 140.7m, ["2025-Q2"] = 141.7m, ["2025-Q3"] = 142.8m, ["2025-Q4"] = 143.7m,
        ["2026-Q1"] = 144.8m, ["2026-Q2"] = 145.9m, ["2026-Q3"] = 146.9m,
    };
}
