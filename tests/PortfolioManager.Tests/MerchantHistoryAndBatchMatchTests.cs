using PortfolioManager.Core.Accounting;

namespace PortfolioManager.Tests;

public class MerchantHistoryAndBatchMatchTests
{
    [Fact]
    public void MatchBatch_evaluates_multiple_narrations_preserving_order_and_metadata()
    {
        AllocationRule[] rules =
        [
            new(1, "TELSTRA", RuleDirection.Withdrawal, 6300, "6300 - Telephone", "Telstra bill", 10,
                TaxCode: "GST", NotContains: "REFUND", IsActive: true, IsPractice: true, AccountNumber: 6300,
                ExternalGlCode: "3910", SupplierAbn: "33051775556", PersonalUsePct: 20m),
            new(2, "INTEREST", RuleDirection.Deposit, 4100, "4100 - Bank Interest", null, 20,
                TaxCode: "FRE", IsActive: true, IsPractice: false, AccountNumber: 4100),
            new(3, "PAUSED", RuleDirection.Any, 6900, "6900 - Other", null, 5,
                IsActive: false, IsPractice: false, AccountNumber: 6900),
        ];

        BatchNarrationInput[] items =
        [
            new("row-1", "TELSTRA DIRECT DEBIT 4451", 89.00m, RuleDirection.Withdrawal),
            new("row-2", "TELSTRA REFUND ADJUSTMENT", 89.00m, RuleDirection.Withdrawal),
            new("row-3", "CREDIT INTEREST PAID", 12.50m, RuleDirection.Deposit),
            new("row-4", "PAUSED MERCHANT TEST", 50.00m, RuleDirection.Withdrawal),
        ];

        var res = AllocationRuleService.MatchBatch(rules, items);

        Assert.Equal(4, res.Total);
        Assert.Equal(2, res.MatchedCount);
        Assert.Equal(2, res.UnmatchedCount);

        var r1 = res.Results[0];
        Assert.Equal("row-1", r1.Id);
        Assert.True(r1.Matched);
        Assert.Equal("Practice", r1.Scope);
        Assert.Equal(6300, r1.AccountNumber);
        Assert.Equal("GST", r1.TaxCode);
        Assert.Equal("3910", r1.ExternalGlCode);
        Assert.Equal("33051775556", r1.SupplierAbn);
        Assert.Equal(20m, r1.PersonalUsePct);

        Assert.False(res.Results[1].Matched); // excluded by NOT word REFUND
        Assert.True(res.Results[2].Matched);
        Assert.Equal(4100, res.Results[2].AccountNumber);
        Assert.False(res.Results[3].Matched); // inactive rule ignored
    }

    [Fact]
    public void SummariseHistory_ranks_by_distinct_portfolios_then_tx_count_and_excludes_suspense()
    {
        RawMerchantLedgerLine[] lines =
        [
            // Account 6250 used across 2 distinct portfolios (3 tx total) -> should rank #1
            new(1, new DateOnly(2026, 2, 1), 6250, "Repairs & Maintenance", "Expense", "GST", 120m, 0m, "BUNNINGS ALEXANDRIA"),
            new(2, new DateOnly(2026, 3, 10), 6250, "Repairs & Maintenance", "Expense", "GST", 85m, 0m, "BUNNINGS PARRAMATTA"),
            new(2, new DateOnly(2026, 4, 15), 6250, "Repairs & Maintenance", "Expense", "GST", 45m, 0m, "BUNNINGS WAREHOUSE"),
            // Account 6400 used 4 times in 1 portfolio -> ranks #2 (fewer distinct portfolios)
            new(1, new DateOnly(2026, 1, 5), 6400, "Tools & Supplies", "Expense", "GST", 30m, 0m, "BUNNINGS"),
            new(1, new DateOnly(2026, 1, 6), 6400, "Tools & Supplies", "Expense", "GST", 35m, 0m, "BUNNINGS"),
            new(1, new DateOnly(2026, 1, 7), 6400, "Tools & Supplies", "Expense", "GST", 40m, 0m, "BUNNINGS"),
            new(1, new DateOnly(2026, 1, 8), 6400, "Tools & Supplies", "Expense", "GST", 45m, 0m, "BUNNINGS"),
            // Suspense line should always be excluded
            new(1, new DateOnly(2026, 5, 1), 9999, BankImportService.SuspenseAccountName, "Asset", null, 50m, 0m, "BUNNINGS"),
            // Deposit/refund line (Credit > 0) should be excluded when filtering for Withdrawals
            new(3, new DateOnly(2026, 5, 2), 6250, "Repairs & Maintenance", "Expense", "GST", 0m, 20m, "BUNNINGS REFUND"),
        ];

        var withdrawals = MerchantHistoryService.SummariseHistory(lines, RuleDirection.Withdrawal);
        Assert.Equal(2, withdrawals.Count);
        Assert.Equal(6250, withdrawals[0].AccountNumber);
        Assert.Equal(2, withdrawals[0].DistinctPortfolios);
        Assert.Equal(3, withdrawals[0].TransactionCount);
        Assert.Equal(new DateOnly(2026, 4, 15), withdrawals[0].LastUsed);
        Assert.Equal("BUNNINGS WAREHOUSE", withdrawals[0].SampleNarration);

        Assert.Equal(6400, withdrawals[1].AccountNumber);
        Assert.Equal(1, withdrawals[1].DistinctPortfolios);
        Assert.Equal(4, withdrawals[1].TransactionCount);

        var deposits = MerchantHistoryService.SummariseHistory(lines, RuleDirection.Deposit);
        var refund = Assert.Single(deposits);
        Assert.Equal(RuleDirection.Deposit, refund.Direction);
        Assert.Equal("BUNNINGS REFUND", refund.SampleNarration);
    }

    [Fact]
    public void FilterMatchingRules_finds_both_portfolio_and_practice_rules_for_keyword()
    {
        AllocationRule[] rules =
        [
            new(1, "BUNNINGS", RuleDirection.Withdrawal, 6250, "6250 - Repairs", null, 10, IsPractice: true, AccountNumber: 6250),
            new(2, "HARDWARE", RuleDirection.Withdrawal, 6400, "6400 - Supplies", "Bunnings supplies", 20, IsPractice: false, AccountNumber: 6400),
            new(3, "TELSTRA", RuleDirection.Withdrawal, 6300, "6300 - Phone", null, 30, IsPractice: true, AccountNumber: 6300),
        ];

        var hits = MerchantHistoryService.FilterMatchingRules(rules, "bunnings", RuleDirection.Withdrawal);
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => h.RuleId == 1 && h.Scope == "Practice");
        Assert.Contains(hits, h => h.RuleId == 2 && h.Scope == "Portfolio");
    }
}
