-- =============================================
-- 2026-12-25-02 Personal bills and sinking funds (Money > Bills and sinking funds)
--   * tblPersonalBills: each regular bill (or sinking fund) with its amount, how often it comes, the date one is due
--     (later due dates are worked out from it) and, optionally, the account it's coded to, to see when it was last paid.
--   * uspSavePersonalBill, uspDeletePersonalBill.
--   * uspGetMenuUsage: HasMoney is also true once a portfolio has a bill, so the Money menu shows.
-- Run after 2026-12-25-01-personal-spending-menu.sql. Only adds things. Safe to run twice.
-- =============================================
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.tblPersonalBills', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblPersonalBills (
        iBillID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblPersonalBills PRIMARY KEY,
        iUserID         INT NOT NULL,
        strName         NVARCHAR(100) NOT NULL,
        dblAmount       DECIMAL(19,4) NOT NULL,          -- each time it's due
        strFrequency    VARCHAR(12) NOT NULL,            -- Weekly, Fortnightly, Monthly, Quarterly, HalfYearly, Yearly
        dtmDueDate      DATE NOT NULL,                   -- one due date; the others step from it by the frequency
        iAccountID      INT NULL,                        -- the account it's coded to, if any
        bIsSinkingFund  BIT NOT NULL CONSTRAINT DF_tblPersonalBills_Sinking DEFAULT (0),
        bIsActive       BIT NOT NULL CONSTRAINT DF_tblPersonalBills_Active DEFAULT (1),
        dtmUpdatedDate  DATETIME NOT NULL CONSTRAINT DF_tblPersonalBills_Updated DEFAULT (GETDATE())
    );
    CREATE INDEX IX_tblPersonalBills_User ON dbo.tblPersonalBills (iUserID);
END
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
    @bIsActive      BIT = 1
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026
-- Description: Adds or changes one of a portfolio's personal bills. Returns Result ('Success' or 'Error: ...') and Id.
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
        INSERT tblPersonalBills (iUserID, strName, dblAmount, strFrequency, dtmDueDate, iAccountID, bIsSinkingFund, bIsActive)
        VALUES (@iUserId, @strName, @dblAmount, @strFrequency, @dtmDueDate, @iAccountID, ISNULL(@bIsSinkingFund, 0), ISNULL(@bIsActive, 1));
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS Id;
        RETURN;
    END
    UPDATE tblPersonalBills
    SET strName = @strName, dblAmount = @dblAmount, strFrequency = @strFrequency, dtmDueDate = @dtmDueDate, iAccountID = @iAccountID,
        bIsSinkingFund = ISNULL(@bIsSinkingFund, 0), bIsActive = ISNULL(@bIsActive, 1), dtmUpdatedDate = GETDATE()
    WHERE iBillID = @iBillID AND iUserID = @iUserId;
    SELECT CASE WHEN @@ROWCOUNT = 1 THEN 'Success' ELSE 'Error: That bill isn''t in this portfolio.' END AS Result, @iBillID AS Id;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspDeletePersonalBill
    @iUserId INT,
    @iBillID INT
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026
-- Description: Deletes one of a portfolio's personal bills. Returns Result.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    DELETE FROM tblPersonalBills WHERE iBillID = @iBillID AND iUserID = @iUserId;
    SELECT CASE WHEN @@ROWCOUNT = 1 THEN 'Success' ELSE 'Error: That bill isn''t in this portfolio.' END AS Result;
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
-- Date:        25-Dec-2026 (HasMoney: personal spending set up, or a personal bill)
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
                  THEN 1 ELSE 0 END AS BIT) AS HasMoney;
END
GO
