using System.Text.Json;
using PortfolioManager.Core.Accounting;

namespace PortfolioManager.Core.SalesTax;

/// <summary>A saved BAS snapshot with ATO Document ID (A1) and revision number (tblBasSnapshots).</summary>
public sealed record BasSnapshot(
    int SnapshotId,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    int Revision,
    string? DocumentId,
    bool CashBasis,
    decimal G1,
    decimal Label1A,
    decimal Label1B,
    decimal W1,
    decimal W2,
    decimal W5,
    decimal Label5A,
    decimal Label7D,
    decimal Label8A,
    decimal Label8B,
    decimal Label9,
    string LabelsJson,
    string? Notes,
    string? SavedBy,
    DateTime SavedDate);

/// <summary>A pre-flight compliance warning or reminder shown before lodging a BAS or sales tax return.</summary>
public sealed record BasComplianceIssue(string Severity, string Code, string Message, string? ActionPage = null);

/// <summary>
/// Pre-flight compliance checks and box drill-down helpers for the BAS / Sales Tax page:
/// uncoded bank lines in or prior to the period, period-not-yet-ended warnings, and
/// prior-BAS omission checks (5A, W1, W2, 7D, GST activity).
/// </summary>
public static class BasComplianceChecker
{
    public const string Warning = "Warning";
    public const string Info = "Info";

    public static IReadOnlyList<BasComplianceIssue> Evaluate(
        DateOnly periodFrom,
        DateOnly periodTo,
        DateOnly today,
        ActivityStatement? statement,
        IReadOnlyList<UnallocatedLine> unallocated,
        BasSnapshot? priorSnapshot)
    {
        var issues = new List<BasComplianceIssue>();

        if (today < periodTo)
        {
            issues.Add(new BasComplianceIssue(
                Info,
                "PERIOD_OPEN",
                $"This period runs until {periodTo:d MMM yyyy} (not yet finished), so figures may still change."));
        }

        var inPeriod = unallocated.Where(u => u.Date >= periodFrom && u.Date <= periodTo).ToList();
        if (inPeriod.Count > 0)
        {
            issues.Add(new BasComplianceIssue(
                Warning,
                "UNCODED_IN_PERIOD",
                $"{inPeriod.Count} unallocated bank transaction{(inPeriod.Count == 1 ? "" : "s")} dated between {periodFrom:d MMM yyyy} and {periodTo:d MMM yyyy} haven't been coded yet and aren't in this return.",
                "/Accounting/Unallocated"));
        }

        var beforePeriod = unallocated.Where(u => u.Date < periodFrom).ToList();
        if (beforePeriod.Count > 0)
        {
            issues.Add(new BasComplianceIssue(
                Warning,
                "UNCODED_PRIOR",
                $"{beforePeriod.Count} older unallocated bank transaction{(beforePeriod.Count == 1 ? "" : "s")} dated before {periodFrom:d MMM yyyy} are still sitting in Bank Import Suspense.",
                "/Accounting/Unallocated"));
        }

        if (statement is not null && priorSnapshot is not null)
        {
            var priorLabel = $"{priorSnapshot.PeriodFrom:d MMM yyyy} – {priorSnapshot.PeriodTo:d MMM yyyy}";
            var cur5A = statement.Amount("5A") ?? 0m;
            var curW1 = statement.Amount("W1") ?? 0m;
            var curW2 = statement.Amount("W2") ?? 0m;
            var cur7D = statement.Amount("7D") ?? 0m;
            var cur1A = statement.Amount("1A") ?? 0m;
            var cur1B = statement.Amount("1B") ?? 0m;

            if (priorSnapshot.Label5A > 0m && cur5A == 0m)
                issues.Add(new BasComplianceIssue(Warning, "OMISSION_5A",
                    $"PAYG income tax instalment (5A) was {priorSnapshot.Label5A:C0} on the previous saved BAS ({priorLabel}), but is $0 here."));

            if (priorSnapshot.W1 > 0m && curW1 == 0m)
                issues.Add(new BasComplianceIssue(Warning, "OMISSION_W1",
                    $"Total salary and wages (W1) was {priorSnapshot.W1:C0} on the previous saved BAS ({priorLabel}), but is $0 here."));

            if (priorSnapshot.W2 > 0m && curW2 == 0m)
                issues.Add(new BasComplianceIssue(Warning, "OMISSION_W2",
                    $"Amounts withheld from wages (W2) was {priorSnapshot.W2:C0} on the previous saved BAS ({priorLabel}), but is $0 here."));

            if (priorSnapshot.Label7D > 0m && cur7D == 0m)
                issues.Add(new BasComplianceIssue(Warning, "OMISSION_7D",
                    $"Fuel tax credits (7D) was {priorSnapshot.Label7D:C0} on the previous saved BAS ({priorLabel}), but is $0 here."));

            if ((priorSnapshot.Label1A > 0m || priorSnapshot.Label1B > 0m) && cur1A == 0m && cur1B == 0m)
                issues.Add(new BasComplianceIssue(Warning, "OMISSION_GST",
                    $"Both GST on sales (1A) and GST on purchases (1B) are $0, whereas the previous saved BAS ({priorLabel}) had GST activity."));
        }

        return issues;
    }

    /// <summary>The most recent saved BAS snapshot whose period finished before the current period started.</summary>
    public static BasSnapshot? FindPriorSnapshot(IEnumerable<BasSnapshot> snapshots, DateOnly periodFrom) =>
        snapshots
            .Where(s => s.PeriodTo < periodFrom)
            .OrderByDescending(s => s.PeriodTo)
            .ThenByDescending(s => s.Revision)
            .ThenByDescending(s => s.SnapshotId)
            .FirstOrDefault();

    /// <summary>Underlying ledger lines contributing to a return box (G1, G11, 1A, 1B, etc.) for drill-down.</summary>
    public static IReadOnlyList<SalesTaxLine> LinesForBox(SalesTaxReport report, string box)
    {
        if (string.IsNullOrWhiteSpace(box))
            return [];

        var matchingCodes = report.CodesById.Values
            .Where(c => string.Equals(c.TaxBox, box, StringComparison.OrdinalIgnoreCase)
                        || TaxCode.SplitBoxes(c.AmountBoxes).Any(b => string.Equals(b, box, StringComparison.OrdinalIgnoreCase)))
            .Select(c => c.TaxCodeId)
            .ToHashSet();

        return report.Lines.Where(l => matchingCodes.Contains(l.TaxCodeId)).ToList();
    }

    /// <summary>Serialises all non-null BAS labels into a compact JSON map for snapshot archival.</summary>
    public static string LabelsToJson(ActivityStatement statement)
    {
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in statement.Lines)
        {
            if (line.Amount is { } a)
                map[line.Label] = a;
        }
        return JsonSerializer.Serialize(map);
    }
}

/// <summary>Portable BAS snapshot record matching the open <c>bas-snapshot</c> v1.0 interchange schema.</summary>
public sealed record BasSnapshotItem(
    string PeriodFrom,
    string PeriodTo,
    int Revision,
    string? DocumentId,
    bool CashBasis,
    IReadOnlyDictionary<string, decimal> Labels,
    string? Notes,
    string? SavedBy,
    string SavedAt);

/// <summary>Portable BAS snapshot bundle (<c>bas-snapshot</c> v1.0) for archival and cross-tool review.</summary>
public sealed record BasSnapshotBundle(
    string Format,
    string Version,
    string ExportedUtc,
    string EntityName,
    IReadOnlyList<BasSnapshotItem> Snapshots);

/// <summary>Builds and parses portable <c>bas-snapshot</c> v1.0 JSON bundles.</summary>
public static class BasSnapshotInterchange
{
    public const string FormatName = "bas-snapshot";
    public const string FormatVersion = "1.0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static BasSnapshotItem ToItem(BasSnapshot s)
    {
        var labels = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(s.LabelsJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, decimal>>(s.LabelsJson);
                if (parsed is not null)
                {
                    foreach (var (k, v) in parsed)
                        labels[k] = v;
                }
            }
            catch (JsonException)
            {
                // Fall back to structured summary columns below.
            }
        }

        // Ensure core ATO summary labels are always present
        labels.TryAdd("G1", s.G1);
        labels.TryAdd("1A", s.Label1A);
        labels.TryAdd("1B", s.Label1B);
        labels.TryAdd("W1", s.W1);
        labels.TryAdd("W2", s.W2);
        labels.TryAdd("W5", s.W5);
        labels.TryAdd("4", s.W5);
        labels.TryAdd("5A", s.Label5A);
        labels.TryAdd("7D", s.Label7D);
        labels.TryAdd("8A", s.Label8A);
        labels.TryAdd("8B", s.Label8B);
        labels.TryAdd("9", s.Label9);

        return new BasSnapshotItem(
            s.PeriodFrom.ToString("yyyy-MM-dd"),
            s.PeriodTo.ToString("yyyy-MM-dd"),
            s.Revision,
            s.DocumentId,
            s.CashBasis,
            labels,
            s.Notes,
            s.SavedBy,
            s.SavedDate.ToString("yyyy-MM-ddTHH:mm:ss"));
    }

    public static BasSnapshotBundle Export(string entityName, IEnumerable<BasSnapshot> snapshots, DateTime? exportedUtc = null) =>
        new(
            FormatName,
            FormatVersion,
            (exportedUtc ?? DateTime.UtcNow).ToString("O"),
            string.IsNullOrWhiteSpace(entityName) ? "Portfolio" : entityName.Trim(),
            snapshots.Select(ToItem).ToList());

    public static string Serialize(BasSnapshotBundle bundle) => JsonSerializer.Serialize(bundle, JsonOptions);

    public static (BasSnapshotBundle? Bundle, string? Error) ParseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, "JSON text is empty.");
        try
        {
            var bundle = JsonSerializer.Deserialize<BasSnapshotBundle>(json, JsonOptions);
            if (bundle is null || !string.Equals(bundle.Format, FormatName, StringComparison.OrdinalIgnoreCase))
                return (null, $"Expected format \"{FormatName}\".");
            if (bundle.Snapshots is null)
                return (null, "The BAS snapshot bundle has no snapshots array.");
            return (bundle, null);
        }
        catch (JsonException ex)
        {
            return (null, $"Invalid JSON: {ex.Message}");
        }
    }
}
