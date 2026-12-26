-- =============================================
-- 2026-12-26-04-health-check-dismissals.sql
-- Health check items can be dismissed with a reason (tblHealthCheckDismissals). An item stays hidden while its key and
-- amount are the same, and comes back when the amount changes. uspDismissHealthIssue and uspRestoreHealthIssue.
-- Safe to run twice. To undo, see the end of this file.
-- =============================================
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.tblHealthCheckDismissals', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblHealthCheckDismissals (
        iDismissalID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblHealthCheckDismissals PRIMARY KEY,
        iUserID      INT NOT NULL,
        strKey       NVARCHAR(400) NOT NULL,
        dblAmount    DECIMAL(19,2) NULL,
        strReason    NVARCHAR(500) NOT NULL,
        strBy        NVARCHAR(200) NULL,
        dtmDismissed DATETIME NOT NULL CONSTRAINT DF_tblHealthCheckDismissals_When DEFAULT (GETDATE())
    );
    CREATE INDEX IX_tblHealthCheckDismissals_User ON dbo.tblHealthCheckDismissals (iUserID);
END
GO

CREATE OR ALTER PROCEDURE dbo.uspDismissHealthIssue
    @iUserID   INT,
    @strKey    NVARCHAR(400),
    @dblAmount DECIMAL(19,2) = NULL,
    @strReason NVARCHAR(500),
    @strBy     NVARCHAR(200) = NULL
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Dismisses a health check item with a reason, replacing any earlier dismissal of it. Returns Result.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    IF NULLIF(LTRIM(RTRIM(@strReason)), '') IS NULL
    BEGIN
        SELECT 'Error: Say why it can be dismissed.' AS Result;
        RETURN;
    END
    IF NOT EXISTS (SELECT 1 FROM dbo.tblUsers WHERE iUserID = @iUserID)
    BEGIN
        SELECT 'Error: That portfolio was not found.' AS Result;
        RETURN;
    END
    BEGIN TRANSACTION;
    DELETE FROM dbo.tblHealthCheckDismissals WHERE iUserID = @iUserID AND strKey = @strKey;
    INSERT INTO dbo.tblHealthCheckDismissals (iUserID, strKey, dblAmount, strReason, strBy)
    VALUES (@iUserID, @strKey, @dblAmount, LTRIM(RTRIM(@strReason)), @strBy);
    COMMIT TRANSACTION;
    SELECT 'Success' AS Result;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspRestoreHealthIssue
    @iUserID INT,
    @strKey  NVARCHAR(400)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Brings a dismissed health check item back. Returns Result.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    DELETE FROM dbo.tblHealthCheckDismissals WHERE iUserID = @iUserID AND strKey = @strKey;
    SELECT 'Success' AS Result;
END
GO

-- To undo:
--   DROP PROCEDURE IF EXISTS dbo.uspRestoreHealthIssue;
--   DROP PROCEDURE IF EXISTS dbo.uspDismissHealthIssue;
--   DROP TABLE IF EXISTS dbo.tblHealthCheckDismissals;
