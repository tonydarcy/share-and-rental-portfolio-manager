-- =============================================
-- 2026-12-25-03 Cash calendar (Money > Cash calendar)
--   * tblPersonalBills.bIsIncome: money coming in (net pay, rent) for the cash calendar, rather than a bill.
--   * tblCashCalendarAccounts: which ledger accounts (bank, offset, savings) make up the calendar's opening cash.
--   * uspSavePersonalBill takes @bIsIncome; uspSaveCashCalendarAccounts saves the account list.
-- Run after 2026-12-25-02-personal-bills.sql. Only adds things. Safe to run twice.
-- =============================================
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.tblPersonalBills', 'U') IS NULL
BEGIN
    RAISERROR('Stopped: run 2026-12-25-02-personal-bills.sql first. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

IF COL_LENGTH('dbo.tblPersonalBills', 'bIsIncome') IS NULL
    ALTER TABLE dbo.tblPersonalBills ADD bIsIncome BIT NOT NULL CONSTRAINT DF_tblPersonalBills_Income DEFAULT (0);
GO

IF OBJECT_ID('dbo.tblCashCalendarAccounts', 'U') IS NULL
    CREATE TABLE dbo.tblCashCalendarAccounts (
        iUserID     INT NOT NULL,
        iAccountID  INT NOT NULL,
        CONSTRAINT PK_tblCashCalendarAccounts PRIMARY KEY (iUserID, iAccountID)
    );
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
    @bIsIncome      BIT = 0
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026 (bIsIncome added)
-- Description: Adds or changes one of a portfolio's personal bills or income items. Returns Result ('Success' or 'Error: ...') and Id.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET @strName = LTRIM(RTRIM(ISNULL(@strName, '')));
    SET @iAccountID = NULLIF(@iAccountID, 0);
    DECLARE @Error VARCHAR(200) = CASE
        WHEN @strName = '' THEN 'Enter a name for the bill.'
        WHEN @dblAmount IS NULL OR @dblAmount <= 0 THEN 'Enter the amount, more than zero.'
        WHEN ISNULL(@strFrequency, '') NOT IN ('Weekly', 'Fortnightly', 'Monthly', 'Quarterly', 'HalfYearly', 'Yearly') THEN 'Choose how often it''s due.'
        WHEN @dtmDueDate IS NULL THEN 'Enter a due date.'
        WHEN @iAccountID IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM tblChartOfAccounts WHERE iAccountID = @iAccountID AND (iUserID = @iUserId OR iUserID = 0)) THEN 'Choose an account from the list.'
        END;
    IF @Error IS NOT NULL
    BEGIN
        SELECT 'Error: ' + @Error AS Result, NULL AS Id;
        RETURN;
    END

    IF ISNULL(@iBillID, 0) = 0
    BEGIN
        INSERT tblPersonalBills (iUserID, strName, dblAmount, strFrequency, dtmDueDate, iAccountID, bIsSinkingFund, bIsActive, bIsIncome)
        VALUES (@iUserId, @strName, @dblAmount, @strFrequency, @dtmDueDate, @iAccountID, ISNULL(@bIsSinkingFund, 0), ISNULL(@bIsActive, 1), ISNULL(@bIsIncome, 0));
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS Id;
        RETURN;
    END
    UPDATE tblPersonalBills
    SET strName = @strName, dblAmount = @dblAmount, strFrequency = @strFrequency, dtmDueDate = @dtmDueDate, iAccountID = @iAccountID,
        bIsSinkingFund = ISNULL(@bIsSinkingFund, 0), bIsActive = ISNULL(@bIsActive, 1), bIsIncome = ISNULL(@bIsIncome, 0), dtmUpdatedDate = GETDATE()
    WHERE iBillID = @iBillID AND iUserID = @iUserId;
    SELECT CASE WHEN @@ROWCOUNT = 1 THEN 'Success' ELSE 'Error: That bill isn''t in this portfolio.' END AS Result, @iBillID AS Id;
END
GO

-- Replaces the portfolio's opening cash accounts with <a id="accountId"/> elements.
CREATE OR ALTER PROCEDURE dbo.uspSaveCashCalendarAccounts
    @iUserId     INT,
    @xmlAccounts XML
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026
-- Description: Saves which of the portfolio's balance sheet accounts make up the cash calendar's opening cash.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    DECLARE @Accounts TABLE (iAccountID INT PRIMARY KEY);
    INSERT @Accounts (iAccountID)
    SELECT DISTINCT X.a.value('@id', 'INT') FROM @xmlAccounts.nodes('/accounts/a') AS X(a);

    IF EXISTS (SELECT 1 FROM @Accounts L WHERE NOT EXISTS (
            SELECT 1 FROM tblChartOfAccounts A WHERE A.iAccountID = L.iAccountID AND (A.iUserID = @iUserId OR A.iUserID = 0)
              AND A.strAccountType IN ('Asset', 'Liability')))
    BEGIN
        SELECT 'Error: Choose bank, savings or card accounts from the list.' AS Result;
        RETURN;
    END

    BEGIN TRANSACTION;
    DELETE FROM tblCashCalendarAccounts WHERE iUserID = @iUserId;
    INSERT tblCashCalendarAccounts (iUserID, iAccountID) SELECT @iUserId, iAccountID FROM @Accounts;
    COMMIT TRANSACTION;
    SELECT 'Success' AS Result;
END
GO

SET NOEXEC OFF;
GO
