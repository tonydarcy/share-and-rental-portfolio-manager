-- =============================================
-- Migration: Allocation rules v2 (multi-word include/NOT, amount ranges,
--            active toggle, hit tracking, and practice-wide shared rules)
-- Date:      08-Dec-2026
-- Safe to run more than once (idempotent, SQL Server compat level 120).
-- No USE statement: select your database first.
--
-- What it changes:
--   * tblAllocationRule: adds strContainsAll, strNotContains, dblAmountMin,
--     dblAmountMax, bIsActive, iHitCount, dtmLastUsed.
--   * tblPracticeAllocationRule (new): shared rules belonging to a login
--     (accountant/practice), matched to each portfolio by account number and
--     tax code. Portfolio rules take priority over practice rules.
--   * Updates uspGetAllocationRules, uspSaveAllocationRule.
--   * Adds uspToggleAllocationRule, uspRecordAllocationRuleHit,
--     uspGetPracticeAllocationRules, uspSavePracticeAllocationRule,
--     uspDeletePracticeAllocationRule, uspTogglePracticeAllocationRule.
-- =============================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('dbo.tblAllocationRule', 'strContainsAll') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD strContainsAll NVARCHAR(500) NULL;
IF COL_LENGTH('dbo.tblAllocationRule', 'strNotContains') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD strNotContains NVARCHAR(500) NULL;
IF COL_LENGTH('dbo.tblAllocationRule', 'dblAmountMin') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD dblAmountMin DECIMAL(19,2) NULL;
IF COL_LENGTH('dbo.tblAllocationRule', 'dblAmountMax') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD dblAmountMax DECIMAL(19,2) NULL;
IF COL_LENGTH('dbo.tblAllocationRule', 'bIsActive') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD bIsActive BIT NOT NULL CONSTRAINT DF_tblAllocationRule_Active DEFAULT (1);
IF COL_LENGTH('dbo.tblAllocationRule', 'iHitCount') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD iHitCount INT NOT NULL CONSTRAINT DF_tblAllocationRule_HitCount DEFAULT (0);
IF COL_LENGTH('dbo.tblAllocationRule', 'dtmLastUsed') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD dtmLastUsed DATETIME NULL;
GO

IF OBJECT_ID('dbo.tblPracticeAllocationRule', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblPracticeAllocationRule (
        iPracticeRuleID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblPracticeAllocationRule PRIMARY KEY,
        iOwnerLoginID   INT NOT NULL,
        strContains     VARCHAR(200) NOT NULL,
        strContainsAll  NVARCHAR(500) NULL,
        strNotContains  NVARCHAR(500) NULL,
        strDirection    VARCHAR(10) NOT NULL CONSTRAINT DF_tblPracticeRule_Dir DEFAULT ('Any'),
        iAccountNumber  INT NOT NULL,
        strAccountName  NVARCHAR(200) NULL,
        strTaxCode      VARCHAR(20) NULL,
        strDescription  VARCHAR(500) NULL,
        dblAmountMin    DECIMAL(19,2) NULL,
        dblAmountMax    DECIMAL(19,2) NULL,
        iSortOrder      INT NOT NULL CONSTRAINT DF_tblPracticeRule_Sort DEFAULT (100),
        bIsActive       BIT NOT NULL CONSTRAINT DF_tblPracticeRule_Active DEFAULT (1),
        iHitCount       INT NOT NULL CONSTRAINT DF_tblPracticeRule_Hit DEFAULT (0),
        dtmLastUsed     DATETIME NULL,
        dtmCreatedDate  DATETIME NOT NULL CONSTRAINT DF_tblPracticeRule_Created DEFAULT (GETDATE())
    );
    CREATE INDEX IX_tblPracticeAllocationRule_Owner ON dbo.tblPracticeAllocationRule (iOwnerLoginID, iSortOrder);
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspGetAllocationRules]
(
    @iUserId INT
)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT R.iRuleID, R.strContains, R.strContainsAll, R.strNotContains, R.strDirection,
           R.iAccountID, R.strDescription, R.iSortOrder,
           R.dblAmountMin, R.dblAmountMax, R.bIsActive, R.iHitCount, R.dtmLastUsed,
           A.iAccountNumber, A.strAccountName, R.iTaxCodeID, T.strCode AS strTaxCode
    FROM dbo.tblAllocationRule R
    LEFT JOIN dbo.tblChartOfAccounts A ON A.iAccountID = R.iAccountID
    LEFT JOIN dbo.tblTaxCodes T ON T.iTaxCodeID = R.iTaxCodeID AND T.iUserID = R.iUserID
    WHERE R.iUserID = @iUserId
    ORDER BY R.iSortOrder, R.iRuleID;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspSaveAllocationRule]
(
    @iUserId        INT,
    @iRuleID        INT = NULL,
    @strContains    VARCHAR(200),
    @strDirection   VARCHAR(10),
    @iAccountID     INT,
    @strDescription VARCHAR(500) = NULL,
    @iSortOrder     INT = NULL,
    @iTaxCodeID     INT = NULL,
    @strContainsAll NVARCHAR(500) = NULL,
    @strNotContains NVARCHAR(500) = NULL,
    @dblAmountMin   DECIMAL(19,2) = NULL,
    @dblAmountMax   DECIMAL(19,2) = NULL,
    @bIsActive      BIT = 1
)
AS
BEGIN
    SET NOCOUNT ON;

    SET @strContains    = LTRIM(RTRIM(ISNULL(@strContains, '')));
    SET @strDescription = NULLIF(LTRIM(RTRIM(ISNULL(@strDescription, ''))), '');
    SET @strContainsAll = NULLIF(LTRIM(RTRIM(ISNULL(@strContainsAll, ''))), '');
    SET @strNotContains = NULLIF(LTRIM(RTRIM(ISNULL(@strNotContains, ''))), '');

    IF @strContains = ''
    BEGIN
        SELECT 'Error: Enter the text to look for.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF ISNULL(@strDirection, '') NOT IN ('Any', 'Deposit', 'Withdrawal')
    BEGIN
        SELECT 'Error: Choose deposits, withdrawals or both.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @dblAmountMin IS NOT NULL AND @dblAmountMin < 0
    BEGIN
        SELECT 'Error: Minimum amount can''t be negative.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @dblAmountMax IS NOT NULL AND @dblAmountMax < 0
    BEGIN
        SELECT 'Error: Maximum amount can''t be negative.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @dblAmountMin IS NOT NULL AND @dblAmountMax IS NOT NULL AND @dblAmountMin > @dblAmountMax
    BEGIN
        SELECT 'Error: Minimum amount can''t be greater than maximum amount.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF NOT EXISTS (SELECT 1 FROM dbo.tblChartOfAccounts
                   WHERE iAccountID = @iAccountID AND (iUserID = @iUserId OR iUserID = 0)
                     AND ISNULL(bIsPostable, 1) = 1 AND strAccountName <> 'Bank Import Suspense')
    BEGIN
        SELECT 'Error: Choose an account from the list.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @iTaxCodeID IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.tblTaxCodes WHERE iTaxCodeID = @iTaxCodeID AND iUserID = @iUserId)
    BEGIN
        SELECT 'Error: Choose a tax code from the list.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @iRuleID IS NULL
    BEGIN
        INSERT INTO dbo.tblAllocationRule (
            iUserID, strContains, strContainsAll, strNotContains, strDirection, iAccountID,
            strDescription, iSortOrder, iTaxCodeID, dblAmountMin, dblAmountMax, bIsActive
        )
        VALUES (
            @iUserId, @strContains, @strContainsAll, @strNotContains, @strDirection, @iAccountID,
            @strDescription,
            ISNULL(@iSortOrder, (SELECT ISNULL(MAX(iSortOrder), 0) + 10 FROM dbo.tblAllocationRule WHERE iUserID = @iUserId)),
            @iTaxCodeID, @dblAmountMin, @dblAmountMax, ISNULL(@bIsActive, 1)
        );
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS RuleId;
        RETURN;
    END

    UPDATE dbo.tblAllocationRule
    SET strContains    = @strContains,
        strContainsAll = @strContainsAll,
        strNotContains = @strNotContains,
        strDirection   = @strDirection,
        iAccountID     = @iAccountID,
        strDescription = @strDescription,
        iSortOrder     = ISNULL(@iSortOrder, iSortOrder),
        iTaxCodeID     = @iTaxCodeID,
        dblAmountMin   = @dblAmountMin,
        dblAmountMax   = @dblAmountMax,
        bIsActive      = ISNULL(@bIsActive, 1)
    WHERE iRuleID = @iRuleID AND iUserID = @iUserId;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That rule was not found in this portfolio.' AS Result, CAST(NULL AS INT) AS RuleId;
    ELSE
        SELECT 'Success' AS Result, @iRuleID AS RuleId;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspToggleAllocationRule]
(
    @iUserId   INT,
    @iRuleID   INT,
    @bIsActive BIT
)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.tblAllocationRule
    SET bIsActive = @bIsActive
    WHERE iRuleID = @iRuleID AND iUserID = @iUserId;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That rule was not found in this portfolio.' AS Result;
    ELSE
        SELECT 'Success' AS Result;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspRecordAllocationRuleHit]
(
    @bIsPractice BIT,
    @iOwnerId    INT,
    @iRuleID     INT
)
AS
BEGIN
    SET NOCOUNT ON;
    IF @bIsPractice = 1
        UPDATE dbo.tblPracticeAllocationRule
        SET iHitCount = iHitCount + 1, dtmLastUsed = GETDATE()
        WHERE iPracticeRuleID = @iRuleID AND iOwnerLoginID = @iOwnerId;
    ELSE
        UPDATE dbo.tblAllocationRule
        SET iHitCount = iHitCount + 1, dtmLastUsed = GETDATE()
        WHERE iRuleID = @iRuleID AND iUserID = @iOwnerId;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspGetPracticeAllocationRules]
(
    @iOwnerLoginID INT
)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT iPracticeRuleID, iOwnerLoginID, strContains, strContainsAll, strNotContains,
           strDirection, iAccountNumber, strAccountName, strTaxCode, strDescription,
           dblAmountMin, dblAmountMax, iSortOrder, bIsActive, iHitCount, dtmLastUsed
    FROM dbo.tblPracticeAllocationRule
    WHERE iOwnerLoginID = @iOwnerLoginID
    ORDER BY iSortOrder, iPracticeRuleID;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspSavePracticeAllocationRule]
(
    @iOwnerLoginID   INT,
    @iPracticeRuleID INT = NULL,
    @strContains     VARCHAR(200),
    @strDirection    VARCHAR(10),
    @iAccountNumber  INT,
    @strAccountName  NVARCHAR(200) = NULL,
    @strTaxCode      VARCHAR(20) = NULL,
    @strDescription  VARCHAR(500) = NULL,
    @iSortOrder      INT = NULL,
    @strContainsAll  NVARCHAR(500) = NULL,
    @strNotContains  NVARCHAR(500) = NULL,
    @dblAmountMin    DECIMAL(19,2) = NULL,
    @dblAmountMax    DECIMAL(19,2) = NULL,
    @bIsActive       BIT = 1
)
AS
BEGIN
    SET NOCOUNT ON;

    SET @strContains    = LTRIM(RTRIM(ISNULL(@strContains, '')));
    SET @strAccountName = NULLIF(LTRIM(RTRIM(ISNULL(@strAccountName, ''))), '');
    SET @strTaxCode     = NULLIF(UPPER(LTRIM(RTRIM(ISNULL(@strTaxCode, '')))), '');
    SET @strDescription = NULLIF(LTRIM(RTRIM(ISNULL(@strDescription, ''))), '');
    SET @strContainsAll = NULLIF(LTRIM(RTRIM(ISNULL(@strContainsAll, ''))), '');
    SET @strNotContains = NULLIF(LTRIM(RTRIM(ISNULL(@strNotContains, ''))), '');

    IF @strContains = ''
    BEGIN
        SELECT 'Error: Enter the text to look for.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF ISNULL(@strDirection, '') NOT IN ('Any', 'Deposit', 'Withdrawal')
    BEGIN
        SELECT 'Error: Choose deposits, withdrawals or both.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @iAccountNumber IS NULL OR @iAccountNumber <= 0
    BEGIN
        SELECT 'Error: Choose an account from the list.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @dblAmountMin IS NOT NULL AND @dblAmountMin < 0
    BEGIN
        SELECT 'Error: Minimum amount can''t be negative.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @dblAmountMax IS NOT NULL AND @dblAmountMax < 0
    BEGIN
        SELECT 'Error: Maximum amount can''t be negative.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @dblAmountMin IS NOT NULL AND @dblAmountMax IS NOT NULL AND @dblAmountMin > @dblAmountMax
    BEGIN
        SELECT 'Error: Minimum amount can''t be greater than maximum amount.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @iPracticeRuleID IS NULL
    BEGIN
        INSERT INTO dbo.tblPracticeAllocationRule (
            iOwnerLoginID, strContains, strContainsAll, strNotContains, strDirection,
            iAccountNumber, strAccountName, strTaxCode, strDescription,
            dblAmountMin, dblAmountMax, iSortOrder, bIsActive
        )
        VALUES (
            @iOwnerLoginID, @strContains, @strContainsAll, @strNotContains, @strDirection,
            @iAccountNumber, @strAccountName, @strTaxCode, @strDescription,
            @dblAmountMin, @dblAmountMax,
            ISNULL(@iSortOrder, (SELECT ISNULL(MAX(iSortOrder), 90) + 10 FROM dbo.tblPracticeAllocationRule WHERE iOwnerLoginID = @iOwnerLoginID)),
            ISNULL(@bIsActive, 1)
        );
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS RuleId;
        RETURN;
    END

    UPDATE dbo.tblPracticeAllocationRule
    SET strContains    = @strContains,
        strContainsAll = @strContainsAll,
        strNotContains = @strNotContains,
        strDirection   = @strDirection,
        iAccountNumber = @iAccountNumber,
        strAccountName = ISNULL(@strAccountName, strAccountName),
        strTaxCode     = @strTaxCode,
        strDescription = @strDescription,
        dblAmountMin   = @dblAmountMin,
        dblAmountMax   = @dblAmountMax,
        iSortOrder     = ISNULL(@iSortOrder, iSortOrder),
        bIsActive      = ISNULL(@bIsActive, 1)
    WHERE iPracticeRuleID = @iPracticeRuleID AND iOwnerLoginID = @iOwnerLoginID;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That practice rule was not found.' AS Result, CAST(NULL AS INT) AS RuleId;
    ELSE
        SELECT 'Success' AS Result, @iPracticeRuleID AS RuleId;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspDeletePracticeAllocationRule]
(
    @iOwnerLoginID   INT,
    @iPracticeRuleID INT
)
AS
BEGIN
    SET NOCOUNT ON;
    DELETE FROM dbo.tblPracticeAllocationRule
    WHERE iPracticeRuleID = @iPracticeRuleID AND iOwnerLoginID = @iOwnerLoginID;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That practice rule was not found.' AS Result;
    ELSE
        SELECT 'Success' AS Result;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspTogglePracticeAllocationRule]
(
    @iOwnerLoginID   INT,
    @iPracticeRuleID INT,
    @bIsActive       BIT
)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.tblPracticeAllocationRule
    SET bIsActive = @bIsActive
    WHERE iPracticeRuleID = @iPracticeRuleID AND iOwnerLoginID = @iOwnerLoginID;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That practice rule was not found.' AS Result;
    ELSE
        SELECT 'Success' AS Result;
END
GO
