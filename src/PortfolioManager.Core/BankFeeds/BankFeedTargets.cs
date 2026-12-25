using PortfolioManager.Core.Accounting;

namespace PortfolioManager.Core.BankFeeds;

/// <summary>The kinds a feed's ledger account is sorted into, in the order the dropdown lists them.</summary>
public enum FeedTargetKind
{
    Cash,
    CreditCard,
    Loan,
    Other,
}

/// <summary>A ledger account a Redbark account can feed, with its kind.</summary>
public sealed record BankFeedTarget(int AccountId, string DisplayName, FeedTargetKind Kind)
{
    public string KindLabel => BankFeedTargets.Label(Kind);
}

/// <summary>
/// Sorts the accounts a bank feed can go into: cash (bank) accounts first, then credit cards, then loans, then the rest.
/// The chart of accounts doesn't say which liability is a credit card, so it goes by the account's name and its parents'
/// names; a loan picked on Debt > Loans always counts as a loan.
/// </summary>
public static class BankFeedTargets
{
    private static readonly string[] CardWords = ["credit card", "card", "visa", "mastercard", "amex", "american express", "diners"];
    private static readonly string[] LoanWords = ["loan", "mortgage", "line of credit", "overdraft", "borrowing", "finance", "lease"];
    private static readonly string[] CashWords = ["bank", "cash", "saving", "cheque", "checking", "offset", "transaction", "everyday", "at call"];

    public static string Label(FeedTargetKind kind) => kind switch
    {
        FeedTargetKind.Cash => "Cash accounts",
        FeedTargetKind.CreditCard => "Credit cards",
        FeedTargetKind.Loan => "Loans",
        _ => "Other accounts",
    };

    /// <summary>
    /// The import accounts (in the order uspGetAccountsForImport gives them) grouped cash, credit cards, loans, others,
    /// keeping that order within each group. An account missing from the chart counts as other.
    /// </summary>
    public static IReadOnlyList<BankFeedTarget> Order(IReadOnlyList<AccountChoice> choices, IReadOnlyList<LedgerAccount> chart,
        IReadOnlySet<int> loanAccountIds)
    {
        var byId = chart.GroupBy(a => a.AccountId).ToDictionary(g => g.Key, g => g.First());
        return choices
            .Select(c => new BankFeedTarget(c.AccountId, c.DisplayName,
                byId.TryGetValue(c.AccountId, out var a) ? Classify(a, byId, loanAccountIds) : FeedTargetKind.Other))
            .OrderBy(t => t.Kind) // OrderBy is stable, so the proc's order stays within a group
            .ToList();
    }

    public static FeedTargetKind Classify(LedgerAccount account, IReadOnlyDictionary<int, LedgerAccount> byId, IReadOnlySet<int> loanAccountIds)
    {
        var line = Lineage(account, byId);
        var names = line.Select(a => a.Name.ToLowerInvariant()).ToList();
        bool Has(string[] words) => names.Any(n => words.Any(n.Contains));

        if (string.Equals(account.Type, "Liability", StringComparison.OrdinalIgnoreCase))
        {
            if (loanAccountIds.Contains(account.AccountId))
                return FeedTargetKind.Loan;
            if (Has(CardWords))
                return FeedTargetKind.CreditCard;
            return Has(LoanWords) ? FeedTargetKind.Loan : FeedTargetKind.Other;
        }
        if (string.Equals(account.Type, "Asset", StringComparison.OrdinalIgnoreCase)
            && (line.Any(a => a.Number is >= 1100 and <= 1199) || Has(CashWords)))
            return FeedTargetKind.Cash;
        return FeedTargetKind.Other;
    }

    /// <summary>The account and its parents, nearest first, guarding against loops.</summary>
    private static List<LedgerAccount> Lineage(LedgerAccount account, IReadOnlyDictionary<int, LedgerAccount> byId)
    {
        var line = new List<LedgerAccount> { account };
        var current = account;
        while (current.ParentId is { } p && byId.TryGetValue(p, out var parent) && line.All(a => a.AccountId != parent.AccountId) && line.Count < 20)
        {
            line.Add(parent);
            current = parent;
        }
        return line;
    }
}
