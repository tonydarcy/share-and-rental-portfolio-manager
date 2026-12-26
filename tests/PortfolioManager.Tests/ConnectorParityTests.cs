using System.Text.RegularExpressions;
using PortfolioManager.Web.Api;

namespace PortfolioManager.Tests;

/// <summary>
/// Keeps the connector (MCP and /api/v1) in step with the site. Every page that saves something is listed here with
/// the tools that do the same job, as a known gap still to build, or as site-only on purpose. A new page with a
/// save button fails the test until it is listed, so gaps are a choice, not an accident.
/// </summary>
public class ConnectorParityTests
{
    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string[] Tools(params string[] names) => names;
    private const string Gap = "gap";
    private const string SiteOnly = "site only";

    /// <summary>Page, then either the tools that cover it or (Gap/SiteOnly, why).</summary>
    public static readonly IReadOnlyDictionary<string, (string[] Tools, string? Kind, string? Why)> Pages =
        new Dictionary<string, (string[], string?, string?)>
        {
            // Sign-in, account and legal pages belong to the person, not a portfolio
            ["Account/Alerts"] = ([], SiteOnly, "login settings"),
            ["Account/ApiKeys"] = ([], SiteOnly, "an agent must not make its own keys"),
            ["Account/Connect"] = ([], SiteOnly, "login settings"),
            ["Account/Delete"] = ([], SiteOnly, "closing a login"),
            ["Account/ForgotPassword"] = ([], SiteOnly, "sign-in"),
            ["Account/Login"] = ([], SiteOnly, "sign-in"),
            ["Account/LoginTwoFactor"] = ([], SiteOnly, "sign-in"),
            ["Account/Logout"] = ([], SiteOnly, "sign-in"),
            ["Account/Register"] = ([], SiteOnly, "sign-in"),
            ["Account/ResendConfirmation"] = ([], SiteOnly, "sign-in"),
            ["Account/ResetPassword"] = ([], SiteOnly, "sign-in"),
            ["Account/TestEmail"] = ([], SiteOnly, "site admin"),
            ["Account/TwoFactor"] = ([], SiteOnly, "sign-in security"),
            ["Legal/Accept"] = ([], SiteOnly, "a person must accept the terms"),
            ["Onboard/Index"] = ([], SiteOnly, "first-time setup wizard"),
            ["Assistant/Index"] = ([], SiteOnly, "the site's own assistant, which uses these tools"),

            // Accounting
            ["Accounting/AccountEdit"] = (Tools("create_ledger_account", "edit_ledger_account"), null, null),
            ["Accounting/Accounts"] = (Tools("create_ledger_account", "edit_ledger_account", "list_chart_of_accounts"), null, null),
            ["Accounting/Allocate"] = (Tools("allocate_bank_transaction", "match_bank_transaction", "add_trade_from_bank_transaction", "allocate_bank_transaction_to_property"), null, null),
            ["Accounting/BankFeeds"] = (Tools("get_bank_feed", "connect_bank_feed", "disconnect_bank_feed", "link_bank_feed_account", "sync_bank_feed", "save_bank_feed_settings", "refresh_bank_feed_accounts"), null, null),
            ["Accounting/BankImport"] = (Tools("import_bank_transactions"), null, null),
            ["Accounting/Budget"] = ([], Gap, "accounting budgets"),
            ["Accounting/Budgets"] = ([], Gap, "accounting budgets"),
            ["Accounting/Currency"] = ([], Gap, "foreign currency accounts"),
            ["Accounting/Export"] = (Tools("preview_handiledger_export"), Gap, "sending to Xero or MYOB needs the person's own sign-in"),
            ["Accounting/FxRevaluation"] = ([], Gap, "year-end FX revaluation"),
            ["Accounting/HealthCheck"] = (Tools("get_books_health_check", "dismiss_health_check_item"), null, null),
            ["Accounting/ImportHistory"] = (Tools("list_undo_batches", "undo_batch"), null, null),
            ["Accounting/Journal"] = (Tools("get_journal", "delete_journal"), Gap, "reverse a journal"),
            ["Accounting/JournalEntry"] = (Tools("save_journal"), null, null),
            ["Accounting/Journals"] = (Tools("list_journals", "delete_journal"), null, null),
            ["Accounting/Lock"] = (Tools("get_lock_date"), SiteOnly, "locking a year should be a person's decision"),
            ["Accounting/Reconcile"] = (Tools("list_bank_reconciliations", "check_bank_reconciliation", "reconcile_bank_account"), Gap, "ticking lines one by one, reopening and deleting"),
            ["Accounting/Repeating"] = ([], Gap, "repeating journals"),
            ["Accounting/Revaluation"] = ([], Gap, "market value revaluation"),
            ["Accounting/Rules"] = (Tools("list_allocation_rules", "save_allocation_rule", "save_allocation_rules", "delete_allocation_rule", "toggle_allocation_rule", "copy_allocation_rule", "preview_practice_rules_sync", "apply_practice_rules_sync", "undo_batch"), null, null),
            ["Accounting/SwitchToDoubleEntry"] = ([], SiteOnly, "one-off switch, needs a person to check first"),
            ["Accounting/Tracking"] = ([], Gap, "tracking categories"),
            ["Accounting/Unallocated"] = (Tools("list_unallocated", "allocate_bank_transaction", "allocate_bank_transactions_bulk", "apply_allocation_rules", "unallocate_bank_transactions", "undo_batch"), null, null),

            // Business
            ["Assets/Depreciate"] = (Tools("post_depreciation"), null, null),
            ["Assets/Edit"] = (Tools("list_fixed_assets"), Gap, "add, change or dispose of a fixed asset"),
            ["Attachments/Index"] = (Tools("list_attachments", "add_attachment"), null, null),
            ["Bills/Edit"] = (Tools("save_bill"), null, null),
            ["Bills/Repeating"] = ([], Gap, "repeating bills"),
            ["Bills/Suppliers"] = (Tools("list_suppliers", "save_supplier"), null, null),
            ["Bills/View"] = (Tools("get_bill", "add_bill_payment", "void_bill"), null, null),
            ["Claims/Index"] = ([], Gap, "expense claims"),
            ["Inventory/Index"] = (Tools("list_inventory_items"), Gap, "add or change stock items"),
            ["Inventory/Stocktake"] = ([], Gap, "stocktakes"),
            ["Invoices/Customers"] = (Tools("list_customers", "save_customer"), null, null),
            ["Invoices/Edit"] = (Tools("save_invoice"), null, null),
            ["Invoices/Repeating"] = ([], Gap, "repeating invoices"),
            ["Invoices/Settings"] = ([], SiteOnly, "logo and invoice layout"),
            ["Invoices/View"] = (Tools("get_invoice", "add_invoice_payment", "send_invoice", "void_invoice"), Gap, "credit notes and refunds"),
            ["Orders/Edit"] = ([], Gap, "quotes and purchase orders"),
            ["Orders/View"] = ([], Gap, "quotes and purchase orders"),
            ["Reading/Index"] = ([], SiteOnly, "reads a photo; an agent reads the file itself and calls save_bill or add_trade"),
            ["SalesTax/Codes"] = (Tools("list_tax_codes"), Gap, "set up sales tax codes"),
            ["SalesTax/Index"] = (Tools("get_bas_report", "save_bas_snapshot", "list_bas_snapshots"), null, null),

            // Investments
            ["Cash/Add"] = (Tools("add_cash_transaction", "edit_cash_transaction", "delete_cash_transaction"), null, null),
            ["CorporateActions/AddReturnOfCapital"] = (Tools("add_return_of_capital"), null, null),
            ["CorporateActions/AddSplit"] = (Tools("add_split"), null, null),
            ["CorporateActions/AddTransfer"] = ([], Gap, "demergers, takeovers and option exercises"),
            ["CorporateActions/Announced"] = (Tools("list_corporate_actions"), Gap, "confirm an announced dividend or split"),
            ["CorporateActions/Index"] = (Tools("list_corporate_actions", "delete_split", "delete_return_of_capital"), null, null),
            ["Debt/FixedIncome"] = (Tools("list_term_deposits", "save_term_deposit", "delete_term_deposit"), null, null),
            ["Debt/Loans"] = (Tools("list_loans", "save_loan", "delete_loan", "list_loan_entries", "add_loan_entry", "delete_loan_entry", "link_loan_to_property"), null, null),
            ["Groups/Edit"] = ([], Gap, "holding groups"),
            ["Groups/Index"] = ([], Gap, "holding groups"),
            ["Import/Crypto"] = ([], SiteOnly, "file upload; an agent adds the trades with add_trade"),
            ["Import/DividendDetails"] = ([], SiteOnly, "site admin"),
            ["Import/Navexa"] = ([], SiteOnly, "file upload"),
            ["Import/NavexaSync"] = ([], SiteOnly, "needs the person's Navexa sign-in"),
            ["Import/Prices"] = (Tools("export_market_reference_data"), SiteOnly, "site admin"),
            ["Import/Trades"] = (Tools("export_share_portfolio_transfer"), SiteOnly, "file upload; an agent adds the trades with add_trade"),
            ["Payouts/Add"] = (Tools("add_payout"), null, null),
            ["Payouts/AddCryptoReward"] = (Tools("add_drp"), null, null),
            ["Payouts/AddDrp"] = (Tools("add_drp"), null, null),
            ["Payouts/AddRental"] = (Tools("add_rental_entry"), null, null),
            ["Payouts/Edit"] = (Tools("edit_payout"), null, null),
            ["Payouts/EditRental"] = (Tools("edit_rental_entry"), null, null),
            ["Payouts/EmployeeShares"] = ([], Gap, "employee share scheme statements"),
            ["Payouts/FundStatements"] = ([], Gap, "fund tax statements (AMMA)"),
            ["Payouts/Index"] = (Tools("list_payouts", "delete_payout"), null, null),
            ["Prices/LookThrough"] = ([], Gap, "fund look-through"),
            ["Prices/Manual"] = (Tools("list_manual_prices", "set_manual_price", "delete_manual_price"), null, null),
            ["Trades/Add"] = (Tools("add_trade", "edit_trade"), null, null),
            ["Trades/CryptoSwap"] = ([], Gap, "crypto swaps"),
            ["Trades/Delete"] = (Tools("delete_trade"), null, null),
            ["Trades/Parcels"] = ([], Gap, "pick the parcels a sale uses"),

            // Money
            ["Money/Bills"] = (Tools("list_personal_bills", "save_personal_bill", "delete_personal_bill"), null, null),
            ["Money/CashCalendar"] = (Tools("get_cash_calendar", "save_cash_calendar_accounts", "save_personal_bill"), null, null),
            ["Money/Goals"] = (Tools("list_savings_goals", "save_savings_goal", "delete_savings_goal"), null, null),
            ["Money/NetWorth"] = (Tools("list_net_worth_snapshots", "save_net_worth_snapshot", "delete_net_worth_snapshot", "suggest_net_worth_snapshot"), null, null),
            ["Money/Spending"] = (Tools("get_spending_report", "set_up_personal_spending", "add_spending_category", "save_spending_budget"), null, null),

            // Portfolio settings
            ["Portfolio/Backup"] = ([], SiteOnly, "downloads every record; a person's decision"),
            ["Portfolio/Delete"] = ([], SiteOnly, "too destructive for an agent"),
            ["Portfolio/Manage"] = (Tools("list_portfolios"), SiteOnly, "creating portfolios"),
            ["Portfolio/Select"] = (Tools("list_portfolios"), null, null),
            ["Portfolio/Settings"] = ([], SiteOnly, "country, year and menu settings"),
            ["Portfolio/Sharing"] = ([], SiteOnly, "who can see a portfolio is a person's decision"),

            // Property
            ["Rentals/Ledger"] = (Tools("get_property_profit_and_loss", "check_rental_ledger", "list_rental_category_accounts", "save_rental_category_account", "move_rental_expenses"), null, null),
            ["Rentals/Property"] = (Tools("get_property_records", "save_rental_property", "save_tenancy", "add_rent_payment", "delete_rent_payment", "save_maintenance_job", "delete_maintenance_job", "link_loan_to_property"), Gap, "tenant bills, inspections, compliance, co-owners and the sale"),
            ["TaxWork/Rental"] = (Tools("get_rental_figures", "save_rental_figures", "save_rental_asset", "delete_rental_asset", "save_rental_property"), null, null),

            // Reports and tax work
            ["Reports/Cgt2027"] = (Tools("report_capital_gains"), Gap, "CGT 2027 valuations and opening losses"),
            ["Reports/Consolidated"] = ([], Gap, "family group setup"),
            ["TaxWork/CompanyTax"] = ([], Gap, "company tax and franking account"),
            ["TaxWork/Distribution"] = ([], Gap, "trust distributions"),
            ["TaxWork/EssReport"] = ([], Gap, "ESS annual report for employers"),
            ["TaxWork/Prefill"] = ([], Gap, "ATO prefill import"),
            ["TaxWork/Reconciliation"] = (Tools("report_taxable_income"), Gap, "income tax reconciliation adjustments"),
            ["TaxWork/Smsf"] = ([], Gap, "SMSF members"),
            ["TaxWork/SmsfExtras"] = ([], Gap, "SMSF TBAR, ECPI and strategy"),
            ["TaxWork/TradingStock"] = ([], Gap, "shares as trading stock"),
            ["TaxWork/Workpapers"] = ([], Gap, "workpaper checklist"),

            // Accountants' practice pages
            ["Clients/Details"] = ([], SiteOnly, "practice records"),
            ["Clients/Onboarding"] = ([], SiteOnly, "sends invitations to clients"),
            ["Clients/Practice"] = ([], SiteOnly, "practice details"),
            ["Clients/Queries"] = ([], Gap, "client queries"),
        };

    private static IEnumerable<string> PagesThatSave()
    {
        var root = Path.Combine(Repo(), "src", "PortfolioManager.Web", "Pages");
        return Directory.EnumerateFiles(root, "*.cshtml.cs", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bOnPost\w*\s*\("))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')[..^".cshtml.cs".Length]);
    }

    [Fact]
    public void Every_page_that_saves_is_matched_by_tools_or_listed_as_a_gap()
    {
        var missing = PagesThatSave().Where(p => !Pages.ContainsKey(p)).OrderBy(p => p).ToList();
        Assert.True(missing.Count == 0, "List these pages in ConnectorParityTests.Pages (tools, a gap or site only): " + string.Join(", ", missing));
    }

    [Fact]
    public void The_listed_tools_exist()
    {
        var tools = new AgentTools();
        var unknown = Pages.SelectMany(p => p.Value.Tools.Select(t => (p.Key, Tool: t))).Where(x => tools.Find(x.Tool) is null).ToList();
        Assert.True(unknown.Count == 0, "Unknown tools: " + string.Join(", ", unknown.Select(u => $"{u.Key} -> {u.Tool}")));
    }

    [Fact]
    public void A_page_with_no_tools_says_why()
    {
        Assert.All(Pages.Where(p => p.Value.Tools.Length == 0), p => Assert.False(string.IsNullOrWhiteSpace(p.Value.Why), p.Key));
    }

    [Fact]
    public void The_new_register_tools_are_there_and_marked_as_writing_or_not()
    {
        var tools = new AgentTools();
        foreach (var read in new[] { "list_loan_entries", "list_term_deposits", "get_property_records", "get_rental_figures", "list_fixed_assets", "list_inventory_items" })
            Assert.False(tools.Find(read)!.Writes, read);
        foreach (var write in new[] { "save_loan", "delete_loan", "add_loan_entry", "delete_loan_entry", "save_term_deposit", "delete_term_deposit", "save_tenancy",
                     "add_rent_payment", "delete_rent_payment", "save_maintenance_job", "delete_maintenance_job", "save_rental_figures", "save_rental_asset",
                     "delete_rental_asset", "post_depreciation", "void_invoice", "void_bill" })
            Assert.True(tools.Find(write)!.Writes, write);
    }
}
