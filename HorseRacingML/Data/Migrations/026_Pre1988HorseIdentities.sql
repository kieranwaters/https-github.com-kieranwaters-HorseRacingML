/*
    Synthetic historical horse identities for pre-1988 cleaned OCR runners.
    Names were heavily reused across centuries and there are no stable IDs, so
    identities are clustered conservatively by normalised name plus temporal,
    owner and age continuity. These IDs never link to modern Horse rows by name.
*/

IF OBJECT_ID(N'dbo.Pre1988HistoricalHorse', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Pre1988HistoricalHorse
    (
        HistoricalHorseId  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Pre1988HistoricalHorse PRIMARY KEY,
        IdentityKey        CHAR(64)      NOT NULL,
        HorseName          NVARCHAR(256) NOT NULL,
        NormalizedHorseName NVARCHAR(256) NOT NULL,
        PrimaryOwnerName   NVARCHAR(256) NULL,
        FirstRaceDate      DATE          NULL,
        LastRaceDate       DATE          NULL,
        BirthYearEstimate  INT           NULL,
        RaceCount          INT           NOT NULL,
        WinCount           INT           NOT NULL,
        CreatedUtc         DATETIME2(0)  NOT NULL CONSTRAINT DF_Pre1988HistoricalHorse_CreatedUtc DEFAULT SYSUTCDATETIME()
    );

    CREATE UNIQUE INDEX UX_Pre1988HistoricalHorse_IdentityKey
        ON dbo.Pre1988HistoricalHorse (IdentityKey);
    CREATE INDEX IX_Pre1988HistoricalHorse_NormalizedName
        ON dbo.Pre1988HistoricalHorse (NormalizedHorseName)
        INCLUDE (HorseName, FirstRaceDate, LastRaceDate, RaceCount, WinCount);
END;
GO

IF COL_LENGTH(N'dbo.Pre1988CleanRunner', N'HistoricalHorseId') IS NULL
BEGIN
    ALTER TABLE dbo.Pre1988CleanRunner ADD HistoricalHorseId BIGINT NULL;
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Pre1988CleanRunner_HistoricalHorse')
BEGIN
    ALTER TABLE dbo.Pre1988CleanRunner WITH NOCHECK
        ADD CONSTRAINT FK_Pre1988CleanRunner_HistoricalHorse
        FOREIGN KEY (HistoricalHorseId) REFERENCES dbo.Pre1988HistoricalHorse (HistoricalHorseId);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Pre1988CleanRunner_HistoricalHorseId' AND object_id = OBJECT_ID(N'dbo.Pre1988CleanRunner', N'U'))
BEGIN
    CREATE INDEX IX_Pre1988CleanRunner_HistoricalHorseId
        ON dbo.Pre1988CleanRunner (HistoricalHorseId);
END;
GO
