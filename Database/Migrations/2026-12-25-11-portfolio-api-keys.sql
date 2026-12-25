-- =============================================
-- Migration: API keys limited to one portfolio
-- Date:      25-Dec-2026
-- Run this before deploying the build with "Only this portfolio" on the API keys page and the
-- GET /api/portfolios/{id}/balances endpoint. Run it AFTER 2026-10-20-api-keys.sql.
-- Safe to run more than once. Existing keys keep working exactly as before (they reach every portfolio
-- their login can open).
--
-- What it changes:
--   * tblApiKeys.iPortfolioID: when set, the key works on that one portfolio only.
--   * uspAddApiKey takes @iPortfolioId; uspGetApiKeys and uspFindApiKey return it.
-- =============================================
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

IF OBJECT_ID('dbo.tblApiKeys', 'U') IS NULL
BEGIN
    RAISERROR('Stopped: run 2026-10-20-api-keys.sql first. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

IF COL_LENGTH('dbo.tblApiKeys', 'iPortfolioID') IS NULL
    ALTER TABLE dbo.tblApiKeys ADD iPortfolioID INT NULL; -- the one portfolio (tblUsers row) the key may open; NULL = all the login's
GO

CREATE OR ALTER PROCEDURE [dbo].[uspAddApiKey]
(
    @iUserId INT,
    @strName NVARCHAR(100),
    @strKeyPrefix VARCHAR(20),
    @strKeyHash CHAR(64),
    @bReadOnly BIT,
    @iPortfolioId INT = NULL
)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        20-Oct-2026, 25-Dec-2026 (one portfolio only)
-- Description: Saves a new API key for a login (its hash only). The site checks the login can open
--              @iPortfolioId before calling; the key is checked again on every request.
-- =============================================
BEGIN
    SET NOCOUNT ON;

    IF NOT EXISTS (SELECT 1 FROM tblUsers WHERE iUserId = @iUserId)
    BEGIN
        SELECT 'Error: Login not found.' AS Result, CAST(NULL AS INT) AS Id;
        RETURN;
    END
    IF LTRIM(RTRIM(ISNULL(@strName, ''))) = ''
    BEGIN
        SELECT 'Error: Give the key a name.' AS Result, CAST(NULL AS INT) AS Id;
        RETURN;
    END
    IF @iPortfolioId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM tblUsers WHERE iUserId = @iPortfolioId)
    BEGIN
        SELECT 'Error: Portfolio not found.' AS Result, CAST(NULL AS INT) AS Id;
        RETURN;
    END

    INSERT INTO tblApiKeys (iUserID, strName, strKeyPrefix, strKeyHash, bReadOnly, iPortfolioID)
    VALUES (@iUserId, LTRIM(RTRIM(@strName)), @strKeyPrefix, @strKeyHash, ISNULL(@bReadOnly, 0), @iPortfolioId);

    SELECT 'Key Added' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS Id;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspGetApiKeys]
(
    @iUserId INT
)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        20-Oct-2026, 25-Dec-2026 (portfolio)
-- Description: A login's API keys, newest first (never the key itself).
-- =============================================
BEGIN
    SET NOCOUNT ON;

    SELECT K.iApiKeyID, K.strName, K.strKeyPrefix, K.bReadOnly, K.dtmCreatedDate, K.dtmLastUsedDate, K.dtmRevokedDate,
           K.iPortfolioID, P.strEntityName AS PortfolioName
    FROM tblApiKeys K
    LEFT JOIN tblUsers P ON P.iUserId = K.iPortfolioID
    WHERE K.iUserID = @iUserId
    ORDER BY CASE WHEN K.dtmRevokedDate IS NULL THEN 0 ELSE 1 END, K.dtmCreatedDate DESC;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[uspFindApiKey]
(
    @strKeyHash CHAR(64)
)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        20-Oct-2026, 25-Dec-2026 (portfolio)
-- Description: The working (not revoked) key with this hash, if any, and notes
--              when it was last used (at most every five minutes, to save writes).
-- =============================================
BEGIN
    SET NOCOUNT ON;

    DECLARE @iApiKeyID INT;
    SELECT @iApiKeyID = iApiKeyID FROM tblApiKeys WHERE strKeyHash = @strKeyHash AND dtmRevokedDate IS NULL;
    IF @iApiKeyID IS NULL
        RETURN;

    UPDATE tblApiKeys SET dtmLastUsedDate = GETDATE()
    WHERE iApiKeyID = @iApiKeyID
      AND (dtmLastUsedDate IS NULL OR dtmLastUsedDate < DATEADD(MINUTE, -5, GETDATE()));

    SELECT K.iApiKeyID, K.iUserID, K.strName, K.bReadOnly, U.strLoginEmail, K.iPortfolioID
    FROM tblApiKeys K
    JOIN tblUsers U ON U.iUserId = K.iUserID
    WHERE K.iApiKeyID = @iApiKeyID;
END
GO

SET NOEXEC OFF;
GO
