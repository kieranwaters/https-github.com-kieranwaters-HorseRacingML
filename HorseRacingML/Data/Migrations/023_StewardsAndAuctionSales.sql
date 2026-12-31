/*
    Stewards' reports (BHA public read-only API) and auction sales
    (Tattersalls/Goffs quickfind or CSV imports). Both are stored as
    append/update-in-place raw records so later feature engineering can
    parse horse mentions and build point-in-time features without
    re-fetching the sources.
*/

IF OBJECT_ID(N'dbo.StewardReport', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.StewardReport
    (
        StewardReportId   BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_StewardReport PRIMARY KEY,
        Source            NVARCHAR(32)   NOT NULL CONSTRAINT DF_StewardReport_Source DEFAULT N'BHA',
        FixtureYear       INT            NOT NULL,
        FixtureId         INT            NOT NULL,
        ReportDate        DATE           NOT NULL,
        CourseName        NVARCHAR(256)  NOT NULL,
        PdfReportUrl      NVARCHAR(512)  NULL,
        AbandonedReason   NVARCHAR(512)  NULL,
        FixtureComments   NVARCHAR(MAX)  NULL,
        EnquiryHtml       NVARCHAR(MAX)  NULL,
        ContentHash       CHAR(64)       NOT NULL,
        FirstObservedUtc  DATETIME2(0)   NOT NULL CONSTRAINT DF_StewardReport_FirstObservedUtc DEFAULT SYSUTCDATETIME(),
        LastObservedUtc   DATETIME2(0)   NOT NULL CONSTRAINT DF_StewardReport_LastObservedUtc DEFAULT SYSUTCDATETIME()
    );

    CREATE UNIQUE INDEX UX_StewardReport_Source_Fixture
        ON dbo.StewardReport (Source, FixtureYear, FixtureId);
    CREATE INDEX IX_StewardReport_ReportDate
        ON dbo.StewardReport (ReportDate);
END;
GO

IF OBJECT_ID(N'dbo.AuctionSale', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AuctionSale
    (
        AuctionSaleId      BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AuctionSale PRIMARY KEY,
        Source             NVARCHAR(32)   NOT NULL,
        SaleCode           NVARCHAR(64)   NULL,
        SaleName           NVARCHAR(256)  NULL,
        SaleDate           DATE           NULL,
        LotNumber          NVARCHAR(32)   NULL,
        HorseName          NVARCHAR(256)  NOT NULL,
        NormalizedHorseName NVARCHAR(256) NOT NULL,
        HorseId            INT            NULL,
        Sex                NVARCHAR(32)   NULL,
        SireName           NVARCHAR(256)  NULL,
        DamName            NVARCHAR(256)  NULL,
        Type               NVARCHAR(64)   NULL,
        Consignor          NVARCHAR(256)  NULL,
        Purchaser          NVARCHAR(256)  NULL,
        Price              DECIMAL(18,2)  NULL,
        Currency           NVARCHAR(8)    NULL,
        SourceUrl          NVARCHAR(512)  NULL,
        RawText            NVARCHAR(MAX)  NULL,
        ContentHash        CHAR(64)       NOT NULL,
        FirstObservedUtc   DATETIME2(0)   NOT NULL CONSTRAINT DF_AuctionSale_FirstObservedUtc DEFAULT SYSUTCDATETIME(),
        LastObservedUtc    DATETIME2(0)   NOT NULL CONSTRAINT DF_AuctionSale_LastObservedUtc DEFAULT SYSUTCDATETIME()
    );

    CREATE INDEX IX_AuctionSale_NormalizedHorseName
        ON dbo.AuctionSale (NormalizedHorseName, SaleDate);
    CREATE INDEX IX_AuctionSale_Source_Sale
        ON dbo.AuctionSale (Source, SaleCode, LotNumber, NormalizedHorseName);
END;
GO
