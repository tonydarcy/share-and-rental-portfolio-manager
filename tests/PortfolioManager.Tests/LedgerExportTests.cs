using System.Text;
using PortfolioManager.Core.Exports;

namespace PortfolioManager.Tests;

public class LedgerExportTests
{
    private static readonly ExportLine[] Lines =
    [
        new(1, new DateOnly(2026, 1, 5), "Dividend BHP", 10, 1100, "Bank", 70, 0, null),
        new(1, new DateOnly(2026, 1, 5), "Dividend BHP", 11, 4200, "Dividends", 0, 70, "BHP, final"),
        new(2, new DateOnly(2026, 1, 20), "Bank fee", 12, 6100, "Bank fees", 5, 0, null),
        new(2, new DateOnly(2026, 1, 20), "Bank fee", 10, 1100, "Bank", 0, 5, null),
        new(3, new DateOnly(2026, 2, 3), "Interest", 10, 1100, "Bank", 1.5m, 0, null),
        new(3, new DateOnly(2026, 2, 3), "Interest", 13, 4300, "Interest", 0, 1.5m, null),
    ];

    private static readonly Dictionary<int, ExportMapping> Map = new() { [11] = new(11, "260", "GST Free Income") };

    [Fact]
    public void Every_journal_goes_across_with_mapped_codes()
    {
        var j = LedgerExportFiles.Build(Lines, ExportShapes.Journals, ExportSystems.Xero, new DateOnly(2026, 6, 30), Map);
        Assert.Equal(3, j.Count);
        Assert.Equal("Dividend BHP (#1)", j[0].Narration);
        Assert.Equal(("1100", "BAS Excluded", "Dividend BHP", 70m), j[0].Lines[0]);
        Assert.Equal(("260", "GST Free Income", "BHP, final", -70m), j[0].Lines[1]);
        Assert.All(j, x => Assert.Equal(0, x.Lines.Sum(l => l.Amount)));
    }

    [Fact]
    public void Monthly_summary_nets_each_account()
    {
        var j = LedgerExportFiles.Build(Lines, ExportShapes.Monthly, ExportSystems.Myob, new DateOnly(2026, 6, 30), Map);
        Assert.Equal(2, j.Count);
        Assert.Equal(new DateOnly(2026, 1, 31), j[0].Date);
        Assert.Contains(j[0].Lines, l => l.Code == "1100" && l.Amount == 65 && l.Tax == "N-T");
    }

    [Fact]
    public void Balances_make_one_journal_and_leave_out_nil_accounts()
    {
        var lines = Lines.Append(new(4, new DateOnly(2026, 3, 1), "Fee refund", 12, 6100, "Bank fees", 0, 5, null))
            .Append(new(4, new DateOnly(2026, 3, 1), "Fee refund", 10, 1100, "Bank", 5, 0, null));
        var j = Assert.Single(LedgerExportFiles.Build(lines, ExportShapes.Balances, ExportSystems.Xero, new DateOnly(2026, 6, 30), Map));
        Assert.DoesNotContain(j.Lines, l => l.Code == "6100");
        Assert.Equal(0, j.Lines.Sum(l => l.Amount));
    }

    [Fact]
    public void Xero_file_has_its_headings_and_signed_amounts()
    {
        var text = Encoding.UTF8.GetString(LedgerExportFiles.Xero(LedgerExportFiles.Build(Lines, ExportShapes.Journals, ExportSystems.Xero, new DateOnly(2026, 6, 30), Map)));
        var rows = text.TrimStart('﻿').Split("\r\n".ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("*Narration,*Date,Description,*AccountCode,*TaxRate,*Amount", rows[0]);
        Assert.Equal("Dividend BHP (#1),05/01/2026,\"BHP, final\",260,GST Free Income,-70.00,,,,", rows[2]);
    }

    [Fact]
    public void Myob_file_is_tab_delimited_with_a_blank_line_between_journals()
    {
        var text = Encoding.UTF8.GetString(LedgerExportFiles.Myob(LedgerExportFiles.Build(Lines, ExportShapes.Journals, ExportSystems.Myob, new DateOnly(2026, 6, 30), Map)));
        var rows = text.Replace("\r\n", "\n").Split('\n');
        Assert.Equal("Journal Number", rows[0].Split('\t')[0]);
        Assert.Equal(["PM00001", "05/01/2026", "Dividend BHP (#1)", "1100", "70.00", "70.00", "", "", "N-T", "Dividend BHP"], rows[1].Split('\t'));
        Assert.Equal("", rows[3]);
    }

    [Fact]
    public void HandiLedger_export_produces_balanced_12_column_csv_with_rolled_gst_and_4_digit_codes()
    {
        ExportLine[] taxedLines =
        [
            // Expense purchase $110 inc GST ($100 net + $10 GST) paid from Bank 1100
            new(10, new DateOnly(2026, 3, 15), "Office \"Supplies\" \n Invoice", 20, 6200, "Office", 100m, 0m, null, TaxCodeId: 1, TaxAmount: 10m, IsTaxLine: false, TaxCode: "GST"),
            new(10, new DateOnly(2026, 3, 15), "Office \"Supplies\" \n Invoice", 21, 2200, "GST Control", 10m, 0m, null, TaxCodeId: 1, TaxAmount: 0m, IsTaxLine: true, TaxCode: "GST"),
            new(10, new DateOnly(2026, 3, 15), "Office \"Supplies\" \n Invoice", 10, 1100, "Bank", 0m, 110m, null),
            // Receipt $220 inc GST ($200 net + $20 GST) into Bank 1100
            new(11, new DateOnly(2026, 3, 16), "Consulting fee", 10, 1100, "Bank", 220m, 0m, null),
            new(11, new DateOnly(2026, 3, 16), "Consulting fee", 30, 4100, "Sales", 0m, 200m, null, TaxCodeId: 2, TaxAmount: 20m, IsTaxLine: false, TaxCode: "GST"),
            new(11, new DateOnly(2026, 3, 16), "Consulting fee", 21, 2200, "GST Control", 0m, 20m, null, TaxCodeId: 2, TaxAmount: 0m, IsTaxLine: true, TaxCode: "GST"),
        ];
        var hlMap = new Dictionary<int, ExportMapping> { [20] = new(20, "356510", null) };

        var hl = LedgerExportFiles.HandiLedger(taxedLines, ExportShapes.Journals, new DateOnly(2026, 6, 30), hlMap, unallocatedInPeriod: 3);

        Assert.Equal(2, hl.Summary.JournalCount);
        Assert.Equal(4, hl.Summary.LineCount);
        Assert.Equal(hl.Summary.TotalDebits, hl.Summary.TotalCredits);
        Assert.Equal(330m, hl.Summary.TotalDebits);
        Assert.Equal(10m, hl.Summary.TotalGstPaid);
        Assert.Equal(20m, hl.Summary.TotalGstCollected);
        Assert.Equal(["356510"], hl.Summary.TruncatedCodes);
        Assert.Equal(3, hl.Summary.UnallocatedInPeriod);

        var rows = Encoding.UTF8.GetString(hl.Csv).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, rows.Length);
        Assert.Equal("\"15/03/2026\",1,0,0,\"3565\",\"Office 'Supplies'   Invoice\",110.00,0.00,10.00,\"INP\",\"P\",\"Y\"", rows[0]);
        Assert.Equal("\"15/03/2026\",1,0,0,\"1100\",\"Office 'Supplies'   Invoice\",0.00,110.00,0.00,\"\",\"P\",\"Y\"", rows[1]);
        Assert.Equal("\"16/03/2026\",2,0,0,\"1100\",\"Consulting fee\",220.00,0.00,0.00,\"\",\"R\",\"Y\"", rows[2]);
        Assert.Equal("\"16/03/2026\",2,0,0,\"4100\",\"Consulting fee\",0.00,220.00,-20.00,\"GST\",\"R\",\"Y\"", rows[3]);
    }
}
