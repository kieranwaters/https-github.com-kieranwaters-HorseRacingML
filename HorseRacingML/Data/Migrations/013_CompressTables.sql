/*
    Applies PAGE compression to every user table and its indexes.

    The database previously had DATA_COMPRESSION = NONE everywhere. PAGE
    compression is a good fit for the repetitive dates, going/surface text and
    numeric weather/sectional columns. It does not compress NVARCHAR(MAX) LOB
    values, so this migration is intentionally run after the text columns have
    been converted to VARCHAR and the dead rows have been removed.

    The script is idempotent: tables whose partitions are already PAGE
    compressed are skipped. Each table is rebuilt independently; the cursor
    keeps the operation sequential so it does not saturate SQL Express.
*/

DECLARE @schema sysname;
DECLARE @table sysname;
DECLARE @has_clustered bit;
DECLARE @sql nvarchar(max);

DECLARE table_cursor CURSOR LOCAL FAST_FORWARD FOR
    SELECT s.name,
           t.name,
           CASE WHEN EXISTS (
                    SELECT 1
                    FROM sys.indexes i
                    WHERE i.object_id = t.object_id
                      AND i.index_id = 1
                ) THEN 1 ELSE 0 END
    FROM sys.tables t
    JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE t.is_ms_shipped = 0
      AND EXISTS (
          SELECT 1
          FROM sys.partitions p
          WHERE p.object_id = t.object_id
            AND p.data_compression_desc <> N'PAGE'
      )
    ORDER BY t.name;

OPEN table_cursor;
FETCH NEXT FROM table_cursor INTO @schema, @table, @has_clustered;

WHILE @@FETCH_STATUS = 0
BEGIN
    IF @has_clustered = 1
    BEGIN
        SET @sql =
            N'ALTER INDEX ALL ON ' + QUOTENAME(@schema) + N'.' + QUOTENAME(@table) +
            N' REBUILD WITH (DATA_COMPRESSION = PAGE);';
    END
    ELSE
    BEGIN
        SET @sql =
            N'ALTER TABLE ' + QUOTENAME(@schema) + N'.' + QUOTENAME(@table) +
            N' REBUILD WITH (DATA_COMPRESSION = PAGE);';
    END;

    EXEC sp_executesql @sql;

    FETCH NEXT FROM table_cursor INTO @schema, @table, @has_clustered;
END;

CLOSE table_cursor;
DEALLOCATE table_cursor;
GO
