using PortfolioManager.Core.Accounting;

namespace PortfolioManager.Tests;

/// <summary>Bank reconciliation checks: owed balances, duplicates, gaps and what broke (made-up figures).</summary>
public class BankRecCheckTests
{
    private static readonly DateOnly D = new(2026, 11, 30);

    private static BankRecCheck Check(decimal ledger, decimal? statement, string kind = "cash") =>
        new(1, "Bank", kind, D, D.AddMonths(-1), ledger, statement, [], [], [], []);

    [Fact]
    public void Agreeing_account_can_be_reconciled_and_one_cent_out_cannot()
    {
        Assert.True(Check(1234.56m, 1234.56m).CanReconcile);
        Assert.False(Check(1234.56m, 1234.57m).CanReconcile);
        Assert.Equal(0.01m, Check(1234.56m, 1234.57m).Difference);
    }

    [Fact]
    public void Cards_and_loans_are_shown_as_amounts_owed()
    {
        // A card owing 500 is a 500 credit in the ledger
        var card = Check(-500m, 500m, AccountBalanceService.Card);
        Assert.Equal(500m, card.ShownLedger);
        Assert.True(card.CanReconcile);
        Assert.Equal(-500m, BankRecRules.ToLedger(AccountBalanceService.Loan, 500m));
        Assert.Equal(-500m, BankRecRules.ToLedger(AccountBalanceService.Cash, -500m));
    }

    [Fact]
    public void Same_date_amount_and_similar_description_are_possible_duplicates()
    {
        BankRecHint H(int id, string text, decimal amount = -12.5m) => new(id, D, text, "BankImport", amount);
        var groups = BankRecRules.Duplicates([H(1, "CARD PURCHASE Coffee Shop 1234"), H(2, "Card purchase coffee shop"), H(3, "Something else"), H(4, "CARD PURCHASE Coffee Shop", -13m)]);
        var g = Assert.Single(groups);
        Assert.Equal([1, 2], g.Select(h => h.LineId));
    }

    [Fact]
    public void Gaps_over_a_month_without_bank_lines_are_listed()
    {
        var from = new DateOnly(2026, 7, 1);
        var gaps = BankRecRules.Gaps([new(2026, 7, 5), new(2026, 7, 20), new(2026, 9, 1)], from, new DateOnly(2026, 9, 10));
        Assert.Equal([(new DateOnly(2026, 7, 20), new DateOnly(2026, 9, 1))], gaps);
    }

    [Fact]
    public void Changes_say_which_line_broke_the_reconciliation()
    {
        Assert.Contains("was deleted", new BankRecChange(1, "Deleted", 9, D, "Rent", 350m).Text);
        Assert.Contains("35.00 and", new BankRecChange(1, "Changed", 9, D, "Rent", 350m, 35m, D.AddDays(1)).Text);
        Assert.Contains("350.00 to ", new BankRecChange(1, "Changed", 9, D, "Rent", 350m, 35m, D).Text);
        Assert.Contains("added after", new BankRecChange(1, "Added", 9, D, "Rent", 350m).Text);
    }

    [Fact]
    public void Status_is_broken_overdue_or_reconciled()
    {
        var today = new DateOnly(2026, 12, 26);
        BankRecStatus S(DateOnly? last, DateOnly? newest, params BankRecChange[] changes) =>
            new(1, "Bank", "cash", 100, last, 100, null, false, changes, newest);
        Assert.Equal("Reconciled", S(new(2026, 11, 30), new(2026, 12, 20)).State(today));
        Assert.Equal("Overdue", S(new(2026, 10, 31), new(2026, 12, 20)).State(today));
        Assert.Equal("Never reconciled", S(null, new(2026, 12, 20)).State(today));
        Assert.Equal("Broken", S(new(2026, 11, 30), null, new BankRecChange(1, "Deleted", 9, D, "x", 1)).State(today));
    }
}
