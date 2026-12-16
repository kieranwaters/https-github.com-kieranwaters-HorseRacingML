/*
    Point-in-time racecard, official course-condition and non-runner data.

    The BHA public racecard feed exposes:
      * declared entries with current trainer/jockey, weight, BHA rating,
        jockey claim, penalty, headgear and wind-surgery flag;
      * fixture going updates with GoingStick, rails, stalls, watering,
        inspections and distance changes;
      * non-runner declarations with declaration time and reason.

    Snapshot rows are append-only versions keyed by a content hash. Repeated
    identical captures update LastObservedUtc instead of creating duplicates;
    a changed card, going report or withdrawal creates a new version with a
    new CapturedUtc. Historical backfills are marked by their real CapturedUtc,
    so callers can avoid treating a post-race fetch as a pre-race feature.

    HorseSourceIdentity maps source-specific horse ids (BHA animalId,
    RacingTV pedigree id, future SportingLife/HRI ids) to the single internal
    Horse row used by the rolling form features.
*/

IF OBJECT_ID(N'dbo.HorseSourceIdentity', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.HorseSourceIdentity
    (
        HorseSourceIdentityId INT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_HorseSourceIdentity PRIMARY KEY,
        HorseId               INT           NULL,
        Source                NVARCHAR(32)  NOT NULL,
        SourceHorseId         NVARCHAR(128) NOT NULL,
        SourceName            NVARCHAR(256) NULL,
        NormalizedName        NVARCHAR(256) NOT NULL,
        CountrySuffix         NVARCHAR(16)  NULL,
        Sex                   NVARCHAR(32)  NULL,
        FoalingYear           SMALLINT      NULL,
        FirstSeenUtc          DATETIME2(0)  NOT NULL CONSTRAINT DF_HorseSourceIdentity_FirstSeenUtc DEFAULT SYSUTCDATETIME(),
        LastSeenUtc           DATETIME2(0)  NOT NULL CONSTRAINT DF_HorseSourceIdentity_LastSeenUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_HorseSourceIdentity_Horse FOREIGN KEY (HorseId) REFERENCES dbo.Horse(HorseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HorseSourceIdentity_Source_SourceHorseId' AND object_id = OBJECT_ID(N'dbo.HorseSourceIdentity', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_HorseSourceIdentity_Source_SourceHorseId
        ON dbo.HorseSourceIdentity(Source, SourceHorseId);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HorseSourceIdentity_HorseId' AND object_id = OBJECT_ID(N'dbo.HorseSourceIdentity', N'U'))
BEGIN
    CREATE INDEX IX_HorseSourceIdentity_HorseId ON dbo.HorseSourceIdentity(HorseId);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HorseSourceIdentity_NormalizedName' AND object_id = OBJECT_ID(N'dbo.HorseSourceIdentity', N'U'))
BEGIN
    CREATE INDEX IX_HorseSourceIdentity_NormalizedName ON dbo.HorseSourceIdentity(NormalizedName);
END;
GO

IF OBJECT_ID(N'dbo.CourseConditionSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CourseConditionSnapshot
    (
        ConditionSnapshotId BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_CourseConditionSnapshot PRIMARY KEY,
        FixtureYear         SMALLINT      NOT NULL,
        FixtureId           INT           NOT NULL,
        CourseId            SMALLINT      NULL,
        CourseName          NVARCHAR(256) NULL,
        FixtureDate         DATE          NOT NULL,
        FixtureType         NVARCHAR(32)  NULL,
        CapturedUtc         DATETIME2(0)  NOT NULL CONSTRAINT DF_CourseConditionSnapshot_CapturedUtc DEFAULT SYSUTCDATETIME(),
        LastObservedUtc     DATETIME2(0)  NOT NULL CONSTRAINT DF_CourseConditionSnapshot_LastObservedUtc DEFAULT SYSUTCDATETIME(),
        OfficialGoing       NVARCHAR(1024) NULL,
        GroundText          NVARCHAR(128) NULL,
        GoingStick          FLOAT         NULL,
        GoingStickUpdatedAt DATETIME2(0)  NULL,
        GoingStickComment   NVARCHAR(512) NULL,
        Rails               NVARCHAR(2000) NULL,
        Stalls              NVARCHAR(1000) NULL,
        WateringStatus      NVARCHAR(128) NULL,
        Watering            NVARCHAR(2000) NULL,
        Weather             NVARCHAR(2000) NULL,
        InspectionStatus    NVARCHAR(512) NULL,
        InspectionText      NVARCHAR(1000) NULL,
        OtherText           NVARCHAR(2000) NULL,
        Abandoned           BIT           NOT NULL CONSTRAINT DF_CourseConditionSnapshot_Abandoned DEFAULT 0,
        AbandonmentText     NVARCHAR(1000) NULL,
        LowSunProvision     NVARCHAR(500) NULL,
        SourceUpdatedAt     DATETIME2(0)  NULL,
        Source              NVARCHAR(32)  NOT NULL CONSTRAINT DF_CourseConditionSnapshot_Source DEFAULT 'BHA',
        ContentHash         CHAR(64)      NOT NULL,
        CONSTRAINT FK_CourseConditionSnapshot_Course FOREIGN KEY (CourseId) REFERENCES dbo.Course(CourseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CourseConditionSnapshot_Fixture_Content' AND object_id = OBJECT_ID(N'dbo.CourseConditionSnapshot', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_CourseConditionSnapshot_Fixture_Content
        ON dbo.CourseConditionSnapshot(FixtureYear, FixtureId, ContentHash);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CourseConditionSnapshot_Date_Course' AND object_id = OBJECT_ID(N'dbo.CourseConditionSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_CourseConditionSnapshot_Date_Course
        ON dbo.CourseConditionSnapshot(FixtureDate, CourseId, CapturedUtc);
END;
GO

IF OBJECT_ID(N'dbo.CourseConditionTrackSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CourseConditionTrackSnapshot
    (
        TrackSnapshotId      BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_CourseConditionTrackSnapshot PRIMARY KEY,
        ConditionSnapshotId  BIGINT        NOT NULL,
        SourceTrackId        INT           NULL,
        RaceType             NVARCHAR(64)  NULL,
        SubTrack             NVARCHAR(128) NULL,
        SubCourse            NVARCHAR(128) NULL,
        GroundText           NVARCHAR(128) NULL,
        ConditionInPlacesText NVARCHAR(128) NULL,
        GoingStick           FLOAT         NULL,
        GoingStickUpdatedAt  DATETIME2(0)  NULL,
        GoingStickComment    NVARCHAR(512) NULL,
        GroundComment        NVARCHAR(128) NULL,
        SourceUpdatedAt      DATETIME2(0)  NULL,
        CONSTRAINT FK_CourseConditionTrackSnapshot_Snapshot FOREIGN KEY (ConditionSnapshotId)
            REFERENCES dbo.CourseConditionSnapshot(ConditionSnapshotId) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CourseConditionTrackSnapshot_Snapshot' AND object_id = OBJECT_ID(N'dbo.CourseConditionTrackSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_CourseConditionTrackSnapshot_Snapshot
        ON dbo.CourseConditionTrackSnapshot(ConditionSnapshotId);
END;
GO

IF OBJECT_ID(N'dbo.CourseConditionHistory', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CourseConditionHistory
    (
        ConditionHistoryId    BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_CourseConditionHistory PRIMARY KEY,
        FixtureYear           SMALLINT      NOT NULL,
        FixtureId             INT           NOT NULL,
        CourseId              SMALLINT      NULL,
        CourseName            NVARCHAR(256) NULL,
        FixtureDate           DATE          NULL,
        SourceTimestamp       DATETIME2(0)  NULL,
        TrackType             NVARCHAR(32)  NULL,
        GroundText            NVARCHAR(128) NULL,
        ConditionInPlacesText NVARCHAR(128) NULL,
        GoingStick            FLOAT         NULL,
        GoingStickUpdatedAt   DATETIME2(0)  NULL,
        GoingStickComment     NVARCHAR(512) NULL,
        GroundComment         NVARCHAR(MAX) NULL,
        Rails                 NVARCHAR(2000) NULL,
        Stalls                NVARCHAR(1000) NULL,
        WateringStatus        NVARCHAR(128) NULL,
        Watering              NVARCHAR(2000) NULL,
        Weather               NVARCHAR(2000) NULL,
        Abandoned             BIT           NOT NULL CONSTRAINT DF_CourseConditionHistory_Abandoned DEFAULT 0,
        AbandonmentText       NVARCHAR(1000) NULL,
        TracksJson            NVARCHAR(MAX) NULL,
        ContentHash           CHAR(64)      NOT NULL,
        FetchedUtc            DATETIME2(0)  NOT NULL CONSTRAINT DF_CourseConditionHistory_FetchedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CourseConditionHistory_Course FOREIGN KEY (CourseId) REFERENCES dbo.Course(CourseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CourseConditionHistory_Fixture_Content' AND object_id = OBJECT_ID(N'dbo.CourseConditionHistory', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_CourseConditionHistory_Fixture_Content
        ON dbo.CourseConditionHistory(FixtureYear, FixtureId, ContentHash);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CourseConditionHistory_Date' AND object_id = OBJECT_ID(N'dbo.CourseConditionHistory', N'U'))
BEGIN
    CREATE INDEX IX_CourseConditionHistory_Date
        ON dbo.CourseConditionHistory(FixtureDate, CourseId, SourceTimestamp);
END;
GO

IF OBJECT_ID(N'dbo.RacecardSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RacecardSnapshot
    (
        RacecardSnapshotId       BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_RacecardSnapshot PRIMARY KEY,
        FixtureYear              SMALLINT      NOT NULL,
        FixtureId                INT           NOT NULL,
        SourceRaceId             INT           NOT NULL,
        DivisionSequence         SMALLINT      NOT NULL CONSTRAINT DF_RacecardSnapshot_DivisionSequence DEFAULT 0,
        RaceId                   INT           NULL,
        CourseId                 SMALLINT      NULL,
        CourseName               NVARCHAR(256) NULL,
        FixtureDate              DATE          NOT NULL,
        RaceTime                 TIME(0)       NULL,
        RaceName                 NVARCHAR(512) NULL,
        RaceType                 NVARCHAR(64)  NULL,
        Surface                  NVARCHAR(64)  NULL,
        RaceClass                TINYINT       NULL,
        AgeLimit                 NVARCHAR(64)  NULL,
        DistanceYards            INT           NULL,
        DistanceText             NVARCHAR(64)  NULL,
        DistanceChangeYards      INT           NULL,
        DistanceChangeText       NVARCHAR(64)  NULL,
        GoingText                NVARCHAR(512) NULL,
        TrackConditionText       NVARCHAR(512) NULL,
        TrackGoingStick          FLOAT         NULL,
        TrackGoingStickUpdatedAt DATETIME2(0)  NULL,
        PrizeAmount              DECIMAL(12,2) NULL,
        PrizeCurrency            NVARCHAR(8)   NULL,
        CapturedUtc              DATETIME2(0)  NOT NULL CONSTRAINT DF_RacecardSnapshot_CapturedUtc DEFAULT SYSUTCDATETIME(),
        LastObservedUtc          DATETIME2(0)  NOT NULL CONSTRAINT DF_RacecardSnapshot_LastObservedUtc DEFAULT SYSUTCDATETIME(),
        Source                   NVARCHAR(32)  NOT NULL CONSTRAINT DF_RacecardSnapshot_Source DEFAULT 'BHA',
        ContentHash              CHAR(64)      NOT NULL,
        CONSTRAINT FK_RacecardSnapshot_Race FOREIGN KEY (RaceId) REFERENCES dbo.Race(RaceId),
        CONSTRAINT FK_RacecardSnapshot_Course FOREIGN KEY (CourseId) REFERENCES dbo.Course(CourseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_RacecardSnapshot_SourceRace_Content' AND object_id = OBJECT_ID(N'dbo.RacecardSnapshot', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_RacecardSnapshot_SourceRace_Content
        ON dbo.RacecardSnapshot(FixtureYear, FixtureId, SourceRaceId, DivisionSequence, ContentHash);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardSnapshot_Date_Course' AND object_id = OBJECT_ID(N'dbo.RacecardSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_RacecardSnapshot_Date_Course
        ON dbo.RacecardSnapshot(FixtureDate, CourseId, CapturedUtc);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardSnapshot_SourceRace' AND object_id = OBJECT_ID(N'dbo.RacecardSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_RacecardSnapshot_SourceRace
        ON dbo.RacecardSnapshot(FixtureYear, FixtureId, SourceRaceId, DivisionSequence, CapturedUtc);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardSnapshot_RaceId' AND object_id = OBJECT_ID(N'dbo.RacecardSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_RacecardSnapshot_RaceId ON dbo.RacecardSnapshot(RaceId, CapturedUtc);
END;
GO

IF OBJECT_ID(N'dbo.RacecardRunnerSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RacecardRunnerSnapshot
    (
        RunnerSnapshotId      BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_RacecardRunnerSnapshot PRIMARY KEY,
        RacecardSnapshotId    BIGINT        NOT NULL,
        SourceAnimalId        BIGINT        NULL,
        HorseId               INT           NULL,
        SourceHorseName       NVARCHAR(256) NULL,
        HorseName             NVARCHAR(256) NOT NULL,
        ClothNumber           TINYINT       NULL,
        Draw                  TINYINT       NULL,
        Age                   TINYINT       NULL,
        Sex                   NVARCHAR(32)  NULL,
        SourceTrainerId       BIGINT        NULL,
        TrainerId             SMALLINT      NULL,
        TrainerName           NVARCHAR(256) NULL,
        SourceJockeyId        BIGINT        NULL,
        JockeyId              SMALLINT      NULL,
        JockeyName            NVARCHAR(256) NULL,
        WeightLbs             SMALLINT      NULL,
        WeightText            NVARCHAR(32)  NULL,
        JockeyClaimLbs        TINYINT       NULL,
        PenaltyLbs            SMALLINT      NULL,
        OfficialRating        SMALLINT      NULL,
        HeadgearCode          NVARCHAR(16)  NULL,
        HeadgearDescription   NVARCHAR(128) NULL,
        HeadgearAbbreviation  NVARCHAR(32)  NULL,
        WindSurgeryFirstRun   BIT           NULL,
        IsReserve             BIT           NOT NULL CONSTRAINT DF_RacecardRunnerSnapshot_IsReserve DEFAULT 0,
        ReserveNumber         TINYINT       NULL,
        RunnerStatus          NVARCHAR(64)  NULL,
        EntryStatus           NVARCHAR(64)  NULL,
        IsNonRunner           BIT           NOT NULL CONSTRAINT DF_RacecardRunnerSnapshot_IsNonRunner DEFAULT 0,
        NonRunnerReason       NVARCHAR(256) NULL,
        NonRunnerDeclaredAt   DATETIME2(0)  NULL,
        IsCourseWinner        BIT           NULL,
        IsDistanceWinner      BIT           NULL,
        CONSTRAINT FK_RacecardRunnerSnapshot_Snapshot FOREIGN KEY (RacecardSnapshotId)
            REFERENCES dbo.RacecardSnapshot(RacecardSnapshotId) ON DELETE CASCADE,
        CONSTRAINT FK_RacecardRunnerSnapshot_Horse FOREIGN KEY (HorseId) REFERENCES dbo.Horse(HorseId),
        CONSTRAINT FK_RacecardRunnerSnapshot_Trainer FOREIGN KEY (TrainerId) REFERENCES dbo.Trainer(TrainerId),
        CONSTRAINT FK_RacecardRunnerSnapshot_Jockey FOREIGN KEY (JockeyId) REFERENCES dbo.Jockey(JockeyId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardRunnerSnapshot_Snapshot' AND object_id = OBJECT_ID(N'dbo.RacecardRunnerSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_RacecardRunnerSnapshot_Snapshot
        ON dbo.RacecardRunnerSnapshot(RacecardSnapshotId);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardRunnerSnapshot_HorseId' AND object_id = OBJECT_ID(N'dbo.RacecardRunnerSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_RacecardRunnerSnapshot_HorseId
        ON dbo.RacecardRunnerSnapshot(HorseId, RacecardSnapshotId);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardRunnerSnapshot_SourceAnimalId' AND object_id = OBJECT_ID(N'dbo.RacecardRunnerSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_RacecardRunnerSnapshot_SourceAnimalId
        ON dbo.RacecardRunnerSnapshot(SourceAnimalId, RacecardSnapshotId);
END;
GO

IF OBJECT_ID(N'dbo.NonRunnerEvent', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NonRunnerEvent
    (
        NonRunnerEventId    BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_NonRunnerEvent PRIMARY KEY,
        Source              NVARCHAR(32)  NOT NULL CONSTRAINT DF_NonRunnerEvent_Source DEFAULT 'BHA',
        RaceKey             NVARCHAR(160) NOT NULL,
        RunnerKey           NVARCHAR(320) NOT NULL,
        FixtureYear         SMALLINT      NOT NULL,
        FixtureId           INT           NOT NULL,
        SourceRaceId        INT           NULL,
        DivisionSequence    SMALLINT      NULL,
        FixtureDate         DATE          NULL,
        CourseName          NVARCHAR(256) NULL,
        ScheduledOff        TIME(0)       NULL,
        RaceTitle           NVARCHAR(512) NULL,
        SourceAnimalId      BIGINT        NULL,
        HorseName           NVARCHAR(256) NOT NULL,
        NormalizedHorseName NVARCHAR(256) NOT NULL,
        ClothNumber         TINYINT       NULL,
        Draw                TINYINT       NULL,
        Reason              NVARCHAR(256) NULL,
        DeclaredAt          DATETIME2(0)  NULL,
        FirstObservedUtc    DATETIME2(0)  NOT NULL CONSTRAINT DF_NonRunnerEvent_FirstObservedUtc DEFAULT SYSUTCDATETIME(),
        LastObservedUtc     DATETIME2(0)  NOT NULL CONSTRAINT DF_NonRunnerEvent_LastObservedUtc DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_NonRunnerEvent_Source_Race_Runner' AND object_id = OBJECT_ID(N'dbo.NonRunnerEvent', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_NonRunnerEvent_Source_Race_Runner
        ON dbo.NonRunnerEvent(Source, RaceKey, RunnerKey);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_NonRunnerEvent_Date_Course' AND object_id = OBJECT_ID(N'dbo.NonRunnerEvent', N'U'))
BEGIN
    CREATE INDEX IX_NonRunnerEvent_Date_Course
        ON dbo.NonRunnerEvent(FixtureDate, CourseName, SourceRaceId);
END;
GO

/* Seed existing Racing TV pedigree identities so BHA/Racing TV rows can be
   linked to the same internal horse without waiting for a new backfill. */
IF OBJECT_ID(N'dbo.HorsePedigree', N'U') IS NOT NULL
BEGIN
    ;WITH pedigree_candidates AS
    (
        SELECT hp.HorseId,
               src.SourceHorseId,
               COALESCE(hp.SourceSlug, CAST(hp.SourceHorseId AS NVARCHAR(128))) AS SourceName,
               LOWER(LTRIM(RTRIM(h.Name))) AS NormalizedName,
               hp.FetchedUtc,
               ROW_NUMBER() OVER
               (
                   PARTITION BY src.SourceHorseId
                   ORDER BY hp.FetchedUtc DESC, hp.HorseId DESC
               ) AS RowNumber
        FROM dbo.HorsePedigree hp
        JOIN dbo.Horse h ON h.HorseId = hp.HorseId
        CROSS APPLY
        (
            SELECT COALESCE(CAST(hp.SourceHorseId AS NVARCHAR(128)), NULLIF(hp.SourceSlug, N'')) AS SourceHorseId
        ) src
        WHERE src.SourceHorseId IS NOT NULL
    )
    INSERT INTO dbo.HorseSourceIdentity
        (HorseId, Source, SourceHorseId, SourceName, NormalizedName, FirstSeenUtc, LastSeenUtc)
    SELECT pc.HorseId,
           'RacingTV',
           pc.SourceHorseId,
           pc.SourceName,
           pc.NormalizedName,
           pc.FetchedUtc,
           pc.FetchedUtc
    FROM pedigree_candidates pc
    WHERE pc.RowNumber = 1
      AND NOT EXISTS
      (
          SELECT 1
          FROM dbo.HorseSourceIdentity hsi
          WHERE hsi.Source = N'RacingTV'
            AND hsi.SourceHorseId = pc.SourceHorseId
      );
END;
GO
