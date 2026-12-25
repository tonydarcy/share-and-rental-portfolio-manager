-- =============================================
-- Migration: bank rules can name a bank account and a rental property
-- Date:      25-Dec-2026
-- Run this against your Share Portfolio Manager database before deploying. Safe to run more
-- than once.
--
-- What it changes:
--   * tblAllocationRule: iBankAccountID (only lines imported into that bank account),
--     strPropertyCode and strRentalField (record a rental entry for that property instead of
--     allocating to an account).
--   * uspGetUnallocatedTransactions: also returns each line's bank account (iBankAccountID,
--     strBankAccountName) and import batch (strBatchID), so rules can check the bank account and
--     a bank feed sync can apply rules to its new lines only.
-- =============================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('dbo.tblAllocationRule', 'iBankAccountID') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD iBankAccountID INT NULL;
GO
IF COL_LENGTH('dbo.tblAllocationRule', 'strPropertyCode') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD strPropertyCode NVARCHAR(50) NULL;
GO
IF COL_LENGTH('dbo.tblAllocationRule', 'strRentalField') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD strRentalField VARCHAR(80) NULL;
GO

CREATE OR ALTER PROCEDURE [dbo].[uspGetUnallocatedTransactions]
(
    @iUserId INT
)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026
-- Description: Imported bank lines still in Bank Import Suspense, with the bank
--              account each was imported into (the import journal's other line)
--              and its import batch. Only lines of imported statements.
-- =============================================
BEGIN
    SET NOCOUNT ON;

    DECLARE @SuspenseAccID INT;
    SELECT TOP 1 @SuspenseAccID = iAccountID
    FROM tblChartOfAccounts
    WHERE strAccountName = 'Bank Import Suspense' AND (iUserID = @iUserId OR iUserID = 0)
    ORDER BY iUserID DESC, iAccountID;

    SELECT
        JL.iJournalLineID,
        J.dtmTransactionDate,
        J.strDescription,
        (JL.dblCredit - JL.dblDebit) AS Amount,
        JL.iMatchedJournalID,
        Bank.iAccountID AS iBankAccountID,
        Bank.strAccountName AS strBankAccountName,
        J.strBatchID
    FROM tblJournalLines JL
    INNER JOIN tblJournal J ON JL.iJournalID = J.iJournalID
    OUTER APPLY (
        SELECT TOP 1 B.iAccountID, A.strAccountName
        FROM tblJournalLines B
        INNER JOIN tblChartOfAccounts A ON A.iAccountID = B.iAccountID
        WHERE B.iJournalID = J.iJournalID AND B.iAccountID <> @SuspenseAccID
        ORDER BY B.iJournalLineID
    ) Bank
    WHERE JL.iAccountID = @SuspenseAccID
      AND J.iUserID = @iUserId
      AND J.strSourceModule = 'BankImport'
      AND JL.iMatchedJournalID IS NULL
    ORDER BY J.dtmTransactionDate ASC;
END
GO
