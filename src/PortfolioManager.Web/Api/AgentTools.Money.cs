using System.Text.Json;
using PortfolioManager.Core.Accounting;
using PortfolioManager.Core.Money;
using PortfolioManager.Core.Regions;
using PortfolioManager.Core.Tax;

namespace PortfolioManager.Web.Api;

/// <summary>
/// The Money menu's tools: personal spending and its budget, personal bills (with sinking funds, pay and one-offs),
/// the cash calendar, savings goals and net worth snapshots. Named personal_bill so they aren't mixed up with
/// supplier bills (list_bills, save_bill).
/// </summary>
public sealed partial class AgentTools
{
    public const int MaxBillsPerCall = 100;
    public const int MaxCalendarDays = 366;

    private static readonly string[] BillFrequencies = Enum.GetNames<BillFrequency>();

    private static List<AgentTool> BuildMoney() =>
    [
        // Spending
        new("get_spending_report", "Personal spending against budget",
            "Money > Spending: what was spent in each personal spending category (equity sub-accounts under 3900 Personal spending, "
            + "so they never reach the profit and loss or tax return) for a week (Monday to Sunday) or calendar month, the period before, "
            + "and the budget. isSetUp is false until set_up_personal_spending has run. Spending is coded to a category like any account "
            + "(allocate_bank_transaction with its accountId).",
            false, new ToolSchema().Portfolio()
                .String("view", "Week or Month (default Month)", choices: ["Week", "Month"])
                .Date("date", "Any day in the period (default today)").Build(),
            SpendingReport),

        new("set_up_personal_spending", "Set up personal spending",
            "Adds account 3900 Personal spending (equity) if it's missing, and the starter categories under it (Groceries, Fuel and "
            + "transport and so on) whose names aren't already in the chart. Safe to run twice.",
            true, new ToolSchema().Portfolio().Build(),
            SetUpSpending),

        new("add_spending_category", "Add a personal spending category",
            "Adds a category (an equity sub-account) under 3900 Personal spending, numbered after the last one.",
            true, new ToolSchema().Portfolio()
                .String("name", "The category's name, e.g. Pet costs", required: true).Build(),
            AddSpendingCategory),

        new("save_spending_budget", "Save the personal spending budget",
            "Sets the monthly budget for categories in a financial year's \"Personal spending\" budget (a week's budget is monthly x 12 / 52). "
            + "Only the categories given change; 0 removes a category's budget.",
            true, new ToolSchema().Portfolio()
                .Int("year", "The financial year, by the year it ends (default the current one)")
                .Array("budgets", "One entry per category to change", new ToolSchema()
                    .Int("accountId", "The category, from get_spending_report", required: true)
                    .Number("monthly", "The budget for a month (0 for none)", required: true), required: true).Build(),
            SaveSpendingBudget),

        // Personal bills
        new("list_personal_bills", "List personal bills, sinking funds and income",
            "Money > Bills and the cash calendar's items: each regular bill, sinking fund, income (pay, rent received) and one-off item, "
            + "with how often it comes, the next due date, the amount that should be set aside by now and when it was last paid "
            + "(found in the ledger on its account). Not supplier bills: those are list_bills.",
            false, new ToolSchema().Portfolio()
                .Bool("includeInactive", "Include items switched off (default true)").Build(),
            ListPersonalBills),

        new("save_personal_bill", "Add or change personal bills",
            $"Adds or changes up to {MaxBillsPerCall} personal bills, sinking funds, income items or one-offs in one call. Leave out billId "
            + "to add one; with billId only the fields given change. Each item is saved on its own, so one refused item doesn't stop the "
            + "rest: check each result. A sinking fund is money put aside for a bill (shown on Bills, left out of the cash calendar); "
            + "income is money coming in such as net pay; a transfer (cashAccountId and toAccountId) moves money between two accounts, "
            + "such as a weekly move to the bills account. dueDate is any due date: the next ones are stepped from it. "
            + "startDate and endDate (optional) limit a regular item to a stretch of time.",
            true, new ToolSchema().Portfolio()
                .Array("bills", $"The items (1 to {MaxBillsPerCall})", new ToolSchema()
                    .Int("billId", "The item to change, from list_personal_bills (leave out to add one)")
                    .String("name", "e.g. Car insurance (required for a new one)")
                    .Number("amount", "The amount each time, more than zero (required for a new one)")
                    .String("frequency", "How often (required for a new one; Once for a one-off; EveryNMonths with everyMonths, e.g. 24 for every 2 years)", choices: BillFrequencies)
                    .Int("everyMonths", $"Months between due dates, for EveryNMonths (1 to {PersonalBillRules.MaxEveryMonths})")
                    .Date("dueDate", "A due date (required for a new one)")
                    .Date("startDate", "Optional: no due dates before this (regular items only)")
                    .Date("endDate", "Optional: no due dates after this, e.g. when a transfer stops (regular items only)")
                    .Bool("clearDates", "true removes the start and end dates")
                    .Int("accountId", "Ledger account it's paid to, so the last payment is found (0 for none)")
                    .Bool("sinkingFund", "Money put aside for it rather than a bill paid on the date (default false)")
                    .Bool("income", "Money coming in, such as pay (default false)")
                    .Int("cashAccountId", "The bank account it's paid from or into, for the cash calendar by account (0 for none)")
                    .Int("toAccountId", "For a transfer between accounts: the account it goes to (cashAccountId is the one it comes from; 0 makes it not a transfer)")
                    .Bool("active", "Switched on (default true)"), required: true).Build(),
            SavePersonalBills),

        new("delete_personal_bill", "Delete a personal bill",
            "Deletes a personal bill, sinking fund, income item or one-off. To keep it but leave it out, save it with active false.",
            true, new ToolSchema().Portfolio()
                .Int("billId", "The item, from list_personal_bills", required: true).Build(),
            DeletePersonalBill),

        // Cash calendar
        new("get_cash_calendar", "Cash calendar",
            "Money > Cash calendar: today's balance of the chosen cash accounts (save_cash_calendar_accounts), then each day with pay, "
            + "bills or one-offs and the balance left, the lowest point and the first day it goes below zero. Sinking funds and switched-off "
            + "items are left out. Together, transfers between the chosen accounts cancel out; accounts gives each account's own "
            + "opening, lowest point and first short day, since together they can look fine while one runs short.",
            false, new ToolSchema().Portfolio()
                .Int("days", $"How many days ahead, from today (default {CashCalendarRules.DefaultDays}, at most {MaxCalendarDays})")
                .Int("accountId", "Show one account on its own, with transfers in and out (-1 for items not linked to an account). "
                    + "Left out: all accounts together, plus a summary of each account").Build(),
            CashCalendarReport),

        new("save_cash_calendar_accounts", "Choose the cash calendar's accounts",
            "Sets which balance sheet accounts make up \"cash today\" on the cash calendar (replaces the list). A card owed on counts "
            + "as negative. list_ledger_accounts gives the ids.",
            true, new ToolSchema().Portfolio()
                .Array("accountIds", "The accounts (an empty list clears it)", new ToolSchema(), required: true).Build(),
            SaveCashCalendarAccounts),

        // Savings goals
        new("list_savings_goals", "List savings goals",
            "Money > Goals: each goal with its target, what is saved (the linked account's balance today, or the amount typed in), "
            + "percent, weeks to go at the weekly amount, what's needed each week to reach it by its date, and whether it's on track.",
            false, new ToolSchema().Portfolio().Build(),
            ListSavingsGoals),

        new("save_savings_goal", "Add or change a savings goal",
            "Adds a goal (leave out goalId) or changes one; an edit takes only what changes. Give accountId to follow an account's "
            + "balance, or saved for an amount typed in.",
            true, new ToolSchema().Portfolio()
                .Int("goalId", "The goal to change, from list_savings_goals (leave out to add one)")
                .String("name", "e.g. Holiday (required for a new goal)")
                .Number("target", "The amount to reach")
                .Number("saved", "Saved so far, when no account is linked")
                .Int("accountId", "Account whose balance is the amount saved (0 for none)")
                .Number("weekly", "Amount put in each week")
                .Date("targetDate", "When it's wanted by").Build(),
            SaveSavingsGoal),

        new("delete_savings_goal", "Delete a savings goal",
            "Deletes a savings goal.",
            true, new ToolSchema().Portfolio()
                .Int("goalId", "The goal, from list_savings_goals", required: true).Build(),
            DeleteSavingsGoal),

        // Net worth
        new("suggest_net_worth_snapshot", "Starting lines for a net worth snapshot",
            "The lines the Net worth page starts a new snapshot from: the last snapshot's lines, with the share portfolio's market "
            + "value, the cash calendar's accounts, rental property values (the owner's share) and loans and cards in the ledger "
            + "filled in fresh. Saves nothing: check the lines, then save_net_worth_snapshot.",
            false, new ToolSchema().Portfolio().Build(),
            SuggestNetWorthSnapshot),

        new("list_net_worth_snapshots", "List net worth snapshots",
            "Money > Net worth: each dated snapshot with what's owned, what's owed and net worth, oldest first.",
            false, new ToolSchema().Portfolio().Build(),
            ListNetWorthSnapshots),

        new("get_net_worth_snapshot", "Net worth snapshot lines",
            "One snapshot's lines: each thing owned (Asset) or owed (Liability) and its amount.",
            false, new ToolSchema().Portfolio()
                .Int("snapshotId", "The snapshot, from list_net_worth_snapshots", required: true).Build(),
            GetNetWorthSnapshot),

        new("save_net_worth_snapshot", "Save a net worth snapshot",
            "Saves a snapshot for a date, past dates included (to load old ones). A snapshot already on that date is replaced, lines and all. "
            + "Amounts are positive: put debts under Liability. Lines with a zero amount are left out.",
            true, new ToolSchema().Portfolio()
                .Date("date", "The snapshot's date", required: true)
                .String("note", "Note to keep with it (up to 200 characters)")
                .Array("lines", "What's owned and owed", new ToolSchema()
                    .String("name", "e.g. Home, Super, Home loan", required: true)
                    .String("kind", "Asset (owned) or Liability (owed)", required: true, choices: [NetWorthRules.Asset, NetWorthRules.Liability])
                    .Number("amount", "The amount, positive", required: true), required: true).Build(),
            SaveNetWorthSnapshot),

        new("delete_net_worth_snapshot", "Delete a net worth snapshot",
            "Deletes a net worth snapshot and its lines.",
            true, new ToolSchema().Portfolio()
                .Int("snapshotId", "The snapshot, from list_net_worth_snapshots", required: true).Build(),
            DeleteNetWorthSnapshot),
    ];

    private static DateOnly MoneyToday => DateOnly.FromDateTime(DateTime.Today);

    private static void Check(Core.Data.ProcResult result)
    {
        if (!result.Ok)
            throw new AgentToolException(400, result.Error!);
    }

    /// <summary>An array argument read into a list of argument classes (names match, any case).</summary>
    private static List<T> ReadList<T>(AgentCall c, string name, bool required = true)
    {
        if (c.Arg(name) is not { } v)
            return required ? throw new AgentToolException(400, $"{name} is required.") : [];
        if (v.ValueKind != JsonValueKind.Array)
            throw new AgentToolException(400, $"{name} must be a list.");
        try
        {
            return v.Deserialize<List<T>>(AgentJson.Options) ?? [];
        }
        catch (JsonException ex)
        {
            throw new AgentToolException(400, $"An item in {name} isn't in the right format{(ex.Path is { Length: > 2 } p ? $" ({p[2..]})" : "")}. Dates are yyyy-mm-dd and amounts are plain numbers.");
        }
    }

    // ---- Spending

    private static async Task<object?> SpendingReport(AgentCall c)
    {
        var view = c.String("view") is { } v
            ? Enum.TryParse<SpendingView>(v, true, out var parsed) ? parsed : throw new AgentToolException(400, "view must be Week or Month.")
            : SpendingView.Month;
        var report = await c.Service<PersonalSpendingService>().GetAsync(c.PortfolioId,
            PersonalSpendingRules.Period(view, c.Date("date") ?? MoneyToday), RegionSettings.Current.YearStart);
        return new
        {
            report.IsSetUp,
            Period = report.Period.Label,
            report.Period.From,
            report.Period.To,
            report.BudgetYear,
            report.Spent,
            report.PreviousSpent,
            report.Budget,
            Categories = report.Lines.Select(l => new { l.AccountId, l.Number, l.Name, l.Spent, l.PreviousSpent, l.MonthlyBudget, l.Budget, l.Left, l.Over }),
        };
    }

    private static async Task<object?> SetUpSpending(AgentCall c)
    {
        Check(await c.Service<PersonalSpendingService>().SetUpAsync(c.PortfolioId));
        return new { Message = "Personal spending is set up. get_spending_report lists the categories." };
    }

    private static async Task<object?> AddSpendingCategory(AgentCall c)
    {
        var name = c.String("name") ?? throw new AgentToolException(400, "name is required.");
        Check(await c.Service<PersonalSpendingService>().AddCategoryAsync(c.PortfolioId, name));
        var added = (await c.Service<ChartOfAccountsService>().GetAccountsAsync(c.PortfolioId))
            .FirstOrDefault(a => a.Type == "Equity" && a.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
        return new { Message = $"Added the category {name}.", added?.AccountId, added?.Number };
    }

    private sealed class BudgetArg
    {
        public int AccountId { get; init; }
        public decimal? Monthly { get; init; }
    }

    private static async Task<object?> SaveSpendingBudget(AgentCall c)
    {
        var region = RegionSettings.Current;
        var year = c.Int("year") ?? FinancialYear.EndYearFor(MoneyToday, region.YearStart);
        var given = ReadList<BudgetArg>(c, "budgets");
        if (given.Count == 0)
            throw new AgentToolException(400, "Give at least one category's budget.");
        if (given.Any(b => b.Monthly is null or < 0))
            throw new AgentToolException(400, "Each budget needs a monthly amount of 0 or more.");

        // The service replaces every category's budget, so start from what's saved for the year
        var spending = c.Service<PersonalSpendingService>();
        var current = await spending.GetAsync(c.PortfolioId,
            PersonalSpendingRules.Period(SpendingView.Month, FinancialYear.StartDate(year, region.YearStart)), region.YearStart);
        if (!current.IsSetUp || current.Lines.Count == 0)
            throw new AgentToolException(400, "Set up personal spending first (set_up_personal_spending).");
        var known = current.Lines.Select(l => l.AccountId).ToHashSet();
        if (given.FirstOrDefault(b => !known.Contains(b.AccountId)) is { } stray)
            throw new AgentToolException(400, $"Account {stray.AccountId} isn't a personal spending category. get_spending_report lists them.");

        var monthly = MergeMonthlyBudget(current.Lines.ToDictionary(l => l.AccountId, l => l.MonthlyBudget), given.Select(b => (b.AccountId, b.Monthly!.Value)));
        Check(await spending.SaveBudgetAsync(c.PortfolioId, year, monthly));
        return new { Message = $"Saved the personal spending budget for {FinancialYear.Label(year, region.YearStart)}.", Year = year, Changed = given.Count };
    }

    /// <summary>The saved monthly budgets with the given ones laid over them (0 clears one).</summary>
    public static Dictionary<int, decimal?> MergeMonthlyBudget(IReadOnlyDictionary<int, decimal> saved, IEnumerable<(int AccountId, decimal Monthly)> given)
    {
        var result = saved.ToDictionary(s => s.Key, s => (decimal?)s.Value);
        foreach (var (id, amount) in given)
            result[id] = amount;
        return result;
    }

    // ---- Personal bills

    private static string BillKind(PersonalBill b) =>
        b.IsTransfer ? "Transfer" : b.IsIncome ? "Income" : b.Frequency == BillFrequency.Once ? "One-off" : b.IsSinkingFund ? "Sinking fund" : "Bill";

    private static async Task<object?> ListPersonalBills(AgentCall c)
    {
        var service = c.Service<PersonalBillService>();
        var status = (await service.GetStatusAsync(c.PortfolioId, MoneyToday)).ToDictionary(s => s.Bill.BillId);
        var includeInactive = c.Bool("includeInactive", true);
        return (await service.GetBillsAsync(c.PortfolioId)).Where(b => includeInactive || b.IsActive).Select(b =>
        {
            status.TryGetValue(b.BillId, out var s);
            return new
            {
                b.BillId,
                b.Name,
                Kind = BillKind(b),
                b.Amount,
                b.Frequency,
                b.EveryMonths,
                Every = b.FrequencyLabel,
                b.DueDate,
                b.StartDate,
                b.EndDate,
                Ended = b.HasEnded(MoneyToday),
                b.CashAccountId,
                b.ToAccountId,
                b.AccountId,
                b.IsActive,
                NextDue = s?.NextDue,
                DaysUntilDue = s?.DaysUntilDue,
                SetAsideNow = b.IsIncome ? null : s?.SetAsideNow,
                PerMonth = Math.Round(b.PerYear / 12m, 2, MidpointRounding.AwayFromZero),
                LastPaid = s?.LastPaid,
                PaidThisCycle = s?.PaidThisCycle,
            };
        }).ToList();
    }

    /// <summary>One item of save_personal_bill.</summary>
    public sealed class PersonalBillArg
    {
        public int? BillId { get; init; }
        public string? Name { get; init; }
        public decimal? Amount { get; init; }
        public string? Frequency { get; init; }
        public DateOnly? DueDate { get; init; }
        public int? AccountId { get; init; }
        public bool? SinkingFund { get; init; }
        public bool? Income { get; init; }
        public int? EveryMonths { get; init; }
        public int? CashAccountId { get; init; }
        public int? ToAccountId { get; init; }
        public DateOnly? StartDate { get; init; }
        public DateOnly? EndDate { get; init; }
        public bool? ClearDates { get; init; }
        public bool? Active { get; init; }
    }

    /// <summary>
    /// The bill to save: the stored one (for an edit) with the given fields laid over it, or the error to send back.
    /// Pure, so tested without a database.
    /// </summary>
    public static (PersonalBill? Bill, string? Error) ToPersonalBill(PersonalBillArg a, PersonalBill? stored)
    {
        BillFrequency? frequency = null;
        if (a.Frequency is { } f)
        {
            var text = f.Replace("-", "").Replace(" ", "");
            if (text.Equals("OnceOnly", StringComparison.OrdinalIgnoreCase))
                text = nameof(BillFrequency.Once);
            if (text.All(char.IsDigit) || !Enum.TryParse<BillFrequency>(text, true, out var parsed) || !Enum.IsDefined(parsed))
                return (null, $"frequency must be one of {string.Join(", ", BillFrequencies)}.");
            frequency = parsed;
        }

        var name = a.Name?.Trim() is { Length: > 0 } n ? n : stored?.Name;
        var amount = a.Amount ?? stored?.Amount;
        frequency ??= stored?.Frequency;
        var due = a.DueDate ?? stored?.DueDate;
        if (string.IsNullOrWhiteSpace(name))
            return (null, "name is required for a new item.");
        if (name.Length > 100)
            return (null, "name can be up to 100 characters.");
        if (amount is null or <= 0)
            return (null, "amount must be more than zero.");
        if (frequency is null)
            return (null, "frequency is required for a new item.");
        if (due is null)
            return (null, "dueDate is required for a new item.");

        var income = a.Income ?? stored?.IsIncome ?? false;
        var sinking = a.SinkingFund ?? stored?.IsSinkingFund ?? false;
        if (income && sinking)
            return (null, "An item can be income or a sinking fund, not both.");
        if (sinking && frequency == BillFrequency.Once)
            return (null, "A sinking fund needs a regular frequency, not Once.");
        var account = a.AccountId is { } id ? id > 0 ? id : null : stored?.AccountId;
        var cash = a.CashAccountId is { } ca ? ca > 0 ? ca : null : stored?.CashAccountId;
        var to = a.ToAccountId is { } ta ? ta > 0 ? ta : null : stored?.ToAccountId;
        var months = frequency == BillFrequency.EveryNMonths ? a.EveryMonths ?? stored?.EveryMonths : null;
        var clear = a.ClearDates == true;
        var start = a.StartDate ?? (clear ? null : stored?.StartDate);
        var end = a.EndDate ?? (clear ? null : stored?.EndDate);
        var bill = new PersonalBill(stored?.BillId ?? 0, name, amount.Value, frequency.Value, due.Value, account, sinking, a.Active ?? stored?.IsActive ?? true, income,
            months, cash, to, start, end);
        return PersonalBillRules.Check(bill) is { } problem ? (null, problem) : (bill, null);
    }

    private sealed record BillResult(int Index, int? BillId, bool Saved, string? Error);

    private static async Task<object?> SavePersonalBills(AgentCall c)
    {
        var items = ReadList<PersonalBillArg>(c, "bills");
        if (items.Count is 0 or > MaxBillsPerCall)
            throw new AgentToolException(400, $"Give 1 to {MaxBillsPerCall} bills.");

        var service = c.Service<PersonalBillService>();
        var stored = (await service.GetBillsAsync(c.PortfolioId)).ToDictionary(b => b.BillId);
        var results = new List<BillResult>();
        foreach (var (item, i) in items.Select((x, i) => (x, i)))
        {
            PersonalBill? existing = null;
            if (item.BillId is > 0 && !stored.TryGetValue(item.BillId.Value, out existing))
            {
                results.Add(new BillResult(i, item.BillId, false, "There is no personal bill with that id in this portfolio."));
                continue;
            }
            var (bill, error) = ToPersonalBill(item, existing);
            if (bill is null)
            {
                results.Add(new BillResult(i, item.BillId, false, error));
                continue;
            }
            var saved = await service.SaveAsync(c.PortfolioId, bill);
            results.Add(saved.Ok
                ? new BillResult(i, existing?.BillId ?? saved.Id, true, null)
                : new BillResult(i, item.BillId, false, saved.Error));
        }
        var ok = results.Count(r => r.Saved);
        return new { Message = $"Saved {ok} of {items.Count}.", Results = results };
    }

    private static async Task<object?> DeletePersonalBill(AgentCall c)
    {
        Check(await c.Service<PersonalBillService>().DeleteAsync(c.PortfolioId, c.RequiredInt("billId")));
        return new { Message = "Deleted." };
    }

    // ---- Cash calendar

    private static async Task<object?> CashCalendarReport(AgentCall c)
    {
        var days = c.Int("days") ?? CashCalendarRules.DefaultDays;
        if (days is < 1 or > MaxCalendarDays)
            throw new AgentToolException(400, $"days must be from 1 to {MaxCalendarDays}.");
        var calendar = c.Service<CashCalendarService>();
        var accountIds = await calendar.GetAccountIdsAsync(c.PortfolioId);
        var byAccount = await calendar.BuildByAccountAsync(c.PortfolioId, MoneyToday, days);
        var report = await calendar.BuildAsync(c.PortfolioId, MoneyToday, days);
        if (c.Int("accountId") is { } shown and not 0)
        {
            var key = shown == -1 ? 0 : shown;
            report = byAccount.FirstOrDefault(a => a.AccountId == key).Report
                ?? throw new AgentToolException(400, shown == -1 ? "No items are left without an account." : "That account isn't one of the cash calendar's accounts.");
        }
        return new
        {
            AccountId = c.Int("accountId") is { } a and not 0 ? a : (int?)null,
            report.From,
            report.To,
            AccountIds = accountIds,
            Note = accountIds.Count == 0 ? "No cash accounts are chosen, so the opening balance is 0. save_cash_calendar_accounts picks them." : null,
            report.Opening,
            report.MoneyIn,
            report.MoneyOut,
            report.Closing,
            Lowest = report.Lowest is { } low ? new { low.Date, low.Balance } : null,
            report.FirstShort,
            Days = report.Days.Select(d => new { d.Date, d.Balance, Items = d.Events.Select(e => new { e.Name, e.Amount, e.AccountId, e.IsTransfer }) }),
            Accounts = byAccount.Select(a => new
            {
                AccountId = a.AccountId == 0 ? -1 : a.AccountId,
                a.Report.Opening,
                a.Report.Closing,
                Lowest = a.Report.Lowest is { } lo ? new { lo.Date, lo.Balance } : null,
                a.Report.FirstShort,
            }),
        };
    }

    private static async Task<object?> SaveCashCalendarAccounts(AgentCall c)
    {
        var ids = ReadList<int>(c, "accountIds").Distinct().ToList();
        var accounts = (await c.Service<ChartOfAccountsService>().GetAccountsAsync(c.PortfolioId)).ToDictionary(a => a.AccountId);
        if (ids.FirstOrDefault(id => !accounts.TryGetValue(id, out var a) || a.Type is not ("Asset" or "Liability")) is var bad and > 0)
            throw new AgentToolException(400, $"Account {bad} isn't an asset or liability account in this portfolio. list_ledger_accounts gives the ids.");
        Check(await c.Service<CashCalendarService>().SaveAccountsAsync(c.PortfolioId, ids));
        return new { Message = ids.Count == 0 ? "Cleared the cash calendar's accounts." : $"The cash calendar now starts from {ids.Count} account(s).", AccountIds = ids };
    }

    // ---- Savings goals

    private static async Task<object?> ListSavingsGoals(AgentCall c) =>
        (await c.Service<SavingsGoalService>().GetProgressAsync(c.PortfolioId, MoneyToday)).Select(p => new
        {
            p.Goal.GoalId,
            p.Goal.Name,
            p.Goal.Target,
            p.Saved,
            p.Goal.AccountId,
            p.Goal.Weekly,
            p.Goal.TargetDate,
            p.Remaining,
            p.Percent,
            p.Reached,
            p.WeeksToGo,
            p.FinishDate,
            p.NeededPerWeek,
            p.OnTrack,
        }).ToList();

    private static async Task<object?> SaveSavingsGoal(AgentCall c)
    {
        var service = c.Service<SavingsGoalService>();
        var id = c.Int("goalId") ?? 0;
        SavingsGoal? stored = null;
        if (id != 0)
            stored = (await service.GetGoalsAsync(c.PortfolioId)).FirstOrDefault(g => g.GoalId == id)
                ?? throw new AgentToolException(404, "There is no savings goal with that id in this portfolio. list_savings_goals gives the ids.");

        var name = c.String("name") ?? stored?.Name;
        if (string.IsNullOrWhiteSpace(name))
            throw new AgentToolException(400, "name is required for a new goal.");
        var target = c.Decimal("target") ?? stored?.Target ?? 0;
        var saved = c.Decimal("saved") ?? stored?.Saved ?? 0;
        var weekly = c.Decimal("weekly") ?? stored?.Weekly ?? 0;
        if (target < 0 || saved < 0 || weekly < 0)
            throw new AgentToolException(400, "target, saved and weekly can't be negative.");
        var account = c.Int("accountId") is { } a ? a > 0 ? a : null : stored?.AccountId;

        var result = await service.SaveAsync(c.PortfolioId, new SavingsGoal(id, name, target, saved, account, weekly, c.Date("targetDate") ?? stored?.TargetDate));
        Check(result);
        return new { Message = stored is null ? "Added the goal." : "Updated the goal.", GoalId = id != 0 ? id : result.Id };
    }

    private static async Task<object?> DeleteSavingsGoal(AgentCall c)
    {
        Check(await c.Service<SavingsGoalService>().DeleteAsync(c.PortfolioId, c.RequiredInt("goalId")));
        return new { Message = "Deleted." };
    }

    // ---- Net worth

    private static async Task<object?> SuggestNetWorthSnapshot(AgentCall c) =>
        (await c.Service<NetWorthStarter>().SuggestAsync(c.PortfolioId, MoneyToday)).Select(l => new { l.Name, l.Kind, l.Amount }).ToList();

    private static async Task<object?> ListNetWorthSnapshots(AgentCall c) =>
        (await c.Service<NetWorthService>().GetSnapshotsAsync(c.PortfolioId))
            .Select(s => new { s.SnapshotId, s.Date, s.Note, s.Assets, s.Liabilities, s.NetWorth }).ToList();

    private static async Task<object?> GetNetWorthSnapshot(AgentCall c)
    {
        var id = c.RequiredInt("snapshotId");
        var service = c.Service<NetWorthService>();
        var snapshot = (await service.GetSnapshotsAsync(c.PortfolioId)).FirstOrDefault(s => s.SnapshotId == id)
            ?? throw new AgentToolException(404, "There is no net worth snapshot with that id in this portfolio. list_net_worth_snapshots gives the ids.");
        var lines = await service.GetLinesAsync(c.PortfolioId, id);
        return new { snapshot.SnapshotId, snapshot.Date, snapshot.Note, snapshot.Assets, snapshot.Liabilities, snapshot.NetWorth, Lines = lines.Select(l => new { l.Name, l.Kind, l.Amount }) };
    }

    /// <summary>One line of save_net_worth_snapshot.</summary>
    public sealed class NetWorthLineArg
    {
        public string? Name { get; init; }
        public string? Kind { get; init; }
        public decimal? Amount { get; init; }
    }

    /// <summary>The lines to save, or the error to send back. Pure, so tested without a database.</summary>
    public static (List<NetWorthLine> Lines, string? Error) ToNetWorthLines(IReadOnlyList<NetWorthLineArg> given)
    {
        var lines = new List<NetWorthLine>();
        foreach (var l in given)
        {
            var name = l.Name?.Trim();
            if (string.IsNullOrEmpty(name))
                return ([], "Each line needs a name.");
            if (name.Length > 100)
                return ([], $"\"{name[..40]}...\" is too long: names can be up to 100 characters.");
            var kind = string.Equals(l.Kind, NetWorthRules.Asset, StringComparison.OrdinalIgnoreCase) ? NetWorthRules.Asset
                : string.Equals(l.Kind, NetWorthRules.Liability, StringComparison.OrdinalIgnoreCase) ? NetWorthRules.Liability
                : null;
            if (kind is null)
                return ([], $"{name}: kind must be Asset or Liability.");
            if (l.Amount is null or < 0)
                return ([], $"{name}: amount must be 0 or more (put debts under Liability).");
            if (l.Amount > 0)
                lines.Add(new NetWorthLine(name, kind, l.Amount.Value));
        }
        return lines.Count == 0 ? ([], "Give at least one line with an amount.") : (lines, null);
    }

    private static async Task<object?> SaveNetWorthSnapshot(AgentCall c)
    {
        var date = c.Date("date") ?? throw new AgentToolException(400, "date is required.");
        var (lines, error) = ToNetWorthLines(ReadList<NetWorthLineArg>(c, "lines"));
        if (error is not null)
            throw new AgentToolException(400, error);
        var result = await c.Service<NetWorthService>().SaveAsync(c.PortfolioId, date, c.String("note"), lines);
        Check(result);
        var (assets, liabilities) = NetWorthRules.Totals(lines);
        return new { Message = $"Saved the net worth snapshot for {date:yyyy-MM-dd}.", SnapshotId = result.Id, Assets = assets, Liabilities = liabilities, NetWorth = assets - liabilities };
    }

    private static async Task<object?> DeleteNetWorthSnapshot(AgentCall c)
    {
        Check(await c.Service<NetWorthService>().DeleteAsync(c.PortfolioId, c.RequiredInt("snapshotId")));
        return new { Message = "Deleted." };
    }
}
