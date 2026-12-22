/*
    T-60 / T-30 / T-15 / T-5 last-traded price snapshots from Betfair
    Historical BASIC archives. These give the feature pass a historical
    pre-off price path to learn price movement without storing the full
    one-minute tape in MarketBookSnapshot.
*/

IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT60') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT60 DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT30') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT30 DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT15') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT15 DECIMAL(9,2) NULL;
IF COL_LENGTH(N'dbo.RunnerResult', N'BetfairLastTradedT5') IS NULL
    ALTER TABLE dbo.RunnerResult ADD BetfairLastTradedT5 DECIMAL(9,2) NULL;
GO
