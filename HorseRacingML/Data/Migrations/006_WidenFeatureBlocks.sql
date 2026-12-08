-- The canonical list of all enabled blocks is longer than the original
-- NVARCHAR(128) column once every block is selected. Baseline/reference rows
-- need to store the exact block list, so widen the column once.
IF COL_LENGTH(N'dbo.MLParameters', N'FeatureBlocks') IS NOT NULL
BEGIN
    IF EXISTS (
        SELECT 1
        FROM sys.columns
        WHERE object_id = OBJECT_ID(N'dbo.MLParameters')
          AND name = N'FeatureBlocks'
          AND max_length < 512
    )
    BEGIN
        ALTER TABLE dbo.MLParameters
            ALTER COLUMN FeatureBlocks NVARCHAR(256) NULL;
    END
END
GO
