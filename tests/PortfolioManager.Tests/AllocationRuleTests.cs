using PortfolioManager.Core.Accounting;

namespace PortfolioManager.Tests;

public class AllocationRuleTests
{
    private static UnallocatedLine Line(string description, decimal amount, int id = 1) => new(id, new DateOnly(2026, 3, 1), description, amount);

    private static AllocationRule Rule(int id, string contains, int account, string direction = RuleDirection.Any, int order = 0) =>
        new(id, contains, direction, account, $"Account {account}", null, order);

    [Fact]
    public void A_rule_matches_text_anywhere_ignoring_case_and_spacing()
    {
        var rule = Rule(1, "account  fee", 6000);

        Assert.True(rule.Matches(Line("MONTHLY ACCOUNT FEE 03/26", -5m)));
        Assert.False(rule.Matches(Line("ACCOUNT KEEPING", -5m)));
    }

    [Fact]
    public void A_rule_can_be_only_for_deposits_or_withdrawals()
    {
        var deposits = Rule(1, "ATO", 1400, RuleDirection.Deposit);
        var withdrawals = Rule(2, "ATO", 2100, RuleDirection.Withdrawal);

        Assert.True(deposits.Matches(Line("ATO REFUND", 900m)));
        Assert.False(deposits.Matches(Line("ATO PAYMENT", -900m)));
        Assert.True(withdrawals.Matches(Line("ATO PAYMENT", -900m)));
    }

    [Fact]
    public void The_first_rule_in_order_wins()
    {
        AllocationRule[] rules = [Rule(1, "interest", 4100, order: 20), Rule(2, "interest charged", 6100, order: 10)];

        Assert.Equal(6100, AllocationRule.FirstMatch(rules, Line("INTEREST CHARGED", -3m))!.AccountId);
        Assert.Equal(4100, AllocationRule.FirstMatch(rules, Line("INTEREST PAID", 3m))!.AccountId);
        Assert.Null(AllocationRule.FirstMatch(rules, Line("TRANSFER", 3m)));
    }

    [Fact]
    public void An_empty_rule_matches_nothing()
    {
        Assert.False(Rule(1, "  ", 6000).Matches(Line("anything", 1m)));
    }

    [Theory]
    [InlineData("ACCOUNT FEE 03/26 REF 12345", "ACCOUNT FEE")]
    [InlineData("Direct Credit 401234 BHP GROUP DIV", "Direct Credit")]
    [InlineData("123456 7890 TRANSFER", "123456 7890 TRANSFER")]
    [InlineData("  Netbank   transfer  ", "Netbank transfer")]
    public void A_suggested_rule_keeps_the_words_before_the_numbers(string description, string expected)
    {
        Assert.Equal(expected, AllocationRule.Suggest(description));
    }

    [Fact]
    public void Rules_map_with_the_account_number_and_name()
    {
        var rows = new[]
        {
            new Dictionary<string, object?>
            {
                ["iRuleID"] = 7, ["strContains"] = "FEE", ["strDirection"] = "Withdrawal", ["iAccountID"] = 55,
                ["strDescription"] = null, ["iSortOrder"] = 10, ["iAccountNumber"] = 6000, ["strAccountName"] = "Bank Fees",
            },
        };

        var rule = Assert.Single(AllocationRuleService.Map(rows));
        Assert.Equal("6000 - Bank Fees", rule.AccountName);
        Assert.Equal(RuleDirection.Withdrawal, rule.Direction);
        Assert.Null(rule.Description);
    }

    [Fact]
    public void Rules_support_multi_word_AND_NOT_amount_range_and_active_flag()
    {
        var rule = new AllocationRule(
            1, "BP", RuleDirection.Withdrawal, 6200, "6200 - Fuel", null, 10,
            ContainsAll: "SERVICE, STATION",
            NotContains: "REFUND, CAFE",
            AmountMin: 10m,
            AmountMax: 200m,
            IsActive: true);

        Assert.True(rule.Matches(Line("BP SERVICE STATION SYDNEY", -65m)));
        Assert.False(rule.Matches(Line("BP SERVICE STATION CAFE", -65m)));      // excluded by NOT
        Assert.False(rule.Matches(Line("BP EXPRESS SYDNEY", -65m)));            // missing AND word
        Assert.False(rule.Matches(Line("BP SERVICE STATION SYDNEY", -5m)));     // below min
        Assert.False(rule.Matches(Line("BP SERVICE STATION SYDNEY", -250m)));   // above max
        Assert.False((rule with { IsActive = false }).Matches(Line("BP SERVICE STATION SYDNEY", -65m)));
    }

    [Fact]
    public void Portfolio_rules_take_priority_over_practice_rules_and_tester_explains_reasons()
    {
        var practice = new AllocationRule(1, "TELSTRA", RuleDirection.Withdrawal, 6300, "6300 - Phone", null, 5, IsPractice: true);
        var portfolio = new AllocationRule(2, "TELSTRA", RuleDirection.Withdrawal, 6310, "6310 - Mobile", null, 50, IsPractice: false);
        var excluded = new AllocationRule(3, "TELSTRA", RuleDirection.Withdrawal, 6320, "6320 - Internet", null, 1, NotContains: "BILL");

        var res = AllocationRule.Evaluate([practice, portfolio, excluded], Line("TELSTRA BILL PAYMENT", -89m));
        Assert.Equal(portfolio.RuleId, res.Winner!.RuleId);
        Assert.Contains(res.Evaluations, e => e.Rule.RuleId == 3 && !e.Matched && e.Status.Contains("NOT word"));
        Assert.Contains(res.Evaluations, e => e.Rule.RuleId == 1 && e.Matched && !e.IsWinner);
    }

    [Fact]
    public void Practice_rules_resolve_by_account_number_and_diagnostics_flag_issues()
    {
        PracticeAllocationRule[] practice =
        [
            new(1, 99, "BANK FEE", null, null, RuleDirection.Withdrawal, 6100, "Bank Fees", "FRE", null, null, null, 100, true, 0, null),
            new(2, 99, "MISSING ACCT", null, null, RuleDirection.Any, 9999, "Ghost", null, null, null, null, 110, true, 0, null),
        ];
        AccountChoice[] accounts = [new(501, "6100 - Bank Fees")];
        PortfolioManager.Core.SalesTax.TaxCode[] codes = [new(7, "FRE", "GST Free", "Purchases", 0m, "G14", null, true, true, 1, false)];

        var resolved = AllocationRuleService.ResolvePracticeRules(practice, accounts, codes);
        Assert.Equal(501, resolved[0].AccountId);
        Assert.Equal(7, resolved[0].TaxCodeId);
        Assert.Equal(0, resolved[1].AccountId);

        var portfolioOverride = new AllocationRule(10, "BANK FEE", RuleDirection.Withdrawal, 501, "6100 - Bank Fees", null, 10);
        var inverted = new AllocationRule(11, "BAD RANGE", RuleDirection.Any, 501, "6100 - Bank Fees", null, 20, AmountMin: 100m, AmountMax: 50m);
        var diag = AllocationRuleDiagnostics.Inspect([portfolioOverride, inverted, .. resolved], new HashSet<int> { 501 });

        Assert.Equal(RuleDiagnostic.Error, diag[(true, 2)].Level);
        Assert.Equal(RuleDiagnostic.Error, diag[(false, 11)].Level);
        Assert.Equal(RuleDiagnostic.Warning, diag[(false, 10)].Level); // overrides practice rule
        Assert.Equal(RuleDiagnostic.Warning, diag[(true, 1)].Level);   // overridden by portfolio rule
    }
}
