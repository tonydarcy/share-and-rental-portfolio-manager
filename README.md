# Share Portfolio Manager

Free, open-source software that keeps an investor's whole financial life in one place: shares and crypto, rental
properties, everyday spending and bills, bank feeds, double-entry books, invoicing and the year-end tax, for
individuals, SMSFs, family trusts and investment companies, and the accountants who look after them.

It does the work people usually pay several apps for:

| Instead of | It gives you |
| --- | --- |
| Navexa or Sharesight | Holdings, performance, dividends, corporate actions and capital gains |
| A rental property spreadsheet or property app | A rental schedule per property, laid out like the ATO's, with loans, depreciation, tenants and repairs |
| A budgeting app | Spending against a budget, bills and sinking funds, a cash calendar, savings goals and net worth |
| Xero or MYOB | Bank feeds, coding rules, reconciliation, financial statements, invoices, bills and BAS |
| Class or BGL, plus tax software keying | SMSF, trust and company work, tax planning and return labels ready to key or copy |

Because every trade, dividend, rent statement and bank line posts its own journal, the portfolio, the rental schedule,
the personal budget, the ledger and the tax figures always agree. The owner and their accountant work in the same
books, each with their own login, and Claude or another AI assistant can do the bookkeeping through the site's
connector. There is also an Android app.

Live site: https://app.shareportfoliomanager.com. You can use it there, or run your own copy (see
[Running it yourself](#running-it-yourself)). It is made for Australia but works anywhere: each portfolio has its own
country, financial year, currency and number format, and the Australian defaults can be changed.

## What it does

### Shares, crypto and other investments

- Several portfolios per login, one per person or entity, with a picker in the menu bar. Each has its own country,
  financial year, currency and number format (Australia, 1 July to 30 June, AUD by default).
- Holdings with today's value, gain and 200-day trend; share trades (part units too, up to 8 decimal places, for crypto
  and managed funds), cash accounts, and payouts (dividends, distributions, interest and rent) with franking credits and
  foreign tax. Selling more units than you hold is stopped unless you say to record it anyway.
- Dividend reinvestment plans (DRP), splits and consolidations, bonus issues, returns of capital, demergers (the cost
  base split by percentage, and a demerger paid partly as a dividend), takeovers with or without scrip-for-scrip
  rollover (including one where only some shares are taken up), code and name changes, worthless or delisted shares,
  and options exercised or lapsed.
- Announced dividends and splits for the stocks you hold, fetched daily, ready to confirm with one click
  (Corporate actions > Announced). Their franking and DRP price come from a dividend details file the site admin
  uploads (Import > Dividend details), so a DRP can be added with its units worked out.
- Foreign shares in their own currency. Trades and payouts take that day's exchange rate when none is entered, the
  ledger is kept in the portfolio's currency, and a check page flags rates that look wrong.
- Managed funds, unlisted shares, property and other assets with prices you enter or upload.
- Crypto, priced daily (BTC is held as BTC-AUD, the price feed's code). A coin swapped for another is recorded in one
  step as a sale and a purchase at the swap's value, and staking, airdrop and mining rewards as income paid in coins
  (their value is income and the coins' cost base, and shows as other income on the return). Crypto never gets franking.
- Margin and investment loans (loan-to-value ratio, interest and its deductible part), and term deposits and bonds
  (interest earned and accrued at the year end), posted to the ledger with year-end interest accruals. Paid-out loans
  can be closed (with the loan that replaced them), which hides them without changing any figures.
- Custom groups, to classify holdings your own way (for example by risk or strategy).

### Rental properties

- A rental schedule for each property laid out like the ATO's, with a column for each owner, filling labels 21P, 21Q,
  21F and 21U and shown in the Taxable income report. Agent statements (rental payouts with the property's code), the
  maintenance log, the rent ledger, bills the tenant paid and linked loans fill it in, alongside figures keyed for the
  year.
- Loan interest by property, read from the bank feed: an "interest charged" line coded to an interest account
  (several loans can share one) or matched to a rental entry counts once, on the loan, the rental schedule and the
  profit and loss.
- Rental expenses posted to an account per category (6401-6419 by default, changeable), a profit and loss by property
  (a column per property, any dates), a check against the rental schedule that names the reconciling items, and a
  reversible move of past entries out of the old single expense account.
- Depreciating assets (diminishing value, prime cost or the low-value pool, worked out for the pool as a whole, with a
  sold or scrapped asset's value taken off the pool), capital works, balancing adjustments, holiday homes and private
  use, and private redraws on a property loan.
- Income and expenses by month for any period, year on year with big changes flagged, a depreciation schedule a few
  years ahead, and a review checklist before the return goes in.
- The sale of a property: the five cost base elements less capital works claimed, the main residence exemption, the
  six-year rule and the market value rule, going into the capital gains report.
- Running the property: tenancies with the bond and lease dates, a rent ledger showing arrears, bills passed on to the
  tenant, rent receipts and arrears reminders emailed to the tenant, a maintenance log that decides repair or capital
  (and splits a job between capital works and depreciating assets such as an oven or carpet), inspections with photos,
  safety checks and renewals by state, documents, and reminders by email. Each property's value, loans, equity and
  yields, with equity counted in net worth on the dashboard.

### Personal money (Money menu)

The Money menu appears once you use it (or switch it on in Portfolio settings) and is kept apart from the tax figures.

- Personal spending and budget: code everyday spending to personal categories that are kept out of the profit and
  loss and the tax return, and see each week or month against a budget.
- Bills and sinking funds: what each regular bill costs a week, month and year (weekly to yearly, every few months, or
  once), when it's next due, how much should be set aside by now, which account pays it, and when it was last paid.
  Pay, rent coming in and transfers between accounts are entered the same way, each with optional start and end dates.
- Cash calendar: from 30 days to 6 months of cash ahead, starting from today's bank balances and adding pay, rent,
  bills, transfers and one-off amounts, for all your accounts or one at a time, warning before money runs short.
  Items can be changed straight from the calendar.
- A Money overview with a getting-started list, savings goals, net worth history (suggested from your accounts,
  property values, loans, mortgages and cards, and can be back-dated) and a financial independence (FIRE) calculator.

### Bank feeds and bank coding

- Bank feeds (Accounting > Bank > Bank feeds): your bank transactions come in by themselves each day, through
  [Redbark](https://redbark.com), which connects to Australian banks under open banking (the Consumer Data Right).
  You sign up with Redbark yourself (Developer plan or higher, paid to Redbark), connect your bank there, and paste
  your Redbark API key into the site. Pick which bank account each Redbark account feeds and the date to start from.
  New transactions then arrive daily, or when you press Get new transactions, just like an imported statement:
  allocation rules run on them and the rest wait on the Unallocated page. No transaction is imported twice; pending
  ones wait until the bank posts them. The site never sees your bank login, and the key is stored encrypted.
  The account list puts cash accounts first, then credit cards, then loans. Get older transactions goes back to any
  past date, for one account or all of them, skipping lines already imported from a statement file.
- Bank statements (QIF, OFX or CSV) for banks without a feed.
- A coding workstation: filter by side or narration, code rows inline, bulk-allocate selected lines, send a line to a
  rental property so it reaches the rental schedule, and record and match a new share buy or sell or dividend directly
  from a bank line with the ticker guessed and the unit price worked out. Bank allocation and journals have phone
  layouts.
- Allocation rules: up to 5 words that must appear and 5 that mustn't, amount ranges, a bank account or property
  condition, pause and resume, Practice rules shared across your portfolios, conflict warnings, a "Which rule would
  fire?" tester and a preview before applying. Any batch of coding or rules can be undone in one step, on the site or
  through the connector.
- Bank reconciliation for every bank, card and loan account, including ones with only PDF statements: tick lines
  one by one, or check the ledger against a statement's closing balance and reconcile in one step when it agrees to
  the cent. Cards and loans show the amount owed. When it doesn't agree, it lists uncoded lines, entries that didn't
  come from the bank, possible duplicates and gaps in the feed. A line deleted, changed or back-dated into a
  reconciled period marks that reconciliation as broken and names the line.
- A books health check (Accounting > Ledger > Health check) that prompts a review, with the amount and a link to fix
  each item: deductions claimed last year but not this year, clearing and suspense accounts not at nil, loans without
  interest, paid-out loans to close, broken or overdue reconciliations, bank accounts with no feed or reconciliation,
  no lock date after a finished year, uncoded lines, and pages (cash, fixed assets, stock, term deposits, rent) that
  disagree with the ledger. Items can be dismissed with a reason and come back if their amount changes.

### Reports

- A dashboard showing the latest day's move, this year's gain and income, the value over any period against the
  ASX 200, what needs attention (bank lines to code, old prices, BAS due, overdue bills, rent arrears), top holdings and
  where the money is, income by month with franking, the tax year so far, and a client list for accountants.
- Performance (time-weighted return, monthly returns) against an index or any share, and contribution by holding,
  split into price gain, income and currency.
- Diversity by sector, country and company, looking through ETFs and funds (from the fund issuer's holdings file, the
  price feed, or entered by hand).
- Income calendar, what-if sale, tax-loss selling (with a warning about wash sales), capital gains, unrealised gains
  and taxable income. The capital gains and unrealised gains reports follow the parcels chosen on each sale.
- A consolidated view across a family's portfolios: each entity's value, cash, income and net capital gain, the
  group's performance over time (and each entity's), every holding across the group, and a printable pack for the
  adviser.
- Share quotes and price trends, and a Go to search box for any page or portfolio.

### Imports and prices

- Broker CSV exports: CommSec, CMC, SelfWealth, Stake, Pearler, Superhero, Interactive Brokers, and any CSV with a
  header row. An example file is in `samples/`.
- A one-off Navexa import (from its CSV files) and an ongoing Navexa sync (with your Navexa API key), crypto and
  custom holdings included.
- Crypto exchange exports: Coinbase, Swyftx, CoinSpot, Independent Reserve, and any CSV with a header row. Buys, sells,
  coin-for-coin swaps and rewards come in; deposits, withdrawals and wallet transfers are left out.
- End-of-day prices, exchange rates, dividends and splits from [EODHD](https://eodhd.com), downloaded each day by the
  price updater, for the ASX and US, UK, Canadian, NZ, Hong Kong, Singapore and Indian exchanges. London prices quoted
  in pence are turned into pounds. Prices can also be uploaded as a CSV.
- Reading a receipt or bill from a PDF or photo into a draft bill, expense claim or trade.

### Accounting

- Chart of accounts (with sub-accounts rolled up under their parent in the reports), manual journals (including
  repeating and reversing ones), trial balance, profit and loss, balance sheet and cash movement.
- Realised gains posted automatically on each sale, and market value revaluation with deferred tax.
- Budgets, tracking categories (with a profit and loss by category), foreign currency accounts and foreign exchange
  revaluation.
- Switch an old single-entry portfolio to double entry (Portfolio settings): posts the journal every trade, cash
  transaction, payout, DRP, return of capital, demerger, fund statement and loan entry would have posted, so the
  ledger reports include them. New portfolios are always double entry.
- Locked periods, an audit trail (changes after a lock are marked), and attachments on trades, journals, clients,
  years and workpapers.
- Export to Xero (manual journal CSV), MYOB AccountRight (general journal) and **HandiLedger** (12-column double-entry
  CSV with 4-digit codes, rolled GST `INP`/`GST` tax codes, and a pre-export summary with unallocated-line and
  code-truncation warnings), or connect the portfolio to Xero or MYOB and send the journals straight there (Xero gets
  them as drafts to check and post), with a history of each send and a warning before the same dates go twice.
- Financial statements with comparatives for each entity type, and a printable report pack with declarations and an
  APES 315 compilation report.
- GST, VAT or sales tax codes, with a report by return box and clickable box drill-down into the underlying ledger
  lines (presets for Australia, the UK, the US, Canada and India).
- The whole activity statement in Australia: GST on an accruals or cash basis (invoices and bills counted when they
  are paid), PAYG withholding (W1 to W5), PAYG instalments by the ATO's amount or by instalment income times the rate
  (T1 suggested from the ledger, or a varied amount at T9), FBT instalments, wine and luxury car tax, fuel tax credits,
  the summary to 9, **pre-flight compliance checks** (open period, uncoded bank lines in or before the period, and
  prior-BAS omission warnings when recurring labels 5A, W1, W2, 7D or GST drop to $0), and **saved BAS snapshots**
  with ATO Document ID (A1) and revision history.

### Business books

- Customers, invoices (with or without tax, discounts, your logo and payment details, print or save as PDF), quotes,
  credit notes (and refunds of them to the customer), repeating invoices, deposits matched to an invoice or split over
  several, customer statements and aged receivables. Approved invoices post to the ledger.
- Suppliers, bills, repeating bills, purchase orders and aged payables.
- Inventory and stocktakes, expense claims, and a fixed asset register with depreciation.

### Tax (Australia)

- First in, first out capital gains with the 50% discount for assets held more than 12 months, or a choice of parcels
  on each sale (picked, smallest gain or largest gain).
- Fund tax statements (AMIT/AMMA), entered or read from a registry's statement file, which replace the payouts'
  breakdown in the workpapers and labels, adjust the cost base of units held, and post the cost base change to the
  ledger.
- Employee share schemes: the employee's statements (with the $1,000 reduction and its income test in tax planning),
  and for an employer, a register of grants, each employee's ESS statement and the ESS annual report figures.
- Shares held as trading stock, with some holdings kept as investments if wanted, and the year's trading stock journal
  posted to the ledger.
- Deductible interest on investment loans in the return labels and the tax reconciliation.
- Income tax reconciliation, workpapers and a year-end checklist.
- Tax planning: for individuals (with the Medicare levy low-income reduction, and seniors' thresholds), for a company
  (and the largest fully franked dividend its tax would frank), for an SMSF (extra income, gains and contributions,
  with the ECPI share left out of tax), and for a family trust (trying a split of income and gains between
  beneficiaries and seeing each one's extra tax, and the trustee's on anything left undistributed).
- Trust distribution statement and resolution; SMSF member accounts, contribution caps, minimum pensions (pro-rated
  for a pension started during the year), TBAR events, ECPI and a member data file for the actuary, pension minute,
  investment strategy and audit pack; company tax, deferred tax check and franking account;
  a Division 7A calculator.
- ATO prefill comparison (paste or upload the prefill report), tax return labels for each entity type (a printable
  page and a CSV keying sheet for Xero Tax, HandiTax or LodgeiT), and a sheet to copy onto the ATO's paper return form.
- Outside Australia: allowance lines for capital gains in the UK, Canada and India, a warning when shares are bought
  back within 30 days of a loss, India's securities transaction tax on trades, and business number labels by country.

### For accountants

- Clients with entity type, ABN/ACN and officeholders, practice details, and a practice dashboard showing every
  client's year status and year end (grouped by country, as each client's financial year follows its own country),
  open queries, unallocated bank lines and workpapers to review. Logins with practice details, or three or more
  portfolios, get the Clients menu first.
- Practice allocation rules shared across every client, and the HandiLedger, Xero and MYOB exports, BAS, report pack
  and tax labels described above.
- Attachments for a year printed into the SMSF audit pack and the report pack, and a "supporting documents as one
  PDF" download (PDFs, photos and text files; Word, Excel and email files are listed for downloading separately).
- Client queries asked from a bank line or journal and answered by the client, and client onboarding.
- Sharing: give someone a role in an entity's books by email, as owner (view, change and share), editor (view and
  change, for the accountant or bookkeeper) or read only (for an auditor). People who haven't signed up yet are
  invited by email.

### Android app

An Android app (`src/PortfolioManager.Mobile`, .NET MAUI) signs in through the site, or your own copy of it, and shows
the dashboard, holdings with a price chart for each share, payouts and rental properties (net rent, the rental
schedule and entries). Quick entries add a trade (with a photo of the contract note), a payout, a cash line or a rental
entry. It locks with fingerprint, face or PIN, hides its screens in recent apps, and keeps an encrypted offline copy.
Each version is published on GitHub, ready to install with Obtainium. An iPhone version is planned.

### API and AI assistants

An assistant in the site (Assistant in the menu): ask Claude about the portfolio in plain English, or ask it to record
something. It looks things up by itself, but every change is shown to you to approve or reject first. Each person uses
their own Anthropic API key, kept encrypted, or the host can provide one.

A JSON API (`/api/v1`) and an MCP server (`/mcp`), so Claude or another AI assistant (or your own app) can do almost
everything the site does: read and change trades, payouts, DRPs, splits, returns of capital, cash and manual journals;
set up bank feeds, import, match, code and bulk-allocate bank lines, run and undo allocation rules, and reconcile bank
accounts; keep rental properties, tenancies, rent, repairs, assets and loans; run the Money menu (spending categories
and budgets, personal bills, the cash calendar, savings goals and net worth); create, approve, email and pay invoices
and bills; run the health check, BAS and every main report (capital gains, income, trial balance, profit and loss,
balance sheet, rental schedule, profit and loss by property, account balances). Claude connects as a custom connector
by logging in to the site (OAuth); other apps use API keys. Each login makes its own API keys (account menu > API
keys), which can be read only or limited to one portfolio; a key reaches the same portfolios with the same role as its
login, and every change made with one is logged. Details are in
[README-razor-pages.md](README-razor-pages.md#api-and-mcp-server).

### Accounts and security

Email checks for new accounts, password reset by email, two-factor sign-in with any authenticator app (which admins
can be required to use), a 15-minute lockout after 5 wrong passwords, a list of recent sign-ins and security events
(Account > Recent sign-ins), an optional "I'm human" check, and email alerts for price targets, announced dividends,
failed syncs and bank lines waiting to be allocated. Terms, privacy and disclaimer pages, accepted at sign-up.

The site works on a phone and can be added to the home screen, with a bottom menu bar on phones and tablets, and
"Offline copies on this device" (account menu) keeps the main pages to look at with no connection, deleted on signing
out. Light and dark colours follow the device's setting, or pick Light, Dark or Auto under Colours in the account menu
(remembered on that device; reports still print on white).

Owners can permanently delete data (account menu > Delete data): all share trades, all payouts, all cash
transactions, every journal, prices entered by hand, or everything in a portfolio while keeping its settings; or a
whole extra portfolio. Journals go whole, so the accounts still balance, and locked years are respected. The
portfolio's name must be typed to confirm. Deleting everything also switches an old single-entry portfolio to double
entry.

Backup and restore (account menu > Back up or restore): an owner downloads the whole portfolio as one file, which
restores as a new portfolio on this site or on another copy of it, so you can move between the hosted site and one
you run yourself, either way, or just keep a copy of your own. A backup from an older or newer copy still restores;
anything the copy restoring it can't hold yet is listed.

Account > Delete account removes the account after its email and password are typed: portfolios only you use are
deleted, and portfolios you've shared stay with the people you shared them with.

## Running it yourself

[SETUP.md](SETUP.md) walks through it step by step, from installing the tools to running it on a Windows or Linux
server. The quickest way to try it is Docker:

```
docker compose up -d
```

then open http://localhost:8080 and register. Without Docker:

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and SQL Server (Express, Developer or
   the Docker image is fine).
2. Create an empty database and run `Database/CreateDatabase.sql` in it, then every script in `Database/Migrations`
   dated after 2026-10-16, in file name order.
3. Give the app its connection string, kept outside the repo:
   ```
   cd src/PortfolioManager.Web
   dotnet user-secrets set "ConnectionStrings:Default" "Server=.;Database=PortfolioManager;Trusted_Connection=true;TrustServerCertificate=true"
   ```
4. `dotnet run --project src/PortfolioManager.Web`, open the address it prints and register. The first account
   registered is the site administrator.
5. Follow [First steps](SETUP.md#7-first-steps) to set up your first entity, share it and raise an invoice.

A made-up demo portfolio (`Database/SampleData/demo-portfolio.sql`) is there for trying the reports.

### Settings

Everything is optional except the connection string. On a server, settings go in `appsettings.Production.json` next to
the published site (never in git); on your own computer, in user-secrets; with Docker, as environment variables.
[SETUP.md](SETUP.md#6-run-it-on-a-server) explains each one.

| Setting | What it turns on |
| --- | --- |
| `ConnectionStrings:Default` | The database. Required. |
| `Site` | Your own site name, logo, public address (`BaseUrl`, needed for links in emails), support email and demo login. |
| `Email` | Your SMTP server, for password resets, account checks, sharing invitations, emailed invoices and alerts. |
| `Captcha` | A Cloudflare Turnstile "I'm human" check on the login, sign-up and reset forms. |
| `DocumentReading:AnthropicApiKey` | Reading photos and scanned PDFs of receipts and bills (files are sent to Anthropic's API). |
| `AccountingLink` | Your app registrations with Xero and MYOB, so portfolios can send journals straight to them. |
| `DataProtection:KeysPath` | Where the keys protecting sign-ins, two-factor secrets and saved Navexa keys, Anthropic keys and Xero and MYOB sign-ins are kept. |
| `SiteAdminUserIds` | Which logins can upload prices for everyone (the first account by default). |
| `Assistant:AnthropicApiKey` | A shared Anthropic key for the in-site Assistant, so people needn't bring their own. |
| `Legal` | Your name, ABN, contact email and hosting location on the Terms and Privacy pages. |
| `Security:RequireTwoFactorForAdmins` | Makes site admins turn on two-factor sign-in. |
| `Push:FirebaseCredentialsFile` | Push notifications to phones registered with the API (Firebase Cloud Messaging). |
| `Prices:Eodhd` (price updater) | Your EODHD API key and exchange codes for the daily price download. |

### Updating

Pull the new code, run any new scripts in `Database/Migrations` (in file name order, before the new build goes live),
then publish and copy the site again as in [SETUP.md](SETUP.md#updating-to-a-new-version). With Docker,
`docker compose up -d --build` does all of it.

## Limitations

- **The tax rules are Australian.** Each portfolio can use another country, financial year and currency, and GST, VAT
  and sales tax work anywhere, but the CGT discount, franking, SMSF, trust, company and return pages are Australian
  and hide themselves elsewhere. Capital gains outside Australia are plain first in, first out, which is wrong where
  the law requires pooled or average cost (the UK and Canada, for example). What is missing for the UK, the US, Canada and India is listed in
  [ROADMAP.md](ROADMAP.md#using-it-outside-australia).
- **Part units** go to 8 decimal places (coins kept to more places, as Navexa does, are rounded).
- **Crypto** exchange files are read by their column names and haven't been checked against real exports yet. A fee
  paid in coins is added to the cost, but those coins aren't taken off the holding. Personal use assets (the CGT
  exemption for crypto under $10,000 bought to spend) aren't worked out, and lost or stolen coins are recorded by hand.
- **Announced dividends** have no franking or DRP price in the daily feed. Until the site admin uploads a dividend
  details file for them, the franking is taken from the last payout, so check each one against the statement.
- **Statement and holdings files** from fund registries and issuers are read by their column names, and haven't yet
  been checked against every registry's layout. PDF statements aren't read.
- **No lodgment.** Returns are prepared for keying into tax software or copying onto the paper form; the site doesn't
  lodge with the ATO. The employer's ESS annual report is given as figures and a CSV, not the ATO's own file. There is
  no payroll. Live bank feeds need your own Redbark subscription (from A$16 a month, paid to Redbark); without it,
  bank statements are imported as files.
- **Sending to Xero and MYOB** needs the site's host to register an app with each of them first. The MYOB API
  address is a setting because it hasn't been tested against a live MYOB file yet.
- **Tax planning** for trusts and SMSFs is an estimate: family Medicare thresholds, the trust's own losses and the
  actuary's exact ECPI percentage aren't applied.
- **Backups restore as a new portfolio**, never over an existing one, and the file isn't password protected. Sharing,
  API keys and connections to Xero, MYOB and Navexa aren't in it (connect them again), and nor are market prices. A
  backup to restore can be up to 256 MB; leave attached files out of a bigger one.
- **The phone app is Android only** for now, and doesn't yet show capital gains reports or alerts.
- **English only.**
- **Daily prices need an EODHD plan** that covers your exchanges (the free plan allows 20 calls a day and may not
  include the ASX). Without one, upload prices as a CSV.

What's planned is in [ROADMAP.md](ROADMAP.md).

## Built with

ASP.NET Core 10 Razor Pages (C#), SQL Server with stored procedures (Dapper), xUnit. Runs on Windows (IIS), Linux
(nginx) or Docker.

| Folder | What |
| --- | --- |
| `src/PortfolioManager.Core` | Services and calculations, no web code |
| `src/PortfolioManager.Web` | The website (Razor Pages), the JSON API and the MCP server |
| `src/PortfolioManager.PriceUpdater` | Daily price download job |
| `tests/PortfolioManager.Tests` | Unit tests (`dotnet test PortfolioManager.slnx`) |
| `Database/CreateDatabase.sql` | Builds a new, empty database |
| `Database/Migrations` | SQL scripts applied in file name order |
| `Database/SampleData` | The demo portfolio |
| `samples` | Example import files |

[README-razor-pages.md](README-razor-pages.md) is the technical reference: how each feature works underneath, every
database migration, the API and MCP server, and the price updater.

## Contributing

Bug reports, ideas and code are all welcome, especially from accountants and investors who know what's missing.
See [CONTRIBUTING.md](CONTRIBUTING.md). Please report security problems privately as described in
[SECURITY.md](SECURITY.md).

## Not advice

This software helps you keep records and prepare figures. It is not financial or tax advice, and its results should be
checked by someone qualified before they are relied on or lodged.

## Licence

[GNU Affero General Public License v3.0](LICENSE). You may use, change and share it freely. If you run a changed
version for other people over a network, you must offer them its source code under the same licence.
