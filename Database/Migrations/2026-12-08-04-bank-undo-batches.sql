-- =============================================
-- Migration: Bank coding & rule undo batches (Web & MCP)
-- Date:      08-Dec-2026
-- Safe to run more than once (idempotent, SQL Server compat level 120).
-- No USE statement: select your database first.
--
-- What it changes:
--   * tblBankUndoBatch (new): one row per bank allocation batch (inline,
--     bulk, rule apply, MCP) or rule change, keyed by strBatchKey.
--   * tblBankUndoItem (new): individual undoable records within a batch.
--   * uspCreateBankUndoBatch, uspAddBankUndoItem, uspGetBankUndoBatches,
--     uspGetBankUndoItems, uspMarkBankUndoItemUndone,
--     uspMarkBankUndoBatchUndone, uspUndoBankAllocation (new).
-- =============================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.tblBankUndoBatch', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblBankUndoBatch (
        iBatchID       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblBankUndoBatch PRIMARY KEY,
        strBatchKey    VARCHAR(40) NOT NULL CONSTRAINT UQ_tblBankUndoBatch_Key UNIQUE,
        iUserID        INT NOT NULL,
        iActorUserID   INT NULL,
        strAction      VARCHAR(30) NOT NULL,
        strSource      VARCHAR(20) NOT NULL CONSTRAINT DF_tblBankUndoBatch_Source DEFAULT ('Web'),
        strSummary     NVARCHAR(300) NOT NULL,
        iItemCount     INT NOT NULL CONSTRAINT DF_tblBankUndoBatch_Count DEFAULT (0),
        bUndone        BIT NOT NULL CONSTRAINT DF_tblBankUndoBatch_Undone DEFAULT (0),
        dtmCreatedDate DATETIME NOT NULL CONSTRAINT DF_tblBankUndoBatch_Created DEFAULT (GETDATE()),
        dtmUndoneDate  DATETIME NULL
    );
    CREATE INDEX IX_tblBankUndoBatch_User ON dbo.tblBankUndoBatch (iUserID, dtmCreatedDate DESC);
END
GO

IF OBJECT_ID('dbo.tblBankUndoItem', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblBankUndoItem (
        iItemID       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblBankUndoItem PRIMARY KEY,
        iBatchID      INT NOT NULL CONSTRAINT FK_tblBankUndoItem_Batch REFERENCES dbo.tblBankUndoBatch (iBatchID) ON DELETE CASCADE,
        iUserID       INT NOT NULL,
        strEntityType VARCHAR(30) NOT NULL,   -- BankAllocation, AllocationRule
        iRecordID     INT NOT NULL,           -- iJournalLineID (suspense) or iRuleID
        iRelatedID    INT NULL,               -- allocation iJournalID for BankAllocation
        strOldJson    NVARCHAR(MAX) NULL,
        strNewJson    NVARCHAR(MAX) NULL,
        bUndone       BIT NOT NULL CONSTRAINT DF_tblBankUndoItem_Undone DEFAULT (0)
    );
    CREATE INDEX IX_tblBankUndoItem_Batch ON dbo.tblBankUndoItem (iBatchID, iItemID);
    CREATE INDEX IX_tblBankUndoItem_User ON dbo.tblBankUndoItem (iUserID);
END
GO

CREATE OR ALTER PROCEDURE dbo.uspCreateBankUndoBatch
    @strBatchKey  VARCHAR(40),
    @iUserID      INT,
    @iActorUserID INT = NULL,
    @strAction    VARCHAR(30),
    @strSource    VARCHAR(20) = 'Web',
    @strSummary   NVARCHAR(300)
AS
BEGIN
    SET NOCOUNT ON;
    INSERT INTO dbo.tblBankUndoBatch (strBatchKey, iUserID, iActorUserID, strAction, strSource, strSummary)
    VALUES (@strBatchKey, @iUserID, @iActorUserID, @strAction, ISNULL(@strSource, 'Web'), LEFT(ISNULL(@strSummary, ''), 300));

    SELECT CAST(SCOPE_IDENTITY() AS INT) AS BatchId;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspAddBankUndoItem
    @iBatchID      INT,
    @iUserID       INT,
    @strEntityType VARCHAR(30),
    @iRecordID     INT,
    @iRelatedID    INT = NULL,
    @strOldJson    NVARCHAR(MAX) = NULL,
    @strNewJson    NVARCHAR(MAX) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    INSERT INTO dbo.tblBankUndoItem (iBatchID, iUserID, strEntityType, iRecordID, iRelatedID, strOldJson, strNewJson)
    VALUES (@iBatchID, @iUserID, @strEntityType, @iRecordID, @iRelatedID, @strOldJson, @strNewJson);

    UPDATE dbo.tblBankUndoBatch
    SET iItemCount = iItemCount + 1
    WHERE iBatchID = @iBatchID AND iUserID = @iUserID;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspGetBankUndoBatches
    @iUserID INT,
    @iLimit  INT = 25
AS
BEGIN
    SET NOCOUNT ON;
    SET @iLimit = CASE WHEN @iLimit IS NULL OR @iLimit < 1 THEN 25 WHEN @iLimit > 100 THEN 100 ELSE @iLimit END;

    SELECT TOP (@iLimit)
           iBatchID, strBatchKey, iUserID, iActorUserID, strAction, strSource,
           strSummary, iItemCount, bUndone, dtmCreatedDate, dtmUndoneDate
    FROM dbo.tblBankUndoBatch
    WHERE iUserID = @iUserID AND iItemCount > 0
    ORDER BY dtmCreatedDate DESC, iBatchID DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspGetBankUndoItems
    @iUserID     INT,
    @strBatchKey VARCHAR(40)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT I.iItemID, I.iBatchID, B.strBatchKey, B.strAction, B.bUndone AS bBatchUndone,
           I.strEntityType, I.iRecordID, I.iRelatedID, I.strOldJson, I.strNewJson, I.bUndone
    FROM dbo.tblBankUndoItem I
    INNER JOIN dbo.tblBankUndoBatch B ON B.iBatchID = I.iBatchID
    WHERE B.iUserID = @iUserID AND B.strBatchKey = @strBatchKey
    ORDER BY I.iItemID DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspMarkBankUndoItemUndone
    @iUserID INT,
    @iItemID INT
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.tblBankUndoItem
    SET bUndone = 1
    WHERE iItemID = @iItemID AND iUserID = @iUserID;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspMarkBankUndoBatchUndone
    @iUserID     INT,
    @strBatchKey VARCHAR(40)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.tblBankUndoBatch
    SET bUndone = 1, dtmUndoneDate = GETDATE()
    WHERE iUserID = @iUserID AND strBatchKey = @strBatchKey;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspUndoBankAllocation
    @iUserID            INT,
    @iSuspenseLineID    INT,
    @iExpectedJournalID INT
AS
-- =============================================
-- Safely undoes one bank allocation (ManualAllocation journal):
--   * Confirms the suspense line still points to @iExpectedJournalID
--     (optimistic concurrency check).
--   * Refuses if the journal is in a locked period or ticked on a
--     bank reconciliation.
--   * Unlinks the suspense line and removes the allocation journal in
--     one transaction, putting the bank line back in Unallocated.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @CurrentMatchedID INT;
    DECLARE @dtJournal DATE;
    DECLARE @strSource VARCHAR(50);

    SELECT @CurrentMatchedID = JL.iMatchedJournalID
    FROM dbo.tblJournalLines JL
    INNER JOIN dbo.tblJournal J ON J.iJournalID = JL.iJournalID
    WHERE JL.iJournalLineID = @iSuspenseLineID AND J.iUserID = @iUserID;

    IF @CurrentMatchedID IS NULL OR @CurrentMatchedID <> @iExpectedJournalID
    BEGIN
        SELECT 'Error: This line has changed since the batch ran.' AS Result;
        RETURN;
    END

    SELECT @dtJournal = dtmTransactionDate, @strSource = strSourceModule
    FROM dbo.tblJournal
    WHERE iJournalID = @iExpectedJournalID AND iUserID = @iUserID;

    IF @dtJournal IS NULL OR ISNULL(@strSource, '') <> 'ManualAllocation'
    BEGIN
        SELECT 'Error: The allocation journal was not found or can''t be undone automatically.' AS Result;
        RETURN;
    END

    IF dbo.fnLockedTo(@iUserID) >= @dtJournal
    BEGIN
        SELECT 'Error: This transaction is in a locked period.' AS Result;
        RETURN;
    END

    IF EXISTS (
        SELECT 1
        FROM dbo.tblBankReconciliationLine RL
        INNER JOIN dbo.tblJournalLines JL ON JL.iJournalLineID = RL.iJournalLineID
        WHERE JL.iJournalID = @iExpectedJournalID
    )
    BEGIN
        SELECT 'Error: This allocation is ticked on a bank reconciliation.' AS Result;
        RETURN;
    END

    BEGIN TRANSACTION;

    UPDATE dbo.tblJournalLines
    SET iMatchedJournalID = NULL
    WHERE iJournalLineID = @iSuspenseLineID AND iMatchedJournalID = @iExpectedJournalID;

    IF @@ROWCOUNT = 0
    BEGIN
        ROLLBACK TRANSACTION;
        SELECT 'Error: This line has changed since the batch ran.' AS Result;
        RETURN;
    END

    DELETE FROM dbo.tblJournalLines WHERE iJournalID = @iExpectedJournalID;
    DELETE FROM dbo.tblJournal WHERE iJournalID = @iExpectedJournalID AND iUserID = @iUserID;

    COMMIT TRANSACTION;
    SELECT 'Success' AS Result;
END
GO
