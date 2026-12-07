-- =============================================
-- Australian 1 July 2027 CGT reforms & opening capital losses
-- Author:      Tony Darcy & Antigravity
-- Date:        07-Dec-2026
-- Safe to run more than once (idempotent, SQL Server compat level 120).
--   tblCpiIndex                 ABS All Groups CPI quarterly numbers for post-1 Jul 2027 cost-base indexation
--   tblTransitionalValuations   30 June 2027 closing market values (iUserID = 0 shared, or per-portfolio override)
--   tblCgtSettings              opening capital losses brought forward per portfolio
-- =============================================

IF OBJECT_ID('dbo.tblCpiIndex', 'U') IS NULL
CREATE TABLE dbo.tblCpiIndex
(
    strQuarter  VARCHAR(10)   NOT NULL CONSTRAINT PK_tblCpiIndex PRIMARY KEY, -- e.g. '2027-Q2'
    iYear       INT           NOT NULL,
    iQuarter    INT           NOT NULL, -- 1=Mar, 2=Jun, 3=Sep, 4=Dec
    dblCpiValue DECIMAL(10,2) NOT NULL,
    strNote     VARCHAR(100)  NOT NULL CONSTRAINT DF_tblCpiIndex_Note DEFAULT ('ABS All Groups CPI')
);
GO

IF NOT EXISTS (SELECT 1 FROM dbo.tblCpiIndex)
INSERT INTO dbo.tblCpiIndex (strQuarter, iYear, iQuarter, dblCpiValue, strNote)
VALUES
    ('2015-Q1', 2015, 1, 106.8, 'ABS All Groups CPI'), ('2015-Q2', 2015, 2, 107.5, 'ABS All Groups CPI'),
    ('2015-Q3', 2015, 3, 108.0, 'ABS All Groups CPI'), ('2015-Q4', 2015, 4, 108.4, 'ABS All Groups CPI'),
    ('2016-Q1', 2016, 1, 108.2, 'ABS All Groups CPI'), ('2016-Q2', 2016, 2, 108.6, 'ABS All Groups CPI'),
    ('2016-Q3', 2016, 3, 109.4, 'ABS All Groups CPI'), ('2016-Q4', 2016, 4, 110.0, 'ABS All Groups CPI'),
    ('2017-Q1', 2017, 1, 110.5, 'ABS All Groups CPI'), ('2017-Q2', 2017, 2, 110.7, 'ABS All Groups CPI'),
    ('2017-Q3', 2017, 3, 111.4, 'ABS All Groups CPI'), ('2017-Q4', 2017, 4, 112.1, 'ABS All Groups CPI'),
    ('2018-Q1', 2018, 1, 112.6, 'ABS All Groups CPI'), ('2018-Q2', 2018, 2, 113.0, 'ABS All Groups CPI'),
    ('2018-Q3', 2018, 3, 113.5, 'ABS All Groups CPI'), ('2018-Q4', 2018, 4, 114.1, 'ABS All Groups CPI'),
    ('2019-Q1', 2019, 1, 114.1, 'ABS All Groups CPI'), ('2019-Q2', 2019, 2, 114.8, 'ABS All Groups CPI'),
    ('2019-Q3', 2019, 3, 115.4, 'ABS All Groups CPI'), ('2019-Q4', 2019, 4, 116.2, 'ABS All Groups CPI'),
    ('2020-Q1', 2020, 1, 116.6, 'ABS All Groups CPI'), ('2020-Q2', 2020, 2, 114.4, 'ABS All Groups CPI'),
    ('2020-Q3', 2020, 3, 116.2, 'ABS All Groups CPI'), ('2020-Q4', 2020, 4, 117.2, 'ABS All Groups CPI'),
    ('2021-Q1', 2021, 1, 117.9, 'ABS All Groups CPI'), ('2021-Q2', 2021, 2, 118.8, 'ABS All Groups CPI'),
    ('2021-Q3', 2021, 3, 119.7, 'ABS All Groups CPI'), ('2021-Q4', 2021, 4, 121.3, 'ABS All Groups CPI'),
    ('2022-Q1', 2022, 1, 123.9, 'ABS All Groups CPI'), ('2022-Q2', 2022, 2, 126.1, 'ABS All Groups CPI'),
    ('2022-Q3', 2022, 3, 128.4, 'ABS All Groups CPI'), ('2022-Q4', 2022, 4, 130.8, 'ABS All Groups CPI'),
    ('2023-Q1', 2023, 1, 132.6, 'ABS All Groups CPI'), ('2023-Q2', 2023, 2, 133.7, 'ABS All Groups CPI'),
    ('2023-Q3', 2023, 3, 135.3, 'ABS All Groups CPI'), ('2023-Q4', 2023, 4, 136.1, 'ABS All Groups CPI'),
    ('2024-Q1', 2024, 1, 137.4, 'ABS All Groups CPI'), ('2024-Q2', 2024, 2, 138.8, 'ABS All Groups CPI'),
    ('2024-Q3', 2024, 3, 139.1, 'ABS All Groups CPI'), ('2024-Q4', 2024, 4, 139.4, 'ABS All Groups CPI'),
    ('2025-Q1', 2025, 1, 140.7, 'ABS All Groups CPI'), ('2025-Q2', 2025, 2, 141.7, 'ABS All Groups CPI'),
    ('2025-Q3', 2025, 3, 142.8, 'ABS All Groups CPI'), ('2025-Q4', 2025, 4, 143.7, 'ABS All Groups CPI'),
    ('2026-Q1', 2026, 1, 144.8, 'ABS All Groups CPI'), ('2026-Q2', 2026, 2, 145.9, 'ABS All Groups CPI'),
    ('2026-Q3', 2026, 3, 146.9, 'ABS All Groups CPI');
GO

IF OBJECT_ID('dbo.tblTransitionalValuations', 'U') IS NULL
CREATE TABLE dbo.tblTransitionalValuations
(
    iValuationID          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblTransitionalValuations PRIMARY KEY,
    iUserID               INT               NOT NULL CONSTRAINT DF_tblTransVal_User DEFAULT (0), -- 0 = shared, >0 = portfolio
    strStockExchangeCode  VARCHAR(50)       NOT NULL,
    strStockCode          VARCHAR(50)       NOT NULL,
    dtmValuationDate      DATE              NOT NULL CONSTRAINT DF_tblTransVal_Date DEFAULT ('2027-06-30'),
    dblMarketValuePerUnit DECIMAL(19,6)     NOT NULL, -- in portfolio currency (AUD)
    strSource             VARCHAR(30)       NOT NULL CONSTRAINT DF_tblTransVal_Src DEFAULT ('MANUAL'),
    strComment            VARCHAR(500)      NULL,
    dtmUpdated            DATETIME2(0)      NOT NULL CONSTRAINT DF_tblTransVal_Upd DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT UQ_tblTransitionalValuations UNIQUE (iUserID, strStockExchangeCode, strStockCode)
);
GO

IF OBJECT_ID('dbo.tblCgtSettings', 'U') IS NULL
CREATE TABLE dbo.tblCgtSettings
(
    iUserID               INT           NOT NULL CONSTRAINT PK_tblCgtSettings PRIMARY KEY,
    decOpeningCapitalLoss DECIMAL(19,2) NOT NULL CONSTRAINT DF_tblCgtSettings_Loss DEFAULT (0),
    iOpeningLossFy        INT           NULL,
    dtmUpdated            DATETIME2(0)  NOT NULL CONSTRAINT DF_tblCgtSettings_Upd DEFAULT (SYSUTCDATETIME())
);
GO
