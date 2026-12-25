-- Each run of the daily price updater (src/PortfolioManager.PriceUpdater), so the site admin can see on
-- Import > Prices when prices last updated, and the site can email them when the updater stops.
-- Shared by the whole site (no portfolio column). Safe to run twice.

IF OBJECT_ID('dbo.tblPriceUpdateRuns', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblPriceUpdateRuns (
        iRunID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblPriceUpdateRuns PRIMARY KEY,
        dtmStarted DATETIME NOT NULL,
        dtmFinished DATETIME NOT NULL,
        iExitCode INT NOT NULL,          -- 0 all updated, 1 some failed, 2 could not run or updated nothing
        iSymbols INT NOT NULL,
        iFailed INT NOT NULL,
        iPricesSaved INT NOT NULL,
        dtmLatestPrice DATETIME NULL,    -- newest price date fetched in the run
        strMessage NVARCHAR(2000) NULL   -- what failed, if anything
    );
END
GO
