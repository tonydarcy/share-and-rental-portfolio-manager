-- 2026-12-25 Personal spending: the Money menu shows once a portfolio has set up personal spending.
--   * uspGetMenuUsage also returns HasMoney: the portfolio has its own equity account 3900 (Personal spending),
--     which the Money > Spending and budget page adds. Read only; changes no data. Safe to run twice.
--   The site still works before this runs (the Money menu then shows only when switched on in Portfolio settings).

SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

CREATE OR ALTER PROCEDURE [dbo].[uspGetMenuUsage]
(
    @iUserId INT,
    @iPortfolioId INT
)
AS
-- =============================================
-- Author:      Tony Darcy & Claude
-- Date:        25-Dec-2026 (HasMoney added)
-- Description: What the top menu needs for a login looking at a portfolio. Read only.
-- =============================================
BEGIN
    SET NOCOUNT ON;

    SELECT
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblInvoices WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblBills WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblQuotesOrders WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblInventoryItems WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblFixedAssets WHERE iUserID = @iPortfolioId)
                    OR EXISTS (SELECT 1 FROM dbo.tblExpenseClaims WHERE iUserID = @iPortfolioId)
                  THEN 1 ELSE 0 END AS BIT) AS HasBusiness,
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblRentalProperties WHERE iUserID = @iPortfolioId)
                  THEN 1 ELSE 0 END AS BIT) AS HasProperty,
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblPracticeDetails WHERE iUserID = @iUserId)
                  THEN 1 ELSE 0 END AS BIT) AS HasPracticeDetails,
        (SELECT strEntityType FROM dbo.tblUsers WHERE iUserID = @iPortfolioId) AS EntityType,
        (SELECT strMenuAreas FROM dbo.tblUsers WHERE iUserID = @iPortfolioId) AS PortfolioChoices,
        (SELECT strMenuAreas FROM dbo.tblUsers WHERE iUserID = @iUserId) AS LoginChoices,
        CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tblChartOfAccounts
                               WHERE iUserID = @iPortfolioId AND iAccountNumber = 3900 AND strAccountType = 'Equity')
                  THEN 1 ELSE 0 END AS BIT) AS HasMoney;
END
GO
