using PortfolioManager.Core.BankFeeds;

namespace PortfolioManager.Tests;

public class BankFeedFailureTests
{
    [Theory]
    [InlineData("CAFE &amp;amp; BAR", "CAFE & BAR")]
    [InlineData("A &amp; B", "A & B")]
    [InlineData("  PLAIN   TEXT ", "PLAIN TEXT")]
    [InlineData("O&#39;BRIEN", "O'BRIEN")]
    public void Descriptions_are_decoded(string raw, string expected) => Assert.Equal(expected, RedbarkApiClient.Decode(raw));

    [Fact]
    public void Summary_names_the_failed_account_and_what_was_saved()
    {
        var result = new BankFeedResult(12, 3, [], 0, [new BankFeedFailure("Example Card", "Redbark answered 500", "AB12CD34")]);
        Assert.Contains("Imported 12 new transactions", result.Summary);
        Assert.Contains("Example Card: not synced, Redbark answered 500 (reference AB12CD34)", result.Summary);
    }

    [Fact]
    public void Reasons_never_show_internal_errors()
    {
        Assert.Equal("something went wrong on this site", BankFeedFailure.ReasonFor(new InvalidOperationException("SQL detail")));
        Assert.Equal("Redbark is limiting requests", BankFeedFailure.ReasonFor(new RedbarkApiException("Redbark is limiting requests.")));
        Assert.Equal(8, BankFeedFailure.NewReference().Length);
    }

    [Fact]
    public void Accounts_left_out_are_named_with_their_category()
    {
        var list = new RedbarkAccountList([new RedbarkAccount("1", "Bank Everyday", "AUD", "banking")],
            [new RedbarkAccount("2", "Bank Card", "AUD", "credit")]);
        Assert.Equal("Left out because Redbark doesn't class them as bank accounts: Bank Card (credit).", list.SkippedNote);
        Assert.Null(new RedbarkAccountList([], []).SkippedNote);
    }
}
