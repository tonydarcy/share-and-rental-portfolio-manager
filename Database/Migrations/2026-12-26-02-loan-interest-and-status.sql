-- =============================================
-- 2026-12-26-02-loan-interest-and-status.sql
-- Loans for the rental books:
--   1. Several loans may share one interest account (uspSetLoanAccounts no longer refuses it). Interest is told apart
--      by the loan whose bank line it was coded from, so nothing else changes.
--   2. A loan can be closed: tblLoans.dtmClosed (NULL = open) and iRefinancedToLoanID (the loan that replaced it),
--      set with uspSetLoanStatus. Closing changes no figures; it only hides the loan and quietens the health check.
-- Safe to run twice. No data changes. To undo, see the end of this file.
-- =============================================
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('dbo.tblLoans', 'dtmClosed') IS NULL
    ALTER TABLE dbo.tblLoans ADD dtmClosed DATE NULL;
GO
IF COL_LENGTH('dbo.tblLoans', 'iRefinancedToLoanID') IS NULL
    ALTER TABLE dbo.tblLoans ADD iRefinancedToLoanID INT NULL;
GO

CREATE OR ALTER PROCEDURE dbo.uspSetLoanAccounts
    @iUserID            INT,
    @iLoanID            INT,
    @iAccountID         INT = NULL, -- a liability account of this portfolio; NULL lets the loan's entries make their own
    @iInterestAccountID INT = NULL  -- an expense account; NULL for none. Loans may share one
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        07-Nov-2026
-- Description: Sets the ledger account a loan's balance comes from and its interest account. Returns Result.
-- =============================================
-- Date:        26-Dec-2026
-- Description: Loans may share an interest account (e.g. 6409 Interest on Loans); each loan's interest is read from
--              the bank lines in its own account.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.tblLoans WHERE iLoanID = @iLoanID AND iUserID = @iUserID)
    BEGIN
        SELECT 'Error: That loan isn''t in this portfolio.' AS Result;
        RETURN;
    END
    IF @iAccountID IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.tblChartOfAccounts
        WHERE iAccountID = @iAccountID AND iUserID = @iUserID AND strAccountType = 'Liability' AND ISNULL(bIsPostable, 1) = 1)
    BEGIN
        SELECT 'Error: Choose one of this portfolio''s own liability accounts for the loan.' AS Result;
        RETURN;
    END
    IF @iInterestAccountID IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.tblChartOfAccounts
        WHERE iAccountID = @iInterestAccountID AND (iUserID = @iUserID OR iUserID = 0) AND strAccountType = 'Expense' AND ISNULL(bIsPostable, 1) = 1)
    BEGIN
        SELECT 'Error: Choose an expense account for the loan''s interest.' AS Result;
        RETURN;
    END
    IF @iAccountID IS NOT NULL AND EXISTS (SELECT 1 FROM dbo.tblLoans WITH (UPDLOCK, HOLDLOCK) WHERE iUserID = @iUserID AND iLoanID <> @iLoanID AND iAccountID = @iAccountID)
    BEGIN
        SELECT 'Error: Another loan already uses that ledger account.' AS Result;
        RETURN;
    END
    -- The check above holds its lock until the caller (LoanService.SaveAsync) commits, so two edits can't both link one account
    UPDATE dbo.tblLoans SET iAccountID = @iAccountID, iInterestAccountID = @iInterestAccountID WHERE iLoanID = @iLoanID AND iUserID = @iUserID;
    SELECT 'Success' AS Result;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspSetLoanStatus
    @iUserID             INT,
    @iLoanID             INT,
    @dtmClosed           DATE = NULL, -- NULL reopens the loan
    @iRefinancedToLoanID INT = NULL   -- another loan of this portfolio that replaced it
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Closes or reopens a loan. Changes no journals, so the lock date doesn't apply. Returns Result.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.tblLoans WHERE iLoanID = @iLoanID AND iUserID = @iUserID)
    BEGIN
        SELECT 'Error: That loan isn''t in this portfolio.' AS Result;
        RETURN;
    END
    IF @iRefinancedToLoanID IS NOT NULL AND (@iRefinancedToLoanID = @iLoanID
        OR NOT EXISTS (SELECT 1 FROM dbo.tblLoans WHERE iLoanID = @iRefinancedToLoanID AND iUserID = @iUserID))
    BEGIN
        SELECT 'Error: Choose another loan in this portfolio as the one it was refinanced to.' AS Result;
        RETURN;
    END
    UPDATE dbo.tblLoans SET dtmClosed = @dtmClosed, iRefinancedToLoanID = CASE WHEN @dtmClosed IS NULL THEN NULL ELSE @iRefinancedToLoanID END
    WHERE iLoanID = @iLoanID AND iUserID = @iUserID;
    SELECT 'Success' AS Result;
END
GO

-- To undo (only if no loan has been closed that you want to keep closed):
--   DROP PROCEDURE IF EXISTS dbo.uspSetLoanStatus;
--   ALTER TABLE dbo.tblLoans DROP COLUMN iRefinancedToLoanID;
--   ALTER TABLE dbo.tblLoans DROP COLUMN dtmClosed;
--   and run 2026-11-07-loan-ledger-accounts.sql again for the old uspSetLoanAccounts.
