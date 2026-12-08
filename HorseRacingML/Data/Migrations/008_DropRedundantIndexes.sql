/*
    Drops two redundant indexes before the storage-optimisation rebuilds.

    IX_RunnerResult_RaceId is a strict prefix of
    IX_RunnerResult_RaceId_RunnerResultId and is also covered by
    UX_RunnerResult_RaceId_HorseId.

    IX_Race_RaceDate is a strict prefix of
    IX_Race_RaceDate_ScheduledOff_RaceId.

    The 221 MB IX_RunnerResult_RaceId_Covering index was reviewed and kept:
    it serves the chronological feature-building scan.

    The migration is idempotent.
*/

IF EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_RunnerResult_RaceId'
      AND object_id = OBJECT_ID(N'dbo.RunnerResult', N'U')
)
BEGIN
    DROP INDEX IX_RunnerResult_RaceId ON dbo.RunnerResult;
END;
GO

IF EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_Race_RaceDate'
      AND object_id = OBJECT_ID(N'dbo.Race', N'U')
)
BEGIN
    DROP INDEX IX_Race_RaceDate ON dbo.Race;
END;
GO
