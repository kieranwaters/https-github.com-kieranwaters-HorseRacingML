/*
    Converts the large text columns from NVARCHAR to UTF-8 VARCHAR.

    Measured storage before the change:
        RunnerSectional.RawJson     ~1,866 MB
        RunnerResult.Comment          ~610 MB
        Race.SourceRaceId              ~37 MB
        Race.Title                     ~29 MB
        RunnerResult.SourceRunnerId    ~11 MB

    Every value round-trips through CP1252; only RunnerResult.Comment contains
    a handful of characters (curly apostrophes) outside it, which is why the
    UTF-8 collation is used for all five columns.

    VARCHAR(n) is measured in bytes, so the declared lengths are widened to
    preserve the original character capacity under UTF-8:
        Title          512 chars -> VARCHAR(1024)
        Source...Id    128 chars -> VARCHAR(384)
        Comment/RawJson        -> VARCHAR(MAX)

    This is a size-of-data operation: each ALTER rewrites its table once.
    The script is idempotent.
*/

IF COL_LENGTH(N'dbo.RunnerResult', N'Comment') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.columns c
       JOIN sys.types ty ON ty.user_type_id = c.user_type_id
       WHERE c.object_id = OBJECT_ID(N'dbo.RunnerResult')
         AND c.name = N'Comment'
         AND (ty.name = N'nvarchar'
              OR c.collation_name <> N'Latin1_General_100_CI_AS_SC_UTF8'))
BEGIN
    ALTER TABLE dbo.RunnerResult
        ALTER COLUMN Comment VARCHAR(MAX)
            COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL;
END;
GO

IF COL_LENGTH(N'dbo.RunnerResult', N'SourceRunnerId') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.columns c
       JOIN sys.types ty ON ty.user_type_id = c.user_type_id
       WHERE c.object_id = OBJECT_ID(N'dbo.RunnerResult')
         AND c.name = N'SourceRunnerId'
         AND (ty.name = N'nvarchar'
              OR c.collation_name <> N'Latin1_General_100_CI_AS_SC_UTF8'
              OR c.max_length <> 384))
BEGIN
    ALTER TABLE dbo.RunnerResult
        ALTER COLUMN SourceRunnerId VARCHAR(384)
            COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL;
END;
GO

IF COL_LENGTH(N'dbo.RunnerSectional', N'RawJson') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.columns c
       JOIN sys.types ty ON ty.user_type_id = c.user_type_id
       WHERE c.object_id = OBJECT_ID(N'dbo.RunnerSectional')
         AND c.name = N'RawJson'
         AND (ty.name = N'nvarchar'
              OR c.collation_name <> N'Latin1_General_100_CI_AS_SC_UTF8'))
BEGIN
    ALTER TABLE dbo.RunnerSectional
        ALTER COLUMN RawJson VARCHAR(MAX)
            COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL;
END;
GO

IF COL_LENGTH(N'dbo.Race', N'Title') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.columns c
       JOIN sys.types ty ON ty.user_type_id = c.user_type_id
       WHERE c.object_id = OBJECT_ID(N'dbo.Race')
         AND c.name = N'Title'
         AND (ty.name = N'nvarchar'
              OR c.collation_name <> N'Latin1_General_100_CI_AS_SC_UTF8'
              OR c.max_length <> 1024))
BEGIN
    ALTER TABLE dbo.Race
        ALTER COLUMN Title VARCHAR(1024)
            COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL;
END;
GO

IF COL_LENGTH(N'dbo.Race', N'SourceRaceId') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.columns c
       JOIN sys.types ty ON ty.user_type_id = c.user_type_id
       WHERE c.object_id = OBJECT_ID(N'dbo.Race')
         AND c.name = N'SourceRaceId'
         AND (ty.name = N'nvarchar'
              OR c.collation_name <> N'Latin1_General_100_CI_AS_SC_UTF8'
              OR c.max_length <> 384))
BEGIN
    /* IX_Race_SourceRaceId keys on this column; rebuild it around the ALTER. */
    DECLARE @rebuild_source_index bit = 0;

    IF EXISTS (
        SELECT 1
        FROM sys.indexes
        WHERE name = N'IX_Race_SourceRaceId'
          AND object_id = OBJECT_ID(N'dbo.Race', N'U')
    )
    BEGIN
        SET @rebuild_source_index = 1;
        DROP INDEX IX_Race_SourceRaceId ON dbo.Race;
    END;

    ALTER TABLE dbo.Race
        ALTER COLUMN SourceRaceId VARCHAR(384)
            COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL;

    IF @rebuild_source_index = 1
    BEGIN
        CREATE INDEX IX_Race_SourceRaceId ON dbo.Race(Source, SourceRaceId);
    END;
END;
GO
