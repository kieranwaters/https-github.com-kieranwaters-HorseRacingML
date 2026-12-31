/*
    Staging tables for pre-1988 public-domain OCR sources (Internet Archive
    Racing Calendar / Ruff's Guide and manually supplied OCR files).

    These tables are deliberately isolated from Race/RunnerResult/Horse:
    OCR text has noisy names, no stable horse/jockey/trainer IDs and no
    pre-off odds. Rows are reviewable candidates with raw-text provenance
    and confidence scores; they are never used for training automatically.
*/

IF OBJECT_ID(N'dbo.Pre1988OcrSource', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Pre1988OcrSource
    (
        OcrSourceId          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Pre1988OcrSource PRIMARY KEY,
        Provider             NVARCHAR(64)   NOT NULL CONSTRAINT DF_Pre1988OcrSource_Provider DEFAULT N'InternetArchive',
        Identifier           NVARCHAR(256)  NOT NULL,
        Title                NVARCHAR(512)  NULL,
        SourceYear           INT             NULL,
        SourceUrl            NVARCHAR(512)  NULL,
        OcrUrl               NVARCHAR(512)  NULL,
        Rights               NVARCHAR(512)  NULL,
        ContentHash          CHAR(64)        NOT NULL,
        OcrCharCount         INT             NOT NULL,
        RawOcrText           NVARCHAR(MAX)   NOT NULL,
        LastParseRaceCount   INT             NOT NULL CONSTRAINT DF_Pre1988OcrSource_RaceCount DEFAULT 0,
        LastParseRunnerCount INT             NOT NULL CONSTRAINT DF_Pre1988OcrSource_RunnerCount DEFAULT 0,
        FirstDownloadedUtc   DATETIME2(0)    NOT NULL CONSTRAINT DF_Pre1988OcrSource_FirstDownloadedUtc DEFAULT SYSUTCDATETIME(),
        LastParsedUtc        DATETIME2(0)    NOT NULL CONSTRAINT DF_Pre1988OcrSource_LastParsedUtc DEFAULT SYSUTCDATETIME()
    );

    CREATE UNIQUE INDEX UX_Pre1988OcrSource_Provider_Identifier
        ON dbo.Pre1988OcrSource (Provider, Identifier);
    CREATE INDEX IX_Pre1988OcrSource_SourceYear
        ON dbo.Pre1988OcrSource (SourceYear);
END;
GO

IF OBJECT_ID(N'dbo.Pre1988OcrRaceCandidate', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Pre1988OcrRaceCandidate
    (
        OcrRaceCandidateId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Pre1988OcrRaceCandidate PRIMARY KEY,
        OcrSourceId        BIGINT        NOT NULL,
        SequenceNo         INT           NOT NULL,
        MeetingName        NVARCHAR(128) NULL,
        MeetingDate        DATE          NULL,
        RaceTitle          NVARCHAR(512) NULL,
        DistanceText       NVARCHAR(64)  NULL,
        StartLine          INT           NOT NULL,
        EndLine            INT           NOT NULL,
        Confidence         TINYINT       NOT NULL,
        RawText            NVARCHAR(MAX) NULL,
        CreatedUtc         DATETIME2(0)  NOT NULL CONSTRAINT DF_Pre1988OcrRaceCandidate_CreatedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Pre1988OcrRaceCandidate_Source
            FOREIGN KEY (OcrSourceId) REFERENCES dbo.Pre1988OcrSource (OcrSourceId) ON DELETE CASCADE
    );

    CREATE UNIQUE INDEX UX_Pre1988OcrRaceCandidate_Source_Sequence
        ON dbo.Pre1988OcrRaceCandidate (OcrSourceId, SequenceNo);
    CREATE INDEX IX_Pre1988OcrRaceCandidate_MeetingDate
        ON dbo.Pre1988OcrRaceCandidate (MeetingDate, MeetingName)
        INCLUDE (OcrSourceId, RaceTitle, Confidence, StartLine, EndLine);
END;
GO

IF OBJECT_ID(N'dbo.Pre1988OcrRunnerCandidate', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Pre1988OcrRunnerCandidate
    (
        OcrRunnerCandidateId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Pre1988OcrRunnerCandidate PRIMARY KEY,
        OcrRaceCandidateId   BIGINT        NOT NULL,
        SequenceNo           INT           NOT NULL,
        HorseName            NVARCHAR(256) NULL,
        NormalizedHorseName  NVARCHAR(256) NULL,
        OwnerName            NVARCHAR(256) NULL,
        JockeyName           NVARCHAR(128) NULL,
        AgeText              NVARCHAR(32)  NULL,
        WeightText           NVARCHAR(32)  NULL,
        FinishPosition       INT           NULL,
        RawLine              NVARCHAR(1024) NULL,
        LineNumber           INT           NOT NULL,
        Confidence           TINYINT       NOT NULL,
        CreatedUtc           DATETIME2(0)  NOT NULL CONSTRAINT DF_Pre1988OcrRunnerCandidate_CreatedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Pre1988OcrRunnerCandidate_Race
            FOREIGN KEY (OcrRaceCandidateId) REFERENCES dbo.Pre1988OcrRaceCandidate (OcrRaceCandidateId) ON DELETE CASCADE
    );

    CREATE UNIQUE INDEX UX_Pre1988OcrRunnerCandidate_Race_Sequence
        ON dbo.Pre1988OcrRunnerCandidate (OcrRaceCandidateId, SequenceNo);
    CREATE INDEX IX_Pre1988OcrRunnerCandidate_NormalizedHorseName
        ON dbo.Pre1988OcrRunnerCandidate (NormalizedHorseName)
        INCLUDE (OcrRaceCandidateId, HorseName, FinishPosition, Confidence);
END;
GO
