-- =============================================
-- Migration: Term deposits and bonds linked to a ledger account (26-Dec-2026).
-- Safe to run more than once.
--   * tblFixedIncome.iAccountID: the asset account the holding's money sits in (optional; several holdings may share one).
--     The Health check compares the face value held with that account's ledger balance.
--   * uspSetFixedIncomeAccount: sets or clears it.
-- =============================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.tblFixedIncome', 'U') IS NOT NULL AND COL_LENGTH('dbo.tblFixedIncome', 'iAccountID') IS NULL
    ALTER TABLE dbo.tblFixedIncome ADD iAccountID INT NULL;
GO

CREATE OR ALTER PROCEDURE dbo.uspSetFixedIncomeAccount
    @iUserID        INT,
    @iFixedIncomeID INT,
    @iAccountID     INT = NULL -- an asset account of this portfolio; NULL for none
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Sets the ledger asset account a term deposit, bond or hybrid is held in. Returns Result.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.tblFixedIncome WHERE iFixedIncomeID = @iFixedIncomeID AND iUserID = @iUserID)
    BEGIN
        SELECT 'Error: That term deposit or bond isn''t in this portfolio.' AS Result;
        RETURN;
    END
    IF @iAccountID IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.tblChartOfAccounts
        WHERE iAccountID = @iAccountID AND (iUserID = @iUserID OR iUserID = 0) AND strAccountType = 'Asset' AND ISNULL(bIsPostable, 1) = 1)
    BEGIN
        SELECT 'Error: Choose an asset account for the term deposit or bond.' AS Result;
        RETURN;
    END
    UPDATE dbo.tblFixedIncome SET iAccountID = @iAccountID WHERE iFixedIncomeID = @iFixedIncomeID AND iUserID = @iUserID;
    SELECT 'Success' AS Result;
END
GO
