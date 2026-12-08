using PortfolioManager.Core.SalesTax;

namespace PortfolioManager.Tests;

public class ActivityStatementTests
{
    private static SalesTaxReport Gst(params (string Box, decimal Amount)[] boxes) =>
        new("GST", new DateOnly(2026, 7, 1), new DateOnly(2026, 9, 30), [], [.. boxes.Select(b => new ReturnBox(b.Box, b.Amount, []))], [],
            new Dictionary<int, TaxCode>());

    private static readonly SalesTaxReport Quarter = Gst(("G1", 1100), ("1A", 100), ("G11", 550.75m), ("1B", 50.75m));

    [Fact]
    public void Instalment_income_times_the_rate_gives_the_instalment_and_the_totals()
    {
        var bas = ActivityStatementBuilder.Build(Quarter, new BasSettings(false, PaygMethods.Rate, null, 2),
            new Dictionary<string, decimal> { ["W1"] = 5000, ["W2"] = 1000 }, 10_000.4m);
        Assert.Equal(10_000m, bas.Amount("T1"));
        Assert.Equal(200m, bas.Amount("T11"));
        Assert.Equal(1_000m, bas.Amount("W5"));
        Assert.Equal(550m, bas.Amount("G11"));       // cents left off
        Assert.Equal(1_300m, bas.Amount("8A"));      // 100 + 1,000 + 200
        Assert.Equal(50m, bas.Amount("8B"));
        Assert.Equal(1_250m, bas.Amount("9"));
        Assert.Null(bas.Warning);
    }

    [Fact]
    public void A_varied_instalment_wins_and_needs_a_reason()
    {
        var bas = ActivityStatementBuilder.Build(Quarter, new BasSettings(false, PaygMethods.Amount, 900, null),
            new Dictionary<string, decimal> { ["T9"] = 400 }, 0);
        Assert.Equal(400m, bas.Amount("5A"));
        Assert.Null(bas.Amount("T7"));
        Assert.NotNull(bas.Warning);
    }

    [Fact]
    public void The_ato_amount_option_uses_the_instalment_from_settings()
    {
        var bas = ActivityStatementBuilder.Build(Quarter, new BasSettings(false, PaygMethods.Amount, 900, null), new Dictionary<string, decimal>(), 0);
        Assert.Equal(900m, bas.Amount("T7"));
        Assert.Equal(950m, bas.Amount("9"));
    }

    [Fact]
    public void Fuel_tax_credits_and_fbt_go_into_the_summary()
    {
        var bas = ActivityStatementBuilder.Build(Gst(), BasSettings.Default, new Dictionary<string, decimal> { ["F1"] = 300, ["7D"] = 120 }, 0);
        Assert.Equal(300m, bas.Amount("8A"));
        Assert.Equal(120m, bas.Amount("8B"));
        Assert.Equal(180m, bas.Net);
    }

    [Fact]
    public void Cash_basis_swaps_invoices_and_bills_for_their_payments()
    {
        var day = new DateOnly(2026, 8, 1);
        SalesTaxLine L(int j, string source, decimal net) => new(j, day, "x", source, "Sales", 1, net, net / 10);
        var lines = ActivityStatementBuilder.CashBasis([L(1, "Invoice", -1000), L(2, "Bill", 500), L(3, "Journal", -200)], [L(1, "Invoice", -400)]);
        Assert.Equal([(3, -200m), (1, -400m)], lines.Select(l => (l.JournalId, l.Net)));
    }

    [Fact]
    public void Instalment_income_leaves_out_gains_and_franking()
    {
        Assert.Equal(1_500m, ActivityStatementService.InstalmentIncome([("Sales", 1000), ("Interest", 500), ("Capital gains", 2000), ("Franking credits", 300)]));
    }

    [Fact]
    public void Bas_compliance_checker_flags_open_period_uncoded_lines_and_prior_omissions()
    {
        var from = new DateOnly(2026, 10, 1);
        var to = new DateOnly(2026, 12, 31);
        var today = new DateOnly(2026, 12, 8);
        var currentBas = ActivityStatementBuilder.Build(Gst(), BasSettings.Default, new Dictionary<string, decimal>(), 0);

        PortfolioManager.Core.Accounting.UnallocatedLine[] unallocated =
        [
            new(1, new DateOnly(2026, 9, 15), "Old uncoded", -50m),
            new(2, new DateOnly(2026, 11, 10), "In period uncoded", -120m),
        ];

        var prior = new BasSnapshot(
            1, new DateOnly(2026, 7, 1), new DateOnly(2026, 9, 30), 1, "DOC123", false,
            G1: 11000m, Label1A: 1000m, Label1B: 200m, W1: 8000m, W2: 1500m, W5: 1500m,
            Label5A: 600m, Label7D: 90m, Label8A: 3100m, Label8B: 290m, Label9: 2810m,
            "{}", null, "tony", new DateTime(2026, 10, 20));

        var issues = BasComplianceChecker.Evaluate(from, to, today, currentBas, unallocated, prior);

        Assert.Contains(issues, i => i.Code == "PERIOD_OPEN");
        Assert.Contains(issues, i => i.Code == "UNCODED_IN_PERIOD");
        Assert.Contains(issues, i => i.Code == "UNCODED_PRIOR");
        Assert.Contains(issues, i => i.Code == "OMISSION_5A");
        Assert.Contains(issues, i => i.Code == "OMISSION_W1");
        Assert.Contains(issues, i => i.Code == "OMISSION_W2");
        Assert.Contains(issues, i => i.Code == "OMISSION_7D");
        Assert.Contains(issues, i => i.Code == "OMISSION_GST");
    }

    [Fact]
    public void Bas_box_drilldown_returns_exact_lines_for_each_box()
    {
        var saleCode = new TaxCode(1, "GST", "GST on Sales", TaxKind.Sales, 10m, "G1", "1A", true, true, 1, true);
        var buyCode = new TaxCode(2, "GSTP", "GST on Purchases", TaxKind.Purchases, 10m, "G11", "1B", true, true, 2, true);
        SalesTaxLine[] lines =
        [
            new(100, new DateOnly(2026, 8, 1), "Client invoice", "Invoice", "Sales", 1, -1000m, -100m),
            new(101, new DateOnly(2026, 8, 5), "Office supplies", "ManualAllocation", "Office", 2, 200m, 20m),
        ];
        var report = SalesTaxReport.Build("GST", new DateOnly(2026, 7, 1), new DateOnly(2026, 9, 30), [saleCode, buyCode], lines);

        Assert.Single(BasComplianceChecker.LinesForBox(report, "G1"), l => l.JournalId == 100);
        Assert.Single(BasComplianceChecker.LinesForBox(report, "1A"), l => l.JournalId == 100);
        Assert.Single(BasComplianceChecker.LinesForBox(report, "G11"), l => l.JournalId == 101);
        Assert.Single(BasComplianceChecker.LinesForBox(report, "1B"), l => l.JournalId == 101);
    }
}
