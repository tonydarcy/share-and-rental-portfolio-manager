using System.Globalization;
using System.Text;

namespace PortfolioManager.Core.Tax;

/// <summary>RFC 4180 CSV export formatters for the Realised CGT and Taxable Income reports.</summary>
public static class TaxReportCsv
{
    public static string FormatCapitalGains(CgtReturnReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("EventType,Exchange,Code,Acquired,Disposed,Units,CostBase,Proceeds,NominalGain,HeldOver12m,Regime,LegacyDiscountGain,LegacyOtherGain,Post2027RealGain,CpiFactor,CpiReduction,CapitalLoss,Note");
        foreach (var e in report.Events)
        {
            var fields = new[]
            {
                e.Type.ToString(),
                e.ExchangeCode,
                e.StockCode,
                e.Acquired.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                e.Disposed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                e.Units.ToString("0.######", CultureInfo.InvariantCulture),
                e.CostBase.ToString("0.00", CultureInfo.InvariantCulture),
                e.Proceeds.ToString("0.00", CultureInfo.InvariantCulture),
                e.Gain.ToString("0.00", CultureInfo.InvariantCulture),
                e.DiscountEligible ? "Yes" : "No",
                e.Regime?.ToString() ?? "",
                (e.LegacyDiscountGain ?? 0m).ToString("0.00", CultureInfo.InvariantCulture),
                (e.LegacyOtherGain ?? 0m).ToString("0.00", CultureInfo.InvariantCulture),
                (e.Post2027RealGain ?? 0m).ToString("0.00", CultureInfo.InvariantCulture),
                e.CpiFactor?.ToString("0.000", CultureInfo.InvariantCulture) ?? "",
                e.CpiReduction.ToString("0.00", CultureInfo.InvariantCulture),
                (e.CapitalLoss ?? 0m).ToString("0.00", CultureInfo.InvariantCulture),
                e.Note ?? "",
            };
            sb.AppendLine(string.Join(",", fields.Select(Esc)));
        }
        return sb.ToString();
    }

    public static string FormatTaxableIncome(TaxableIncomeReport report, CgtReturnReport? cgt = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Exchange,Code,Payments,CashReceived,Unfranked,Franked,FrankingCredits,Interest,TrustIncome,ForeignTaxPaid,GrossIncome");
        foreach (var l in report.Lines)
        {
            var fields = new[]
            {
                l.ExchangeCode,
                l.StockCode,
                l.PaymentCount.ToString(CultureInfo.InvariantCulture),
                l.CashReceived.ToString("0.00", CultureInfo.InvariantCulture),
                l.Unfranked.ToString("0.00", CultureInfo.InvariantCulture),
                l.Franked.ToString("0.00", CultureInfo.InvariantCulture),
                l.FrankingCredits.ToString("0.00", CultureInfo.InvariantCulture),
                l.Interest.ToString("0.00", CultureInfo.InvariantCulture),
                l.TrustIncome.ToString("0.00", CultureInfo.InvariantCulture),
                l.ForeignTaxPaid.ToString("0.00", CultureInfo.InvariantCulture),
                l.GrossIncome.ToString("0.00", CultureInfo.InvariantCulture),
            };
            sb.AppendLine(string.Join(",", fields.Select(Esc)));
        }
        if (cgt is not null)
        {
            sb.AppendLine();
            sb.AppendLine("SummaryItem,Amount");
            sb.AppendLine($"GrossDistributionIncome,{report.Summary.GrossIncome.ToString("0.00", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"NetCapitalGain,{cgt.Summary.NetCapitalGain.ToString("0.00", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"TotalTaxableInvestmentIncome,{(report.Summary.GrossIncome + cgt.Summary.NetCapitalGain).ToString("0.00", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"CapitalLossCarriedForward,{cgt.Summary.LossCarriedForward.ToString("0.00", CultureInfo.InvariantCulture)}");
        }
        return sb.ToString();
    }

    private static string Esc(string s) =>
        s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}
