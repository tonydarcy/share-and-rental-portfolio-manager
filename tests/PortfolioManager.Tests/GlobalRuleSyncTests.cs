using PortfolioManager.Core.Accounting;

namespace PortfolioManager.Tests;

public class GlobalRuleSyncTests
{
    private static PracticeAllocationRule PracticeRule(
        int id,
        string contains,
        int accountNumber,
        string? ruleUid = null,
        string? containsAll = null,
        string? notContains = null,
        string direction = RuleDirection.Withdrawal,
        string? taxCode = "GST",
        string? externalGl = null,
        string? supplierAbn = null,
        decimal personalUsePct = 0m,
        bool isActive = true,
        DateTime? updatedUtc = null) =>
        new(id, 1, contains, containsAll, notContains, direction, accountNumber, $"Account {accountNumber}", taxCode,
            null, null, null, 10, isActive, 0, null, ruleUid, externalGl, supplierAbn, personalUsePct, updatedUtc);

    [Fact]
    public void Export_bundle_serialises_practice_rules_with_mapped_external_gl_codes()
    {
        PracticeAllocationRule[] rules =
        [
            PracticeRule(1, "TELSTRA", 6300, ruleUid: "11111111-1111-1111-1111-111111111111",
                containsAll: "MOBILE", notContains: "REFUND", supplierAbn: "33051775556", personalUsePct: 20m),
            PracticeRule(2, "BP", 6200, ruleUid: "22222222-2222-2222-2222-222222222222", externalGl: "3410"),
        ];
        PracticeRuleAccountMap[] maps =
        [
            new(1, 1, "3910", 6300, "Telephone", "GST", new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)),
        ];

        var bundle = GlobalRuleSyncService.BuildExportBundle(rules, maps, exportedAtUtc: new DateTime(2026, 12, 10, 1, 0, 0, DateTimeKind.Utc));
        var json = GlobalRuleSyncService.SerializeBundle(bundle);
        var (parsed, err) = GlobalRuleSyncService.ParseBundle(json);

        Assert.Null(err);
        Assert.NotNull(parsed);
        Assert.Equal(GlobalRuleSyncService.SyncFormat, parsed!.Format);
        Assert.Equal(2, parsed.Rules.Count);

        var telstra = parsed.Rules[0];
        Assert.Equal("3910", telstra.ExternalGlCode);
        Assert.Equal(["TELSTRA", "MOBILE"], telstra.Words);
        Assert.Equal(["REFUND"], telstra.NotWords);
        Assert.Equal("33051775556", telstra.SupplierAbn);
        Assert.Equal(20m, telstra.PersonalUsePct);

        Assert.Equal("3410", parsed.Rules[1].ExternalGlCode);
    }

    [Fact]
    public void Parse_bundle_normalises_unbounded_amount_sentinels_to_null()
    {
        const string externalJson = """
        {
          "format": "bank-allocation-rules-sync",
          "schemaVersion": "1.0",
          "sourceApp": "ExternalLedger",
          "exportedAtUtc": "2026-12-10T00:00:00Z",
          "rules": [
            {
              "ruleUid": "AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA",
              "words": ["BUNNINGS", "WAREHOUSE", "bunnings"],
              "notWords": ["REFUND"],
              "direction": "Withdrawal",
              "externalGlCode": "3620",
              "accountName": "Repairs & Maintenance",
              "amountMin": -9999999.99,
              "amountMax": 99999999.99,
              "weight": 10,
              "supplierAbn": "26008672179",
              "personalUsePct": 0,
              "active": true,
              "updatedAtUtc": "2026-12-10T00:00:00Z"
            }
          ]
        }
        """;

        var (bundle, err) = GlobalRuleSyncService.ParseBundle(externalJson);
        Assert.Null(err);
        var rule = Assert.Single(bundle!.Rules);
        Assert.Equal("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", rule.RuleUid);
        Assert.Equal(["BUNNINGS", "WAREHOUSE"], rule.Words);
        Assert.Null(rule.AmountMin);
        Assert.Null(rule.AmountMax);
    }

    [Fact]
    public void Preview_resolves_saved_gl_map_4_digit_prefix_and_flags_unmapped_codes()
    {
        var bundle = new GlobalRuleSyncBundle(
            GlobalRuleSyncService.SyncFormat, "1.0", "ExternalLedger", DateTime.UtcNow,
            [
                new("uid-1", ["TELSTRA"], [], RuleDirection.Withdrawal, "3910", null, "Telephone", "GST", null, null, 10, null, null, 0m, true, DateTime.UtcNow),
                new("uid-2", ["OPTUS"], [], RuleDirection.Withdrawal, "391010", null, "Telephone Sub", null, null, null, 10, null, null, 0m, true, DateTime.UtcNow),
                new("uid-3", ["MYSTERY"], [], RuleDirection.Withdrawal, "9988", null, "Unknown Expense", null, null, null, 10, null, null, 0m, true, DateTime.UtcNow),
            ]);

        PracticeRuleAccountMap[] maps =
        [
            new(1, 1, "3910", 6300, "Telephone & Internet", "GST", DateTime.UtcNow),
        ];

        var preview = GlobalRuleSyncService.PreviewImport(bundle, [], maps);

        Assert.Equal(2, preview.NewCount);
        Assert.Equal(1, preview.UnmappedCount);
        Assert.Equal(6300, preview.Items[0].ResolvedAccountNumber);
        Assert.Equal(6300, preview.Items[1].ResolvedAccountNumber);
        Assert.Contains("4-digit", preview.Items[1].ResolvedVia!);
        Assert.Equal(RuleSyncAction.Unmapped, preview.Items[2].Action);
        var unmapped = Assert.Single(preview.UnmappedGlCodes);
        Assert.Equal("9988", unmapped.ExternalGlCode);
        Assert.Equal("Unknown Expense", unmapped.SampleAccountName);
        Assert.Equal(1, unmapped.RuleCount);
    }

    [Fact]
    public void Preview_matches_by_uid_or_signature_and_detects_newer_local_conflicts()
    {
        var older = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var newer = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);

        PracticeAllocationRule[] existing =
        [
            // Matches by UID, local is newer → Conflict
            PracticeRule(10, "TELSTRA", 6300, ruleUid: "uid-conflict", supplierAbn: "111", updatedUtc: newer),
            // Matches by signature (different UID), identical → Unchanged
            PracticeRule(11, "ATO", 2100, ruleUid: "local-only-uid", taxCode: "FRE", updatedUtc: older),
            // Matches by UID, incoming is newer → Update
            PracticeRule(12, "BP", 6200, ruleUid: "uid-update", personalUsePct: 0m, updatedUtc: older),
        ];

        var bundle = new GlobalRuleSyncBundle(
            GlobalRuleSyncService.SyncFormat, "1.0", "ExternalLedger", newer,
            [
                new("uid-conflict", ["TELSTRA"], [], RuleDirection.Withdrawal, null, 6300, "Phone", "GST", null, null, 10, null, "222", 0m, true, older),
                new("remote-uid-ato", ["ATO"], [], RuleDirection.Withdrawal, null, 2100, "Tax", "FRE", null, null, 10, null, null, 0m, true, newer),
                new("uid-update", ["BP"], [], RuleDirection.Withdrawal, null, 6200, "Fuel", "GST", null, null, 10, null, null, 25m, true, newer),
            ]);

        var preview = GlobalRuleSyncService.PreviewImport(bundle, existing, []);

        Assert.Equal(1, preview.ConflictCount);
        Assert.Equal(1, preview.UnchangedCount);
        Assert.Equal(1, preview.UpdateCount);
        Assert.Equal(RuleSyncAction.Conflict, preview.Items[0].Action);
        Assert.Equal(10, preview.Items[0].ExistingRuleId);
        Assert.Equal(RuleSyncAction.Unchanged, preview.Items[1].Action);
        Assert.Equal(11, preview.Items[1].ExistingRuleId);
        Assert.Equal(RuleSyncAction.Update, preview.Items[2].Action);
        Assert.Equal(12, preview.Items[2].ExistingRuleId);
    }

    [Fact]
    public void BuildSignature_is_case_and_word_order_insensitive()
    {
        var s1 = GlobalRuleSyncService.BuildSignature("Withdrawal", ["bp", "service"], ["refund", "cafe"], -9999999.99m, 99999999.99m);
        var s2 = GlobalRuleSyncService.BuildSignature("withdrawal", ["SERVICE", "BP"], ["CAFE", "REFUND"], null, null);
        Assert.Equal(s1, s2);
    }
}
