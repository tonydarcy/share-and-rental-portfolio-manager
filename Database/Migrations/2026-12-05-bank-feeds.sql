-- =============================================
-- Bank feeds through Redbark (Bank > Bank feeds page)
-- Author:      Tony Darcy & Claude
-- Date:        05-Dec-2026
-- Safe to run more than once.
--   tblBankFeedConnection   one row per portfolio: the user's own Redbark API key (encrypted) and settings
--   tblBankFeedAccount      each Redbark bank account and the ledger bank account it feeds (NULL = not linked)
--   tblBankFeedTransaction  every Redbark transaction already imported, so none is added twice. A row whose
--                           import batch has been deleted is forgotten, so deleting a batch lets it come back.
-- Imported lines go through uspAddBankImportJournal, the same proc as a bank statement file.
-- =============================================

IF OBJECT_ID('dbo.tblBankFeedConnection', 'U') IS NULL
CREATE TABLE dbo.tblBankFeedConnection
(
    iUserId             INT            NOT NULL CONSTRAINT PK_tblBankFeedConnection PRIMARY KEY, -- the portfolio
    strProvider         VARCHAR(20)    NOT NULL CONSTRAINT DF_tblBankFeedConnection_Provider DEFAULT ('Redbark'),
    strApiKeyProtected  NVARCHAR(MAX)  NOT NULL, -- encrypted by the web app; never the plain key
    strApiKeyHint       NVARCHAR(10)   NULL,     -- last four characters, to show which key is saved
    bDaily              BIT            NOT NULL CONSTRAINT DF_tblBankFeedConnection_Daily DEFAULT (1),
    bApplyRules         BIT            NOT NULL CONSTRAINT DF_tblBankFeedConnection_ApplyRules DEFAULT (1),
    dtmLastChecked      DATETIME2(0)   NULL,     -- UTC, by Get new transactions or the daily run
    strLastResult       NVARCHAR(1000) NULL,
    dtmCreated          DATETIME2(0)   NOT NULL CONSTRAINT DF_tblBankFeedConnection_Created DEFAULT (SYSUTCDATETIME())
);
GO

IF OBJECT_ID('dbo.tblBankFeedAccount', 'U') IS NULL
CREATE TABLE dbo.tblBankFeedAccount
(
    iUserId              INT           NOT NULL,
    strExternalAccountId VARCHAR(100)  NOT NULL, -- Redbark acct_...
    strName              NVARCHAR(300) NULL,     -- bank, account name and masked number, as Redbark shows it
    strCurrency          VARCHAR(3)    NULL,
    iAccountID           INT           NULL,     -- the ledger bank account it feeds; NULL = not linked
    dtmImportFrom        DATE          NULL,     -- the first date to import
    dtmLastTransaction   DATE          NULL,     -- newest transaction imported so far
    CONSTRAINT PK_tblBankFeedAccount PRIMARY KEY (iUserId, strExternalAccountId)
);
GO

IF OBJECT_ID('dbo.tblBankFeedTransaction', 'U') IS NULL
CREATE TABLE dbo.tblBankFeedTransaction
(
    iUserId              INT           NOT NULL,
    strExternalId        VARCHAR(100)  NOT NULL, -- Redbark txn_...
    strExternalAccountId VARCHAR(100)  NOT NULL,
    dtmDate              DATE          NOT NULL,
    strBatchID           VARCHAR(50)   NOT NULL, -- tblJournal.strBatchID of the import
    dtmImported          DATETIME2(0)  NOT NULL CONSTRAINT DF_tblBankFeedTransaction_Imported DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_tblBankFeedTransaction PRIMARY KEY (iUserId, strExternalId)
);
GO
