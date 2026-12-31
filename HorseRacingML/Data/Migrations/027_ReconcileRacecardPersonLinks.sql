-- Racecard trainer/jockey links are reconciled in code as part of this
-- migration (see BhaRacecardRepository.ReconcileRacecardPersonLinks). Name
-- alias matching needs initials-aware logic that is easier to test in C# than
-- in T-SQL, and the repair must run transactionally with the migration record.
SET NOCOUNT ON;
