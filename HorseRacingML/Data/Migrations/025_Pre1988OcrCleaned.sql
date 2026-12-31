/*
    Cleaned, reviewable layer derived from the raw Pre1988Ocr* staging tables.
    The cleaner rebuilds these tables transactionally; raw staging rows are
    never overwritten. No rows are written into the modern Race/RunnerResult
    schema and there are still no odds columns.
*/

IF OBJECT_ID(N'dbo.Pre1988CleanRace', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Pre1988CleanRace
    (
        CleanRaceId           BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Pre1988CleanRace PRIMARY KEY,
        OcrRaceCandidateId    BIGINT        NOT NULL,
        OcrSourceId           BIGINT        NOT NULL,
        SourceIdentifier      NVARCHAR(256) NOT NULL,
        SourceYear            INT           NULL,
        MeetingName           NVARCHAR(128) NOT NULL,
        OriginalMeetingName   NVARCHAR(128) NULL,
        MeetingDate           DATE          NULL,
        DateAccepted          BIT           NOT NULL,
        RaceTitle             NVARCHAR(512) NOT NULL,
        OriginalRaceTitle     NVARCHAR(512) NULL,
        DistanceText          NVARCHAR(64)  NULL,
        StartLine             INT           NOT NULL,
        EndLine               INT           NOT NULL,
        RunnerCount           INT           NOT NULL,
        NamedRunnerCount      INT           NOT NULL,
        PositionedRunnerCount INT           NOT NULL,
        HasPositionConflict   BIT           NOT NULL,
        QualityTier           CHAR(1)       NOT NULL,
        QualityScore          TINYINT       NOT NULL,
        SourceConfidence      TINYINT       NOT NULL,
        CleanedUtc            DATETIME2(0)  NOT NULL CONSTRAINT DF_Pre1988CleanRace_CleanedUtc DEFAULT SYSUTCDATETIME()
    );

    CREATE UNIQUE INDEX UX_Pre1988CleanRace_OcrCandidate
        ON dbo.Pre1988CleanRace (OcrRaceCandidateId);
    CREATE INDEX IX_Pre1988CleanRace_Meeting_Date
        ON dbo.Pre1988CleanRace (MeetingName, MeetingDate)
        INCLUDE (RaceTitle, QualityTier, NamedRunnerCount, PositionedRunnerCount);
    CREATE INDEX IX_Pre1988CleanRace_Quality
        ON dbo.Pre1988CleanRace (QualityTier, SourceYear, MeetingDate)
        INCLUDE (OcrSourceId, SourceIdentifier, MeetingName, RaceTitle);
END;
GO

IF OBJECT_ID(N'dbo.Pre1988CleanRunner', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Pre1988CleanRunner
    (
        CleanRunnerId          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Pre1988CleanRunner PRIMARY KEY,
        CleanRaceId            BIGINT        NOT NULL,
        OcrRunnerCandidateId   BIGINT        NOT NULL,
        SequenceNo             INT           NOT NULL,
        HorseName              NVARCHAR(256) NOT NULL,
        NormalizedHorseName    NVARCHAR(256) NOT NULL,
        OwnerName              NVARCHAR(256) NULL,
        JockeyName             NVARCHAR(128) NULL,
        AgeYears               TINYINT       NULL,
        WeightText             NVARCHAR(32)  NULL,
        FinishPosition         INT           NULL,
        OriginalFinishPosition INT           NULL,
        IsFinishPositionTrusted BIT          NOT NULL,
        FinishPositionStatus   NVARCHAR(32)  NOT NULL,
        RawLine                NVARCHAR(1024) NULL,
        LineNumber             INT           NOT NULL,
        SourceConfidence       TINYINT       NOT NULL,
        CONSTRAINT FK_Pre1988CleanRunner_Race
            FOREIGN KEY (CleanRaceId) REFERENCES dbo.Pre1988CleanRace (CleanRaceId) ON DELETE CASCADE
    );

    CREATE UNIQUE INDEX UX_Pre1988CleanRunner_Race_Sequence
        ON dbo.Pre1988CleanRunner (CleanRaceId, SequenceNo);
    CREATE INDEX IX_Pre1988CleanRunner_NormalizedHorseName
        ON dbo.Pre1988CleanRunner (NormalizedHorseName)
        INCLUDE (CleanRaceId, HorseName, FinishPosition, IsFinishPositionTrusted);
END;
GO
