-- =============================================
-- 2026-12-25-04 Money: one-off cash calendar items, savings goals and net worth history
--   * uspSavePersonalBill accepts strFrequency 'Once' (a one-off amount in or out on the cash calendar).
--   * tblSavingsGoals + uspSaveSavingsGoal, uspDeleteSavingsGoal (Money > Savings goals).
--   * tblNetWorthSnapshots, tblNetWorthLines + uspSaveNetWorthSnapshot, uspDeleteNetWorthSnapshot (Money > Net worth).
--   * uspGetMenuUsage: HasMoney is also true once a portfolio has a goal or a net worth snapshot.
-- Run after 2026-12-25-03-cash-calendar.sql. Only adds things. Safe to run twice.
-- =============================================
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF COL_LENGTH('dbo.tblPersonalBills', 'bIsIncome') IS NULL
BEGIN
    RAISERROR('Stopped: run 2026-12-25-03-cash-calendar.sql first. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.tblSavingsGoals', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblSavingsGoals (
        iGoalID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblSavingsGoals PRIMARY KEY,
        iUserID         INT NOT NULL,
        strName         NVARCHAR(100) NOT NULL,
        dblTarget       DECIMAL(19,4) NOT NULL,
        dblSaved        DECIMAL(19,4) NOT NULL CONSTRAINT DF_tblSavingsGoals_Saved DEFAULT (0),  -- used when no account is linked
        iAccountID      INT NULL,                        -- a savings account whose balance is the amount saved
        dblWeekly       DECIMAL(19,4) NOT NULL CONSTRAINT DF_tblSavingsGoals_Weekly DEFAULT (0),
        dtmTargetDate   DATE NULL,
        iSortOrder      INT NOT NULL CONSTRAINT DF_tblSavingsGoals_Sort DEFAULT (0),
        dtmUpdatedDate  DATETIME NOT NULL CONSTRAINT DF_tblSavingsGoals_Updated DEFAULT (GETDATE())
    );
    CREATE INDEX IX_tblSavingsGoals_User ON dbo.tblSavingsGoals (iUserID);
END
GO

IF OBJECT_ID('dbo.tblNetWorthSnapshots', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblNetWorthSnapshots (
        iSnapshotID     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblNetWorthSnapshots PRIMARY KEY,
        iUserID         INT NOT NULL,
        dtmDate         DATE NOT NULL,
        strNote         NVARCHAR(200) NULL,
        dtmUpdatedDate  DATETIME NOT NULL CONSTRAINT DF_tblNetWorthSnapshots_Updated DEFAULT (GETDATE())
    );
    CREATE UNIQUE INDEX UX_tblNetWorthSnapshots_UserDate ON dbo.tblNetWorthSnapshots (iUserID, dtmDate);
END
GO

IF OBJECT_ID('dbo.tblNetWorthLines', 'U') IS NULL
    CREATE TABLE dbo.tblNetWorthLines (
        iSnapshotID  INT NOT NULL CONSTRAINT FK_tblNetWorthLines_Snapshot REFERENCES dbo.tblNetWorthSnapshots (iSnapshotID) ON DELETE CASCADE,
        iLine        INT NOT NULL,
        strName      NVARCHAR(100) NOT NULL,
        strKind      VARCHAR(10) NOT NULL,               -- Asset or Liability
        dblAmount    DECIMAL(19,4) NOT NULL,             -- positive; a liability is taken off
        CONSTRAINT PK_tblNetWorthLines PRIMARY KEY (iSnapshotID, iLine)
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
-- Date:        25-Dec-2026 (bIsIncome added; 'Once' allowed)
-- Description: Adds or changes one of a portfolio's personal bills or income items. Returns Result ('Success' or 'Error: ...') and Id.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET @strName = LTRIM(RTRIM(ISNULL(@strName, '')));
    SET @iAccountID = NULLIF(@iAccountID, 0);
    DECLARE @Error VARCHAR(200) = CASE
        WHEN @strName = '' THEN 'Enter a name for the bill.'
        WHEN @dblAmount IS NULL OR @dblAmount <= 0 THEN 'Enter the amount, more than zero.'
        WHEN ISNULL(@strFrequency, '') NOT IN ('Weekly', 'Fortnightly', 'Monthly', 'Quarterly', 'HalfYearly', 'Yearly', 'Once') THEN 'Choose how often it''s due.'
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

CREATE OR ALTER PROCEDURE dbo.uspSaveSavingsGoal
    @iUserId        INT,
    @iGoalID        INT,                -- 0 adds one
    @strName        NVARCHAR(100),
    @dblTarget      DECIMAL(19,4),
    @dblSaved       DECIMAL(19,4) = 0,
    @iAccountID     INT = NULL,
    @dblWeekly      DECIMAL(19,4) = 0,
    @dtmTargetDate  DATE = NULL
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026
-- Description: Adds or changes one of a portfolio's savings goals. Returns Result and Id.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET @strName = LTRIM(RTRIM(ISNULL(@strName, '')));
    SET @iAccountID = NULLIF(@iAccountID, 0);
    DECLARE @Error VARCHAR(200) = CASE
        WHEN @strName = '' THEN 'Enter a name for the goal.'
        WHEN @dblTarget IS NULL OR @dblTarget <= 0 THEN 'Enter the target, more than zero.'
        WHEN ISNULL(@dblSaved, 0) < 0 OR ISNULL(@dblWeekly, 0) < 0 THEN 'Amounts can''t be negative.'
        WHEN @iAccountID IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM tblChartOfAccounts WHERE iAccountID = @iAccountID AND (iUserID = @iUserId OR iUserID = 0)) THEN 'Choose an account from the list.'
        END;
    IF @Error IS NOT NULL
    BEGIN
        SELECT 'Error: ' + @Error AS Result, NULL AS Id;
        RETURN;
    END

    IF ISNULL(@iGoalID, 0) = 0
    BEGIN
        INSERT tblSavingsGoals (iUserID, strName, dblTarget, dblSaved, iAccountID, dblWeekly, dtmTargetDate)
        VALUES (@iUserId, @strName, @dblTarget, ISNULL(@dblSaved, 0), @iAccountID, ISNULL(@dblWeekly, 0), @dtmTargetDate);
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS Id;
        RETURN;
    END
    UPDATE tblSavingsGoals
    SET strName = @strName, dblTarget = @dblTarget, dblSaved = ISNULL(@dblSaved, 0), iAccountID = @iAccountID,
        dblWeekly = ISNULL(@dblWeekly, 0), dtmTargetDate = @dtmTargetDate, dtmUpdatedDate = GETDATE()
    WHERE iGoalID = @iGoalID AND iUserID = @iUserId;
    SELECT CASE WHEN @@ROWCOUNT = 1 THEN 'Success' ELSE 'Error: That goal isn''t in this portfolio.' END AS Result, @iGoalID AS Id;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspDeleteSavingsGoal
    @iUserId INT,
    @iGoalID INT
AS
BEGIN
    SET NOCOUNT ON;
    DELETE FROM tblSavingsGoals WHERE iGoalID = @iGoalID AND iUserID = @iUserId;
    SELECT CASE WHEN @@ROWCOUNT = 1 THEN 'Success' ELSE 'Error: That goal isn''t in this portfolio.' END AS Result;
END
GO

-- Saves the snapshot for a date (replacing any already on that date) with
-- <lines><l n="name" k="Asset|Liability" v="amount"/></lines>.
CREATE OR ALTER PROCEDURE dbo.uspSaveNetWorthSnapshot
    @iUserId  INT,
    @dtmDate  DATE,
    @strNote  NVARCHAR(200) = NULL,
    @xmlLines XML
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026
-- Description: Saves a net worth snapshot. Returns Result and Id.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    DECLARE @Lines TABLE (iLine INT IDENTITY(1,1), strName NVARCHAR(100), strKind VARCHAR(10), dblAmount DECIMAL(19,4));
    INSERT @Lines (strName, strKind, dblAmount)
    SELECT LTRIM(RTRIM(X.l.value('@n', 'NVARCHAR(100)'))), X.l.value('@k', 'VARCHAR(10)'), X.l.value('@v', 'DECIMAL(19,4)')
    FROM @xmlLines.nodes('/lines/l') AS X(l);
    DELETE FROM @Lines WHERE ISNULL(dblAmount, 0) = 0 OR ISNULL(strName, '') = '';

    IF @dtmDate IS NULL OR NOT EXISTS (SELECT 1 FROM @Lines)
       OR EXISTS (SELECT 1 FROM @Lines WHERE strKind NOT IN ('Asset', 'Liability') OR dblAmount < 0)
    BEGIN
        SELECT 'Error: Enter a date and at least one amount (no negative amounts: put debts under what you owe).' AS Result, NULL AS Id;
        RETURN;
    END

    BEGIN TRANSACTION;
    DECLARE @id INT = (SELECT iSnapshotID FROM tblNetWorthSnapshots WHERE iUserID = @iUserId AND dtmDate = @dtmDate);
    IF @id IS NULL
    BEGIN
        INSERT tblNetWorthSnapshots (iUserID, dtmDate, strNote) VALUES (@iUserId, @dtmDate, NULLIF(LTRIM(RTRIM(@strNote)), ''));
        SET @id = CAST(SCOPE_IDENTITY() AS INT);
    END
    ELSE
    BEGIN
        UPDATE tblNetWorthSnapshots SET strNote = NULLIF(LTRIM(RTRIM(@strNote)), ''), dtmUpdatedDate = GETDATE() WHERE iSnapshotID = @id;
        DELETE FROM tblNetWorthLines WHERE iSnapshotID = @id;
    END
    INSERT tblNetWorthLines (iSnapshotID, iLine, strName, strKind, dblAmount) SELECT @id, iLine, strName, strKind, dblAmount FROM @Lines;
    COMMIT TRANSACTION;
    SELECT 'Success' AS Result, @id AS Id;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspDeleteNetWorthSnapshot
    @iUserId     INT,
    @iSnapshotID INT
AS
BEGIN
    SET NOCOUNT ON;
    DELETE FROM tblNetWorthSnapshots WHERE iSnapshotID = @iSnapshotID AND iUserID = @iUserId;
    SELECT CASE WHEN @@ROWCOUNT = 1 THEN 'Success' ELSE 'Error: That snapshot isn''t in this portfolio.' END AS Result;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspGetMenuUsage]
(
    @iUserId INT,
    @iPortfolioId INT
)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026 (HasMoney: personal spending, a bill, a goal or a net worth snapshot)
-- Description: What the top menu needs for a login looking at a portfolio. Read only.
-- =============================================
BEGIN
    SET NOCOUNT ON;

    SELECT
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblInvoices WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblBills WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblQuotesOrders WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblInventoryItems WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblFixedAssets WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblExpenseClaims WHERE iUserID = @iPortfolioId)
                  THEN 1 ELSE 0 END AS BIT) AS HasBusiness,
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblRentalProperties WHERE iUserID = @iPortfolioId)
                  THEN 1 ELSE 0 END AS BIT) AS HasProperty,
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblPracticeDetails WHERE iUserID = @iUserId)
                  THEN 1 ELSE 0 END AS BIT) AS HasPracticeDetails,
        (SELECT strEntityType FROM dbo.tblUsers WHERE iUserID = @iPortfolioId) AS EntityType,
        (SELECT strMenuAreas FROM dbo.tblUsers WHERE iUserID = @iPortfolioId) AS PortfolioChoices,
        (SELECT strMenuAreas FROM dbo.tblUsers WHERE iUserID = @iUserId) AS LoginChoices,
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblChartOfAccounts
                               WHERE iUserID = @iPortfolioId AND iAccountNumber = 3900 AND strAccountType = 'Equity')
                    OR EXISTS (SELECT 1 FROM dbo.tblPersonalBills WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblSavingsGoals WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblNetWorthSnapshots WHERE iUserID = @iPortfolioId)
                  THEN 1 ELSE 0 END AS BIT) AS HasMoney;
END
GO

SET NOEXEC OFF;
GO
