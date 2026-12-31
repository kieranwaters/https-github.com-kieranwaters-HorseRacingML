using Dapper;
using HorseRacingML.Models;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    public sealed class Pre1988CleanRepository
    {
        private readonly string _connectionString;

        public Pre1988CleanRepository(string connectionString)
        {
            _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
        }

        public (
            IReadOnlyList<Pre1988StagedSource> Sources,
            IReadOnlyList<Pre1988StagedRace> Races,
            IReadOnlyDictionary<long, List<Pre1988StagedRunner>> RunnersByRace) LoadStaging()
        {
            using var connection = new SqlConnection(_connectionString);
            connection.Open();

            var sources = connection.Query<Pre1988StagedSource>(@"
SELECT OcrSourceId, Provider, Identifier, Title, SourceYear, Rights
FROM dbo.Pre1988OcrSource
ORDER BY OcrSourceId;").ToList();

            var races = connection.Query<Pre1988StagedRace>(@"
SELECT OcrRaceCandidateId, OcrSourceId, SequenceNo, MeetingName, MeetingDate,
       RaceTitle, DistanceText, StartLine, EndLine, Confidence, RawText
FROM dbo.Pre1988OcrRaceCandidate
ORDER BY OcrSourceId, SequenceNo, OcrRaceCandidateId;").ToList();

            var runners = connection.Query<Pre1988StagedRunner>(@"
SELECT OcrRunnerCandidateId, OcrRaceCandidateId, SequenceNo, HorseName,
       NormalizedHorseName, OwnerName, JockeyName, AgeText, WeightText,
       FinishPosition, RawLine, LineNumber, Confidence
FROM dbo.Pre1988OcrRunnerCandidate
ORDER BY OcrRaceCandidateId, SequenceNo, OcrRunnerCandidateId;").ToList();

            var runnersByRace = runners
                .GroupBy(runner => runner.OcrRaceCandidateId)
                .ToDictionary(group => group.Key, group => group.ToList());
            return (sources, races, runnersByRace);
        }

        public void ReplaceCleaned(Pre1988CleanResult result)
        {
            if (result is null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            using var connection = new SqlConnection(_connectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();

            connection.Execute(
                "DELETE FROM dbo.Pre1988CleanRunner; DELETE FROM dbo.Pre1988CleanRace; DELETE FROM dbo.Pre1988HistoricalHorse;",
                transaction: transaction);

            var identityIds = new Dictionary<int, long>();
            foreach (var identity in result.HistoricalHorses)
            {
                long id = connection.ExecuteScalar<long>(@"
INSERT INTO dbo.Pre1988HistoricalHorse
    (IdentityKey, HorseName, NormalizedHorseName, PrimaryOwnerName,
     FirstRaceDate, LastRaceDate, BirthYearEstimate, RaceCount, WinCount, CreatedUtc)
OUTPUT INSERTED.HistoricalHorseId
VALUES
    (@IdentityKey, @HorseName, @NormalizedHorseName, @PrimaryOwnerName,
     @FirstRaceDate, @LastRaceDate, @BirthYearEstimate, @RaceCount, @WinCount, SYSUTCDATETIME());",
                    new
                    {
                        identity.IdentityKey,
                        identity.HorseName,
                        identity.NormalizedHorseName,
                        identity.PrimaryOwnerName,
                        FirstRaceDate = identity.FirstRaceDate?.Date,
                        LastRaceDate = identity.LastRaceDate?.Date,
                        identity.BirthYearEstimate,
                        identity.RaceCount,
                        identity.WinCount
                    },
                    transaction);
                identityIds[identity.Ordinal] = id;
            }

            foreach (var race in result.Races)
            {
                long cleanRaceId = connection.ExecuteScalar<long>(@"
INSERT INTO dbo.Pre1988CleanRace
    (OcrRaceCandidateId, OcrSourceId, SourceIdentifier, SourceYear, MeetingName,
     OriginalMeetingName, MeetingDate, DateAccepted, RaceTitle, OriginalRaceTitle,
     DistanceText, StartLine, EndLine, RunnerCount, NamedRunnerCount,
     PositionedRunnerCount, HasPositionConflict, QualityTier, QualityScore,
     SourceConfidence, CleanedUtc)
OUTPUT INSERTED.CleanRaceId
VALUES
    (@OcrRaceCandidateId, @OcrSourceId, @SourceIdentifier, @SourceYear, @MeetingName,
     @OriginalMeetingName, @MeetingDate, @DateAccepted, @RaceTitle, @OriginalRaceTitle,
     @DistanceText, @StartLine, @EndLine, @RunnerCount, @NamedRunnerCount,
     @PositionedRunnerCount, @HasPositionConflict, @QualityTier, @QualityScore,
     @SourceConfidence, SYSUTCDATETIME());",
                    new
                    {
                        race.OcrRaceCandidateId,
                        race.OcrSourceId,
                        race.SourceIdentifier,
                        race.SourceYear,
                        race.MeetingName,
                        race.OriginalMeetingName,
                        MeetingDate = race.MeetingDate?.Date,
                        race.DateAccepted,
                        race.RaceTitle,
                        race.OriginalRaceTitle,
                        race.DistanceText,
                        race.StartLine,
                        race.EndLine,
                        race.RunnerCount,
                        race.NamedRunnerCount,
                        race.PositionedRunnerCount,
                        race.HasPositionConflict,
                        race.QualityTier,
                        QualityScore = (byte)Math.Clamp(race.QualityScore, 0, 100),
                        SourceConfidence = (byte)Math.Clamp(race.SourceConfidence, 0, 100)
                    },
                    transaction);

                foreach (var runner in race.Runners)
                {
                    connection.Execute(@"
INSERT INTO dbo.Pre1988CleanRunner
    (CleanRaceId, OcrRunnerCandidateId, SequenceNo, HorseName, NormalizedHorseName,
     HistoricalHorseId, OwnerName, JockeyName, AgeYears, WeightText, FinishPosition,
     OriginalFinishPosition, IsFinishPositionTrusted, FinishPositionStatus,
     RawLine, LineNumber, SourceConfidence)
VALUES
    (@CleanRaceId, @OcrRunnerCandidateId, @SequenceNo, @HorseName, @NormalizedHorseName,
     @HistoricalHorseId, @OwnerName, @JockeyName, @AgeYears, @WeightText, @FinishPosition,
     @OriginalFinishPosition, @IsFinishPositionTrusted, @FinishPositionStatus,
     @RawLine, @LineNumber, @SourceConfidence);",
                        new
                        {
                            CleanRaceId = cleanRaceId,
                            runner.OcrRunnerCandidateId,
                            runner.SequenceNo,
                            runner.HorseName,
                            runner.NormalizedHorseName,
                            HistoricalHorseId = identityIds.TryGetValue(runner.HistoricalHorseOrdinal, out long identityId)
                                ? identityId
                                : (long?)null,
                            runner.OwnerName,
                            runner.JockeyName,
                            AgeYears = runner.AgeYears.HasValue ? (byte?)Math.Clamp(runner.AgeYears.Value, 0, 255) : null,
                            runner.WeightText,
                            runner.FinishPosition,
                            runner.OriginalFinishPosition,
                            runner.IsFinishPositionTrusted,
                            runner.FinishPositionStatus,
                            runner.RawLine,
                            runner.LineNumber,
                            SourceConfidence = (byte)Math.Clamp(runner.SourceConfidence, 0, 100)
                        },
                        transaction);
                }
            }

            transaction.Commit();
        }
    }
}
