/*
    Overseas past-performance history for horses running in the UK or Ireland.
    These rows are history features only, never training races, and are only
    linked to horses whose target race is in the UK or Ireland.
*/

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
