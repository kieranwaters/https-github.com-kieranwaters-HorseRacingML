/*
    Removes the runner-level Betfair ADVANCED/PRO columns that were never
    written by any code path (they are 100% NULL in production) along with
    the redundant IX_Horse_Name index.

    BetfairTradedVolume and the available-to-back/lay volumes were added by
    migration 005, but the historical importer only persists BSP, pre-off
    high/low, last traded price, the market anchor and projected SP. Keeping
    three DECIMAL columns on every RunnerResult row cost roughly 270 MB of
    fixed-width storage for data that was never populated.

    IX_Horse_Name duplicated UX_Horse_Name, which already covers the same
    lookups and additionally enforces uniqueness.

    The migration is idempotent: each object is only dropped when it exists.
*/

IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairTradedVolume') IS NOT NULL
    ALTER TABLE dbo.RunnerResult DROP COLUMN BetfairTradedVolume;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairAvailableToBack') IS NOT NULL
    ALTER TABLE dbo.RunnerResult DROP COLUMN BetfairAvailableToBack;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairAvailableToLay') IS NOT NULL
    ALTER TABLE dbo.RunnerResult DROP COLUMN BetfairAvailableToLay;
GO

IF EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_Horse_Name'
      AND object_id = OBJECT_ID(N'dbo.Horse', N'U')
)
BEGIN
    DROP INDEX IX_Horse_Name ON dbo.Horse;
END;
GO
