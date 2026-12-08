/*
    Converts the model weather/sectional columns from FLOAT (8 bytes) to
    REAL (4 bytes). The observed ranges all fit comfortably in REAL's
    ~7 significant digits and the source values carry at most 2-3 decimals.

    Each ALTER COLUMN rewrites its table once. SQL Server only accepts one
    column per ALTER TABLE statement, so the list is applied in a loop.
    The script is idempotent: only columns still typed FLOAT are changed.
*/

DECLARE @changes TABLE
(
    SchemaName sysname NOT NULL,
    TableName  sysname NOT NULL,
    ColumnName sysname NOT NULL
);

INSERT INTO @changes (SchemaName, TableName, ColumnName) VALUES
    (N'dbo', N'CourseWeatherDaily', N'PrecipitationMm'),
    (N'dbo', N'CourseWeatherDaily', N'RainMm'),
    (N'dbo', N'CourseWeatherDaily', N'TempMaxC'),
    (N'dbo', N'CourseWeatherDaily', N'TempMinC'),
    (N'dbo', N'CourseWeatherDaily', N'WindMaxKph'),
    (N'dbo', N'CourseWeatherDaily', N'WindGustMaxKph'),
    (N'dbo', N'CourseWeatherDaily', N'Et0Mm'),
    (N'dbo', N'CourseWeatherDaily', N'WindDirectionDominant'),
    (N'dbo', N'CourseWeatherDaily', N'RelativeHumidityMean'),
    (N'dbo', N'CourseWeatherDaily', N'DewPointMean'),
    (N'dbo', N'CourseWeatherDaily', N'PrecipitationHours'),
    (N'dbo', N'CourseWeatherDaily', N'SnowfallCm'),
    (N'dbo', N'CourseWeatherDaily', N'SoilMoisture0To7'),
    (N'dbo', N'CourseWeatherDaily', N'SoilMoisture0To28'),

    (N'dbo', N'RaceWeather', N'RainPrev1dMm'),
    (N'dbo', N'RaceWeather', N'RainPrev3dMm'),
    (N'dbo', N'RaceWeather', N'RainPrev7dMm'),
    (N'dbo', N'RaceWeather', N'RainPrev14dMm'),
    (N'dbo', N'RaceWeather', N'RainRaceDayMm'),
    (N'dbo', N'RaceWeather', N'WeatherTempMaxC'),
    (N'dbo', N'RaceWeather', N'WeatherTempMinC'),
    (N'dbo', N'RaceWeather', N'WeatherWindMaxKph'),
    (N'dbo', N'RaceWeather', N'WeatherWindDirectionDegrees'),
    (N'dbo', N'RaceWeather', N'WeatherHumidity'),
    (N'dbo', N'RaceWeather', N'WeatherDewPointC'),
    (N'dbo', N'RaceWeather', N'WeatherRainHoursPrev1'),
    (N'dbo', N'RaceWeather', N'WeatherSoilMoisture0To7'),
    (N'dbo', N'RaceWeather', N'WeatherSoilMoisture0To28'),
    (N'dbo', N'RaceWeather', N'WeatherRainAnomaly14dMm'),
    (N'dbo', N'RaceWeather', N'WeatherSoilMoistureAnomaly'),
    (N'dbo', N'RaceWeather', N'WeatherEt0Prev7dMm'),
    (N'dbo', N'RaceWeather', N'WeatherGoingIndex'),
    (N'dbo', N'RaceWeather', N'WeatherSoftRisk'),

    (N'dbo', N'RunnerSectional', N'Last1FSeconds'),
    (N'dbo', N'RunnerSectional', N'Last2FSeconds'),
    (N'dbo', N'RunnerSectional', N'Last3FSeconds'),
    (N'dbo', N'RunnerSectional', N'Last1FPercentile'),
    (N'dbo', N'RunnerSectional', N'Last2FPercentile'),
    (N'dbo', N'RunnerSectional', N'Last3FPercentile'),
    (N'dbo', N'RunnerSectional', N'EarlyPositionNorm'),
    (N'dbo', N'RunnerSectional', N'ClosingPositionNorm'),
    (N'dbo', N'RunnerSectional', N'PaceStyle'),
    (N'dbo', N'RunnerSectional', N'FinishSpeedPct'),
    (N'dbo', N'RunnerSectional', N'TimeIndexScore'),
    (N'dbo', N'RunnerSectional', N'MeetingAverageTimeIndex'),
    (N'dbo', N'RunnerSectional', N'WinTimeVsPar');

DECLARE @schema sysname;
DECLARE @table sysname;
DECLARE @column sysname;
DECLARE @sql nvarchar(max);

DECLARE change_cursor CURSOR LOCAL FAST_FORWARD FOR
    SELECT SchemaName, TableName, ColumnName FROM @changes;

OPEN change_cursor;
FETCH NEXT FROM change_cursor INTO @schema, @table, @column;

WHILE @@FETCH_STATUS = 0
BEGIN
    IF EXISTS (
        SELECT 1
        FROM sys.columns c
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        WHERE c.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@table))
          AND c.name = @column
          AND ty.name = N'float'
    )
    BEGIN
        SET @sql =
            N'ALTER TABLE ' + QUOTENAME(@schema) + N'.' + QUOTENAME(@table) +
            N' ALTER COLUMN ' + QUOTENAME(@column) + N' REAL NULL;';
        EXEC sp_executesql @sql;
    END;

    FETCH NEXT FROM change_cursor INTO @schema, @table, @column;
END;

CLOSE change_cursor;
DEALLOCATE change_cursor;
GO
