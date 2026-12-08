/*
    Drops the one-off cleanup/canonical backup tables left over from the
    November 2026 data-repair work. They are standalone copies (created with
    SELECT INTO) with no foreign keys and no application references.

    The script is idempotent; missing tables are skipped.
*/

IF OBJECT_ID(N'dbo.CleanupSA_Candidates_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.CleanupSA_Candidates_20261125;
IF OBJECT_ID(N'dbo.CleanupSATargetRaces_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.CleanupSATargetRaces_20261125;
IF OBJECT_ID(N'dbo.CleanupTargetRaces_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.CleanupTargetRaces_20261125;
IF OBJECT_ID(N'dbo.Course_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.Course_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.CourseWeatherDaily_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.CourseWeatherDaily_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.Race_CanonicalBackup_20261128', N'U') IS NOT NULL
    DROP TABLE dbo.Race_CanonicalBackup_20261128;
IF OBJECT_ID(N'dbo.Race_ClassBackup_Irish', N'U') IS NOT NULL
    DROP TABLE dbo.Race_ClassBackup_Irish;
IF OBJECT_ID(N'dbo.Race_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.Race_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.Race_CleanupBackup_SA_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.Race_CleanupBackup_SA_20261125;
IF OBJECT_ID(N'dbo.Race_ScheduledOffBackup_2017', N'U') IS NOT NULL
    DROP TABLE dbo.Race_ScheduledOffBackup_2017;
IF OBJECT_ID(N'dbo.RaceCourseChange_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RaceCourseChange_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.RaceWeather_CanonicalBackup_20261128', N'U') IS NOT NULL
    DROP TABLE dbo.RaceWeather_CanonicalBackup_20261128;
IF OBJECT_ID(N'dbo.RaceWeather_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RaceWeather_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.RaceWeather_CleanupBackup_SA_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RaceWeather_CleanupBackup_SA_20261125;
IF OBJECT_ID(N'dbo.RunnerResult_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RunnerResult_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.RunnerResult_CleanupBackup_SA_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RunnerResult_CleanupBackup_SA_20261125;
IF OBJECT_ID(N'dbo.RunnerRunStyle_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RunnerRunStyle_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.RunnerRunStyle_CleanupBackup_SA_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RunnerRunStyle_CleanupBackup_SA_20261125;
IF OBJECT_ID(N'dbo.RunnerSectional_CleanupBackup_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RunnerSectional_CleanupBackup_20261125;
IF OBJECT_ID(N'dbo.RunnerSectional_CleanupBackup_SA_20261125', N'U') IS NOT NULL
    DROP TABLE dbo.RunnerSectional_CleanupBackup_SA_20261125;
GO
