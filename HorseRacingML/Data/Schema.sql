/*
    HorseRacingML database schema.

    The application used to rely on a SQL Server database that was created
    outside of source control, so the schema was never part of the repository.
    This script recreates the tables and indexes that the code in
    HorseRacingML/Data and HorseRacingML/MachineLearning expect.

    The script is idempotent: it only creates objects that are missing and never
    drops or alters existing data. It is also executed automatically on startup
    (see Data/DatabaseBootstrapper.cs), so a fresh clone can create its own
    local database.

    To run it by hand against a database:

        sqlcmd -S (localdb)\MSSQLLocalDB -d HorseRacingML -i Data\Schema.sql

    or open it in SQL Server Management Studio and execute it against the
    HorseRacingML database.
*/

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ------------------------------------------------------------------------- */
/* Reference data                                                            */
/* ------------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.Course', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Course
    (
        CourseId SMALLINT      IDENTITY(1,1) NOT NULL CONSTRAINT PK_Course PRIMARY KEY,
        Name     NVARCHAR(256) NOT NULL,
        Country  NVARCHAR(128) NULL,
        Latitude FLOAT         NULL,
        Longitude FLOAT        NULL,
        TimeZoneId NVARCHAR(64) NULL
    );
END;
GO

IF COL_LENGTH(N'dbo.Course', N'Latitude') IS NULL
    ALTER TABLE dbo.Course ADD Latitude FLOAT NULL;
IF COL_LENGTH(N'dbo.Course', N'Longitude') IS NULL
    ALTER TABLE dbo.Course ADD Longitude FLOAT NULL;
IF COL_LENGTH(N'dbo.Course', N'TimeZoneId') IS NULL
    ALTER TABLE dbo.Course ADD TimeZoneId NVARCHAR(64) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Course_Name' AND object_id = OBJECT_ID(N'dbo.Course', N'U'))
BEGIN
    CREATE INDEX IX_Course_Name ON dbo.Course(Name);
END;
GO

IF OBJECT_ID(N'dbo.Trainer', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Trainer
    (
        TrainerId SMALLINT      IDENTITY(1,1) NOT NULL CONSTRAINT PK_Trainer PRIMARY KEY,
        Name      NVARCHAR(256) NOT NULL
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Trainer_Name' AND object_id = OBJECT_ID(N'dbo.Trainer', N'U'))
BEGIN
    CREATE INDEX IX_Trainer_Name ON dbo.Trainer(Name);
END;
GO

IF OBJECT_ID(N'dbo.Jockey', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Jockey
    (
        JockeyId SMALLINT      IDENTITY(1,1) NOT NULL CONSTRAINT PK_Jockey PRIMARY KEY,
        Name     NVARCHAR(256) NOT NULL
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Jockey_Name' AND object_id = OBJECT_ID(N'dbo.Jockey', N'U'))
BEGIN
    CREATE INDEX IX_Jockey_Name ON dbo.Jockey(Name);
END;
GO

IF OBJECT_ID(N'dbo.Horse', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Horse
    (
        HorseId INT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_Horse PRIMARY KEY,
        Name    NVARCHAR(256) NOT NULL
    );
END;
GO

/* ------------------------------------------------------------------------- */
/* Race results                                                              */
/* ------------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.Race', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Race
    (
        RaceId          INT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_Race PRIMARY KEY,
        CourseId        SMALLINT      NOT NULL,
        RaceDate        DATE          NOT NULL,
        ScheduledOff    TIME(0)       NULL,
        ActualOff       TIME(0)       NULL,
        Title           VARCHAR(1024) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL,
        RaceType        NVARCHAR(128) NULL,
        Class           TINYINT       NULL,
        AgeRestriction  NVARCHAR(64)  NULL,
        Surface         NVARCHAR(64)  NULL,
        Going           NVARCHAR(30)  NULL,
        DistanceYards   SMALLINT      NULL,
        DistanceText    NVARCHAR(64)  NULL,
        RunnerCount     TINYINT       NULL,
        Status          NVARCHAR(64)  NULL,
        WinningTimeMs   INT           NULL,
        WinningTimeText NVARCHAR(64)  NULL,
        Purse           DECIMAL(9,2)  NULL,
        FirstPrize      DECIMAL(9,2)  NULL,
        Source          NVARCHAR(32)  NULL,
        SourceRaceId    VARCHAR(384)  COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL,
        BetfairMarketId NVARCHAR(32)  NULL,
        BetfairMarketName NVARCHAR(512) NULL,
        BetfairTotalMatched DECIMAL(18,2) NULL,
        BetfairBspReconciled BIT       NULL,
        IngestedUtc     DATETIME2(0)  NOT NULL CONSTRAINT DF_Race_IngestedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Race_Course FOREIGN KEY (CourseId) REFERENCES dbo.Course(CourseId)
    );
END;
GO

IF COL_LENGTH(N'dbo.Race', N'Purse') IS NULL
    ALTER TABLE dbo.Race ADD Purse DECIMAL(9,2) NULL;
GO

IF COL_LENGTH(N'dbo.Race', N'FirstPrize') IS NULL
    ALTER TABLE dbo.Race ADD FirstPrize DECIMAL(9,2) NULL;
GO

IF COL_LENGTH(N'dbo.Race', N'BetfairMarketId') IS NULL
    ALTER TABLE dbo.Race ADD BetfairMarketId NVARCHAR(32) NULL;
IF COL_LENGTH(N'dbo.Race', N'BetfairMarketName') IS NULL
    ALTER TABLE dbo.Race ADD BetfairMarketName NVARCHAR(512) NULL;
IF COL_LENGTH(N'dbo.Race', N'BetfairTotalMatched') IS NULL
    ALTER TABLE dbo.Race ADD BetfairTotalMatched DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.Race', N'BetfairBspReconciled') IS NULL
    ALTER TABLE dbo.Race ADD BetfairBspReconciled BIT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Race_CourseId_RaceDate' AND object_id = OBJECT_ID(N'dbo.Race', N'U'))
BEGIN
    CREATE INDEX IX_Race_CourseId_RaceDate ON dbo.Race(CourseId, RaceDate);
END;
GO

IF OBJECT_ID(N'dbo.RunnerResult', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RunnerResult
    (
        RunnerResultId        INT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_RunnerResult PRIMARY KEY,
        RaceId                INT           NOT NULL,
        HorseId               INT           NOT NULL,
        TrainerId             SMALLINT      NULL,
        JockeyId              SMALLINT      NULL,
        SaddleclothNumber     TINYINT       NULL,
        Draw                  TINYINT       NULL,
        Age                   TINYINT       NULL,
        WeightLbs             TINYINT       NULL,
        WeightText            NVARCHAR(64)  NULL,
        OfficialRating        SMALLINT      NULL,
        Headgear              NVARCHAR(128) NULL,
        Medication            NVARCHAR(128) NULL,
        FinishPos             TINYINT       NULL,
        OutcomeCode           NVARCHAR(32)  NULL,
        DistanceBeatenText    NVARCHAR(64)  NULL,
        DistanceBeatenLengths DECIMAL(9,2)  NULL,
        SP_Fraction           NVARCHAR(32)  NULL,
        SP_Decimal            DECIMAL(9,2)  NULL,
        FavTag                NVARCHAR(8)   NULL,
        OpeningFraction       NVARCHAR(32)  NULL,
        TouchedHighFraction   NVARCHAR(32)  NULL,
        TouchedLowFraction    NVARCHAR(32)  NULL,
        BetfairSelectionId    INT           NULL,
        BetfairSP             DECIMAL(9,2)  NULL,
        BetfairPreOffHigh     DECIMAL(9,2)  NULL,
        BetfairPreOffLow      DECIMAL(9,2)  NULL,
        BetfairLastTradedPrice DECIMAL(9,2) NULL,
        MarketAnchorPrice     DECIMAL(9,2)  NULL,
        MarketAnchorCapturedUtc DATETIME2(0) NULL,
        BetfairProjectedSP    DECIMAL(9,2)  NULL,
        BetfairLastTradedT60  DECIMAL(9,2)  NULL,
        BetfairLastTradedT30  DECIMAL(9,2)  NULL,
        BetfairLastTradedT15  DECIMAL(9,2)  NULL,
        BetfairLastTradedT5   DECIMAL(9,2)  NULL,
        Comment               VARCHAR(MAX)  COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL,
        Source                NVARCHAR(32)  NULL,
        SourceRunnerId        VARCHAR(384)  COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL,
        IngestedUtc           DATETIME2(0)  NOT NULL CONSTRAINT DF_RunnerResult_IngestedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_RunnerResult_Race    FOREIGN KEY (RaceId)    REFERENCES dbo.Race(RaceId),
        CONSTRAINT FK_RunnerResult_Horse   FOREIGN KEY (HorseId)   REFERENCES dbo.Horse(HorseId),
        CONSTRAINT FK_RunnerResult_Trainer FOREIGN KEY (TrainerId) REFERENCES dbo.Trainer(TrainerId),
        CONSTRAINT FK_RunnerResult_Jockey  FOREIGN KEY (JockeyId)  REFERENCES dbo.Jockey(JockeyId)
    );
END;
GO

IF COL_LENGTH(N'dbo.RunnerResult', N'OfficialRating') IS NULL
    ALTER TABLE dbo.RunnerResult ADD OfficialRating SMALLINT NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'Headgear') IS NULL
    ALTER TABLE dbo.RunnerResult ADD Headgear NVARCHAR(128) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'Medication') IS NULL
    ALTER TABLE dbo.RunnerResult ADD Medication NVARCHAR(128) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairSelectionId') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairSelectionId INT NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairSP') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairSP DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairPreOffHigh') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairPreOffHigh DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairPreOffLow') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairPreOffLow DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedPrice') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedPrice DECIMAL(9,2) NULL;
/* Timestamped pre-off market anchor: the last traded price at or before the
   configured cutoff (default five minutes before the off). Historical feature
   engineering uses this instead of the opening show so training and live
   scoring read the market at the same point. */
IF COL_LENGTH(N'dbo.RunnerResult', N'MarketAnchorPrice') IS NULL
    ALTER TABLE dbo.RunnerResult ADD MarketAnchorPrice DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'MarketAnchorCapturedUtc') IS NULL
    ALTER TABLE dbo.RunnerResult ADD MarketAnchorCapturedUtc DATETIME2(0) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairProjectedSP') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairProjectedSP DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT60') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT60 DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT30') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT30 DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT15') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT15 DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT5') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT5 DECIMAL(9,2) NULL;
GO

/* Covering index for the chronological feature-building scan. It lets SQL Server
   satisfy the join and projection from one index instead of doing a key lookup
   for every runner row. */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunnerResult_RaceId_Covering' AND object_id = OBJECT_ID(N'dbo.RunnerResult', N'U'))
BEGIN
    CREATE INDEX IX_RunnerResult_RaceId_Covering
        ON dbo.RunnerResult(RaceId)
        INCLUDE (HorseId, TrainerId, JockeyId, SaddleclothNumber, Draw, Age, WeightLbs,
                 FinishPos, OutcomeCode, DistanceBeatenText, SP_Decimal, OpeningFraction);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunnerResult_HorseId' AND object_id = OBJECT_ID(N'dbo.RunnerResult', N'U'))
BEGIN
    CREATE INDEX IX_RunnerResult_HorseId ON dbo.RunnerResult(HorseId);
END;
GO

/* Provenance columns added by migration 002. */
IF COL_LENGTH(N'dbo.Race', N'Source') IS NULL
    ALTER TABLE dbo.Race ADD Source NVARCHAR(32) NULL;
IF COL_LENGTH(N'dbo.Race', N'SourceRaceId') IS NULL
    ALTER TABLE dbo.Race ADD SourceRaceId VARCHAR(384) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL;
IF COL_LENGTH(N'dbo.Race', N'IngestedUtc') IS NULL
    ALTER TABLE dbo.Race ADD IngestedUtc DATETIME2(0) NOT NULL
        CONSTRAINT DF_Race_IngestedUtc DEFAULT SYSUTCDATETIME();
IF COL_LENGTH(N'dbo.RunnerResult', N'Source') IS NULL
    ALTER TABLE dbo.RunnerResult ADD Source NVARCHAR(32) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'SourceRunnerId') IS NULL
    ALTER TABLE dbo.RunnerResult ADD SourceRunnerId VARCHAR(384) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'IngestedUtc') IS NULL
    ALTER TABLE dbo.RunnerResult ADD IngestedUtc DATETIME2(0) NOT NULL
        CONSTRAINT DF_RunnerResult_IngestedUtc DEFAULT SYSUTCDATETIME();
GO

/* ------------------------------------------------------------------------- */
/* Overseas past-performance history                                         */
/* ------------------------------------------------------------------------- */

/* Runs outside GB/IRE used only as historical features for a horse running
   in a UK/Irish race. Repeated imports are keyed by ImportKey so the same
   source run updates in place instead of duplicating. */
IF OBJECT_ID(N'dbo.OverseasRunnerResult', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OverseasRunnerResult
    (
        OverseasRunnerResultId BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_OverseasRunnerResult PRIMARY KEY,
        HorseId                INT           NOT NULL,
        Source                 NVARCHAR(32)  NOT NULL CONSTRAINT DF_OverseasRunnerResult_Source DEFAULT N'OverseasCsv',
        SourceRaceId           NVARCHAR(128) NULL,
        SourceRunnerId         NVARCHAR(128) NULL,
        HorseName              NVARCHAR(256) NULL,
        Country                NVARCHAR(32)  NOT NULL,
        RaceDate               DATE          NOT NULL,
        CourseName             NVARCHAR(256) NULL,
        RaceType               NVARCHAR(64)  NULL,
        Surface                NVARCHAR(64)  NULL,
        Going                  NVARCHAR(64)  NULL,
        DistanceYards          INT           NULL,
        FinishPos              TINYINT       NULL,
        RunnerCount            TINYINT       NULL,
        OutcomeCode            NVARCHAR(32)  NULL,
        DistanceBeatenLengths  DECIMAL(9,2)  NULL,
        OfficialRating         SMALLINT      NULL,
        Age                    TINYINT       NULL,
        WeightLbs              TINYINT       NULL,
        ImportKey              CHAR(64)      NOT NULL,
        IngestedUtc            DATETIME2(0)  NOT NULL CONSTRAINT DF_OverseasRunnerResult_IngestedUtc DEFAULT SYSUTCDATETIME(),
        UpdatedUtc             DATETIME2(0)  NOT NULL CONSTRAINT DF_OverseasRunnerResult_UpdatedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_OverseasRunnerResult_Horse FOREIGN KEY (HorseId) REFERENCES dbo.Horse(HorseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_OverseasRunnerResult_ImportKey' AND object_id = OBJECT_ID(N'dbo.OverseasRunnerResult', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_OverseasRunnerResult_ImportKey
        ON dbo.OverseasRunnerResult(ImportKey);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OverseasRunnerResult_HorseId_RaceDate' AND object_id = OBJECT_ID(N'dbo.OverseasRunnerResult', N'U'))
BEGIN
    CREATE INDEX IX_OverseasRunnerResult_HorseId_RaceDate
        ON dbo.OverseasRunnerResult(HorseId, RaceDate DESC)
        INCLUDE (Country, RaceType, Surface, Going, DistanceYards, FinishPos, RunnerCount, OutcomeCode);
END;
GO

/* ------------------------------------------------------------------------- */
/* Derived run style                                                         */
/* ------------------------------------------------------------------------- */

/* Parsed early-race position from RunnerResult.Comment. Stored separately so
   the chronological feature pass can join a narrow TINYINT/BIT row instead of
   reading the wide comment text for every runner. Version allows the parser
   rules to be re-run without rebuilding RunnerResult. */
IF OBJECT_ID(N'dbo.RunnerRunStyle', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RunnerRunStyle
    (
        RaceId        INT          NOT NULL,
        HorseId       INT          NOT NULL,
        EarlyPosition TINYINT      NOT NULL,
        HeldUp        BIT          NOT NULL,
        Keen          BIT          NOT NULL,
        SlowStart     BIT          NOT NULL,
        TroubleInRunning BIT       NOT NULL CONSTRAINT DF_RunnerRunStyle_TroubleInRunning DEFAULT 0,
        JumpError     BIT          NOT NULL CONSTRAINT DF_RunnerRunStyle_JumpError DEFAULT 0,
        Version       TINYINT      NOT NULL,
        ClassifiedUtc DATETIME2(0) NOT NULL CONSTRAINT DF_RunnerRunStyle_ClassifiedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_RunnerRunStyle PRIMARY KEY (RaceId, HorseId),
        CONSTRAINT CK_RunnerRunStyle_EarlyPosition CHECK (EarlyPosition BETWEEN 0 AND 5)
    );
END;
GO

IF COL_LENGTH(N'dbo.RunnerRunStyle', N'TroubleInRunning') IS NULL
    ALTER TABLE dbo.RunnerRunStyle ADD TroubleInRunning BIT NOT NULL
        CONSTRAINT DF_RunnerRunStyle_TroubleInRunning DEFAULT 0;
IF COL_LENGTH(N'dbo.RunnerRunStyle', N'JumpError') IS NULL
    ALTER TABLE dbo.RunnerRunStyle ADD JumpError BIT NOT NULL
        CONSTRAINT DF_RunnerRunStyle_JumpError DEFAULT 0;
GO

/* ------------------------------------------------------------------------- */
/* Sectionals and breeding (Racing TV / RaceiQ)                              */
/* ------------------------------------------------------------------------- */

/* Sire/dam/damsire as published by the Racing TV racecard. The model does
   not use the raw names; they key the rolling progeny statistics built by
   the Breeding feature block. */
IF OBJECT_ID(N'dbo.HorsePedigree', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.HorsePedigree
    (
        HorseId          INT           NOT NULL CONSTRAINT PK_HorsePedigree PRIMARY KEY,
        SireName         NVARCHAR(256) NULL,
        DamName          NVARCHAR(256) NULL,
        DamSireName      NVARCHAR(256) NULL,
        Sex              NVARCHAR(32)  NULL,
        Colour           NVARCHAR(64)  NULL,
        FoalingDate      DATE          NULL,
        SourceHorseId    INT           NULL,
        SourceSlug       NVARCHAR(256) NULL,
        Source           NVARCHAR(32)  NOT NULL CONSTRAINT DF_HorsePedigree_Source DEFAULT 'RacingTV',
        FetchedUtc       DATETIME2(0)  NOT NULL CONSTRAINT DF_HorsePedigree_FetchedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_HorsePedigree_Horse FOREIGN KEY (HorseId) REFERENCES dbo.Horse(HorseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HorsePedigree_SireName' AND object_id = OBJECT_ID(N'dbo.HorsePedigree', N'U'))
BEGIN
    CREATE INDEX IX_HorsePedigree_SireName ON dbo.HorsePedigree(SireName);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HorsePedigree_DamName' AND object_id = OBJECT_ID(N'dbo.HorsePedigree', N'U'))
BEGIN
    CREATE INDEX IX_HorsePedigree_DamName ON dbo.HorsePedigree(DamName);
END;
GO

/* One summary row per runner and race. The raw furlong splits stay in
   RawJson for audit/future features; the typed columns are what the
   chronological feature pass reads. */
IF OBJECT_ID(N'dbo.RunnerSectional', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RunnerSectional
    (
        RaceId                    INT           NOT NULL,
        HorseId                   INT           NOT NULL,
        FinishPos                 TINYINT       NULL,
        ClothNumber               TINYINT       NULL,
        SectionCount              TINYINT       NULL,
        Last1FSeconds             REAL          NULL,
        Last2FSeconds             REAL          NULL,
        Last3FSeconds             REAL          NULL,
        Last1FPercentile          REAL          NULL,
        Last2FPercentile          REAL          NULL,
        Last3FPercentile          REAL          NULL,
        EarlyPositionNorm         REAL          NULL,
        ClosingPositionNorm       REAL          NULL,
        PaceStyle                 REAL          NULL,
        FinishSpeedPct            REAL          NULL,
        TimeIndexScore            REAL          NULL,
        MeetingAverageTimeIndex   REAL          NULL,
        WinTimeVsPar              REAL          NULL,
        SourceRaceId              NVARCHAR(64)  NULL,
        RawJson                   VARCHAR(MAX)  COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL,
        Source                    NVARCHAR(32)  NOT NULL CONSTRAINT DF_RunnerSectional_Source DEFAULT 'RacingTV',
        FetchedUtc                DATETIME2(0)  NOT NULL CONSTRAINT DF_RunnerSectional_FetchedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_RunnerSectional PRIMARY KEY (RaceId, HorseId),
        CONSTRAINT FK_RunnerSectional_Race FOREIGN KEY (RaceId) REFERENCES dbo.Race(RaceId),
        CONSTRAINT FK_RunnerSectional_Horse FOREIGN KEY (HorseId) REFERENCES dbo.Horse(HorseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunnerSectional_HorseId' AND object_id = OBJECT_ID(N'dbo.RunnerSectional', N'U'))
BEGIN
    CREATE INDEX IX_RunnerSectional_HorseId ON dbo.RunnerSectional(HorseId, RaceId);
END;
GO

/* ------------------------------------------------------------------------- */
/* Machine learning                                                          */
/* ------------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.MLParameters', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MLParameters
    (
        Id                 INT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_MLParameters PRIMARY KEY,
        RunDate            DATETIME2(0)  NOT NULL CONSTRAINT DF_MLParameters_RunDate DEFAULT SYSUTCDATETIME(),
        EarliestTrainingDate DATE       NULL,
        Units              INT           NOT NULL,
        Dropout            FLOAT         NOT NULL,
        Layers             INT           NOT NULL,
        LearningRate       FLOAT         NOT NULL,
        Epochs             INT           NOT NULL,
        BatchSize          INT           NOT NULL,
        Folds              INT           NOT NULL,
        TrainAccuracy      FLOAT         NULL,
        ValidationAccuracy FLOAT         NULL,
        ValidationLoss     FLOAT         NULL,
        TrainLoss          FLOAT         NULL,
        TrainBrier         FLOAT         NULL,
        Fold               INT           NULL,
        ValidationBrier    FLOAT         NULL,
        ModelArtifact      NVARCHAR(260) NULL,
        ModelHash          NVARCHAR(64)  NULL,
        FeatureSchemaHash  NVARCHAR(64)  NULL,
        ExperimentKey      UNIQUEIDENTIFIER NULL,
        DroppedFeatures    NVARCHAR(MAX) NULL,
        FeatureKeyCount    INT           NULL,
        FeatureCount       INT           NULL,
        IsActive           BIT           NOT NULL CONSTRAINT DF_MLParameters_IsActive DEFAULT 0
    );
END;
GO

IF COL_LENGTH(N'dbo.MLParameters', N'EarliestTrainingDate') IS NULL
BEGIN
    ALTER TABLE dbo.MLParameters ADD EarliestTrainingDate DATE NULL;
END;
GO

/* Evaluation/objective metadata added for the chronological dev/test split,
   race-softmax objective, market offset and seed-aware training. */
IF COL_LENGTH(N'dbo.MLParameters', N'Objective') IS NULL
    ALTER TABLE dbo.MLParameters ADD Objective NVARCHAR(32) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'Seed') IS NULL
    ALTER TABLE dbo.MLParameters ADD Seed INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'BestEpoch') IS NULL
    ALTER TABLE dbo.MLParameters ADD BestEpoch INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'MarketOffsetScale') IS NULL
    ALTER TABLE dbo.MLParameters ADD MarketOffsetScale FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'MarketOffsetMode') IS NULL
    ALTER TABLE dbo.MLParameters ADD MarketOffsetMode NVARCHAR(16) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'MarketBlind') IS NULL
    ALTER TABLE dbo.MLParameters ADD MarketBlind BIT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'BlendModelWeight') IS NULL
    ALTER TABLE dbo.MLParameters ADD BlendModelWeight FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'BlendMarketWeight') IS NULL
    ALTER TABLE dbo.MLParameters ADD BlendMarketWeight FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'NormalizationMode') IS NULL
    ALTER TABLE dbo.MLParameters ADD NormalizationMode NVARCHAR(64) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'FeatureBlocks') IS NULL
    ALTER TABLE dbo.MLParameters ADD FeatureBlocks NVARCHAR(256) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'RaceBatchSize') IS NULL
    ALTER TABLE dbo.MLParameters ADD RaceBatchSize INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TrainingStartDate') IS NULL
    ALTER TABLE dbo.MLParameters ADD TrainingStartDate DATE NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TrainingEndDate') IS NULL
    ALTER TABLE dbo.MLParameters ADD TrainingEndDate DATE NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevStartDate') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevStartDate DATE NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevEndDate') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevEndDate DATE NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestStartDate') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestStartDate DATE NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestEndDate') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestEndDate DATE NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TrainingRaceCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD TrainingRaceCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevRaceCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevRaceCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestRaceCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestRaceCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TrainingRowCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD TrainingRowCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevRowCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevRowCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestRowCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestRowCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevAccuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevAccuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevRaceLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevRaceLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevTop3Accuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevTop3Accuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevMarketRaceLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevMarketRaceLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevMarketTop1Accuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevMarketTop1Accuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevMarketTop3Accuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevMarketTop3Accuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevTemperature') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevTemperature FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevMarketLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevMarketLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevMarketBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevMarketBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevFairMarketLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevFairMarketLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevFairMarketBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevFairMarketBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevBlendLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevBlendLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevBlendBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevBlendBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DevBlendRaceLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD DevBlendRaceLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestAccuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestAccuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestRaceLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestRaceLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestTop3Accuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestTop3Accuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestMarketRaceLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestMarketRaceLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestMarketTop1Accuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestMarketTop1Accuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestMarketTop3Accuracy') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestMarketTop3Accuracy FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestTemperature') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestTemperature FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestMarketLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestMarketLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestMarketBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestMarketBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestFairMarketLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestFairMarketLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestFairMarketBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestFairMarketBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestBlendLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestBlendLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestBlendBrier') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestBlendBrier FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'TestBlendRaceLogLoss') IS NULL
    ALTER TABLE dbo.MLParameters ADD TestBlendRaceLogLoss FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'WinRateAlpha') IS NULL
    ALTER TABLE dbo.MLParameters ADD WinRateAlpha FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'WinRateBeta') IS NULL
    ALTER TABLE dbo.MLParameters ADD WinRateBeta FLOAT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'SelectedOn') IS NULL
    ALTER TABLE dbo.MLParameters ADD SelectedOn NVARCHAR(16) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'ModelArtifact') IS NULL
    ALTER TABLE dbo.MLParameters ADD ModelArtifact NVARCHAR(260) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'ModelHash') IS NULL
    ALTER TABLE dbo.MLParameters ADD ModelHash NVARCHAR(64) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'FeatureSchemaHash') IS NULL
    ALTER TABLE dbo.MLParameters ADD FeatureSchemaHash NVARCHAR(64) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'EnsembleSize') IS NULL
    ALTER TABLE dbo.MLParameters ADD EnsembleSize INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'ExperimentKey') IS NULL
    ALTER TABLE dbo.MLParameters ADD ExperimentKey UNIQUEIDENTIFIER NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'DroppedFeatures') IS NULL
    ALTER TABLE dbo.MLParameters ADD DroppedFeatures NVARCHAR(MAX) NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'FeatureKeyCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD FeatureKeyCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'FeatureCount') IS NULL
    ALTER TABLE dbo.MLParameters ADD FeatureCount INT NULL;
IF COL_LENGTH(N'dbo.MLParameters', N'IsActive') IS NULL
    ALTER TABLE dbo.MLParameters ADD IsActive BIT NOT NULL CONSTRAINT DF_MLParameters_IsActive DEFAULT 0;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_MLParameters_ExperimentKey_Seed'
      AND object_id = OBJECT_ID(N'dbo.MLParameters', N'U')
)
BEGIN
    CREATE INDEX IX_MLParameters_ExperimentKey_Seed
        ON dbo.MLParameters(ExperimentKey, Seed);
END;
GO

/* ------------------------------------------------------------------------- */
/* Live market data (matching the tables the repository also creates lazily) */
/* ------------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.UpcomingRaces', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UpcomingRaces
    (
        UpcomingRaceId     INT           IDENTITY(1,1) PRIMARY KEY,
        MarketId           NVARCHAR(32)  NOT NULL,
        RaceDate           DATE          NOT NULL,
        ScheduledOff       TIME(0)       NULL,
        VenueName          NVARCHAR(256) NULL,
        VenueCountry       NVARCHAR(128) NULL,
        Title              NVARCHAR(512) NULL,
        RaceDetails        NVARCHAR(MAX) NULL,
        RaceType           NVARCHAR(128) NULL,
        Class              TINYINT       NULL,
        AgeRestriction     NVARCHAR(64)  NULL,
        Surface            NVARCHAR(64)  NULL,
        Going              NVARCHAR(30)  NULL,
        DistanceYards      SMALLINT      NULL,
        DistanceText       NVARCHAR(64)  NULL,
        RunnerCount        TINYINT       NULL,
        BackBookPercentage DECIMAL(9,2)  NULL,
        LayBookPercentage  DECIMAL(9,2)  NULL,
        CreatedUtc         DATETIME2(0)  NOT NULL DEFAULT SYSUTCDATETIME(),
        LastUpdatedUtc     DATETIME2(0)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_UpcomingRaces_MarketId' AND object_id = OBJECT_ID(N'dbo.UpcomingRaces', N'U'))
BEGIN
    CREATE UNIQUE INDEX IX_UpcomingRaces_MarketId ON dbo.UpcomingRaces(MarketId);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_UpcomingRaces_RaceDateVenue' AND object_id = OBJECT_ID(N'dbo.UpcomingRaces', N'U'))
BEGIN
    CREATE INDEX IX_UpcomingRaces_RaceDateVenue ON dbo.UpcomingRaces(RaceDate, VenueName);
END;
GO

IF OBJECT_ID(N'dbo.RaceScreen', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RaceScreen
    (
        RaceScreenId       BIGINT        IDENTITY(1,1) PRIMARY KEY,
        MarketId           NVARCHAR(32)  NULL,
        RaceDate           DATE          NULL,
        OffTime            TIME(0)       NULL,
        Title              NVARCHAR(512) NULL,
        VenueName          NVARCHAR(256) NULL,
        VenueCountry       NVARCHAR(128) NULL,
        EventDateText      NVARCHAR(128) NULL,
        RaceDetails        NVARCHAR(MAX) NULL,
        BackBookPercentage DECIMAL(9,2)  NULL,
        LayBookPercentage  DECIMAL(9,2)  NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.RunnerFlow', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RunnerFlow
    (
        RunnerFlowId BIGINT        IDENTITY(1,1) PRIMARY KEY,
        MarketId     NVARCHAR(32)  NULL,
        SelectionId  NVARCHAR(32)  NULL,
        ClothNumber  TINYINT       NULL,
        Draw         TINYINT       NULL,
        HorseName    NVARCHAR(256) NULL,
        JockeyName   NVARCHAR(256) NULL,
        BackPrice1   DECIMAL(9,2)  NULL,
        BackPrice2   DECIMAL(9,2)  NULL,
        BackPrice3   DECIMAL(9,2)  NULL,
        LayPrice1    DECIMAL(9,2)  NULL,
        LayPrice2    DECIMAL(9,2)  NULL,
        LayPrice3    DECIMAL(9,2)  NULL,
        CapturedUtc  DATETIME2(0)  NOT NULL CONSTRAINT DF_RunnerFlow_CapturedUtc DEFAULT SYSUTCDATETIME(),
        AiOdds       FLOAT         NULL
    );
END;
GO

IF COL_LENGTH(N'dbo.RunnerFlow', N'CapturedUtc') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD CapturedUtc DATETIME2(0) NOT NULL
        CONSTRAINT DF_RunnerFlow_CapturedUtc DEFAULT SYSUTCDATETIME();
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunnerFlow_MarketSelectionPrice' AND object_id = OBJECT_ID(N'dbo.RunnerFlow', N'U'))
BEGIN
    CREATE INDEX IX_RunnerFlow_MarketSelectionPrice
        ON dbo.RunnerFlow(MarketId, SelectionId, RunnerFlowId)
        INCLUDE (HorseName, BackPrice1);
END;
GO

IF OBJECT_ID(N'dbo.PlacedBet', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PlacedBet
    (
        PlacedBetId       BIGINT        IDENTITY(1,1) PRIMARY KEY,
        MarketId          NVARCHAR(32)  NOT NULL,
        SelectionId       NVARCHAR(32)  NULL,
        HorseName         NVARCHAR(256) NULL,
        RequestedOdds     DECIMAL(9,2)  NOT NULL,
        EffectiveOdds     DECIMAL(9,2)  NOT NULL,
        Stake             DECIMAL(18,2) NOT NULL,
        AiProbability     FLOAT         NOT NULL,
        MarketProbability FLOAT         NOT NULL,
        Differential      FLOAT         NOT NULL,
        PlacedUtc         DATETIME2(0)  NOT NULL
    );

    CREATE INDEX IX_PlacedBet_MarketId ON dbo.PlacedBet(MarketId);
END;
GO

/* ------------------------------------------------------------------------- */
/* Weather and going history                                                 */
/* ------------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.CourseWeatherDaily', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CourseWeatherDaily
    (
        CourseId         SMALLINT     NOT NULL,
        WeatherDate      DATE         NOT NULL,
        PrecipitationMm  REAL         NULL,
        RainMm           REAL         NULL,
        TempMaxC         REAL         NULL,
        TempMinC         REAL         NULL,
        WindMaxKph       REAL         NULL,
        WindGustMaxKph   REAL         NULL,
        WindDirectionDominant REAL   NULL,
        RelativeHumidityMean  REAL   NULL,
        DewPointMean          REAL   NULL,
        PrecipitationHours    REAL   NULL,
        SnowfallCm            REAL   NULL,
        SoilMoisture0To7      REAL   NULL,
        SoilMoisture0To28     REAL   NULL,
        Et0Mm            REAL         NULL,
        Source           NVARCHAR(32) NULL,
        FetchedUtc       DATETIME2(0) NOT NULL
            CONSTRAINT DF_CourseWeatherDaily_FetchedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_CourseWeatherDaily PRIMARY KEY (CourseId, WeatherDate),
        CONSTRAINT FK_CourseWeatherDaily_Course FOREIGN KEY (CourseId)
            REFERENCES dbo.Course(CourseId)
    );
END;
GO

IF COL_LENGTH(N'dbo.CourseWeatherDaily', N'WindDirectionDominant') IS NULL
    ALTER TABLE dbo.CourseWeatherDaily ADD WindDirectionDominant REAL NULL;
IF COL_LENGTH(N'dbo.CourseWeatherDaily', N'RelativeHumidityMean') IS NULL
    ALTER TABLE dbo.CourseWeatherDaily ADD RelativeHumidityMean REAL NULL;
IF COL_LENGTH(N'dbo.CourseWeatherDaily', N'DewPointMean') IS NULL
    ALTER TABLE dbo.CourseWeatherDaily ADD DewPointMean REAL NULL;
IF COL_LENGTH(N'dbo.CourseWeatherDaily', N'PrecipitationHours') IS NULL
    ALTER TABLE dbo.CourseWeatherDaily ADD PrecipitationHours REAL NULL;
IF COL_LENGTH(N'dbo.CourseWeatherDaily', N'SnowfallCm') IS NULL
    ALTER TABLE dbo.CourseWeatherDaily ADD SnowfallCm REAL NULL;
IF COL_LENGTH(N'dbo.CourseWeatherDaily', N'SoilMoisture0To7') IS NULL
    ALTER TABLE dbo.CourseWeatherDaily ADD SoilMoisture0To7 REAL NULL;
IF COL_LENGTH(N'dbo.CourseWeatherDaily', N'SoilMoisture0To28') IS NULL
    ALTER TABLE dbo.CourseWeatherDaily ADD SoilMoisture0To28 REAL NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CourseWeatherDaily_Date' AND object_id = OBJECT_ID(N'dbo.CourseWeatherDaily', N'U'))
BEGIN
    CREATE INDEX IX_CourseWeatherDaily_Date ON dbo.CourseWeatherDaily(WeatherDate);
END;
GO

IF OBJECT_ID(N'dbo.RaceWeather', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RaceWeather
    (
        RaceId                INT          NOT NULL,
        CourseId              SMALLINT     NOT NULL,
        WeatherDate           DATE         NOT NULL,
        RainPrev1dMm          REAL         NULL,
        RainPrev3dMm          REAL         NULL,
        RainPrev7dMm          REAL         NULL,
        RainPrev14dMm         REAL         NULL,
        RainRaceDayMm         REAL         NULL,
        WeatherTempMaxC       REAL         NULL,
        WeatherTempMinC       REAL         NULL,
        WeatherWindMaxKph     REAL         NULL,
        WeatherWindDirectionDegrees REAL NULL,
        WeatherHumidity       REAL         NULL,
        WeatherDewPointC      REAL         NULL,
        WeatherRainHoursPrev1 REAL         NULL,
        WeatherFrostDaysPrev7 TINYINT      NULL,
        WeatherSoilMoisture0To7 REAL      NULL,
        WeatherSoilMoisture0To28 REAL     NULL,
        WeatherRainAnomaly14dMm REAL      NULL,
        WeatherSoilMoistureAnomaly REAL   NULL,
        WeatherEt0Prev7dMm    REAL         NULL,
        DaysSinceLastMeeting  SMALLINT     NULL,
        LastGoingAtCourse     NVARCHAR(30) NULL,
        WeatherGoingIndex     REAL         NULL,
        WeatherSoftRisk       REAL         NULL,
        Source                NVARCHAR(32) NULL,
        FetchedUtc            DATETIME2(0) NOT NULL
            CONSTRAINT DF_RaceWeather_FetchedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_RaceWeather PRIMARY KEY (RaceId)
    );
END;
GO

IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherWindDirectionDegrees') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherWindDirectionDegrees REAL NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherHumidity') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherHumidity REAL NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherDewPointC') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherDewPointC REAL NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherRainHoursPrev1') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherRainHoursPrev1 REAL NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherFrostDaysPrev7') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherFrostDaysPrev7 TINYINT NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherSoilMoisture0To7') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherSoilMoisture0To7 REAL NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherSoilMoisture0To28') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherSoilMoisture0To28 REAL NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherRainAnomaly14dMm') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherRainAnomaly14dMm REAL NULL;
IF COL_LENGTH(N'dbo.RaceWeather', N'WeatherSoilMoistureAnomaly') IS NULL
    ALTER TABLE dbo.RaceWeather ADD WeatherSoilMoistureAnomaly REAL NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RaceWeather_CourseId_WeatherDate' AND object_id = OBJECT_ID(N'dbo.RaceWeather', N'U'))
BEGIN
    CREATE INDEX IX_RaceWeather_CourseId_WeatherDate ON dbo.RaceWeather(CourseId, WeatherDate);
END;
GO

IF OBJECT_ID(N'dbo.GoingSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.GoingSnapshot
    (
        GoingSnapshotId BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_GoingSnapshot PRIMARY KEY,
        UpcomingRaceId  INT           NULL,
        MarketId        NVARCHAR(64)  NULL,
        VenueName       NVARCHAR(256) NULL,
        RaceDate        DATE          NULL,
        Going           NVARCHAR(30)  NULL,
        Surface         NVARCHAR(64)  NULL,
        CapturedUtc     DATETIME2(0)  NOT NULL
            CONSTRAINT DF_GoingSnapshot_CapturedUtc DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_GoingSnapshot_MarketId_CapturedUtc' AND object_id = OBJECT_ID(N'dbo.GoingSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_GoingSnapshot_MarketId_CapturedUtc ON dbo.GoingSnapshot(MarketId, CapturedUtc);
END;
GO

-- Natural-key uniqueness and provenance indexes. Migrations 002/003 create
-- these on databases provisioned before this script carried them, so they
-- are repeated here (guarded) to make a manual `sqlcmd -i Schema.sql`
-- install converge with a bootstrapper-provisioned one. The bootstrapper
-- path simply skips them as already present.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Course_Name' AND object_id = OBJECT_ID(N'dbo.Course', N'U'))
    CREATE UNIQUE INDEX UX_Course_Name ON dbo.Course(Name);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Trainer_Name' AND object_id = OBJECT_ID(N'dbo.Trainer', N'U'))
    CREATE UNIQUE INDEX UX_Trainer_Name ON dbo.Trainer(Name);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Jockey_Name' AND object_id = OBJECT_ID(N'dbo.Jockey', N'U'))
    CREATE UNIQUE INDEX UX_Jockey_Name ON dbo.Jockey(Name);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Horse_Name' AND object_id = OBJECT_ID(N'dbo.Horse', N'U'))
    CREATE UNIQUE INDEX UX_Horse_Name ON dbo.Horse(Name);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_RunnerResult_RaceId_HorseId' AND object_id = OBJECT_ID(N'dbo.RunnerResult', N'U'))
    CREATE UNIQUE INDEX UX_RunnerResult_RaceId_HorseId ON dbo.RunnerResult(RaceId, HorseId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PlacedBet_MarketId' AND object_id = OBJECT_ID(N'dbo.PlacedBet', N'U'))
    CREATE UNIQUE INDEX UX_PlacedBet_MarketId ON dbo.PlacedBet(MarketId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Race_SourceRaceId' AND object_id = OBJECT_ID(N'dbo.Race', N'U'))
BEGIN
    CREATE INDEX IX_Race_SourceRaceId ON dbo.Race(Source, SourceRaceId);
END;
GO

-- RaceDate-leading index for date-range scans (GetRaceIdsBetweenDates,
-- earliest/latest race date). Migration 008 assumed this index existed.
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

/* ------------------------------------------------------------------------- */
/* Point-in-time racecards, official course conditions and non-runners       */
/* ------------------------------------------------------------------------- */

/* Canonical mapping from source-specific horse ids to the internal Horse row.
   The schema is repeated in migration 016; existing Racing TV pedigree ids are
   seeded by that migration. */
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
    CREATE UNIQUE INDEX UX_HorseSourceIdentity_Source_SourceHorseId ON dbo.HorseSourceIdentity(Source, SourceHorseId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HorseSourceIdentity_HorseId' AND object_id = OBJECT_ID(N'dbo.HorseSourceIdentity', N'U'))
    CREATE INDEX IX_HorseSourceIdentity_HorseId ON dbo.HorseSourceIdentity(HorseId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HorseSourceIdentity_NormalizedName' AND object_id = OBJECT_ID(N'dbo.HorseSourceIdentity', N'U'))
    CREATE INDEX IX_HorseSourceIdentity_NormalizedName ON dbo.HorseSourceIdentity(NormalizedName);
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
    CREATE UNIQUE INDEX UX_CourseConditionSnapshot_Fixture_Content ON dbo.CourseConditionSnapshot(FixtureYear, FixtureId, ContentHash);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CourseConditionSnapshot_Date_Course' AND object_id = OBJECT_ID(N'dbo.CourseConditionSnapshot', N'U'))
    CREATE INDEX IX_CourseConditionSnapshot_Date_Course ON dbo.CourseConditionSnapshot(FixtureDate, CourseId, CapturedUtc);
GO

IF OBJECT_ID(N'dbo.CourseConditionTrackSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CourseConditionTrackSnapshot
    (
        TrackSnapshotId        BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_CourseConditionTrackSnapshot PRIMARY KEY,
        ConditionSnapshotId    BIGINT        NOT NULL,
        SourceTrackId          INT           NULL,
        RaceType               NVARCHAR(64)  NULL,
        SubTrack               NVARCHAR(128) NULL,
        SubCourse              NVARCHAR(128) NULL,
        GroundText             NVARCHAR(128) NULL,
        ConditionInPlacesText  NVARCHAR(128) NULL,
        GoingStick             FLOAT         NULL,
        GoingStickUpdatedAt    DATETIME2(0)  NULL,
        GoingStickComment      NVARCHAR(512) NULL,
        GroundComment          NVARCHAR(128) NULL,
        SourceUpdatedAt        DATETIME2(0)  NULL,
        CONSTRAINT FK_CourseConditionTrackSnapshot_Snapshot FOREIGN KEY (ConditionSnapshotId)
            REFERENCES dbo.CourseConditionSnapshot(ConditionSnapshotId) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CourseConditionTrackSnapshot_Snapshot' AND object_id = OBJECT_ID(N'dbo.CourseConditionTrackSnapshot', N'U'))
    CREATE INDEX IX_CourseConditionTrackSnapshot_Snapshot ON dbo.CourseConditionTrackSnapshot(ConditionSnapshotId);
GO

IF OBJECT_ID(N'dbo.CourseConditionHistory', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CourseConditionHistory
    (
        ConditionHistoryId     BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_CourseConditionHistory PRIMARY KEY,
        FixtureYear            SMALLINT      NOT NULL,
        FixtureId              INT           NOT NULL,
        CourseId               SMALLINT      NULL,
        CourseName             NVARCHAR(256) NULL,
        FixtureDate            DATE          NULL,
        SourceTimestamp        DATETIME2(0)  NULL,
        TrackType              NVARCHAR(32)  NULL,
        GroundText             NVARCHAR(128) NULL,
        ConditionInPlacesText  NVARCHAR(128) NULL,
        GoingStick             FLOAT         NULL,
        GoingStickUpdatedAt    DATETIME2(0)  NULL,
        GoingStickComment      NVARCHAR(512) NULL,
        GroundComment          NVARCHAR(MAX) NULL,
        Rails                  NVARCHAR(2000) NULL,
        Stalls                 NVARCHAR(1000) NULL,
        WateringStatus         NVARCHAR(128) NULL,
        Watering               NVARCHAR(2000) NULL,
        Weather                NVARCHAR(2000) NULL,
        Abandoned              BIT           NOT NULL CONSTRAINT DF_CourseConditionHistory_Abandoned DEFAULT 0,
        AbandonmentText        NVARCHAR(1000) NULL,
        TracksJson             NVARCHAR(MAX) NULL,
        ContentHash            CHAR(64)      NOT NULL,
        FetchedUtc             DATETIME2(0)  NOT NULL CONSTRAINT DF_CourseConditionHistory_FetchedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CourseConditionHistory_Course FOREIGN KEY (CourseId) REFERENCES dbo.Course(CourseId)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CourseConditionHistory_Fixture_Content' AND object_id = OBJECT_ID(N'dbo.CourseConditionHistory', N'U'))
    CREATE UNIQUE INDEX UX_CourseConditionHistory_Fixture_Content ON dbo.CourseConditionHistory(FixtureYear, FixtureId, ContentHash);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CourseConditionHistory_Date' AND object_id = OBJECT_ID(N'dbo.CourseConditionHistory', N'U'))
    CREATE INDEX IX_CourseConditionHistory_Date ON dbo.CourseConditionHistory(FixtureDate, CourseId, SourceTimestamp);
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
    CREATE UNIQUE INDEX UX_RacecardSnapshot_SourceRace_Content ON dbo.RacecardSnapshot(FixtureYear, FixtureId, SourceRaceId, DivisionSequence, ContentHash);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardSnapshot_Date_Course' AND object_id = OBJECT_ID(N'dbo.RacecardSnapshot', N'U'))
    CREATE INDEX IX_RacecardSnapshot_Date_Course ON dbo.RacecardSnapshot(FixtureDate, CourseId, CapturedUtc);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardSnapshot_SourceRace' AND object_id = OBJECT_ID(N'dbo.RacecardSnapshot', N'U'))
    CREATE INDEX IX_RacecardSnapshot_SourceRace ON dbo.RacecardSnapshot(FixtureYear, FixtureId, SourceRaceId, DivisionSequence, CapturedUtc);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardSnapshot_RaceId' AND object_id = OBJECT_ID(N'dbo.RacecardSnapshot', N'U'))
    CREATE INDEX IX_RacecardSnapshot_RaceId ON dbo.RacecardSnapshot(RaceId, CapturedUtc);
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
    CREATE INDEX IX_RacecardRunnerSnapshot_Snapshot ON dbo.RacecardRunnerSnapshot(RacecardSnapshotId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardRunnerSnapshot_HorseId' AND object_id = OBJECT_ID(N'dbo.RacecardRunnerSnapshot', N'U'))
    CREATE INDEX IX_RacecardRunnerSnapshot_HorseId ON dbo.RacecardRunnerSnapshot(HorseId, RacecardSnapshotId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RacecardRunnerSnapshot_SourceAnimalId' AND object_id = OBJECT_ID(N'dbo.RacecardRunnerSnapshot', N'U'))
    CREATE INDEX IX_RacecardRunnerSnapshot_SourceAnimalId ON dbo.RacecardRunnerSnapshot(SourceAnimalId, RacecardSnapshotId);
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
    CREATE UNIQUE INDEX UX_NonRunnerEvent_Source_Race_Runner ON dbo.NonRunnerEvent(Source, RaceKey, RunnerKey);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_NonRunnerEvent_Date_Course' AND object_id = OBJECT_ID(N'dbo.NonRunnerEvent', N'U'))
    CREATE INDEX IX_NonRunnerEvent_Date_Course ON dbo.NonRunnerEvent(FixtureDate, CourseName, SourceRaceId);
GO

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
    CREATE INDEX IX_BhaFixtureCaptureCheckpoint_Date ON dbo.BhaFixtureCaptureCheckpoint(FixtureDate);
GO
