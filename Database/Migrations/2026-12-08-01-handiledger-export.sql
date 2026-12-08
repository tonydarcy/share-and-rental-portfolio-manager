-- =============================================
-- Migration: HandiLedger 12-column CSV export support
-- Date:      08-Dec-2026
-- Safe to run more than once (idempotent, SQL Server compat level 120).
-- No USE statement: select your database first.
--
-- What it changes:
--   * Widens tblLedgerExportMap.strSystem from VARCHAR(10) to VARCHAR(20) so
--     'HandiLedger' (11 chars) fits alongside 'Xero' and 'MYOB'.
--   * Updates uspSaveLedgerExportMap to accept 'HandiLedger'.
-- =============================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.tblLedgerExportMap', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblLedgerExportMap (
        iMapID       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblLedgerExportMap PRIMARY KEY,
        iUserID      INT NOT NULL,
        strSystem    VARCHAR(20) NOT NULL,   -- Xero, MYOB or HandiLedger
        iAccountID   INT NOT NULL,
        strCode      NVARCHAR(30) NOT NULL,
        strTaxCode   NVARCHAR(50) NULL,
        CONSTRAINT UQ_tblLedgerExportMap UNIQUE (iUserID, strSystem, iAccountID)
    );
END
ELSE IF COL_LENGTH('dbo.tblLedgerExportMap', 'strSystem') < 20
BEGIN
    IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'UQ_tblLedgerExportMap' AND parent_object_id = OBJECT_ID('dbo.tblLedgerExportMap'))
        ALTER TABLE dbo.tblLedgerExportMap DROP CONSTRAINT UQ_tblLedgerExportMap;

    ALTER TABLE dbo.tblLedgerExportMap ALTER COLUMN strSystem VARCHAR(20) NOT NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'UQ_tblLedgerExportMap' AND parent_object_id = OBJECT_ID('dbo.tblLedgerExportMap'))
        ALTER TABLE dbo.tblLedgerExportMap ADD CONSTRAINT UQ_tblLedgerExportMap UNIQUE (iUserID, strSystem, iAccountID);
END
GO

CREATE OR ALTER PROCEDURE dbo.uspSaveLedgerExportMap
    @iUserID    INT,
    @strSystem  VARCHAR(20),
    @iAccountID INT,
    @strCode    NVARCHAR(30),
    @strTaxCode NVARCHAR(50) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @strSystem NOT IN ('Xero', 'MYOB', 'HandiLedger')
    BEGIN
        SELECT 'Choose Xero, MYOB or HandiLedger.';
        RETURN;
    END

    IF NOT EXISTS (SELECT 1 FROM tblChartOfAccounts WHERE iAccountID = @iAccountID AND iUserID IN (0, @iUserID))
    BEGIN
        SELECT 'That account is not in this portfolio.';
        RETURN;
    END

    SET @strCode = LTRIM(RTRIM(ISNULL(@strCode, '')));
    SET @strTaxCode = NULLIF(LTRIM(RTRIM(ISNULL(@strTaxCode, ''))), '');

    IF @strCode = '' AND @strTaxCode IS NULL
        DELETE FROM tblLedgerExportMap WHERE iUserID = @iUserID AND strSystem = @strSystem AND iAccountID = @iAccountID;
    ELSE IF EXISTS (SELECT 1 FROM tblLedgerExportMap WHERE iUserID = @iUserID AND strSystem = @strSystem AND iAccountID = @iAccountID)
        UPDATE tblLedgerExportMap
        SET strCode = @strCode, strTaxCode = @strTaxCode
        WHERE iUserID = @iUserID AND strSystem = @strSystem AND iAccountID = @iAccountID;
    ELSE
        INSERT INTO tblLedgerExportMap (iUserID, strSystem, iAccountID, strCode, strTaxCode)
        VALUES (@iUserID, @strSystem, @iAccountID, @strCode, @strTaxCode);

    SELECT 'Success';
END
GO
