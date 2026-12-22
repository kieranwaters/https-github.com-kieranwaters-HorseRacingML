/*
    Fixture keys for exchange order-book snapshots.

    Live book captures know the local race date, course, scheduled off time
    and title from the market page/upcoming metadata. Storing those keys lets
    pre-off features match a snapshot to a historical Race row even before a
    RaceId or BetfairMarketId link exists.
*/

IF COL_LENGTH(N'dbo.MarketBookSnapshot', N'FixtureDate') IS NULL
    ALTER TABLE dbo.MarketBookSnapshot ADD FixtureDate DATE NULL;
IF COL_LENGTH(N'dbo.MarketBookSnapshot', N'CourseName') IS NULL
    ALTER TABLE dbo.MarketBookSnapshot ADD CourseName NVARCHAR(256) NULL;
IF COL_LENGTH(N'dbo.MarketBookSnapshot', N'ScheduledOff') IS NULL
    ALTER TABLE dbo.MarketBookSnapshot ADD ScheduledOff TIME(0) NULL;
IF COL_LENGTH(N'dbo.MarketBookSnapshot', N'RaceTitle') IS NULL
    ALTER TABLE dbo.MarketBookSnapshot ADD RaceTitle NVARCHAR(512) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_MarketBookSnapshot_Fixture' AND object_id = OBJECT_ID(N'dbo.MarketBookSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_MarketBookSnapshot_Fixture
        ON dbo.MarketBookSnapshot(FixtureDate, CourseName, ScheduledOff, NormalizedHorseName, CapturedUtc);
END;
GO
