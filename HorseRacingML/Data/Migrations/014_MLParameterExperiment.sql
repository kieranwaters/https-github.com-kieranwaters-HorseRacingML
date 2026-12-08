/*
    Groups multi-seed benchmark rows into one experiment and records the
    feature set that was ablated.

    FeatureBlockDevSweep already trains each candidate once per seed. Without a
    group key the three seed rows are indistinguishable from unrelated runs, and
    the dropped-feature names are lost because MLParameters only stores the
    active block list. ExperimentKey + DroppedFeatures make a three-seed
    baseline/ablation reproducible and queryable.
*/

IF COL_LENGTH(N'dbo.MLParameters', N'ExperimentKey') IS NULL
BEGIN
    ALTER TABLE dbo.MLParameters ADD ExperimentKey UNIQUEIDENTIFIER NULL;
END;
GO

IF COL_LENGTH(N'dbo.MLParameters', N'DroppedFeatures') IS NULL
BEGIN
    ALTER TABLE dbo.MLParameters ADD DroppedFeatures NVARCHAR(MAX) NULL;
END;
GO

IF COL_LENGTH(N'dbo.MLParameters', N'FeatureKeyCount') IS NULL
BEGIN
    ALTER TABLE dbo.MLParameters ADD FeatureKeyCount INT NULL;
END;
GO

IF COL_LENGTH(N'dbo.MLParameters', N'FeatureCount') IS NULL
BEGIN
    ALTER TABLE dbo.MLParameters ADD FeatureCount INT NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_MLParameters_ExperimentKey_Seed'
      AND object_id = OBJECT_ID(N'dbo.MLParameters', N'U')
)
BEGIN
    CREATE INDEX IX_MLParameters_ExperimentKey_Seed
        ON dbo.MLParameters(ExperimentKey, Seed);
END;
GO
