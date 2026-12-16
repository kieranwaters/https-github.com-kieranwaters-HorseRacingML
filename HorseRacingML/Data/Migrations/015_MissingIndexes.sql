/*
    Adds indexes that migration 008 assumed already existed but which were
    never created by Schema.sql or any earlier migration:

    * IX_Race_RaceDate_ScheduledOff_RaceId -- supports RaceDate-only scans
      (GetRaceIdsBetweenDates, earliest/latest race date). The only index
      in Schema.sql is (CourseId, RaceDate), which cannot serve those.
    * IX_RunnerResult_RaceId_RunnerResultId -- migration 008 dropped
      IX_RunnerResult_RaceId as a prefix of this index, but it was never
      created anywhere, leaving fresh installs without it.

    Schema.sql now creates both (guarded), so this migration only affects
    databases provisioned before that change. Idempotent.
*/

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Race_RaceDate_ScheduledOff_RaceId' AND object_id = OBJECT_ID(N'dbo.Race', N'U'))
BEGIN
    CREATE INDEX IX_Race_RaceDate_ScheduledOff_RaceId ON dbo.Race(RaceDate, ScheduledOff, RaceId);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunnerResult_RaceId_RunnerResultId' AND object_id = OBJECT_ID(N'dbo.RunnerResult', N'U'))
BEGIN
    CREATE INDEX IX_RunnerResult_RaceId_RunnerResultId ON dbo.RunnerResult(RaceId, RunnerResultId);
END;
GO
