/*
    Market-book, multi-bookmaker odds, independent-rating and tracking-data
    storage for the live/backtest data expansion.

    * RunnerFlow gains the order-book depth/traded-volume fields captured from
      the live Betfair exchange page at the scheduled T-60/30/15/5 windows.
    * MarketBookSnapshot stores timestamped runner-level exchange book
      snapshots for both live captures and Betfair Historical Data
      ADVANCED/PRO imports (prices, sizes, traded volume, projected SP and
      optional full price-ladder JSON).
    * BookmakerOddsSnapshot stores the multi-bookmaker panel (one row per
      race/runner/bookmaker/version). Identical repeated captures only advance
      LastObservedUtc, preserving the change/move timeline.
    * RunnerRatingSnapshot stores independent pre-race ratings (Timeform stars
      1-2-3 from Sporting Life racecards, and BHA performance figures) as well
      as generic licensed rating/speed-figure imports.
    * RunnerTrackingData stores optional GPS/tracking metrics (ground loss,
      wide trip, stride data) from licensed exports such as TPD/Trakus.
*/

IF COL_LENGTH(N'dbo.RunnerFlow', N'BackSize1') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD BackSize1 DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'BackSize2') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD BackSize2 DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'BackSize3') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD BackSize3 DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'LaySize1') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD LaySize1 DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'LaySize2') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD LaySize2 DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'LaySize3') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD LaySize3 DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'TotalMatched') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD TotalMatched DECIMAL(18,2) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'ProjectedSP') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD ProjectedSP DECIMAL(9,3) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'LastTradedPrice') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD LastTradedPrice DECIMAL(9,3) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'BackBookPercentage') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD BackBookPercentage DECIMAL(9,3) NULL;
IF COL_LENGTH(N'dbo.RunnerFlow', N'LayBookPercentage') IS NULL
    ALTER TABLE dbo.RunnerFlow ADD LayBookPercentage DECIMAL(9,3) NULL;
GO

IF OBJECT_ID(N'dbo.MarketBookSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MarketBookSnapshot
    (
        MarketBookSnapshotId BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_MarketBookSnapshot PRIMARY KEY,
        Source               NVARCHAR(32)  NOT NULL CONSTRAINT DF_MarketBookSnapshot_Source DEFAULT 'BetfairLive',
        MarketId             NVARCHAR(64)  NULL,
        RaceId               INT           NULL,
        UpcomingRaceId       INT           NULL,
        SelectionId          NVARCHAR(64)  NULL,
        HorseName            NVARCHAR(256) NULL,
        NormalizedHorseName  NVARCHAR(256) NULL,
        ClothNumber          TINYINT       NULL,
        CapturedUtc          DATETIME2(0)  NOT NULL,
        ScheduledOffUtc      DATETIME2(0)  NULL,
        MinutesToOff         REAL          NULL,
        SnapshotWindowMinutes SMALLINT     NULL,
        BackPrice1           DECIMAL(9,3)  NULL,
        BackPrice2           DECIMAL(9,3)  NULL,
        BackPrice3           DECIMAL(9,3)  NULL,
        BackSize1            DECIMAL(18,2) NULL,
        BackSize2            DECIMAL(18,2) NULL,
        BackSize3            DECIMAL(18,2) NULL,
        LayPrice1            DECIMAL(9,3)  NULL,
        LayPrice2            DECIMAL(9,3)  NULL,
        LayPrice3            DECIMAL(9,3)  NULL,
        LaySize1             DECIMAL(18,2) NULL,
        LaySize2             DECIMAL(18,2) NULL,
        LaySize3             DECIMAL(18,2) NULL,
        LastTradedPrice      DECIMAL(9,3)  NULL,
        TradedVolume         DECIMAL(18,2) NULL,
        MarketTotalMatched   DECIMAL(18,2) NULL,
        ProjectedSP          DECIMAL(9,3)  NULL,
        BackBookPercentage   DECIMAL(9,3)  NULL,
        LayBookPercentage    DECIMAL(9,3)  NULL,
        PriceLadderJson      NVARCHAR(MAX) NULL,
        ContentHash          CHAR(64)      NOT NULL
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_MarketBookSnapshot_Market_Horse_Time' AND object_id = OBJECT_ID(N'dbo.MarketBookSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_MarketBookSnapshot_Market_Horse_Time
        ON dbo.MarketBookSnapshot(MarketId, NormalizedHorseName, CapturedUtc);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_MarketBookSnapshot_Race_Time' AND object_id = OBJECT_ID(N'dbo.MarketBookSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_MarketBookSnapshot_Race_Time
        ON dbo.MarketBookSnapshot(RaceId, CapturedUtc);
END;
GO

IF OBJECT_ID(N'dbo.BookmakerOddsSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BookmakerOddsSnapshot
    (
        BookmakerOddsSnapshotId BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_BookmakerOddsSnapshot PRIMARY KEY,
        Source                  NVARCHAR(32)  NOT NULL CONSTRAINT DF_BookmakerOddsSnapshot_Source DEFAULT 'SportingLife',
        RaceId                  INT           NULL,
        UpcomingRaceId          INT           NULL,
        MarketId                NVARCHAR(64)  NULL,
        FixtureDate             DATE          NOT NULL,
        CourseName              NVARCHAR(256) NULL,
        ScheduledOff            TIME(0)       NULL,
        RaceTitle               NVARCHAR(512) NULL,
        HorseName               NVARCHAR(256) NULL,
        NormalizedHorseName     NVARCHAR(256) NOT NULL,
        ClothNumber             TINYINT       NULL,
        Bookmaker               NVARCHAR(128) NOT NULL,
        DecimalOdds             DECIMAL(9,3)  NOT NULL,
        FractionalOdds          NVARCHAR(32)  NULL,
        BestOdds                BIT           NOT NULL CONSTRAINT DF_BookmakerOddsSnapshot_BestOdds DEFAULT 0,
        MarketName              NVARCHAR(128) NULL,
        CapturedUtc             DATETIME2(0)  NOT NULL,
        LastObservedUtc         DATETIME2(0)  NOT NULL,
        ContentHash             CHAR(64)      NOT NULL
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BookmakerOddsSnapshot_Content' AND object_id = OBJECT_ID(N'dbo.BookmakerOddsSnapshot', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_BookmakerOddsSnapshot_Content
        ON dbo.BookmakerOddsSnapshot(Source, FixtureDate, RaceTitle, NormalizedHorseName, Bookmaker, ContentHash)
        WHERE RaceTitle IS NOT NULL;
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BookmakerOddsSnapshot_Date_Course_Time' AND object_id = OBJECT_ID(N'dbo.BookmakerOddsSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_BookmakerOddsSnapshot_Date_Course_Time
        ON dbo.BookmakerOddsSnapshot(FixtureDate, CourseName, ScheduledOff, CapturedUtc)
        INCLUDE (NormalizedHorseName, Bookmaker, DecimalOdds, RaceId, Source);
END;
GO

IF OBJECT_ID(N'dbo.RunnerRatingSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RunnerRatingSnapshot
    (
        RunnerRatingSnapshotId BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_RunnerRatingSnapshot PRIMARY KEY,
        Source                 NVARCHAR(32)  NOT NULL,
        RaceId                 INT           NULL,
        UpcomingRaceId         INT           NULL,
        FixtureDate            DATE          NOT NULL,
        CourseName             NVARCHAR(256) NULL,
        ScheduledOff           TIME(0)       NULL,
        RaceTitle              NVARCHAR(512) NULL,
        HorseName              NVARCHAR(256) NULL,
        NormalizedHorseName    NVARCHAR(256) NOT NULL,
        ClothNumber            TINYINT       NULL,
        CapturedUtc            DATETIME2(0)  NOT NULL,
        LastObservedUtc        DATETIME2(0)  NOT NULL,
        TimeformStars          TINYINT       NULL,
        TimeformRating123      TINYINT       NULL,
        OfficialRating         SMALLINT      NULL,
        PerformanceFigure      REAL          NULL,
        RatingValue            REAL          NULL,
        RatingType             NVARCHAR(32)  NULL,
        IsPreRace              BIT           NOT NULL CONSTRAINT DF_RunnerRatingSnapshot_IsPreRace DEFAULT 1,
        ContentHash            CHAR(64)      NOT NULL
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_RunnerRatingSnapshot_Content' AND object_id = OBJECT_ID(N'dbo.RunnerRatingSnapshot', N'U'))
BEGIN
    CREATE UNIQUE INDEX UX_RunnerRatingSnapshot_Content
        ON dbo.RunnerRatingSnapshot(Source, FixtureDate, RaceTitle, NormalizedHorseName, IsPreRace, ContentHash)
        WHERE RaceTitle IS NOT NULL;
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunnerRatingSnapshot_Date_Course' AND object_id = OBJECT_ID(N'dbo.RunnerRatingSnapshot', N'U'))
BEGIN
    CREATE INDEX IX_RunnerRatingSnapshot_Date_Course
        ON dbo.RunnerRatingSnapshot(FixtureDate, CourseName, ScheduledOff, Source)
        INCLUDE (NormalizedHorseName, TimeformStars, TimeformRating123, PerformanceFigure, RatingValue, RaceId);
END;
GO

IF OBJECT_ID(N'dbo.RunnerTrackingData', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RunnerTrackingData
    (
        RunnerTrackingDataId BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_RunnerTrackingData PRIMARY KEY,
        Source               NVARCHAR(32)  NOT NULL,
        RaceId               INT           NULL,
        FixtureDate          DATE          NULL,
        CourseName           NVARCHAR(256) NULL,
        HorseName            NVARCHAR(256) NULL,
        NormalizedHorseName  NVARCHAR(256) NOT NULL,
        GroundLossLengths    REAL          NULL,
        GroundLossYards      REAL          NULL,
        WideTripFlag         BIT           NULL,
        WideTripYards        REAL          NULL,
        StrideLengthM        REAL          NULL,
        StrideFrequencyHz    REAL          NULL,
        EarlyPositionNorm    REAL          NULL,
        ClosingPositionNorm  REAL          NULL,
        MaxSpeedMps          REAL          NULL,
        AverageSpeedMps      REAL          NULL,
        PositionDataJson     NVARCHAR(MAX) NULL,
        CapturedUtc          DATETIME2(0)  NOT NULL CONSTRAINT DF_RunnerTrackingData_CapturedUtc DEFAULT SYSUTCDATETIME(),
        SourceKey            NVARCHAR(256) NULL,
        ContentHash          CHAR(64)      NOT NULL
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunnerTrackingData_Race_Horse' AND object_id = OBJECT_ID(N'dbo.RunnerTrackingData', N'U'))
BEGIN
    CREATE INDEX IX_RunnerTrackingData_Race_Horse
        ON dbo.RunnerTrackingData(RaceId, NormalizedHorseName, Source);
END;
GO
