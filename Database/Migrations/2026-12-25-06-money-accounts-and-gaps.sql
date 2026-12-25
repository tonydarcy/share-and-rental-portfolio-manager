-- =============================================
-- 2026-12-25-06 Money: bills every so many months, and the cash calendar by account
--   * tblPersonalBills.iEveryMonths: the gap for strFrequency 'EveryNMonths' (24 = every two years).
--   * tblPersonalBills.iCashAccountID: the bank account an item is paid from or into (cash calendar by account).
--   * tblPersonalBills.iToAccountID: with iCashAccountID, makes the item a transfer between two accounts.
--   * uspSavePersonalBill takes the three new values.
-- Run after 2026-12-25-04-money-goals-net-worth.sql. Only adds things. Safe to run twice.
-- =============================================
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.tblSavingsGoals') IS NULL
BEGIN
    RAISERROR('Stopped: run 2026-12-25-04-money-goals-net-worth.sql first. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

IF COL_LENGTH('dbo.tblPersonalBills', 'iEveryMonths') IS NULL
    ALTER TABLE dbo.tblPersonalBills ADD iEveryMonths INT NULL;
IF COL_LENGTH('dbo.tblPersonalBills', 'iCashAccountID') IS NULL
    ALTER TABLE dbo.tblPersonalBills ADD iCashAccountID INT NULL;
IF COL_LENGTH('dbo.tblPersonalBills', 'iToAccountID') IS NULL
    ALTER TABLE dbo.tblPersonalBills ADD iToAccountID INT NULL;
GO

CREATE OR ALTER PROCEDURE dbo.uspSavePersonalBill
    @iUserId        INT,
    @iBillID        INT,                -- 0 adds one
    @strName        NVARCHAR(100),
    @dblAmount      DECIMAL(19,4),
    @strFrequency   VARCHAR(12),
    @dtmDueDate     DATE,
    @iAccountID     INT = NULL,
    @bIsSinkingFund BIT = 0,
    @bIsActive      BIT = 1,
    @bIsIncome      BIT = 0,
    @iEveryMonths   INT = NULL,
    @iCashAccountID INT = NULL,
    @iToAccountID   INT = NULL
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026 (EveryNMonths, cash account and transfers added)
-- Description: Adds or changes one of a portfolio's personal bills, income items or transfers. Returns Result ('Success' or 'Error: ...') and Id.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET @strName = LTRIM(RTRIM(ISNULL(@strName, '')));
    SET @iAccountID = NULLIF(@iAccountID, 0);
    SET @iCashAccountID = NULLIF(@iCashAccountID, 0);
    SET @iToAccountID = NULLIF(@iToAccountID, 0);
    IF @strFrequency <> 'EveryNMonths'
        SET @iEveryMonths = NULL;
    DECLARE @Error VARCHAR(200) = CASE
        WHEN @strName = '' THEN 'Enter a name for the bill.'
        WHEN @dblAmount IS NULL OR @dblAmount <= 0 THEN 'Enter the amount, more than zero.'
        WHEN ISNULL(@strFrequency, '') NOT IN ('Weekly', 'Fortnightly', 'Monthly', 'Quarterly', 'HalfYearly', 'Yearly', 'Once', 'EveryNMonths') THEN 'Choose how often it''s due.'
        WHEN @strFrequency = 'EveryNMonths' AND (@iEveryMonths IS NULL OR @iEveryMonths < 1 OR @iEveryMonths > 120) THEN 'Enter how many months apart it is, 1 to 120.'
        WHEN @dtmDueDate IS NULL THEN 'Enter a due date.'
        WHEN @iToAccountID IS NOT NULL AND @iCashAccountID IS NULL THEN 'Choose the account a transfer comes from.'
        WHEN @iToAccountID = @iCashAccountID THEN 'A transfer needs two different accounts.'
        WHEN EXISTS (SELECT 1 FROM (VALUES (@iAccountID), (@iCashAccountID), (@iToAccountID)) V(id)
                     WHERE V.id IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM tblChartOfAccounts WHERE iAccountID = V.id AND (iUserID = @iUserId OR iUserID = 0))) THEN 'Choose an account from the list.'
        END;
    IF @Error IS NOT NULL
    BEGIN
        SELECT 'Error: ' + @Error AS Result, NULL AS Id;
        RETURN;
    END

    IF ISNULL(@iBillID, 0) = 0
    BEGIN
        INSERT tblPersonalBills (iUserID, strName, dblAmount, strFrequency, dtmDueDate, iAccountID, bIsSinkingFund, bIsActive, bIsIncome,
                                 iEveryMonths, iCashAccountID, iToAccountID)
        VALUES (@iUserId, @strName, @dblAmount, @strFrequency, @dtmDueDate, @iAccountID, ISNULL(@bIsSinkingFund, 0), ISNULL(@bIsActive, 1), ISNULL(@bIsIncome, 0),
                @iEveryMonths, @iCashAccountID, @iToAccountID);
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS Id;
        RETURN;
    END
    UPDATE tblPersonalBills
    SET strName = @strName, dblAmount = @dblAmount, strFrequency = @strFrequency, dtmDueDate = @dtmDueDate, iAccountID = @iAccountID,
        bIsSinkingFund = ISNULL(@bIsSinkingFund, 0), bIsActive = ISNULL(@bIsActive, 1), bIsIncome = ISNULL(@bIsIncome, 0),
        iEveryMonths = @iEveryMonths, iCashAccountID = @iCashAccountID, iToAccountID = @iToAccountID, dtmUpdatedDate = GETDATE()
    WHERE iBillID = @iBillID AND iUserID = @iUserId;
    SELECT CASE WHEN @@ROWCOUNT = 1 THEN 'Success' ELSE 'Error: That bill isn''t in this portfolio.' END AS Result, @iBillID AS Id;
END
GO

SET NOEXEC OFF;
GO
