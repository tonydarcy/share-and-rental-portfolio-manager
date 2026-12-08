-- =============================================
-- Migration: BAS snapshots & revision history (for pre-flight omission checks)
-- Date:      08-Dec-2026
-- Safe to run more than once (idempotent, SQL Server compat level 120).
-- No USE statement: select your database first.
--
-- What it changes:
--   * tblBasSnapshots (new): saved BAS snapshots with ATO Document ID (A1),
--     revision number, key summary labels (G1, 1A, 1B, W1, W2, W5, 5A, 7D,
--     8A, 8B, 9) and full label JSON for historical reference and prior-BAS
--     omission checks.
--   * uspSaveBasSnapshot, uspGetBasSnapshots, uspDeleteBasSnapshot (new).
-- =============================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.tblBasSnapshots', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblBasSnapshots (
        iSnapshotID   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblBasSnapshots PRIMARY KEY,
        iUserID       INT NOT NULL,
        dtmPeriodFrom DATE NOT NULL,
        dtmPeriodTo   DATE NOT NULL,
        iRevision     INT NOT NULL CONSTRAINT DF_tblBasSnapshots_Rev DEFAULT (1),
        strDocumentId VARCHAR(40) NULL,
        bCashBasis    BIT NOT NULL CONSTRAINT DF_tblBasSnapshots_Cash DEFAULT (0),
        dblG1         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_G1 DEFAULT (0),
        dbl1A         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_1A DEFAULT (0),
        dbl1B         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_1B DEFAULT (0),
        dblW1         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_W1 DEFAULT (0),
        dblW2         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_W2 DEFAULT (0),
        dblW5         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_W5 DEFAULT (0),
        dbl5A         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_5A DEFAULT (0),
        dbl7D         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_7D DEFAULT (0),
        dbl8A         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_8A DEFAULT (0),
        dbl8B         DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_8B DEFAULT (0),
        dbl9          DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblBasSnapshots_9  DEFAULT (0),
        strLabelsJson NVARCHAR(MAX) NOT NULL CONSTRAINT DF_tblBasSnapshots_Json DEFAULT (N'{}'),
        strNotes      NVARCHAR(500) NULL,
        strSavedBy    NVARCHAR(200) NULL,
        dtmSavedDate  DATETIME NOT NULL CONSTRAINT DF_tblBasSnapshots_Saved DEFAULT (GETDATE())
    );
    CREATE INDEX IX_tblBasSnapshots_UserPeriod ON dbo.tblBasSnapshots (iUserID, dtmPeriodFrom DESC, iRevision DESC);
END
GO

CREATE OR ALTER PROCEDURE dbo.uspSaveBasSnapshot
    @iUserID       INT,
    @dtFrom        DATE,
    @dtTo          DATE,
    @strDocumentId VARCHAR(40) = NULL,
    @bCashBasis    BIT = 0,
    @dblG1         DECIMAL(19,2) = 0,
    @dbl1A         DECIMAL(19,2) = 0,
    @dbl1B         DECIMAL(19,2) = 0,
    @dblW1         DECIMAL(19,2) = 0,
    @dblW2         DECIMAL(19,2) = 0,
    @dblW5         DECIMAL(19,2) = 0,
    @dbl5A         DECIMAL(19,2) = 0,
    @dbl7D         DECIMAL(19,2) = 0,
    @dbl8A         DECIMAL(19,2) = 0,
    @dbl8B         DECIMAL(19,2) = 0,
    @dbl9          DECIMAL(19,2) = 0,
    @strLabelsJson NVARCHAR(MAX) = N'{}',
    @strNotes      NVARCHAR(500) = NULL,
    @strSavedBy    NVARCHAR(200) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @dtFrom IS NULL OR @dtTo IS NULL OR @dtTo < @dtFrom
    BEGIN
        SELECT 'Error: Choose a valid BAS period.' AS Result, CAST(NULL AS INT) AS SnapshotId, CAST(NULL AS INT) AS Revision;
        RETURN;
    END

    SET @strDocumentId = NULLIF(LTRIM(RTRIM(ISNULL(@strDocumentId, ''))), '');
    SET @strNotes = NULLIF(LTRIM(RTRIM(ISNULL(@strNotes, ''))), '');
    SET @strSavedBy = NULLIF(LTRIM(RTRIM(ISNULL(@strSavedBy, ''))), '');

    DECLARE @iRevision INT;
    SELECT @iRevision = ISNULL(MAX(iRevision), 0) + 1
    FROM dbo.tblBasSnapshots
    WHERE iUserID = @iUserID AND dtmPeriodFrom = @dtFrom AND dtmPeriodTo = @dtTo;

    INSERT INTO dbo.tblBasSnapshots (
        iUserID, dtmPeriodFrom, dtmPeriodTo, iRevision, strDocumentId, bCashBasis,
        dblG1, dbl1A, dbl1B, dblW1, dblW2, dblW5, dbl5A, dbl7D, dbl8A, dbl8B, dbl9,
        strLabelsJson, strNotes, strSavedBy
    )
    VALUES (
        @iUserID, @dtFrom, @dtTo, @iRevision, @strDocumentId, @bCashBasis,
        @dblG1, @dbl1A, @dbl1B, @dblW1, @dblW2, @dblW5, @dbl5A, @dbl7D, @dbl8A, @dbl8B, @dbl9,
        ISNULL(@strLabelsJson, N'{}'), @strNotes, @strSavedBy
    );

    SELECT 'Success' AS Result, CAST(SCOPE_IDENTITY() AS INT) AS SnapshotId, @iRevision AS Revision;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspGetBasSnapshots
    @iUserID INT
AS
BEGIN
    SET NOCOUNT ON;
    SELECT iSnapshotID, dtmPeriodFrom, dtmPeriodTo, iRevision, strDocumentId, bCashBasis,
           dblG1, dbl1A, dbl1B, dblW1, dblW2, dblW5, dbl5A, dbl7D, dbl8A, dbl8B, dbl9,
           strLabelsJson, strNotes, strSavedBy, dtmSavedDate
    FROM dbo.tblBasSnapshots
    WHERE iUserID = @iUserID
    ORDER BY dtmPeriodFrom DESC, iRevision DESC, iSnapshotID DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspDeleteBasSnapshot
    @iUserID     INT,
    @iSnapshotID INT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @dtTo DATE;
    SELECT @dtTo = dtmPeriodTo FROM dbo.tblBasSnapshots WHERE iSnapshotID = @iSnapshotID AND iUserID = @iUserID;
    IF @dtTo IS NULL
    BEGIN
        SELECT 'Error: That BAS snapshot was not found in this portfolio.' AS Result;
        RETURN;
    END

    IF dbo.fnLockedTo(@iUserID) >= @dtTo
    BEGIN
        SELECT 'Error: This period is locked, so its BAS snapshot can''t be deleted.' AS Result;
        RETURN;
    END

    DELETE FROM dbo.tblBasSnapshots WHERE iSnapshotID = @iSnapshotID AND iUserID = @iUserID;
    SELECT 'Success' AS Result;
END
GO
