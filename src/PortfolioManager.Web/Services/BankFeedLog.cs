using PortfolioManager.Core.BankFeeds;

namespace PortfolioManager.Web.Services;

/// <summary>Writes each account that failed in a bank feed sync to the error log under its reference, so it can be looked up.</summary>
public static class BankFeedLog
{
    public static BankFeedResult Write(ILogger logger, int portfolioId, BankFeedResult result)
    {
        foreach (var f in result.Failed)
            logger.LogError(f.Error, "Bank feed account {Account} failed for portfolio {PortfolioId}, reference {Reference}", f.Account, portfolioId, f.Reference);
        return result;
    }
}
