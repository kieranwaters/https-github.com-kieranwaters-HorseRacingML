using System.Security.Cryptography;
using System.Text;
using Dapper;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Persists raw OCR documents and heuristic race/runner candidates in the
    /// isolated Pre1988Ocr* staging tables. Re-parsing an unchanged OCR document
    /// is idempotent; changed content replaces that source's candidates.
    /// </summary>
    public sealed class Pre1988OcrRepository
    {
        private readonly string _connectionString;

        public Pre1988OcrRepository(string connectionString)
        {
            _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
        }

        public Pre1988OcrSaveResult Save(
            Pre1988OcrDocument document,
            Pre1988OcrParseResult parseResult,
            bool dryRun)
        {
            if (document is null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (parseResult is null)
            {
                throw new ArgumentNullException(nameof(parseResult));
            }

            if (string.IsNullOrWhiteSpace(document.Identifier))
            {
                throw new ArgumentException("OCR document identifier is required.", nameof(document));
            }

            string contentHash = string.IsNullOrWhiteSpace(document.ContentHash)
                ? ComputeHash(document.OcrText ?? string.Empty)
                : document.ContentHash;
            document.ContentHash = contentHash;

            var summary = new Pre1988OcrSaveResult
            {
                RacesInserted = parseResult.Races.Count,
                RunnersInserted = parseResult.RunnerCount
            };

            if (dryRun)
            {
                return summary;
            }

            using var connection = new SqlConnection(_connectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();

            var existing = connection.QuerySingleOrDefault<SourceRow>(@"
SELECT OcrSourceId AS Id, ContentHash
FROM dbo.Pre1988OcrSource
WHERE Provider = @Provider AND Identifier = @Identifier;",
                new
                {
                    Provider = Truncate(document.Provider, 64),
                    Identifier = Truncate(document.Identifier, 256)
                },
                transaction);

            long sourceId;
            if (existing is not null)
            {
                sourceId = existing.Id;
                bool sameContent = string.Equals(existing.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase);
                if (sameContent)
                {
                    // Reuse the stored raw OCR, but rebuild candidates so
                    // parser improvements apply on the next resumable run.
                    connection.Execute(@"
UPDATE dbo.Pre1988OcrSource
SET Title = @Title,
    SourceYear = @SourceYear,
    SourceUrl = @SourceUrl,
    OcrUrl = @OcrUrl,
    Rights = @Rights,
    LastParseRaceCount = @RaceCount,
    LastParseRunnerCount = @RunnerCount,
    LastParsedUtc = SYSUTCDATETIME()
WHERE OcrSourceId = @SourceId;",
                        BuildSourceParameters(document, contentHash, sourceId, parseResult, includeRawText: false),
                        transaction);
                }
                else
                {
                    connection.Execute(@"
UPDATE dbo.Pre1988OcrSource
SET Title = @Title,
    SourceYear = @SourceYear,
    SourceUrl = @SourceUrl,
    OcrUrl = @OcrUrl,
    Rights = @Rights,
    ContentHash = @ContentHash,
    OcrCharCount = @OcrCharCount,
    RawOcrText = @RawOcrText,
    LastParseRaceCount = @RaceCount,
    LastParseRunnerCount = @RunnerCount,
    LastParsedUtc = SYSUTCDATETIME()
WHERE OcrSourceId = @SourceId;",
                        BuildSourceParameters(document, contentHash, sourceId, parseResult, includeRawText: true),
                        transaction);
                }

                connection.Execute(@"
DELETE FROM dbo.Pre1988OcrRunnerCandidate
WHERE OcrRaceCandidateId IN (
    SELECT OcrRaceCandidateId FROM dbo.Pre1988OcrRaceCandidate WHERE OcrSourceId = @SourceId
);
DELETE FROM dbo.Pre1988OcrRaceCandidate WHERE OcrSourceId = @SourceId;",
                    new { SourceId = sourceId },
                    transaction);
            }
            else
            {
                sourceId = connection.ExecuteScalar<long>(@"
INSERT INTO dbo.Pre1988OcrSource
    (Provider, Identifier, Title, SourceYear, SourceUrl, OcrUrl, Rights,
     ContentHash, OcrCharCount, RawOcrText, LastParseRaceCount, LastParseRunnerCount)
OUTPUT INSERTED.OcrSourceId
VALUES
    (@Provider, @Identifier, @Title, @SourceYear, @SourceUrl, @OcrUrl, @Rights,
     @ContentHash, @OcrCharCount, @RawOcrText, @RaceCount, @RunnerCount);",
                    BuildSourceParameters(document, contentHash, 0, parseResult, includeRawText: true),
                    transaction);
            }

            int racesInserted = 0;
            int runnersInserted = 0;
            foreach (var race in parseResult.Races)
            {
                long raceId = connection.ExecuteScalar<long>(@"
INSERT INTO dbo.Pre1988OcrRaceCandidate
    (OcrSourceId, SequenceNo, MeetingName, MeetingDate, RaceTitle, DistanceText,
     StartLine, EndLine, Confidence, RawText)
OUTPUT INSERTED.OcrRaceCandidateId
VALUES
    (@OcrSourceId, @SequenceNo, @MeetingName, @MeetingDate, @RaceTitle, @DistanceText,
     @StartLine, @EndLine, @Confidence, @RawText);",
                    new
                    {
                        OcrSourceId = sourceId,
                        SequenceNo = race.Sequence,
                        MeetingName = Truncate(race.MeetingName, 128),
                        MeetingDate = race.MeetingDate?.Date,
                        RaceTitle = Truncate(race.RaceTitle, 512),
                        DistanceText = Truncate(race.DistanceText, 64),
                        race.StartLine,
                        race.EndLine,
                        Confidence = (byte)Math.Clamp(race.Confidence, 0, 100),
                        RawText = Truncate(race.RawText, 16_000)
                    },
                    transaction);
                racesInserted++;

                foreach (var runner in race.Runners)
                {
                    string? normalizedHorse = string.IsNullOrWhiteSpace(runner.HorseName)
                        ? null
                        : Truncate(RunnerMatcher.NormalizeHorseName(runner.HorseName), 256);
                    if (string.IsNullOrWhiteSpace(normalizedHorse))
                    {
                        normalizedHorse = null;
                    }

                    connection.Execute(@"
INSERT INTO dbo.Pre1988OcrRunnerCandidate
    (OcrRaceCandidateId, SequenceNo, HorseName, NormalizedHorseName, OwnerName,
     JockeyName, AgeText, WeightText, FinishPosition, RawLine, LineNumber, Confidence)
VALUES
    (@OcrRaceCandidateId, @SequenceNo, @HorseName, @NormalizedHorseName, @OwnerName,
     @JockeyName, @AgeText, @WeightText, @FinishPosition, @RawLine, @LineNumber, @Confidence);",
                        new
                        {
                            OcrRaceCandidateId = raceId,
                            SequenceNo = runner.Sequence,
                            HorseName = Truncate(runner.HorseName, 256),
                            NormalizedHorseName = normalizedHorse,
                            OwnerName = Truncate(runner.OwnerName, 256),
                            JockeyName = Truncate(runner.JockeyName, 128),
                            AgeText = Truncate(runner.AgeText, 32),
                            WeightText = Truncate(runner.WeightText, 32),
                            runner.FinishPosition,
                            RawLine = Truncate(runner.RawLine, 1024),
                            runner.LineNumber,
                            Confidence = (byte)Math.Clamp(runner.Confidence, 0, 100)
                        },
                        transaction);
                    runnersInserted++;
                }
            }

            transaction.Commit();
            summary.OcrSourceId = sourceId;
            summary.RacesInserted = racesInserted;
            summary.RunnersInserted = runnersInserted;
            return summary;
        }

        public static string ComputeHash(string text)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        private static object BuildSourceParameters(
            Pre1988OcrDocument document,
            string contentHash,
            long sourceId,
            Pre1988OcrParseResult parseResult,
            bool includeRawText)
            => new
            {
                SourceId = sourceId,
                Provider = Truncate(document.Provider, 64),
                Identifier = Truncate(document.Identifier, 256),
                Title = Truncate(document.Title, 512),
                SourceYear = document.SourceYear,
                SourceUrl = Truncate(document.SourceUrl, 512),
                OcrUrl = Truncate(document.OcrUrl, 512),
                Rights = Truncate(document.Rights, 512),
                ContentHash = contentHash,
                OcrCharCount = (document.OcrText ?? string.Empty).Length,
                RawOcrText = includeRawText ? document.OcrText ?? string.Empty : null,
                RaceCount = parseResult.Races.Count,
                RunnerCount = parseResult.RunnerCount
            };

        private static string? Truncate(string? value, int maxLength)
        {
            if (value is null)
            {
                return null;
            }

            string trimmed = value.Trim();
            if (trimmed.Length == 0)
            {
                return null;
            }

            return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
        }

        private sealed class SourceRow
        {
            public long Id { get; set; }
            public string ContentHash { get; set; } = string.Empty;
        }
    }
}
