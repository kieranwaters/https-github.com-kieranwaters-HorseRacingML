/*
    Trouble-in-running and jumping-error flags parsed from RunnerResult.Comment
    for the prior-run trouble feature block. Version 2 of RunStyleParser fills
    these columns; run --backfill-run-styles after applying the migration.
*/

IF COL_LENGTH(N'dbo.RunnerRunStyle', N'TroubleInRunning') IS NULL
BEGIN
    ALTER TABLE dbo.RunnerRunStyle ADD TroubleInRunning BIT NOT NULL
        CONSTRAINT DF_RunnerRunStyle_TroubleInRunning DEFAULT 0;
END;
GO

IF COL_LENGTH(N'dbo.RunnerRunStyle', N'JumpError') IS NULL
BEGIN
    ALTER TABLE dbo.RunnerRunStyle ADD JumpError BIT NOT NULL
        CONSTRAINT DF_RunnerRunStyle_JumpError DEFAULT 0;
END;
GO
