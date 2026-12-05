using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using PortfolioManager.Core.BankFeeds;

namespace PortfolioManager.Web.Services;

/// <summary>Encrypts Redbark API keys with ASP.NET Data Protection (the same key ring as the sign-in cookie).</summary>
public sealed class BankFeedKeyProtector(IDataProtectionProvider provider) : IBankFeedKeyProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("PortfolioManager.BankFeeds.ApiKey.v1");

    public string Protect(string apiKey) => _protector.Protect(apiKey);

    public string? Unprotect(string protectedKey)
    {
        try
        {
            return _protector.Unprotect(protectedKey);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
