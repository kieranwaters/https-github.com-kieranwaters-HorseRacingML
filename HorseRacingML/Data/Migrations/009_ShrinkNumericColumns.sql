/*
    Shrink numeric columns whose observed maxima fit smaller storage types.

    All guards scan the current data first and abort the migration if a value
    would not fit, so the script is safe to run against a database that has
    grown since the original analysis.

    Each ALTER COLUMN rewrites the table once. The script is idempotent: the
    ALTER only runs while the column still has the old type.
*/

/* ---------------------------------------------------------------------- */
/* RunnerResult                                                           */
/* ---------------------------------------------------------------------- */

IF EXISTS (SELECT 1 FROM dbo.RunnerResult WHERE FinishPos < 0 OR FinishPos > 255)
BEGIN
    ;THROW 50001, 'RunnerResult.FinishPos contains values outside the TINYINT range.', 1;
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'dbo.RunnerResult')
      AND c.name = N'FinishPos'
      AND ty.name = N'smallint'
)
BEGIN
    /* IX_RunnerResult_RaceId_Covering includes FinishPos; rebuild it around the ALTER. */
    DECLARE @rebuild_covering bit = 0;

    IF EXISTS (
        SELECT 1
        FROM sys.indexes
        WHERE name = N'IX_RunnerResult_RaceId_Covering'
          AND object_id = OBJECT_ID(N'dbo.RunnerResult', N'U')
    )
    BEGIN
        SET @rebuild_covering = 1;
        DROP INDEX IX_RunnerResult_RaceId_Covering ON dbo.RunnerResult;
    END;

    ALTER TABLE dbo.RunnerResult ALTER COLUMN FinishPos TINYINT NULL;

    IF @rebuild_covering = 1
    BEGIN
        CREATE INDEX IX_RunnerResult_RaceId_Covering
            ON dbo.RunnerResult(RaceId)
            INCLUDE (HorseId, TrainerId, JockeyId, SaddleclothNumber, Draw, Age, WeightLbs,
                     FinishPos, OutcomeCode, DistanceBeatenText, SP_Decimal, OpeningFraction);
    END;
END;

IF EXISTS (SELECT 1 FROM dbo.RunnerResult WHERE BetfairSelectionId > 2147483647 OR BetfairSelectionId < -2147483648)
BEGIN
    ;THROW 50002, 'RunnerResult.BetfairSelectionId contains values outside the INT range.', 1;
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'dbo.RunnerResult')
      AND c.name = N'BetfairSelectionId'
      AND ty.name = N'bigint'
)
    ALTER TABLE dbo.RunnerResult ALTER COLUMN BetfairSelectionId INT NULL;

/* ---------------------------------------------------------------------- */
/* RunnerSectional                                                        */
/* ---------------------------------------------------------------------- */

IF EXISTS (SELECT 1 FROM dbo.RunnerSectional WHERE FinishPos < 0 OR FinishPos > 255)
BEGIN
    ;THROW 50003, 'RunnerSectional.FinishPos contains values outside the TINYINT range.', 1;
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'dbo.RunnerSectional')
      AND c.name = N'FinishPos'
      AND ty.name = N'smallint'
)
    ALTER TABLE dbo.RunnerSectional ALTER COLUMN FinishPos TINYINT NULL;

/* ---------------------------------------------------------------------- */
/* Race                                                                   */
/* ---------------------------------------------------------------------- */

IF EXISTS (SELECT 1 FROM dbo.Race WHERE Purse > 9999999.99 OR Purse < -9999999.99)
BEGIN
    ;THROW 50004, 'Race.Purse contains values outside the DECIMAL(9,2) range.', 1;
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns c
    WHERE c.object_id = OBJECT_ID(N'dbo.Race')
      AND c.name = N'Purse'
      AND (c.precision > 9 OR c.scale <> 2)
)
    ALTER TABLE dbo.Race ALTER COLUMN Purse DECIMAL(9,2) NULL;

IF EXISTS (SELECT 1 FROM dbo.Race WHERE FirstPrize > 9999999.99 OR FirstPrize < -9999999.99)
BEGIN
    ;THROW 50005, 'Race.FirstPrize contains values outside the DECIMAL(9,2) range.', 1;
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns c
    WHERE c.object_id = OBJECT_ID(N'dbo.Race')
      AND c.name = N'FirstPrize'
      AND (c.precision > 9 OR c.scale <> 2)
)
    ALTER TABLE dbo.Race ALTER COLUMN FirstPrize DECIMAL(9,2) NULL;

/* ---------------------------------------------------------------------- */
/* RaceWeather                                                            */
/* ---------------------------------------------------------------------- */

IF EXISTS (SELECT 1 FROM dbo.RaceWeather WHERE DaysSinceLastMeeting > 32767 OR DaysSinceLastMeeting < -32768)
BEGIN
    ;THROW 50006, 'RaceWeather.DaysSinceLastMeeting contains values outside the SMALLINT range.', 1;
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'dbo.RaceWeather')
      AND c.name = N'DaysSinceLastMeeting'
      AND ty.name = N'int'
)
    ALTER TABLE dbo.RaceWeather ALTER COLUMN DaysSinceLastMeeting SMALLINT NULL;

IF EXISTS (SELECT 1 FROM dbo.RaceWeather WHERE WeatherFrostDaysPrev7 < 0 OR WeatherFrostDaysPrev7 > 255)
BEGIN
    ;THROW 50007, 'RaceWeather.WeatherFrostDaysPrev7 contains values outside the TINYINT range.', 1;
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'dbo.RaceWeather')
      AND c.name = N'WeatherFrostDaysPrev7'
      AND ty.name = N'int'
)
    ALTER TABLE dbo.RaceWeather ALTER COLUMN WeatherFrostDaysPrev7 TINYINT NULL;
GO
