-- =============================================
-- 2026-12-26-05-rental-category-accounts.sql
-- Rental expense categories in the ledger:
--   1. tblRentalCategoryAccounts: each portfolio's choice of ledger account for a rental expense category
--      (uspSaveRentalCategoryAccount). Without a choice, the category's usual account number is used when the
--      portfolio's chart has it (6401 Advertising ... 6419 Sundry, the common Australian layout), otherwise
--      5400 Rental Property Expenses as before. fnRentalCategoryAccount works it out.
--   2. uspPostPayoutJournal posts each rental expense of a rental entry to its category's account (was all 5400).
--   3. uspMoveRentalExpenses moves the rental expense lines of past rental entries from 5400 to their category's
--      account (or back to 5400 with @bBack = 1). Lines in a locked period are left alone and counted.
-- Nothing moves until someone runs uspMoveRentalExpenses (Property > Rental expense accounts). Safe to run twice.
-- To undo, see the end of this file.
-- =============================================
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.tblRentalCategoryAccounts', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblRentalCategoryAccounts (
        iUserID     INT NOT NULL,
        strCategory VARCHAR(40) NOT NULL,
        iAccountID  INT NOT NULL,
        CONSTRAINT PK_tblRentalCategoryAccounts PRIMARY KEY (iUserID, strCategory)
    );
END
GO

-- The rental expense line descriptions uspPostPayoutJournal writes, with their category and usual account number
CREATE OR ALTER FUNCTION dbo.fnRentalExpenseCategories ()
RETURNS TABLE
AS
RETURN (
    SELECT strDescription, strCategory, iAccountNumber FROM (VALUES
        ('Advertising for tenants', 'Advertising', 6401),
        ('Body corporate fees', 'BodyCorporate', 6402),
        ('Borrowing expenses', 'Borrowing', 6403),
        ('Cleaning', 'Cleaning', 6404),
        ('Council rates', 'CouncilRates', 6405),
        ('Capital allowances (depreciation)', 'DeclineInValue', 6406),
        ('Gardening and lawn mowing', 'Gardening', 6407),
        ('Insurance', 'Insurance', 6408),
        ('Interest on loans', 'Interest', 6409),
        ('Land tax', 'LandTax', 6410),
        ('Legal fees', 'Legal', 6411),
        ('Pest control', 'PestControl', 6412),
        ('Property agent fees and commission', 'AgentFees', 6413),
        ('Repairs and maintenance', 'Repairs', 6414),
        ('Capital works deductions', 'CapitalWorksEntered', 6415),
        ('Stationery, telephone and postage', 'Stationery', 6416),
        ('Travel', 'Travel', 6417),
        ('Water charges', 'Water', 6418),
        ('Sundry expense 1', 'Sundry', 6419), ('Sundry expense 2', 'Sundry', 6419), ('Sundry expense 3', 'Sundry', 6419),
        ('Sundry expense 4', 'Sundry', 6419), ('Sundry expense 5', 'Sundry', 6419), ('Sundry expense 6', 'Sundry', 6419),
        ('Sundry expense 7', 'Sundry', 6419), ('Sundry expense 8', 'Sundry', 6419), ('Sundry expense 9', 'Sundry', 6419),
        ('Sundry expense 10', 'Sundry', 6419)
    ) AS V(strDescription, strCategory, iAccountNumber)
);
GO

-- The account a category posts to: the portfolio's choice, else its usual number in the portfolio's chart, else NULL (5400)
CREATE OR ALTER FUNCTION dbo.fnRentalCategoryAccount (@iUserID INT, @strCategory VARCHAR(40))
RETURNS INT
AS
BEGIN
    DECLARE @iAccountID INT = (SELECT iAccountID FROM dbo.tblRentalCategoryAccounts WHERE iUserID = @iUserID AND strCategory = @strCategory);
    IF @iAccountID IS NULL
        SELECT TOP 1 @iAccountID = A.iAccountID
        FROM dbo.tblChartOfAccounts A
        WHERE A.iUserID IN (@iUserID, 0) AND A.strAccountType = 'Expense' AND ISNULL(A.bIsPostable, 1) = 1
          AND A.iAccountNumber = (SELECT TOP 1 iAccountNumber FROM dbo.fnRentalExpenseCategories() WHERE strCategory = @strCategory)
        ORDER BY A.iUserID DESC, A.iAccountID;
    RETURN @iAccountID;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspSaveRentalCategoryAccount
    @iUserID     INT,
    @strCategory VARCHAR(40),
    @iAccountID  INT = NULL -- NULL goes back to the usual account
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Sets the ledger account a rental expense category posts to. Returns Result.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.fnRentalExpenseCategories() WHERE strCategory = @strCategory)
    BEGIN
        SELECT 'Error: That isn''t a rental expense category.' AS Result;
        RETURN;
    END
    IF @iAccountID IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.tblChartOfAccounts
        WHERE iAccountID = @iAccountID AND iUserID IN (@iUserID, 0) AND strAccountType = 'Expense' AND ISNULL(bIsPostable, 1) = 1)
    BEGIN
        SELECT 'Error: Choose one of this portfolio''s expense accounts.' AS Result;
        RETURN;
    END
    DELETE FROM dbo.tblRentalCategoryAccounts WHERE iUserID = @iUserID AND strCategory = @strCategory;
    IF @iAccountID IS NOT NULL
        INSERT INTO dbo.tblRentalCategoryAccounts (iUserID, strCategory, iAccountID) VALUES (@iUserID, @strCategory, @iAccountID);
    SELECT 'Success' AS Result;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspMoveRentalExpenses
    @iUserID  INT,
    @bBack    BIT = 0, -- 1 moves them back to 5400
    @bPreview BIT = 1  -- 1 only counts what would move
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Moves the rental expense lines of rental entries' journals (source Payout) between 5400 Rental
--              Property Expenses and each category's account, matched by the line's description. Amounts, dates
--              and journals don't change, so totals and net profit stay the same. Lines in a locked period stay.
--              Returns one row per category: Category, Lines, Amount, Locked (lines left because of the lock date),
--              FromAccountID, ToAccountID.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    DECLARE @i5400 INT;
    SELECT TOP 1 @i5400 = iAccountID FROM dbo.tblChartOfAccounts WHERE iUserID IN (@iUserID, 0) AND iAccountNumber = 5400 ORDER BY iUserID DESC, iAccountID;
    DECLARE @dtLocked DATE = dbo.fnLockedTo(@iUserID);

    DECLARE @Moves TABLE (iJournalLineID INT PRIMARY KEY, strCategory VARCHAR(40), iFrom INT, iTo INT, Amt DECIMAL(19,4), bLocked BIT);
    INSERT INTO @Moves
    SELECT L.iJournalLineID, C.strCategory, L.iAccountID, CASE WHEN @bBack = 1 THEN @i5400 ELSE T.iAccountID END,
           ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0), CASE WHEN J.dtmTransactionDate <= @dtLocked THEN 1 ELSE 0 END
    FROM dbo.tblJournal J
    JOIN dbo.tblJournalLines L ON L.iJournalID = J.iJournalID
    JOIN dbo.fnRentalExpenseCategories() C ON C.strDescription = L.strDescription
    CROSS APPLY (SELECT dbo.fnRentalCategoryAccount(@iUserID, C.strCategory) AS iAccountID) T
    WHERE J.iUserID = @iUserID AND J.strSourceModule = 'Payout' AND T.iAccountID IS NOT NULL
      AND ((@bBack = 0 AND L.iAccountID = @i5400) OR (@bBack = 1 AND L.iAccountID = T.iAccountID AND T.iAccountID <> @i5400));

    IF @bPreview = 0
        UPDATE L SET iAccountID = M.iTo
        FROM dbo.tblJournalLines L JOIN @Moves M ON M.iJournalLineID = L.iJournalLineID
        WHERE M.bLocked = 0;

    SELECT strCategory AS Category, SUM(CASE WHEN bLocked = 0 THEN 1 ELSE 0 END) AS Lines, SUM(CASE WHEN bLocked = 0 THEN Amt ELSE 0 END) AS Amount,
           SUM(CASE WHEN bLocked = 1 THEN 1 ELSE 0 END) AS Locked, MIN(iFrom) AS FromAccountID, MIN(iTo) AS ToAccountID
    FROM @Moves GROUP BY strCategory ORDER BY strCategory;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspPostPayoutJournal]
(
    @iUserId          INT,
    @iPayoutID        INT,
    @iTargetAccountID INT = NULL, -- the "bank" side; NULL finds the bank account
    @iJournalID       INT = NULL  -- re-post into this journal (its lines must already be cleared)
)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        15-Oct-2026
-- Description: Posts the journal for a payout from its saved row in tblPayouts.
--              Debits are positive, credits negative; the lines always balance.
--                Dr  Bank or target account         cash received (Cr if negative)
--                Dr  1400 TFN Withholding Credits   TFN amount withheld
--                Dr  1420 Foreign Income Tax Offsets foreign tax withheld
--                Dr  1410 Franking Credits Receivable franking credit
--                Dr  5400 Rental Property Expenses  each rental expense
--                Cr  4200 Dividend Income           franked, unfranked, franking credit gross-up
--                Cr  4100 Interest Income           interest
--                Cr  4300 Trust Distribution Income trust income
--                Cr  4400 Rental Income             rent and other rental income
--                Cr  4900 Other Investment Income   other income
--              Any gap between the cash received and the income split goes to
--              Other Investment Income so the journal still balances.
--              A new journal is only posted in Hybrid / DoubleEntry mode.
--              Returns no result set.
-- =============================================
-- Date:        26-Dec-2026
-- Description: Each rental expense posts to its category's account (fnRentalCategoryAccount: the portfolio's
--              choice, else 6401-6419 when the chart has them), falling back to 5400 as before.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF NOT EXISTS (SELECT 1 FROM tblPayouts WHERE iPayoutID = @iPayoutID AND iUserID = @iUserId)
        RETURN;

    IF @iJournalID IS NULL
    BEGIN
        DECLARE @strAccountingMode VARCHAR(20);
        SELECT TOP 1 @strAccountingMode = ISNULL(strAccountingMode, 'SingleEntry') FROM tblUsers WHERE iUserId = @iUserId;
        IF ISNULL(@strAccountingMode, 'SingleEntry') NOT IN ('Hybrid', 'DoubleEntry')
            RETURN;
    END

    -- A. The payout's amounts as signed journal amounts (+ debit, - credit)
    DECLARE @Parts TABLE (iSeq INT NOT NULL, strRole VARCHAR(20) NOT NULL, Amt DECIMAL(19,4) NOT NULL, strDescription VARCHAR(500) NOT NULL, iCategoryAccountID INT NULL);

    INSERT INTO @Parts (iSeq, strRole, Amt, strDescription)
    SELECT V.iSeq, V.strRole, ROUND(CAST(V.Amt AS DECIMAL(19,4)), 2), V.strDescription
    FROM tblPayouts P
    CROSS APPLY (VALUES
        (1,  'Cash',      ISNULL(P.dblTotal, 0), CASE WHEN ISNULL(P.dblTotal, 0) < 0 THEN 'Cash paid' ELSE 'Cash received' END),
        (2,  'TFN',       ISNULL(P.dblTFNWithholdingAmount, 0), 'TFN amount withheld'),
        (3,  'Foreign',   ISNULL(P.dblForeignIncomeTaxAmount, 0), 'Foreign tax withheld'),
        (4,  'Franking',  ISNULL(P.dblFrankingCredit, 0), 'Franking credit'),
        (10, 'Dividend', -ISNULL(P.dblFrankedAmount, 0), 'Franked dividend'),
        (11, 'Dividend', -ISNULL(P.dblFrankingCredit, 0), 'Franking credit gross-up'),
        (12, 'Dividend', -ISNULL(P.dblUnFrankedAmount, 0), 'Unfranked dividend'),
        (13, 'Interest', -ISNULL(P.dblInterestAmount, 0), 'Interest'),
        (14, 'Trust',    -ISNULL(P.dblTrustIncome, 0), 'Trust distribution'),
        (15, 'Other',    -ISNULL(P.dblOtherAmount, 0), 'Other income'),
        (16, 'Rental',   -ISNULL(P.dblRentalIncomeAmount, 0), 'Rental income'),
        (17, 'Rental',   -ISNULL(P.dblOtherRentalRelatedIncomeAmount, 0), 'Other rental related income'),
        (20, 'RentalExp', ISNULL(P.dblAdvertisingForTenantsExpenseAmount, 0), 'Advertising for tenants'),
        (21, 'RentalExp', ISNULL(P.dblBodyCorportateFeesExpenseAmount, 0), 'Body corporate fees'),
        (22, 'RentalExp', ISNULL(P.dblBorrowingExpensesAmount, 0), 'Borrowing expenses'),
        (23, 'RentalExp', ISNULL(P.dblCleaningExpenseAmount, 0), 'Cleaning'),
        (24, 'RentalExp', ISNULL(P.dblCouncilRatesExpenseAmount, 0), 'Council rates'),
        (25, 'RentalExp', ISNULL(P.dblCapitalAllowancesExpenseAmount, 0), 'Capital allowances (depreciation)'),
        (26, 'RentalExp', ISNULL(P.dblGardeningAndLawnMowingExpenseAmount, 0), 'Gardening and lawn mowing'),
        (27, 'RentalExp', ISNULL(P.dblInsuranceExpenseAmount, 0), 'Insurance'),
        (28, 'RentalExp', ISNULL(P.dblInterestOnLoansExpenseAmount, 0), 'Interest on loans'),
        (29, 'RentalExp', ISNULL(P.dblLandTaxExpenseAmount, 0), 'Land tax'),
        (30, 'RentalExp', ISNULL(P.dblLegalFeesExpenseAmount, 0), 'Legal fees'),
        (31, 'RentalExp', ISNULL(P.dblPestControlExpenseAmount, 0), 'Pest control'),
        (32, 'RentalExp', ISNULL(P.dblPropertyAgentFeesAndCommissionExpenseAmount, 0), 'Property agent fees and commission'),
        (33, 'RentalExp', ISNULL(P.dblRepairsAndMaintenanceExpenseAmount, 0), 'Repairs and maintenance'),
        (34, 'RentalExp', ISNULL(P.dblCapitalWorksSpecialBuildWriteOffExpenseAmount, 0), 'Capital works deductions'),
        (35, 'RentalExp', ISNULL(P.dblStationaryTelephoneAndPostageExpenseAmount, 0), 'Stationery, telephone and postage'),
        (36, 'RentalExp', ISNULL(P.dblTravelExpenseAmount, 0), 'Travel'),
        (37, 'RentalExp', ISNULL(P.dblWaterChargesExpenseAmount, 0), 'Water charges'),
        (38, 'RentalExp', ISNULL(P.dblSundryRentalExpense1Amount, 0), 'Sundry expense 1'),
        (39, 'RentalExp', ISNULL(P.dblSundryRentalExpense2Amount, 0), 'Sundry expense 2'),
        (40, 'RentalExp', ISNULL(P.dblSundryRentalExpense3Amount, 0), 'Sundry expense 3'),
        (41, 'RentalExp', ISNULL(P.dblSundryRentalExpense4Amount, 0), 'Sundry expense 4'),
        (42, 'RentalExp', ISNULL(P.dblSundryRentalExpense5Amount, 0), 'Sundry expense 5'),
        (43, 'RentalExp', ISNULL(P.dblSundryRentalExpense6Amount, 0), 'Sundry expense 6'),
        (44, 'RentalExp', ISNULL(P.dblSundryRentalExpense7Amount, 0), 'Sundry expense 7'),
        (45, 'RentalExp', ISNULL(P.dblSundryRentalExpense8Amount, 0), 'Sundry expense 8'),
        (46, 'RentalExp', ISNULL(P.dblSundryRentalExpense9Amount, 0), 'Sundry expense 9'),
        (47, 'RentalExp', ISNULL(P.dblSundryRentalExpense10Amount, 0), 'Sundry expense 10')
    ) AS V(iSeq, strRole, Amt, strDescription)
    WHERE P.iPayoutID = @iPayoutID AND P.iUserID = @iUserId;

    DELETE FROM @Parts WHERE Amt = 0;

    -- Rental expenses go to their category's account when it has one
    UPDATE P SET iCategoryAccountID = dbo.fnRentalCategoryAccount(@iUserId, C.strCategory)
    FROM @Parts P JOIN dbo.fnRentalExpenseCategories() C ON C.strDescription = P.strDescription
    WHERE P.strRole = 'RentalExp';

    -- B. Balance it: a split that doesn't match the cash received goes to Other Investment Income
    DECLARE @Difference DECIMAL(19,4) = (SELECT ISNULL(SUM(Amt), 0) FROM @Parts);
    IF @Difference <> 0
        INSERT INTO @Parts (iSeq, strRole, Amt, strDescription)
        VALUES (99, 'Other', -@Difference, 'Difference between cash received and the income split');

    IF NOT EXISTS (SELECT 1 FROM @Parts)
        RETURN;

    -- C. Accounts for each role that has an amount
    DECLARE @Accounts TABLE (strRole VARCHAR(20) NOT NULL PRIMARY KEY, iAccountID INT NULL);
    INSERT INTO @Accounts (strRole) SELECT DISTINCT strRole FROM @Parts;
    DECLARE @iAccountID INT;

    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Cash')
    BEGIN
        SET @iAccountID = NULL;
        IF @iTargetAccountID > 0
            -- Only an account of this portfolio or a system account
            SELECT @iAccountID = iAccountID FROM tblChartOfAccounts
            WHERE iAccountID = @iTargetAccountID AND (iUserID = @iUserId OR iUserID = 0);
        ELSE
            SELECT TOP 1 @iAccountID = iAccountID FROM tblChartOfAccounts
            WHERE (iUserID = @iUserId OR iUserID = 0) AND iAccountNumber >= 1100 AND iAccountNumber < 1200
            ORDER BY iUserID DESC, iAccountID;

        IF @iAccountID IS NULL AND ISNULL(@iTargetAccountID, 0) <= 0
            EXEC dbo.uspGetLedgerAccount @iUserId, 1100, 'Cash at Bank', 'Asset', @iAccountID OUTPUT;
        -- THROW (not RAISERROR) so XACT_ABORT rolls back the caller's payout too
        IF @iAccountID IS NULL
            THROW 50001, 'The target account for this payout does not belong to the portfolio.', 1;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Cash';
    END

    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'TFN')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 1400, 'TFN Withholding Credits', 'Asset', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'TFN';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Franking')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 1410, 'Franking Credits Receivable', 'Asset', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Franking';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Foreign')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 1420, 'Foreign Income Tax Offsets', 'Asset', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Foreign';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Interest')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 4100, 'Interest Income', 'Revenue', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Interest';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Dividend')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 4200, 'Dividend Income', 'Revenue', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Dividend';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Trust')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 4300, 'Trust Distribution Income', 'Revenue', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Trust';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Rental')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 4400, 'Rental Income', 'Revenue', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Rental';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'Other')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 4900, 'Other Investment Income', 'Revenue', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'Other';
    END
    IF EXISTS (SELECT 1 FROM @Accounts WHERE strRole = 'RentalExp')
    BEGIN
        EXEC dbo.uspGetLedgerAccount @iUserId, 5400, 'Rental Property Expenses', 'Expense', @iAccountID OUTPUT;
        UPDATE @Accounts SET iAccountID = @iAccountID WHERE strRole = 'RentalExp';
    END

    -- D. Journal header
    DECLARE @dtmDate DATE, @strDescription VARCHAR(500);
    SELECT @dtmDate = ISNULL(CAST(dtmTransactionDate AS DATE), CAST(GETDATE() AS DATE)),
           @strDescription = ISNULL(NULLIF(strComment, ''), 'Payout ' + ISNULL(strStockCode, ''))
    FROM tblPayouts
    WHERE iPayoutID = @iPayoutID AND iUserID = @iUserId;

    IF @iJournalID IS NULL
    BEGIN
        INSERT INTO tblJournal (iUserID, dtmTransactionDate, strDescription, strSourceModule, iSourceID)
        VALUES (@iUserId, @dtmDate, @strDescription, 'Payout', @iPayoutID);
        SET @iJournalID = SCOPE_IDENTITY();
    END
    ELSE
        UPDATE tblJournal
        SET dtmTransactionDate = @dtmDate, strDescription = @strDescription
        WHERE iJournalID = @iJournalID AND iUserID = @iUserId;

    -- E. Lines (a missing account fails the insert, so nothing half-posted is kept)
    INSERT INTO tblJournalLines (iJournalID, iAccountID, dblDebit, dblCredit, strDescription)
    SELECT @iJournalID, COALESCE(P.iCategoryAccountID, A.iAccountID),
           CASE WHEN P.Amt > 0 THEN P.Amt ELSE 0 END,
           CASE WHEN P.Amt < 0 THEN -P.Amt ELSE 0 END,
           P.strDescription
    FROM @Parts P
    JOIN @Accounts A ON A.strRole = P.strRole
    ORDER BY P.iSeq;
END
GO

-- To undo: EXEC uspMoveRentalExpenses @iUserID = <portfolio>, @bBack = 1, @bPreview = 0 for each portfolio that moved,
--   run 2026-10-15-ledger-fixes.sql's uspPostPayoutJournal again, then drop uspMoveRentalExpenses, uspSaveRentalCategoryAccount,
--   fnRentalCategoryAccount, fnRentalExpenseCategories and tblRentalCategoryAccounts.
