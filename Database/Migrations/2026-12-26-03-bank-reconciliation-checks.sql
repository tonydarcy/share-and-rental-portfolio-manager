-- =============================================
-- 2026-12-26-03-bank-reconciliation-checks.sql
-- Bank reconciliations that notice later changes:
--   1. tblBankReconciliationLine keeps the date and amount each line had when it was ticked (dtmDate, dblAmount),
--      filled by trigger trgBankReconciliationLineSnapshot, so a ticked line that is later deleted, re-dated or
--      changed can be named. Existing ticked lines are filled from their current values.
--   2. tblBankReconciliation.strCompletedBy records who finished it (uspSetBankReconciliationUser).
-- Safe to run twice. To undo, see the end of this file.
-- =============================================
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('dbo.tblBankReconciliationLine', 'dblAmount') IS NULL
    ALTER TABLE dbo.tblBankReconciliationLine ADD dblAmount DECIMAL(19,4) NULL;
GO
IF COL_LENGTH('dbo.tblBankReconciliationLine', 'dtmDate') IS NULL
    ALTER TABLE dbo.tblBankReconciliationLine ADD dtmDate DATE NULL;
GO
IF COL_LENGTH('dbo.tblBankReconciliation', 'strCompletedBy') IS NULL
    ALTER TABLE dbo.tblBankReconciliation ADD strCompletedBy NVARCHAR(200) NULL;
GO

-- Lines ticked before this migration: their values now
UPDATE RL SET dblAmount = ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0), dtmDate = J.dtmTransactionDate
FROM dbo.tblBankReconciliationLine RL
JOIN dbo.tblJournalLines L ON L.iJournalLineID = RL.iJournalLineID
JOIN dbo.tblJournal J ON J.iJournalID = L.iJournalID
WHERE RL.dblAmount IS NULL;
GO

CREATE OR ALTER TRIGGER dbo.trgBankReconciliationLineSnapshot ON dbo.tblBankReconciliationLine
AFTER INSERT
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Keeps each ticked line's date and amount as they were when ticked, so the reconciliation can tell
--              when one is later deleted or changed.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    UPDATE RL SET dblAmount = ISNULL(L.dblDebit, 0) - ISNULL(L.dblCredit, 0), dtmDate = J.dtmTransactionDate
    FROM dbo.tblBankReconciliationLine RL
    JOIN inserted I ON I.iJournalLineID = RL.iJournalLineID
    JOIN dbo.tblJournalLines L ON L.iJournalLineID = RL.iJournalLineID
    JOIN dbo.tblJournal J ON J.iJournalID = L.iJournalID;
END
GO

CREATE OR ALTER PROCEDURE dbo.uspSetBankReconciliationUser
    @iUserID           INT,
    @iReconciliationID INT,
    @strCompletedBy    NVARCHAR(200)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        26-Dec-2026
-- Description: Records who finished a reconciliation. Returns Result.
-- =============================================
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.tblBankReconciliation SET strCompletedBy = LEFT(@strCompletedBy, 200)
    WHERE iReconciliationID = @iReconciliationID AND iUserID = @iUserID AND dtmCompletedDate IS NOT NULL;
    IF @@ROWCOUNT = 0
        SELECT 'Error: That finished reconciliation was not found in this portfolio.' AS Result;
    ELSE
        SELECT 'Success' AS Result;
END
GO

-- To undo:
--   DROP PROCEDURE IF EXISTS dbo.uspSetBankReconciliationUser;
--   DROP TRIGGER IF EXISTS dbo.trgBankReconciliationLineSnapshot;
--   ALTER TABLE dbo.tblBankReconciliation DROP COLUMN strCompletedBy;
--   ALTER TABLE dbo.tblBankReconciliationLine DROP COLUMN dtmDate, dblAmount;
