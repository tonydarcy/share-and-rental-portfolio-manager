-- =============================================
-- Migration: Unified global/practice bank allocation rules schema & sync map
-- Date:      10-Dec-2026
-- Safe to run more than once (idempotent, SQL Server compat level 120).
-- No USE statement: select your database first.
--
-- What it changes:
--   * tblAllocationRule: adds strRuleUid, strSupplierAbn, dblPersonalUsePct,
--     dtmUpdatedUtc (parity with EzyAcc bank rules).
--   * tblPracticeAllocationRule: adds strRuleUid, strExternalGlCode,
--     strSupplierAbn, dblPersonalUsePct, dtmUpdatedUtc so global rules sync
--     cleanly and losslessly between Share Portfolio Manager and EzyAcc.
--   * tblPracticeRuleAccountMap (new): maps external GL codes (e.g. EzyAcc /
--     HandiLedger 4-6 digit codes) to SPM account numbers and tax codes per
--     owner login, reused across syncs.
--   * Updates uspGetAllocationRules, uspSaveAllocationRule,
--     uspToggleAllocationRule, uspGetPracticeAllocationRules,
--     uspSavePracticeAllocationRule, uspTogglePracticeAllocationRule.
--   * Adds uspGetPracticeRuleAccountMaps, uspSavePracticeRuleAccountMap,
--     uspDeletePracticeRuleAccountMap.
-- =============================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('dbo.tblAllocationRule', 'strRuleUid') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD strRuleUid VARCHAR(36) NULL;
IF COL_LENGTH('dbo.tblAllocationRule', 'strSupplierAbn') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD strSupplierAbn VARCHAR(20) NULL;
IF COL_LENGTH('dbo.tblAllocationRule', 'dblPersonalUsePct') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD dblPersonalUsePct DECIMAL(5,2) NOT NULL CONSTRAINT DF_tblAllocationRule_PersonalUse DEFAULT (0);
IF COL_LENGTH('dbo.tblAllocationRule', 'dtmUpdatedUtc') IS NULL
    ALTER TABLE dbo.tblAllocationRule ADD dtmUpdatedUtc DATETIME2(0) NOT NULL CONSTRAINT DF_tblAllocationRule_UpdatedUtc DEFAULT (SYSUTCDATETIME());
GO

UPDATE dbo.tblAllocationRule
SET strRuleUid = LOWER(CONVERT(VARCHAR(36), NEWID()))
WHERE strRuleUid IS NULL OR LTRIM(RTRIM(strRuleUid)) = '';
GO

IF COL_LENGTH('dbo.tblPracticeAllocationRule', 'strRuleUid') IS NULL
    ALTER TABLE dbo.tblPracticeAllocationRule ADD strRuleUid VARCHAR(36) NULL;
IF COL_LENGTH('dbo.tblPracticeAllocationRule', 'strExternalGlCode') IS NULL
    ALTER TABLE dbo.tblPracticeAllocationRule ADD strExternalGlCode VARCHAR(20) NULL;
IF COL_LENGTH('dbo.tblPracticeAllocationRule', 'strSupplierAbn') IS NULL
    ALTER TABLE dbo.tblPracticeAllocationRule ADD strSupplierAbn VARCHAR(20) NULL;
IF COL_LENGTH('dbo.tblPracticeAllocationRule', 'dblPersonalUsePct') IS NULL
    ALTER TABLE dbo.tblPracticeAllocationRule ADD dblPersonalUsePct DECIMAL(5,2) NOT NULL CONSTRAINT DF_tblPracticeRule_PersonalUse DEFAULT (0);
IF COL_LENGTH('dbo.tblPracticeAllocationRule', 'dtmUpdatedUtc') IS NULL
    ALTER TABLE dbo.tblPracticeAllocationRule ADD dtmUpdatedUtc DATETIME2(0) NOT NULL CONSTRAINT DF_tblPracticeRule_UpdatedUtc DEFAULT (SYSUTCDATETIME());
GO

UPDATE dbo.tblPracticeAllocationRule
SET strRuleUid = LOWER(CONVERT(VARCHAR(36), NEWID()))
WHERE strRuleUid IS NULL OR LTRIM(RTRIM(strRuleUid)) = '';
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_tblPracticeAllocationRule_Uid'
      AND object_id = OBJECT_ID('dbo.tblPracticeAllocationRule')
)
BEGIN
    CREATE UNIQUE INDEX UX_tblPracticeAllocationRule_Uid
        ON dbo.tblPracticeAllocationRule (iOwnerLoginID, strRuleUid)
        WHERE strRuleUid IS NOT NULL;
END
GO

IF OBJECT_ID('dbo.tblPracticeRuleAccountMap', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblPracticeRuleAccountMap (
        iMapID            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblPracticeRuleAccountMap PRIMARY KEY,
        iOwnerLoginID     INT NOT NULL,
        strExternalGlCode VARCHAR(20) NOT NULL,
        iAccountNumber    INT NOT NULL,
        strAccountName    NVARCHAR(200) NULL,
        strTaxCode        VARCHAR(20) NULL,
        dtmUpdatedUtc     DATETIME2(0) NOT NULL CONSTRAINT DF_tblPracticeRuleAccountMap_Upd DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT UQ_tblPracticeRuleAccountMap UNIQUE (iOwnerLoginID, strExternalGlCode)
    );
    CREATE INDEX IX_tblPracticeRuleAccountMap_Owner
        ON dbo.tblPracticeRuleAccountMap (iOwnerLoginID, iAccountNumber);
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
           R.strRuleUid, R.strSupplierAbn, R.dblPersonalUsePct, R.dtmUpdatedUtc,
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
    @iUserId           INT,
    @iRuleID           INT = NULL,
    @strContains       VARCHAR(200),
    @strDirection      VARCHAR(10),
    @iAccountID        INT,
    @strDescription    VARCHAR(500) = NULL,
    @iSortOrder        INT = NULL,
    @iTaxCodeID        INT = NULL,
    @strContainsAll    NVARCHAR(500) = NULL,
    @strNotContains    NVARCHAR(500) = NULL,
    @dblAmountMin      DECIMAL(19,2) = NULL,
    @dblAmountMax      DECIMAL(19,2) = NULL,
    @bIsActive         BIT = 1,
    @strSupplierAbn    VARCHAR(20) = NULL,
    @dblPersonalUsePct DECIMAL(5,2) = 0,
    @strRuleUid        VARCHAR(36) = NULL
)
AS
BEGIN
    SET NOCOUNT ON;

    SET @strContains    = LTRIM(RTRIM(ISNULL(@strContains, '')));
    SET @strDescription = NULLIF(LTRIM(RTRIM(ISNULL(@strDescription, ''))), '');
    SET @strContainsAll = NULLIF(LTRIM(RTRIM(ISNULL(@strContainsAll, ''))), '');
    SET @strNotContains = NULLIF(LTRIM(RTRIM(ISNULL(@strNotContains, ''))), '');
    SET @strSupplierAbn = NULLIF(LTRIM(RTRIM(ISNULL(@strSupplierAbn, ''))), '');
    SET @strRuleUid     = NULLIF(LOWER(LTRIM(RTRIM(ISNULL(@strRuleUid, '')))), '');
    SET @dblPersonalUsePct = ISNULL(@dblPersonalUsePct, 0);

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

    IF @dblPersonalUsePct < 0 OR @dblPersonalUsePct > 100
    BEGIN
        SELECT 'Error: Personal use percentage must be between 0 and 100.' AS Result, CAST(NULL AS INT) AS RuleId;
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
            strDescription, iSortOrder, iTaxCodeID, dblAmountMin, dblAmountMax, bIsActive,
            strSupplierAbn, dblPersonalUsePct, strRuleUid, dtmUpdatedUtc
        )
        VALUES (
            @iUserId, @strContains, @strContainsAll, @strNotContains, @strDirection, @iAccountID,
            @strDescription,
            ISNULL(@iSortOrder, (SELECT ISNULL(MAX(iSortOrder), 0) + 10 FROM dbo.tblAllocationRule WHERE iUserID = @iUserId)),
            @iTaxCodeID, @dblAmountMin, @dblAmountMax, ISNULL(@bIsActive, 1),
            @strSupplierAbn, @dblPersonalUsePct, ISNULL(@strRuleUid, LOWER(CONVERT(VARCHAR(36), NEWID()))), SYSUTCDATETIME()
        );
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS RuleId;
        RETURN;
    END

    UPDATE dbo.tblAllocationRule
    SET strContains       = @strContains,
        strContainsAll    = @strContainsAll,
        strNotContains    = @strNotContains,
        strDirection      = @strDirection,
        iAccountID        = @iAccountID,
        strDescription    = @strDescription,
        iSortOrder        = ISNULL(@iSortOrder, iSortOrder),
        iTaxCodeID        = @iTaxCodeID,
        dblAmountMin      = @dblAmountMin,
        dblAmountMax      = @dblAmountMax,
        bIsActive         = ISNULL(@bIsActive, 1),
        strSupplierAbn    = @strSupplierAbn,
        dblPersonalUsePct = @dblPersonalUsePct,
        strRuleUid        = ISNULL(@strRuleUid, ISNULL(strRuleUid, LOWER(CONVERT(VARCHAR(36), NEWID())))),
        dtmUpdatedUtc     = SYSUTCDATETIME()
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
    SET bIsActive = @bIsActive,
        dtmUpdatedUtc = SYSUTCDATETIME()
    WHERE iRuleID = @iRuleID AND iUserID = @iUserId;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That rule was not found in this portfolio.' AS Result;
    ELSE
        SELECT 'Success' AS Result;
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
           dblAmountMin, dblAmountMax, iSortOrder, bIsActive, iHitCount, dtmLastUsed,
           strRuleUid, strExternalGlCode, strSupplierAbn, dblPersonalUsePct, dtmUpdatedUtc
    FROM dbo.tblPracticeAllocationRule
    WHERE iOwnerLoginID = @iOwnerLoginID
    ORDER BY iSortOrder, iPracticeRuleID;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspSavePracticeAllocationRule]
(
    @iOwnerLoginID     INT,
    @iPracticeRuleID   INT = NULL,
    @strContains       VARCHAR(200),
    @strDirection      VARCHAR(10),
    @iAccountNumber    INT,
    @strAccountName    NVARCHAR(200) = NULL,
    @strTaxCode        VARCHAR(20) = NULL,
    @strDescription    VARCHAR(500) = NULL,
    @iSortOrder        INT = NULL,
    @strContainsAll    NVARCHAR(500) = NULL,
    @strNotContains    NVARCHAR(500) = NULL,
    @dblAmountMin      DECIMAL(19,2) = NULL,
    @dblAmountMax      DECIMAL(19,2) = NULL,
    @bIsActive         BIT = 1,
    @strExternalGlCode VARCHAR(20) = NULL,
    @strSupplierAbn    VARCHAR(20) = NULL,
    @dblPersonalUsePct DECIMAL(5,2) = 0,
    @strRuleUid        VARCHAR(36) = NULL,
    @dtmUpdatedUtc     DATETIME2(0) = NULL
)
AS
BEGIN
    SET NOCOUNT ON;

    SET @strContains       = LTRIM(RTRIM(ISNULL(@strContains, '')));
    SET @strAccountName    = NULLIF(LTRIM(RTRIM(ISNULL(@strAccountName, ''))), '');
    SET @strTaxCode        = NULLIF(UPPER(LTRIM(RTRIM(ISNULL(@strTaxCode, '')))), '');
    SET @strDescription    = NULLIF(LTRIM(RTRIM(ISNULL(@strDescription, ''))), '');
    SET @strContainsAll    = NULLIF(LTRIM(RTRIM(ISNULL(@strContainsAll, ''))), '');
    SET @strNotContains    = NULLIF(LTRIM(RTRIM(ISNULL(@strNotContains, ''))), '');
    SET @strExternalGlCode = NULLIF(LTRIM(RTRIM(ISNULL(@strExternalGlCode, ''))), '');
    SET @strSupplierAbn    = NULLIF(LTRIM(RTRIM(ISNULL(@strSupplierAbn, ''))), '');
    SET @strRuleUid        = NULLIF(LOWER(LTRIM(RTRIM(ISNULL(@strRuleUid, '')))), '');
    SET @dblPersonalUsePct = ISNULL(@dblPersonalUsePct, 0);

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

    IF @dblPersonalUsePct < 0 OR @dblPersonalUsePct > 100
    BEGIN
        SELECT 'Error: Personal use percentage must be between 0 and 100.' AS Result, CAST(NULL AS INT) AS RuleId;
        RETURN;
    END

    IF @iPracticeRuleID IS NULL
    BEGIN
        INSERT INTO dbo.tblPracticeAllocationRule (
            iOwnerLoginID, strContains, strContainsAll, strNotContains, strDirection,
            iAccountNumber, strAccountName, strTaxCode, strDescription,
            dblAmountMin, dblAmountMax, iSortOrder, bIsActive,
            strExternalGlCode, strSupplierAbn, dblPersonalUsePct, strRuleUid, dtmUpdatedUtc
        )
        VALUES (
            @iOwnerLoginID, @strContains, @strContainsAll, @strNotContains, @strDirection,
            @iAccountNumber, @strAccountName, @strTaxCode, @strDescription,
            @dblAmountMin, @dblAmountMax,
            ISNULL(@iSortOrder, (SELECT ISNULL(MAX(iSortOrder), 90) + 10 FROM dbo.tblPracticeAllocationRule WHERE iOwnerLoginID = @iOwnerLoginID)),
            ISNULL(@bIsActive, 1),
            @strExternalGlCode, @strSupplierAbn, @dblPersonalUsePct,
            ISNULL(@strRuleUid, LOWER(CONVERT(VARCHAR(36), NEWID()))),
            ISNULL(@dtmUpdatedUtc, SYSUTCDATETIME())
        );
        SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS RuleId;
        RETURN;
    END

    UPDATE dbo.tblPracticeAllocationRule
    SET strContains       = @strContains,
        strContainsAll    = @strContainsAll,
        strNotContains    = @strNotContains,
        strDirection      = @strDirection,
        iAccountNumber    = @iAccountNumber,
        strAccountName    = ISNULL(@strAccountName, strAccountName),
        strTaxCode        = @strTaxCode,
        strDescription    = @strDescription,
        dblAmountMin      = @dblAmountMin,
        dblAmountMax      = @dblAmountMax,
        iSortOrder        = ISNULL(@iSortOrder, iSortOrder),
        bIsActive         = ISNULL(@bIsActive, 1),
        strExternalGlCode = ISNULL(@strExternalGlCode, strExternalGlCode),
        strSupplierAbn    = @strSupplierAbn,
        dblPersonalUsePct = @dblPersonalUsePct,
        strRuleUid        = ISNULL(@strRuleUid, ISNULL(strRuleUid, LOWER(CONVERT(VARCHAR(36), NEWID())))),
        dtmUpdatedUtc     = ISNULL(@dtmUpdatedUtc, SYSUTCDATETIME())
    WHERE iPracticeRuleID = @iPracticeRuleID AND iOwnerLoginID = @iOwnerLoginID;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That practice rule was not found.' AS Result, CAST(NULL AS INT) AS RuleId;
    ELSE
        SELECT 'Success' AS Result, @iPracticeRuleID AS RuleId;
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
    SET bIsActive = @bIsActive,
        dtmUpdatedUtc = SYSUTCDATETIME()
    WHERE iPracticeRuleID = @iPracticeRuleID AND iOwnerLoginID = @iOwnerLoginID;

    IF @@ROWCOUNT = 0
        SELECT 'Error: That practice rule was not found.' AS Result;
    ELSE
        SELECT 'Success' AS Result;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspGetPracticeRuleAccountMaps]
(
    @iOwnerLoginID INT
)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT iMapID, iOwnerLoginID, strExternalGlCode, iAccountNumber, strAccountName, strTaxCode, dtmUpdatedUtc
    FROM dbo.tblPracticeRuleAccountMap
    WHERE iOwnerLoginID = @iOwnerLoginID
    ORDER BY strExternalGlCode;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspSavePracticeRuleAccountMap]
(
    @iOwnerLoginID     INT,
    @strExternalGlCode VARCHAR(20),
    @iAccountNumber    INT,
    @strAccountName    NVARCHAR(200) = NULL,
    @strTaxCode        VARCHAR(20) = NULL
)
AS
BEGIN
    SET NOCOUNT ON;

    SET @strExternalGlCode = LTRIM(RTRIM(ISNULL(@strExternalGlCode, '')));
    SET @strAccountName    = NULLIF(LTRIM(RTRIM(ISNULL(@strAccountName, ''))), '');
    SET @strTaxCode        = NULLIF(UPPER(LTRIM(RTRIM(ISNULL(@strTaxCode, '')))), '');

    IF @strExternalGlCode = ''
    BEGIN
        SELECT 'Error: Enter the external GL code to map.' AS Result;
        RETURN;
    END

    IF @iAccountNumber IS NULL OR @iAccountNumber <= 0
    BEGIN
        SELECT 'Error: Choose a valid account number.' AS Result;
        RETURN;
    END

    IF EXISTS (SELECT 1 FROM dbo.tblPracticeRuleAccountMap WHERE iOwnerLoginID = @iOwnerLoginID AND strExternalGlCode = @strExternalGlCode)
    BEGIN
        UPDATE dbo.tblPracticeRuleAccountMap
        SET iAccountNumber = @iAccountNumber,
            strAccountName = ISNULL(@strAccountName, strAccountName),
            strTaxCode     = @strTaxCode,
            dtmUpdatedUtc  = SYSUTCDATETIME()
        WHERE iOwnerLoginID = @iOwnerLoginID AND strExternalGlCode = @strExternalGlCode;
    END
    ELSE
    BEGIN
        INSERT INTO dbo.tblPracticeRuleAccountMap (iOwnerLoginID, strExternalGlCode, iAccountNumber, strAccountName, strTaxCode, dtmUpdatedUtc)
        VALUES (@iOwnerLoginID, @strExternalGlCode, @iAccountNumber, @strAccountName, @strTaxCode, SYSUTCDATETIME());
    END

    SELECT 'Success' AS Result;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspDeletePracticeRuleAccountMap]
(
    @iOwnerLoginID     INT,
    @strExternalGlCode VARCHAR(20)
)
AS
BEGIN
    SET NOCOUNT ON;
    DELETE FROM dbo.tblPracticeRuleAccountMap
    WHERE iOwnerLoginID = @iOwnerLoginID AND strExternalGlCode = LTRIM(RTRIM(ISNULL(@strExternalGlCode, '')));

    IF @@ROWCOUNT = 0
        SELECT 'Error: That account mapping was not found.' AS Result;
    ELSE
        SELECT 'Success' AS Result;
END
GO
