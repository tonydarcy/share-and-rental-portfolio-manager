using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Assets;
using PortfolioManager.Core.Bills;
using PortfolioManager.Core.Inventory;
using PortfolioManager.Core.Invoicing;
using PortfolioManager.Core.Regions;
using PortfolioManager.Core.Debt;
using PortfolioManager.Core.Rentals;
using PortfolioManager.Core.Tax;
using PortfolioManager.Core.TaxWork;
using PortfolioManager.Web.Pages.TaxWork;

namespace PortfolioManager.Web.Api;

/// <summary>
/// Tools for the registers kept beside the ledger: loans (Investments or Property > Loans), term deposits and bonds,
/// and a rental property's own records (tenancies, rent received, maintenance, and the yearly figures and assets on
/// Property > Rental figures and assets). They use the same services as those pages.
/// </summary>
public sealed partial class AgentTools
{
    private static List<AgentTool> BuildRegisters() =>
    [
        // Loans
        new("save_loan", "Add or change a loan",
            "Adds a loan (leave out loanId) or changes one; an edit takes only what changes. Use kind Investment for a property, share or other "
            + "investment loan and Margin for a margin loan. Give ledgerAccountId (a liability account, from list_ledger_accounts) to read its "
            + "balance from the ledger, and interestAccountId for the expense account its interest is coded to. Link it to a rental property with "
            + "link_loan_to_property; record drawdowns, repayments and interest with add_loan_entry.",
            true, new ToolSchema().Portfolio()
                .Int("loanId", "The loan to change, from list_loans (leave out to add one)")
                .String("name", "A name, e.g. 'CBA home loan - 12 Smith St' (required for a new loan)")
                .String("lender", "Who lent it")
                .String("kind", "Investment (property, shares, other) or Margin", choices: [.. LoanKinds.All])
                .Number("ratePercent", "Interest rate, e.g. 6.24")
                .Number("deductiblePercent", "Part used to earn income, 0 to 100 (default 100)")
                .Number("limit", "Credit limit")
                .Date("opened", "When the loan started (default today)")
                .Int("ledgerAccountId", "Liability account its balance is read from (0 to clear)")
                .Int("interestAccountId", "Expense account its interest is coded to (0 to clear); loans may share one")
                .String("status", "Open or Closed. Closing hides the loan and changes no figures", choices: ["Open", "Closed"])
                .Date("closedDate", "When it was paid out or refinanced (with status Closed; default today)")
                .Int("refinancedToLoanId", "The loan that replaced it, from list_loans (0 to clear)")
                .String("comment", "Note to keep with the loan").Build(),
            SaveLoan),

        new("delete_loan", "Delete a loan",
            "Deletes a loan, the entries recorded on it and their journals. Ledger lines coded to its accounts stay.",
            true, new ToolSchema().Portfolio().Int("loanId", "From list_loans", required: true).Build(),
            async c => Done(await c.Service<LoanService>().DeleteAsync(c.PortfolioId, c.RequiredInt("loanId")), "Deleted the loan and its entries.")),

        new("list_loan_entries", "List a loan's entries",
            "The drawdowns, repayments, interest, fees and redraws on a loan, newest first, with their ids. fromLedger entries come from journals "
            + "or bank lines coded to the loan's accounts; change those in the ledger, not with delete_loan_entry.",
            false, new ToolSchema().Portfolio().Int("loanId", "From list_loans", required: true).Build(),
            ListLoanEntries),

        new("add_loan_entry", "Record a loan drawdown, repayment, interest or fee",
            "Records an entry on a loan and posts its journal: drawdowns, redraws and repayments go against the portfolio's first bank "
            + "account (11xx), interest and fees against 5300 Investment Loan Interest. So don't use it for money that also went through a bank "
            + "account you code (code that bank line to the loan's ledger account with allocate_bank_transaction instead, or it counts twice), "
            + "or for a loan that paid a purchase directly (use save_journal: debit the asset, credit the loan's ledger account).",
            true, new ToolSchema().Portfolio()
                .Int("loanId", "From list_loans", required: true)
                .Date("date", "The date", required: true)
                .String("kind", "Drawdown, Repayment, Interest (charged to the loan), Fee, or Redraw (private use, not deductible)", required: true,
                    choices: [.. LoanEntryKinds.All])
                .Number("amount", "More than nil", required: true)
                .String("comment", "Note to keep with the entry").Build(),
            AddLoanEntry),

        new("delete_loan_entry", "Delete a loan entry",
            "Deletes an entry recorded on a loan, and its journal. Entries read from the ledger can't be deleted here.",
            true, new ToolSchema().Portfolio().Int("entryId", "From list_loan_entries", required: true).Build(),
            async c => Done(await c.Service<LoanService>().DeleteEntryAsync(c.PortfolioId, c.RequiredInt("entryId")), "Deleted the entry.")),

        // Term deposits and bonds
        new("list_term_deposits", "List term deposits and bonds",
            "Term deposits, bonds and hybrids (Investments > Term deposits and bonds) with their ids, face value, rate, dates and, for the "
            + "financial year, interest earned and interest built up but unpaid at the year end.",
            false, new ToolSchema().Portfolio()
                .Int("financialYear", "Year ending, e.g. 2026 for 2025-26 (default: the current year)").Build(),
            ListTermDeposits),

        new("save_term_deposit", "Add or change a term deposit or bond",
            "Adds a term deposit, bond or hybrid (leave out id) or changes one; an edit takes only what changes. Interest is worked out as "
            + "simple interest on the face value. The money itself still moves through the bank account: code the bank lines as usual.",
            true, new ToolSchema().Portfolio()
                .Int("id", "The holding to change, from list_term_deposits (leave out to add one)")
                .String("kind", "TermDeposit, Bond or Hybrid (default TermDeposit)", choices: [.. FixedIncomeKinds.All])
                .String("name", "e.g. 'ING 6-month TD' (required for a new one)")
                .Number("faceValue", "Amount invested or face value (required for a new one)")
                .Number("ratePercent", "Interest rate a year")
                .Date("start", "Start date (required for a new one)")
                .Date("maturity", "Maturity date")
                .String("frequency", "How often interest is paid (default AtMaturity)", choices: [.. InterestFrequency.All])
                .String("stockCode", "ASX code, for a listed bond or hybrid")
                .Int("ledgerAccountId", "Asset account its money sits in, from list_ledger_accounts (0 to clear); get_books_health_check compares the two")
                .String("comment", "Note to keep with it").Build(),
            SaveTermDeposit),

        new("delete_term_deposit", "Delete a term deposit or bond",
            "Deletes a term deposit, bond or hybrid from the register.",
            true, new ToolSchema().Portfolio().Int("id", "From list_term_deposits", required: true).Build(),
            async c => Done(await c.Service<FixedIncomeService>().DeleteAsync(c.PortfolioId, c.RequiredInt("id")), "Deleted it.")),

        // A rental property's own records
        new("get_property_records", "Show a rental property's records",
            "A rental property's tenancies, rent received (the rent ledger, with arrears), bills passed on to the tenant, maintenance jobs, "
            + "inspections and compliance items, with their ids. Jobs and tenant bills feed the rental schedule. Rent received feeds it only "
            + "when the property has no payout code; otherwise its rent comes from rental entries and these payments just track arrears. "
            + "None of these are ledger journals.",
            false, new ToolSchema().Portfolio().Int("propertyId", "From list_rental_properties", required: true).Build(),
            GetPropertyRecords),

        new("save_tenancy", "Add or change a tenancy",
            "Adds a tenancy to a property (leave out tenancyId) or changes one; an edit takes only what changes.",
            true, new ToolSchema().Portfolio()
                .Int("propertyId", "From list_rental_properties", required: true)
                .Int("tenancyId", "The tenancy to change, from get_property_records")
                .String("tenants", "Tenants' names")
                .String("email", "Tenants' email, for receipts and reminders")
                .String("phone", "Tenants' phone")
                .Date("start", "Start of the tenancy (required for a new one)")
                .Date("leaseEnd", "End of the lease")
                .Number("rent", "Rent each period")
                .String("frequency", "How often rent is due (default Week)", choices: [.. RentFrequencies.All])
                .Number("bond", "Bond held")
                .String("bondLodgement", "Bond lodgement number")
                .Date("rentReview", "Next rent review")
                .Date("vacated", "When the tenants left")
                .String("note", "Note to keep with it").Build(),
            SaveTenancy),

        new("add_rent_payment", "Record rent received from a tenant",
            "Records rent a tenant paid, so arrears are tracked. It reaches the rental schedule only when the property has no payout code. "
            + "Rent that goes through the bank or an agent is better recorded as a rental entry (add_rental_entry or "
            + "allocate_bank_transaction_to_property), which also reaches the ledger.",
            true, new ToolSchema().Portfolio()
                .Int("tenancyId", "From get_property_records", required: true)
                .Date("date", "When it was paid", required: true)
                .Number("amount", "Amount paid", required: true)
                .String("note", "Note").Build(),
            AddRentPayment),

        new("delete_rent_payment", "Delete a rent payment",
            "Deletes rent recorded as received from a tenant.",
            true, new ToolSchema().Portfolio().Int("paymentId", "From get_property_records", required: true).Build(),
            async c => Done(await c.Service<PropertyService>().DeletePaymentAsync(c.PortfolioId, c.RequiredInt("paymentId")), "Deleted the payment.")),

        new("save_maintenance_job", "Add or change a maintenance job",
            "Adds a repair or improvement to a property's maintenance log (leave out jobId) or changes one. Repairs are deductible on the "
            + "rental schedule; initial repairs and improvements are capital (add them as capital works with save_rental_asset).",
            true, new ToolSchema().Portfolio()
                .Int("propertyId", "From list_rental_properties", required: true)
                .Int("jobId", "The job to change, from get_property_records")
                .Date("date", "When the work was done (required for a new one)")
                .String("description", "What was done")
                .String("tradesperson", "Who did it")
                .Number("cost", "What it cost")
                .String("treatment", "Repair (default), Initial (initial repair, capital) or Improvement (capital)", choices: [.. JobTreatments.All])
                .String("invoiceRef", "Invoice number").Build(),
            SaveJob),

        new("delete_maintenance_job", "Delete a maintenance job",
            "Deletes a job from a property's maintenance log.",
            true, new ToolSchema().Portfolio().Int("jobId", "From get_property_records", required: true).Build(),
            async c => Done(await c.Service<PropertyService>().DeleteJobAsync(c.PortfolioId, c.RequiredInt("jobId")), "Deleted the job.")),

        new("get_rental_figures", "Show a property's yearly figures and assets",
            "For one property and financial year: the amounts typed on Rental figures and assets (by category key), the amounts that came from "
            + "linked records (agent statements, rent received, jobs, tenant bills), linked loan interest, and the depreciating assets and capital "
            + "works with this year's deduction. Category keys are listed in categories.",
            false, new ToolSchema().Portfolio()
                .Int("propertyId", "From list_rental_properties", required: true)
                .Int("financialYear", "Year ending, e.g. 2026 for 2025-26 (default: the current year)").Build(),
            GetRentalFigures),

        new("save_rental_figures", "Set a property's typed yearly figures",
            "Sets amounts typed for a property and financial year, by category key (from get_rental_figures), e.g. {\"CouncilRates\": 1840, "
            + "\"Weeks\": 52}. Only the keys given change; give 0 to clear one. Don't type amounts that already come from linked records or agent "
            + "statements, or they count twice.",
            true, new ToolSchema().Portfolio()
                .Int("propertyId", "From list_rental_properties", required: true)
                .Int("financialYear", "Year ending, e.g. 2026 for 2025-26", required: true)
                .Object("amounts", "Amounts by category key", new ToolSchema(), required: true).Build(),
            SaveRentalFigures),

        new("save_rental_asset", "Add or change a rental depreciating asset or capital works",
            "Adds a depreciating asset (kind Plant) or capital works (kind Building) to a property (leave out assetId) or changes one. Plant needs "
            + "lifeYears and method DV or PC, or method LV for the low-value pool. Building needs rate (usually 2.5). These are the property's own "
            + "list and don't post journals; don't also add the same asset under Business > Fixed assets.",
            true, new ToolSchema().Portfolio()
                .Int("propertyId", "From list_rental_properties", required: true)
                .Int("assetId", "The asset to change, from get_rental_figures")
                .String("kind", "Plant or Building", choices: [RentalAssetKinds.Plant, RentalAssetKinds.Building])
                .String("description", "What it is")
                .Date("start", "First used or held for renting")
                .Number("cost", "Cost")
                .Number("lifeYears", "Effective life in years (Plant)")
                .String("method", "DV, PC or LV (Plant)", choices: [RentalAssetKinds.DiminishingValue, RentalAssetKinds.PrimeCost, RentalAssetKinds.LowValuePool])
                .Number("rate", "Percent a year (Building), usually 2.5")
                .Date("disposed", "When it was sold or scrapped")
                .Number("terminationValue", "What it went for when disposed").Build(),
            SaveRentalAsset),

        new("delete_rental_asset", "Delete a rental asset",
            "Deletes a depreciating asset or capital works item from a property.",
            true, new ToolSchema().Portfolio().Int("assetId", "From get_rental_figures", required: true).Build(),
            async c => Done(await c.Service<RentalService>().DeleteAssetAsync(c.PortfolioId, c.RequiredInt("assetId")), "Deleted the asset.")),

        // Business registers
        new("list_fixed_assets", "List fixed assets",
            "The fixed asset register (Business > Fixed assets): cost, method, depreciation posted so far, book value, the ledger accounts each "
            + "posts to, and disposals. Rental property assets are separate: see get_rental_figures.",
            false, new ToolSchema().Portfolio().Build(),
            async c => (await c.Service<FixedAssetService>().GetAsync(c.PortfolioId)).Select(a => new
            {
                AssetId = a.Id, a.Number, a.Name, a.Description, a.Purchased, a.Start, a.Cost, a.Method, a.LifeYears, a.Accumulated, a.BookValue,
                a.AssetAccountId, a.AccumAccountId, a.ExpenseAccountId, a.Disposed, a.Proceeds, a.GainOnSale, DepreciatedTo = a.LastRun,
            }).ToList()),

        new("post_depreciation", "Post depreciation on fixed assets",
            "Posts depreciation on every fixed asset up to a date (usually a month or year end), as on Business > Post depreciation. Each run "
            + "is one journal; a run to a date already covered posts nothing more.",
            true, new ToolSchema().Portfolio().Date("to", "Depreciate up to this date", required: true).Build(),
            async c => Done(await c.Service<FixedAssetService>().PostRunAsync(c.PortfolioId,
                c.Date("to") ?? throw new AgentToolException(400, "to is required."), RegionSettings.Current.YearStart), "Depreciation posted.")),

        new("list_inventory_items", "List stock items",
            "Inventory items (Business > Inventory) with quantity on hand, total and average cost, prices and the accounts each uses.",
            false, new ToolSchema().Portfolio().Build(),
            async c => await c.Service<InventoryService>().GetItemsAsync(c.PortfolioId)),

        new("void_invoice", "Void an invoice",
            "Voids an approved invoice and removes its journal, or deletes a draft. An invoice with payments applied must have them removed first.",
            true, new ToolSchema().Portfolio().Int("invoiceId", "From list_invoices", required: true).Build(),
            async c => Done(await c.Service<InvoiceService>().VoidInvoiceAsync(c.PortfolioId, c.RequiredInt("invoiceId")), "Invoice voided (or draft deleted).")),

        new("void_bill", "Void a supplier bill",
            "Voids an approved supplier bill and removes its journal, or deletes a draft. A bill with payments applied must have them removed first.",
            true, new ToolSchema().Portfolio().Int("billId", "From list_bills", required: true).Build(),
            async c => Done(await c.Service<BillService>().VoidBillAsync(c.PortfolioId, c.RequiredInt("billId")), "Bill voided (or draft deleted).")),

        // Rental expenses in the ledger
        new("get_property_profit_and_loss", "Profit and loss by property",
            "The ledger's income and expenses with one column per rental property, for any dates. A line belongs to a property when it's in a "
            + "rental entry with the property's code, in interest coded from a loan linked to the property, or tagged with a tracking option named "
            + "like the property (address or code). Amounts are positive for both income and expenses.",
            false, new ToolSchema().Portfolio().Date("from", "First date", required: true).Date("to", "Last date", required: true).Build(),
            async c =>
            {
                var from = c.Date("from") ?? throw new AgentToolException(400, "from is required.");
                var to = c.Date("to") ?? throw new AgentToolException(400, "to is required.");
                var pl = await c.Service<RentalLedgerService>().ProfitByPropertyAsync(c.PortfolioId, from, to);
                return new
                {
                    From = from, To = to,
                    Properties = pl.Properties.Select(p => new
                    {
                        PropertyId = p.Id, p.Address, Income = pl.Total("Revenue", p.Id), Expenses = pl.Total("Expense", p.Id), NetProfit = pl.Profit(p.Id),
                        Accounts = pl.Amounts.Where(a => a.PropertyId == p.Id).GroupBy(a => (a.AccountId, a.AccountNumber, a.AccountName, a.AccountType))
                            .Select(g => new { g.Key.AccountId, g.Key.AccountNumber, g.Key.AccountName, Type = g.Key.AccountType, Amount = g.Sum(a => a.Amount) }),
                    }),
                    TotalIncome = pl.Total("Revenue", null), TotalExpenses = pl.Total("Expense", null), NetProfit = pl.Profit(null),
                };
            }),

        new("check_rental_ledger", "Check the rental profit and loss against the schedule",
            "For a financial year, each property and category: the ledger's figure, the rental schedule's (whole property, before ownership share "
            + "and private use), the named reasons they differ (amounts typed on the property's yearly figures, the maintenance log, rent ledger "
            + "and bills paid by the tenant, which aren't journals) and anything unexplained.",
            false, new ToolSchema().Portfolio().Int("financialYear", "Year ending, e.g. 2027 for 2026-27 (default: the current year)").Build(),
            async c => (await c.Service<RentalLedgerService>().CheckAsync(c.PortfolioId, c.Int("financialYear") ?? FinancialYear.EndYearFor(DateOnly.FromDateTime(DateTime.Today))))
                .Select(l => new { l.PropertyId, l.Address, l.Category, l.Name, l.Ledger, l.Schedule, Reasons = l.Reconciling.Select(r => new { r.Reason, r.Amount }), l.Unexplained })),

        new("list_rental_category_accounts", "Rental expense accounts",
            "Which ledger account each rental expense category posts to: the portfolio's own choice, else the usual number when the chart has it "
            + "(6401-6419, a common Australian layout), else 5400 Rental Property Expenses.",
            false, new ToolSchema().Portfolio().Build(),
            async c => await c.Service<RentalLedgerService>().GetAccountsAsync(c.PortfolioId)),

        new("save_rental_category_account", "Choose a rental expense account",
            "Sets the expense account a rental category posts to (accountId 0 goes back to the usual one). New rental entries post there; "
            + "move_rental_expenses moves past ones.",
            true, new ToolSchema().Portfolio()
                .String("category", "The category key, from list_rental_category_accounts", required: true)
                .Int("accountId", "An expense account from list_ledger_accounts, or 0 for the usual account", required: true).Build(),
            async c => Done(await c.Service<RentalLedgerService>().SaveAccountAsync(c.PortfolioId, c.String("category") ?? "",
                c.RequiredInt("accountId") is var a && a == 0 ? null : a), "Saved.")),

        new("move_rental_expenses", "Move past rental expenses to their accounts",
            "Moves the expense lines of past rental entries from 5400 to each category's account (or back to 5400 with back true). Amounts, dates "
            + "and journals don't change, so totals and net profit stay the same. Lines in a locked period stay. preview (default true) only "
            + "counts; ask the person before running it with preview false, and suggest a backup first.",
            true, new ToolSchema().Portfolio()
                .Bool("back", "Move them back to 5400 (default false)")
                .Bool("preview", "Only count what would move (default true)").Build(),
            async c => await c.Service<RentalLedgerService>().MoveAsync(c.PortfolioId, c.Bool("back", false), c.Bool("preview", true))),
    ];

    private static object Done(Core.Data.ProcResult r, string message) =>
        !r.Ok ? throw new AgentToolException(400, r.Error!) : r.Id is { } id ? new { Message = message, Id = id } : new { Message = message };

    /// <summary>An id given as 0 clears the link; left out keeps what was there.</summary>
    private static int? IdOrClear(AgentCall c, string name, int? stored) =>
        c.Int(name) is { } v ? (v == 0 ? null : v) : stored;

    private static async Task<object?> SaveLoan(AgentCall c)
    {
        var service = c.Service<LoanService>();
        var id = c.Int("loanId") ?? 0;
        Loan? stored = null;
        if (id != 0)
            stored = (await service.GetAsync(c.PortfolioId)).Loans.FirstOrDefault(l => l.Id == id)
                ?? throw new AgentToolException(404, "There is no loan with that id in this portfolio. list_loans gives the ids.");
        var loan = new Loan(id, c.String("name")?.Trim() ?? stored?.Name ?? "", c.String("lender") ?? stored?.Lender,
            c.String("kind") ?? stored?.Kind ?? LoanKinds.Investment, c.Decimal("ratePercent") ?? stored?.RatePercent ?? 0,
            c.Decimal("deductiblePercent") ?? stored?.DeductiblePercent ?? 100, c.Decimal("limit") ?? stored?.Limit,
            c.Date("opened") ?? stored?.Opened ?? DateOnly.FromDateTime(DateTime.Today), c.String("comment") ?? stored?.Comment,
            IdOrClear(c, "ledgerAccountId", stored?.AccountId), IdOrClear(c, "interestAccountId", stored?.InterestAccountId));
        if (LoanCalc.Validate(loan) is { Count: > 0 } errors)
            throw new AgentToolException(400, string.Join(" ", errors));
        var withAccounts = stored is null
            ? loan.AccountId is not null || loan.InterestAccountId is not null
            : stored.AccountId != loan.AccountId || stored.InterestAccountId != loan.InterestAccountId;
        var saved = await service.SaveAsync(c.PortfolioId, loan, withAccounts);
        if (!saved.Ok)
            throw new AgentToolException(400, saved.Error!);
        var status = c.String("status");
        var closed = status switch
        {
            "Closed" => c.Date("closedDate") ?? stored?.Closed ?? DateOnly.FromDateTime(DateTime.Today),
            "Open" => null,
            _ => c.Date("closedDate") ?? stored?.Closed,
        };
        var refinancedTo = IdOrClear(c, "refinancedToLoanId", stored?.RefinancedToId);
        if (closed != stored?.Closed || refinancedTo != stored?.RefinancedToId)
        {
            var set = await service.SetStatusAsync(c.PortfolioId, id != 0 ? id : saved.Id ?? 0, closed, refinancedTo);
            if (!set.Ok)
                throw new AgentToolException(400, set.Error!);
        }
        return new
        {
            Message = (stored is null ? "Added the loan." : "Updated the loan.")
                + (loan.AccountId is not null ? " Its balance comes from its ledger account." : " Record its balance with add_loan_entry, or give it a ledgerAccountId."),
            LoanId = id != 0 ? id : saved.Id,
        };
    }

    private static async Task<object?> ListLoanEntries(AgentCall c)
    {
        var loanId = c.RequiredInt("loanId");
        var (loans, entries) = await c.Service<LoanService>().GetAsync(c.PortfolioId);
        if (loans.All(l => l.Id != loanId))
            throw new AgentToolException(404, "There is no loan with that id in this portfolio. list_loans gives the ids.");
        return entries.Where(e => e.LoanId == loanId).OrderByDescending(e => e.Date).Select(e => new
        {
            EntryId = e.FromLedger ? (int?)null : e.Id,
            JournalId = e.FromLedger ? -e.Id : (int?)null,
            e.Date,
            e.Kind,
            KindText = LoanEntryKinds.Text(e.Kind),
            e.Amount,
            e.Comment,
            e.FromLedger,
        }).ToList();
    }

    private static async Task<object?> AddLoanEntry(AgentCall c)
    {
        var kind = c.String("kind") ?? "";
        var amount = c.Decimal("amount") ?? 0;
        if (!LoanEntryKinds.All.Contains(kind))
            throw new AgentToolException(400, $"kind must be one of {string.Join(", ", LoanEntryKinds.All)}.");
        if (amount <= 0)
            throw new AgentToolException(400, "amount must be more than nil.");
        var entry = new LoanEntry(0, c.RequiredInt("loanId"), c.Date("date") ?? throw new AgentToolException(400, "date is required."), kind,
            Math.Round(amount, 2), c.String("comment"));
        var saved = await c.Service<LoanService>().AddEntryAsync(c.PortfolioId, entry);
        return Done(saved, $"{LoanEntryKinds.Text(kind)} of {entry.Amount:N2} recorded.");
    }

    private static async Task<object?> ListTermDeposits(AgentCall c)
    {
        var year = c.Int("financialYear") ?? FinancialYear.EndYearFor(DateOnly.FromDateTime(DateTime.Today));
        var (from, to) = (FinancialYear.StartDate(year), FinancialYear.EndDate(year));
        return new
        {
            FinancialYear = FinancialYear.Label(year),
            Holdings = (await c.Service<FixedIncomeService>().GetAsync(c.PortfolioId)).Select(h =>
            {
                var y = FixedIncomeCalc.Year(h, from, to);
                return new
                {
                    h.Id, h.Kind, h.Name, h.StockCode, LedgerAccountId = h.AccountId, h.FaceValue, h.RatePercent, h.Start, h.Maturity, h.Frequency, h.Comment,
                    HeldAtYearEnd = h.HeldOn(to), y.Earned, y.AccruedAtEnd, y.NextPayment,
                };
            }).ToList(),
        };
    }

    private static async Task<object?> SaveTermDeposit(AgentCall c)
    {
        var service = c.Service<FixedIncomeService>();
        var id = c.Int("id") ?? 0;
        FixedIncomeHolding? stored = null;
        if (id != 0)
            stored = (await service.GetAsync(c.PortfolioId)).FirstOrDefault(h => h.Id == id)
                ?? throw new AgentToolException(404, "There is no term deposit or bond with that id. list_term_deposits gives the ids.");
        var kind = c.String("kind") ?? stored?.Kind ?? FixedIncomeKinds.TermDeposit;
        var frequency = c.String("frequency") ?? stored?.Frequency ?? InterestFrequency.AtMaturity;
        var name = c.String("name")?.Trim() ?? stored?.Name;
        var face = c.Decimal("faceValue") ?? stored?.FaceValue;
        var start = c.Date("start") ?? stored?.Start;
        if (!FixedIncomeKinds.All.Contains(kind) || !InterestFrequency.All.Contains(frequency))
            throw new AgentToolException(400, "Check kind and frequency against the choices.");
        if (string.IsNullOrWhiteSpace(name) || face is not > 0 || start is null)
            throw new AgentToolException(400, "name, a faceValue more than nil and start are needed.");
        var maturity = c.Date("maturity") ?? stored?.Maturity;
        if (maturity is { } m && m <= start)
            throw new AgentToolException(400, "maturity must be after start.");
        var h = new FixedIncomeHolding(id, kind, name, stored?.ExchangeCode, c.String("stockCode")?.Trim().ToUpperInvariant() ?? stored?.StockCode,
            face.Value, c.Decimal("ratePercent") ?? stored?.RatePercent ?? 0, start.Value, maturity, frequency, c.String("comment") ?? stored?.Comment);
        var saved = await service.SaveAsync(c.PortfolioId, h);
        if (!saved.Ok)
            throw new AgentToolException(400, saved.Error!);
        var savedId = id != 0 ? id : saved.Id ?? 0;
        var account = IdOrClear(c, "ledgerAccountId", stored?.AccountId);
        if (savedId > 0 && account != stored?.AccountId)
        {
            if (!FixedIncomeService.HasAccountColumn)
                throw new AgentToolException(409, "Saved, but the ledger account can't be set until the site's 2026-12-26 database update has been run.");
            var linked = await service.SetAccountAsync(c.PortfolioId, savedId, account);
            if (!linked.Ok)
                throw new AgentToolException(400, $"Saved, but the ledger account wasn't set: {linked.Error}");
        }
        return new { Message = stored is null ? $"Added {name}." : $"Updated {name}.", Id = savedId, LedgerAccountId = account };
    }

    private static async Task<RentalProperty> PropertyAsync(AgentCall c, int propertyId) =>
        await c.Service<RentalService>().GetPropertyAsync(c.PortfolioId, propertyId)
            ?? throw new AgentToolException(404, "There is no rental property with that id in this portfolio. list_rental_properties gives the ids.");

    private static async Task<object?> GetPropertyRecords(AgentCall c)
    {
        var property = await PropertyAsync(c, c.RequiredInt("propertyId"));
        var book = (await c.Service<PropertyService>().GetAsync(c.PortfolioId)).For(property.Id);
        var today = DateOnly.FromDateTime(DateTime.Today);
        return new
        {
            property.Address,
            Tenancies = book.Tenancies.Select(t =>
            {
                var position = RentLedger.Position(t, book.Payments.Where(p => p.TenancyId == t.Id), today);
                return new
                {
                    TenancyId = t.Id, t.Tenants, t.Email, t.Phone, t.Start, t.LeaseEnd, t.Rent, t.Frequency, t.Bond, t.BondLodgement, t.RentReview,
                    t.Vacated, t.Note, Current = t.Current(today), position.Arrears, position.Credit, position.PaidTo,
                    Payments = book.Payments.Where(p => p.TenancyId == t.Id).OrderByDescending(p => p.Paid)
                        .Select(p => new { PaymentId = p.Id, Date = p.Paid, p.Amount, p.Note }),
                };
            }),
            TenantBills = book.Bills.Select(b => new { BillId = b.Id, b.TenancyId, b.Category, b.Description, b.Billed, b.Amount, b.Paid }),
            Jobs = book.Jobs.OrderByDescending(j => j.Done).Select(j => new { JobId = j.Id, Date = j.Done, j.Description, j.Tradesperson, j.Cost, j.Treatment, j.InvoiceRef }),
            Inspections = book.Inspections.Select(i => new { i.Id, i.Kind, i.Done, i.Notes }),
            Compliance = book.Compliance.Select(x => new { x.Id, x.Kind, x.LastDone, x.Months, x.Due, x.Note }),
        };
    }

    private static async Task<object?> SaveTenancy(AgentCall c)
    {
        var property = await PropertyAsync(c, c.RequiredInt("propertyId"));
        var service = c.Service<PropertyService>();
        var id = c.Int("tenancyId") ?? 0;
        Tenancy? stored = null;
        if (id != 0)
            stored = (await service.GetAsync(c.PortfolioId)).For(property.Id).Tenancies.FirstOrDefault(t => t.Id == id)
                ?? throw new AgentToolException(404, "That property has no tenancy with that id. get_property_records gives the ids.");
        var start = c.Date("start") ?? stored?.Start ?? throw new AgentToolException(400, "start is required for a new tenancy.");
        var frequency = c.String("frequency") ?? stored?.Frequency ?? RentFrequencies.Week;
        if (!RentFrequencies.All.Contains(frequency))
            throw new AgentToolException(400, $"frequency must be one of {string.Join(", ", RentFrequencies.All)}.");
        var t = new Tenancy(id, property.Id, c.String("tenants")?.Trim() ?? stored?.Tenants ?? "", c.String("email") ?? stored?.Email,
            c.String("phone") ?? stored?.Phone, start, c.Date("leaseEnd") ?? stored?.LeaseEnd, c.Decimal("rent") ?? stored?.Rent ?? 0, frequency,
            c.Decimal("bond") ?? stored?.Bond, c.String("bondLodgement") ?? stored?.BondLodgement, c.Date("rentReview") ?? stored?.RentReview,
            c.Date("vacated") ?? stored?.Vacated, c.String("note") ?? stored?.Note);
        return Done(await service.SaveTenancyAsync(c.PortfolioId, t), stored is null ? "Added the tenancy." : "Updated the tenancy.");
    }

    private static async Task<object?> AddRentPayment(AgentCall c)
    {
        var amount = c.Decimal("amount") ?? 0;
        if (amount <= 0)
            throw new AgentToolException(400, "amount must be more than nil.");
        var payment = new RentPayment(0, c.RequiredInt("tenancyId"), c.Date("date") ?? throw new AgentToolException(400, "date is required."),
            Math.Round(amount, 2), c.String("note"));
        return Done(await c.Service<PropertyService>().AddPaymentAsync(c.PortfolioId, payment), $"Rent of {payment.Amount:N2} recorded.");
    }

    private static async Task<object?> SaveJob(AgentCall c)
    {
        var property = await PropertyAsync(c, c.RequiredInt("propertyId"));
        var service = c.Service<PropertyService>();
        var id = c.Int("jobId") ?? 0;
        RentalJob? stored = null;
        if (id != 0)
            stored = (await service.GetAsync(c.PortfolioId)).For(property.Id).Jobs.FirstOrDefault(j => j.Id == id)
                ?? throw new AgentToolException(404, "That property has no job with that id. get_property_records gives the ids.");
        var treatment = c.String("treatment") ?? stored?.Treatment ?? JobTreatments.Repair;
        if (!JobTreatments.All.Contains(treatment))
            throw new AgentToolException(400, $"treatment must be one of {string.Join(", ", JobTreatments.All)}.");
        var job = new RentalJob(id, property.Id, c.Date("date") ?? stored?.Done ?? throw new AgentToolException(400, "date is required for a new job."),
            c.String("description")?.Trim() ?? stored?.Description ?? "", c.String("tradesperson") ?? stored?.Tradesperson,
            c.Decimal("cost") ?? stored?.Cost ?? 0, treatment, c.String("invoiceRef") ?? stored?.InvoiceRef);
        return Done(await service.SaveJobAsync(c.PortfolioId, job), stored is null ? "Added the job." : "Updated the job.");
    }

    private static async Task<object?> GetRentalFigures(AgentCall c)
    {
        var property = await PropertyAsync(c, c.RequiredInt("propertyId"));
        var year = c.Int("financialYear") ?? FinancialYear.EndYearFor(DateOnly.FromDateTime(DateTime.Today));
        var schedule = await c.Service<RentalService>().GetYearAsync(c.PortfolioId, year, allProperties: true);
        var py = schedule.Properties.FirstOrDefault(p => p.Property.Id == property.Id);
        return new
        {
            property.Address,
            FinancialYear = FinancialYear.Label(year),
            Typed = py?.Amounts ?? new Dictionary<string, decimal>(),
            FromLinkedRecords = py?.Linked ?? new Dictionary<string, decimal>(),
            LinkedLoanInterestAdded = py?.LoanInterest,
            LinkedLoanInterestAll = py?.LoanInterestAll,
            Assets = py?.Assets.Select(a => new
            {
                AssetId = a.Asset.Id, a.Asset.Kind, a.Asset.Description, a.Asset.Start, a.Asset.Cost, a.Asset.LifeYears, a.Asset.Method, a.Asset.Rate,
                a.Asset.Disposed, a.Asset.TerminationValue, a.Opening, ThisYearDeduction = a.Deduction,
            }),
            Categories = RentalCategories.All.Select(k => new { k.Key, k.Name, k.Hint })
                .Concat(RentalCategories.Counts.Select(k => new { Key = k, Name = CountName(k), Hint = (string?)"A count, not money" })),
        };
    }

    private static string CountName(string key) => key switch
    {
        RentalCategories.Weeks => "Weeks rented",
        RentalCategories.DaysAvailable => "Days rented or available (holiday home)",
        RentalCategories.DaysPrivate => "Days used privately",
        _ => "Days owned in the year",
    };

    private static async Task<object?> SaveRentalFigures(AgentCall c)
    {
        var property = await PropertyAsync(c, c.RequiredInt("propertyId"));
        var year = c.RequiredInt("financialYear");
        if ((await c.Service<LockedPeriodService>().GetAsync(c.PortfolioId)).IsYearLocked(year))
            throw new AgentToolException(400, $"{FinancialYear.Label(year)} is locked.");
        Dictionary<string, decimal> given;
        try
        {
            given = c.Arg("amounts") is { ValueKind: System.Text.Json.JsonValueKind.Object } el
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, decimal>>(el.GetRawText())!
                : throw new AgentToolException(400, "amounts must be an object of category keys and numbers.");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new AgentToolException(400, "amounts must be an object of category keys and numbers.");
        }
        var known = RentalCategories.All.Select(k => k.Key).Concat(RentalCategories.Counts).ToHashSet();
        if (given.Keys.FirstOrDefault(k => !known.Contains(k)) is { } unknown)
            throw new AgentToolException(400, $"{unknown} isn't a rental category key. get_rental_figures lists them.");
        var schedule = await c.Service<RentalService>().GetYearAsync(c.PortfolioId, year, allProperties: true);
        var amounts = new Dictionary<string, decimal>(schedule.Properties.FirstOrDefault(p => p.Property.Id == property.Id)?.Amounts
            ?? new Dictionary<string, decimal>());
        foreach (var (key, value) in given)
            if (value == 0) amounts.Remove(key); else amounts[key] = value;
        if (RentalModel.DaysError(amounts) is { } error)
            throw new AgentToolException(400, error);
        return Done(await c.Service<RentalService>().SaveAmountsAsync(c.PortfolioId, property.Id, year, amounts),
            $"Saved the {FinancialYear.Label(year)} figures for {property.Address}.");
    }

    private static async Task<object?> SaveRentalAsset(AgentCall c)
    {
        var property = await PropertyAsync(c, c.RequiredInt("propertyId"));
        var rentals = c.Service<RentalService>();
        var id = c.Int("assetId") ?? 0;
        RentalAsset? stored = null;
        if (id != 0)
            stored = (await rentals.GetAssetsAsync(c.PortfolioId)).FirstOrDefault(a => a.Id == id && a.PropertyId == property.Id)
                ?? throw new AgentToolException(404, "That property has no asset with that id. get_rental_figures gives the ids.");
        var kind = c.String("kind") ?? stored?.Kind ?? throw new AgentToolException(400, "kind is required for a new asset.");
        var description = c.String("description")?.Trim() ?? stored?.Description;
        var start = c.Date("start") ?? stored?.Start;
        if (string.IsNullOrWhiteSpace(description) || start is null)
            throw new AgentToolException(400, "description and start are needed.");
        var plant = kind == RentalAssetKinds.Plant;
        var method = plant ? c.String("method") ?? stored?.Method ?? RentalAssetKinds.DiminishingValue : null;
        var pooled = method == RentalAssetKinds.LowValuePool;
        var life = plant && !pooled ? c.Decimal("lifeYears") ?? stored?.LifeYears : null;
        if (plant && !pooled && life is not > 0)
            throw new AgentToolException(400, "A depreciating asset needs lifeYears, or method LV for the low-value pool.");
        decimal? rate = plant ? null : c.Decimal("rate") ?? stored?.Rate ?? 2.5m;
        var disposed = c.Date("disposed") ?? stored?.Disposed;
        var a = new RentalAsset(id, property.Id, plant ? RentalAssetKinds.Plant : RentalAssetKinds.Building, description, start.Value,
            c.Decimal("cost") ?? stored?.Cost ?? 0, life, method, rate, disposed, disposed is null ? null : c.Decimal("terminationValue") ?? stored?.TerminationValue);
        return Done(await rentals.SaveAssetAsync(c.PortfolioId, a), plant ? "Saved the depreciating asset." : "Saved the capital works.");
    }
}
