/*
    Resumable BHA backfill checkpoints. A fixture is marked complete only after
    its going snapshot, all race entries and non-runner groups were fetched and
    saved without warnings. Manual backfills skip completed fixtures unless
    --force is supplied; the live scheduler never uses the skip path.
*/

IF OBJECT_ID(N'dbo.BhaFixtureCaptureCheckpoint', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BhaFixtureCaptureCheckpoint
    (
        FixtureYear      SMALLINT     NOT NULL,
        FixtureId        INT          NOT NULL,
        FixtureDate      DATE         NOT NULL,
        RaceCount        INT          NOT NULL CONSTRAINT DF_BhaFixtureCaptureCheckpoint_RaceCount DEFAULT 0,
        LastCompletedUtc DATETIME2(0) NOT NULL CONSTRAINT DF_BhaFixtureCaptureCheckpoint_LastCompletedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_BhaFixtureCaptureCheckpoint PRIMARY KEY (FixtureYear, FixtureId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BhaFixtureCaptureCheckpoint_Date' AND object_id = OBJECT_ID(N'dbo.BhaFixtureCaptureCheckpoint', N'U'))
BEGIN
    CREATE INDEX IX_BhaFixtureCaptureCheckpoint_Date
        ON dbo.BhaFixtureCaptureCheckpoint(FixtureDate);
END;
GO
