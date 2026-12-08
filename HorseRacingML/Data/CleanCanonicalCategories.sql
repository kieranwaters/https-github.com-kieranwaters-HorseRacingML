/*
    Canonicalise categorical race text in place.

    Run once against HorseRacingML after backing up the three affected columns
    (the script creates its own backup tables). It is idempotent.

    Age semantics
    -------------
    A bare value means "that age only": the stored "4yo" races average 4.00
    years old and 99.93% of their runners are four or younger. A plus/plus-word
    value is open: "4yo+" races average 6.27 years old. The mapping below keeps
    that distinction and only merges spelling/case/range variants:
        4yo, 4YO only, 4YO only.        -> 4yo
        4yo+, 4YO plus, 4yo plus        -> 4yo+
        4-6yo, 4YO to 6YO               -> 4yo-6yo

    Going semantics
    ---------------
    Fix trailing parentheses, hyphenated variants ("Good - Firm"), and malformed
    values captured from result comments. Malformed values with digits become
    NULL so the feature encoder uses its unknown bucket instead of a one-off
    category.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'dbo.Race_CanonicalBackup_20261128', N'U') IS NULL
    BEGIN
        SELECT RaceId, AgeRestriction, Going
        INTO dbo.Race_CanonicalBackup_20261128
        FROM dbo.Race;
    END;

    IF OBJECT_ID(N'dbo.RaceWeather_CanonicalBackup_20261128', N'U') IS NULL
    BEGIN
        SELECT RaceId, LastGoingAtCourse
        INTO dbo.RaceWeather_CanonicalBackup_20261128
        FROM dbo.RaceWeather;
    END;

    CREATE TABLE #AgeMap
    (
        Raw   NVARCHAR(128) NOT NULL PRIMARY KEY,
        Canon NVARCHAR(128) NULL
    );

    INSERT #AgeMap (Raw, Canon) VALUES
        (N'', N'NULL'),
        (N'unknown', N'unknown'),
        (N'any', N'unknown'),
        (N'open', N'unknown'),
        (N'2yo', N'2yo'),
        (N'2yo only', N'2yo'),
        (N'2yo+', N'2yo+'),
        (N'2yo plus', N'2yo+'),
        (N'2-3yo', N'2yo-3yo'),
        (N'2yo to 3yo', N'2yo-3yo'),
        (N'3yo', N'3yo'),
        (N'3yo only', N'3yo'),
        (N'3yo+', N'3yo+'),
        (N'3yo plus', N'3yo+'),
        (N'3-4yo', N'3yo-4yo'),
        (N'3yo to 4yo', N'3yo-4yo'),
        (N'3-5yo', N'3yo-5yo'),
        (N'3yo to 5yo', N'3yo-5yo'),
        (N'3-6yo', N'3yo-6yo'),
        (N'3yo to 6yo', N'3yo-6yo'),
        (N'3yo to 7yo', N'3yo-7yo'),
        (N'4yo', N'4yo'),
        (N'4yo only', N'4yo'),
        (N'4yo+', N'4yo+'),
        (N'4yo plus', N'4yo+'),
        (N'4-5yo', N'4yo-5yo'),
        (N'4yo to 5yo', N'4yo-5yo'),
        (N'4-6yo', N'4yo-6yo'),
        (N'4yo to 6yo', N'4yo-6yo'),
        (N'4-7yo', N'4yo-7yo'),
        (N'4yo to 7yo', N'4yo-7yo'),
        (N'4-8yo', N'4yo-8yo'),
        (N'4yo to 8yo', N'4yo-8yo'),
        (N'5yo', N'5yo'),
        (N'5yo only', N'5yo'),
        (N'5yo+', N'5yo+'),
        (N'5yo plus', N'5yo+'),
        (N'5-6yo', N'5yo-6yo'),
        (N'5yo to 6yo', N'5yo-6yo'),
        (N'5-7yo', N'5yo-7yo'),
        (N'5yo to 7yo', N'5yo-7yo'),
        (N'5-8yo', N'5yo-8yo'),
        (N'5yo to 8yo', N'5yo-8yo'),
        (N'6yo', N'6yo'),
        (N'6yo+', N'6yo+'),
        (N'6yo plus', N'6yo+'),
        (N'6-7yo', N'6yo-7yo'),
        (N'6yo to 7yo', N'6yo-7yo'),
        (N'6-8yo', N'6yo-8yo'),
        (N'6-9yo', N'6yo-9yo'),
        (N'7yo+', N'7yo+'),
        (N'7yo plus', N'7yo+'),
        (N'7-8yo', N'7yo-8yo'),
        (N'8yo+', N'8yo+'),
        (N'8yo plus', N'8yo+'),
        (N'9yo+', N'9yo+'),
        (N'9yo plus', N'9yo+'),
        (N'10yo+', N'10yo+'),
        (N'10yo plus', N'10yo+');

    UPDATE r
    SET AgeRestriction = CASE WHEN m.Canon = N'NULL' THEN NULL ELSE m.Canon END
    FROM dbo.Race r
    JOIN #AgeMap m
      ON LOWER(LTRIM(RTRIM(ISNULL(r.AgeRestriction, N'')))) = m.Raw;

    CREATE TABLE #GoingMap
    (
        Raw   NVARCHAR(128) NOT NULL PRIMARY KEY,
        Canon NVARCHAR(128) NULL
    );

    INSERT #GoingMap (Raw, Canon) VALUES
        (N'', N'NULL'),
        (N'unknown', N'NULL'),
        (N'good', N'Good'),
        (N'good)', N'Good'),
        (N'good to firm', N'Good to Firm'),
        (N'good to firm)', N'Good to Firm'),
        (N'good - firm', N'Good to Firm'),
        (N'soft', N'Soft'),
        (N'soft)', N'Soft'),
        (N'good to soft', N'Good to Soft'),
        (N'good to soft)', N'Good to Soft'),
        (N'good - soft', N'Good to Soft'),
        (N'standard', N'Standard'),
        (N'standard / slow', N'Standard / Slow'),
        (N'standard / fast', N'Standard / Fast'),
        (N'heavy', N'Heavy'),
        (N'firm', N'Firm'),
        (N'yielding', N'Yielding'),
        (N'good to yielding', N'Good to Yielding'),
        (N'good to yielding)', N'Good to Yielding'),
        (N'good - yielding', N'Good to Yielding'),
        (N'yielding to soft', N'Yielding to Soft'),
        (N'yielding - soft', N'Yielding to Soft'),
        (N'soft to heavy', N'Soft to Heavy'),
        (N'soft - heavy', N'Soft to Heavy'),
        (N'soft - yielding', N'Soft to Yielding'),
        (N'hard', N'Hard'),
        (N'slow', N'Slow'),
        (N'fast', N'Fast'),
        (N'very soft', N'Very Soft'),
        (N'good race 2. 1340 1440 0840', N'NULL');

    UPDATE r
    SET Going = CASE WHEN m.Canon = N'NULL' THEN NULL ELSE m.Canon END
    FROM dbo.Race r
    JOIN #GoingMap m
      ON LOWER(LTRIM(RTRIM(ISNULL(r.Going, N'')))) = m.Raw;

    UPDATE w
    SET LastGoingAtCourse = CASE WHEN m.Canon = N'NULL' THEN NULL ELSE m.Canon END
    FROM dbo.RaceWeather w
    JOIN #GoingMap m
      ON LOWER(LTRIM(RTRIM(ISNULL(w.LastGoingAtCourse, N'')))) = m.Raw;

    DROP TABLE #AgeMap;
    DROP TABLE #GoingMap;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
    BEGIN
        ROLLBACK TRANSACTION;
    END;
    THROW;
END CATCH;
