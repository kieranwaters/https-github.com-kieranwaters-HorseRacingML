using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.ML;
using HorseRacingML.Scraping;
using Xunit;

namespace HorseRacingML.Tests
{
    public class NewMarketDataTests
    {
        [Fact]
        public void NewDataFeatureBlocksAreOptInAndDiscoverable()
        {
            Assert.False(FeatureBlocks.Default.HasFlag(FeatureBlocks.MarketBook));
            Assert.False(FeatureBlocks.Default.HasFlag(FeatureBlocks.BookmakerOddsPanel));
            Assert.False(FeatureBlocks.Default.HasFlag(FeatureBlocks.IndependentRatings));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.MarketBook));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.BookmakerOddsPanel));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.IndependentRatings));
            Assert.Equal(FeatureBlocks.MarketBook, FeatureBlockNames.Parse("orderbook"));
            Assert.Equal(FeatureBlocks.BookmakerOddsPanel, FeatureBlockNames.Parse("multibookmaker"));
            Assert.Equal(FeatureBlocks.IndependentRatings, FeatureBlockNames.Parse("timeform"));

            foreach (var key in FeatureBlockCatalog.MarketBook)
            {
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(key, FeatureBlocks.MarketBook));
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(key, FeatureBlocks.Pace));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
                Assert.True(HyperparameterTrainer.IsMarketFeatureKey(key));
            }
            foreach (var key in FeatureBlockCatalog.BookmakerOddsPanel)
            {
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(key, FeatureBlocks.BookmakerOddsPanel));
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(key, FeatureBlocks.Pace));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
                Assert.True(HyperparameterTrainer.IsMarketFeatureKey(key));
            }
            foreach (var key in FeatureBlockCatalog.IndependentRatings)
            {
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(key, FeatureBlocks.IndependentRatings));
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(key, FeatureBlocks.Pace));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
            }
        }

        [Fact]
        public void HriParserReadsMeetingLinksAndRacecard()
        {
            const string linksHtml = """
                <div class="race-results"><div class="race-result-item">
                  <div class="race-result-item-header"><h2 class="h4"><a href="/racecards/details?meeting=2026-383">Leopardstown</a></h2></div>
                  <table><tr><td>12:05</td><td><a href="/racecards/details?meeting=2026-383&race=1205">The TRI Equestrian Maiden Hurdle</a></td></tr></table>
                </div></div>
                """;
            var links = HriRacecardParser.ParseMeetingLinks(linksHtml);
            var link = Assert.Single(links);
            Assert.Equal("2026-383", link.MeetingKey);
            Assert.Equal("1205", link.RaceKey);
            Assert.Equal("Leopardstown", link.CourseName);
            Assert.Equal("12:05", link.RaceTimeText);

            const string detailHtml = """
                <div class="race-card-header">
                  <p class="race-course"><a href="#">Leopardstown</a></p>
                  <p class="date">Saturday, 26th Dec 2026</p>
                  <p><strong>GOING: <em class="text-muted">Yielding. (Hurdle) &amp; Good in places (Chase).</em></strong></p>
                </div>
                <div class="inner race-details"><h2>The TRI Equestrian Maiden Hurdle</h2>
                  <ul class="list-inline"><li>2m</li><li>EUR15,000</li></ul>
                </div>
                <div id="divRaceCard"><div class="panel panel-default">
                  <div class="panel-heading"><ul class="list-inline race-card-ext">
                    <li><b><span>Aclassact (FR)</span></b></li><li><b>T: </b>Martin Brassil</li>
                    <li><strong>11<text> - </text>7</strong></li></ul></div>
                  <div class="panel-body">
                    <ul class="list-inline"><li><strong>4YO</strong></li><li>B</li><li>G</li><li>Masked Marvel - New Santa</li></ul>
                    <ul class="list-inline race-card-ext">
                      <li><b>Horse: </b><a href="/statistics/horse/data/?hid=239894">Aclassact (FR)</a></li>
                      <li><strong>Rating:</strong> 82</li>
                      <li><strong>Drawn:</strong> 4</li>
                    </ul>
                    <ul class="list-inline race-card-ext">
                      <li><b>Jockey: </b><a href="/statistics/jockey/data/?jid=6948">C.T. Keane</a></li>
                      <li><b>Trainer: </b><a href="/statistics/trainer/data/?tid=9165">Martin Brassil</a></li>
                    </ul>
                  </div>
                </div></div>
                """;
            var card = HriRacecardParser.ParseRacecard(detailHtml, "2026-383", "1205");
            Assert.Equal("Leopardstown", card.CourseName);
            Assert.Equal(new DateTime(2026, 12, 26), card.FixtureDate);
            Assert.Equal(new TimeSpan(12, 5, 0), card.RaceTime);
            Assert.Contains("Yielding", card.GoingText);
            var runner = Assert.Single(card.Runners);
            Assert.Equal("Aclassact (FR)", runner.HorseName);
            Assert.Equal((long?)239894, runner.SourceHorseId);
            Assert.Equal((short?)161, runner.WeightLbs);
            Assert.Equal((byte?)4, runner.Age);
            Assert.Equal((short?)82, runner.OfficialRating);
            Assert.Equal((byte?)4, runner.Draw);
            Assert.Equal("C.T. Keane", runner.JockeyName);
            Assert.Equal("Martin Brassil", runner.TrainerName);
        }

        [Fact]
        public void IhrbParserInfersCurrentYearAndExtractsConditions()
        {
            const string html = """
                <div class="people-widget section">
                  <div class="people-card"><div><h2 class="h3">Leopardstown</h2><p class="fs-3">Saturday, 26 December</p></div></div>
                  <div class="rich-text">
                    <p><strong>17 December 8.26am -</strong> The ground at Leopardstown is yielding (Hurdle) &amp; good, yielding in places (Chase). Watering continues. Unsettled forecast.</p>
                  </div>
                </div>
                """;
            var updates = HriRacecardParser.ParseGroundReports(html, new DateTime(2026, 12, 20));
            var update = Assert.Single(updates);
            Assert.Equal("Leopardstown", update.CourseName);
            Assert.Equal(new DateTime(2026, 12, 26), update.FixtureDate);
            Assert.Equal(new DateTime(2026, 12, 17, 8, 26, 0), update.SourceTimestamp);
            Assert.Contains("yielding", update.GoingText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Watering", update.Watering);
            Assert.False(update.Abandoned);
        }

        [Fact]
        public void ExternalCutoffUsesCourseTimeZoneWithUkFallback()
        {
            var row = new Dictionary<string, object?>
            {
                ["RaceDate"] = new DateTime(2026, 12, 20),
                ["ScheduledOff"] = new TimeSpan(14, 0, 0),
                ["CourseTimeZoneId"] = "America/New_York"
            };
            var cutoff = ExternalMarketFeatureCalculator.ResolveCutoffUtc(row, 5);
            Assert.Equal(new DateTime(2026, 12, 20, 18, 55, 0, DateTimeKind.Utc), cutoff);

            row["CourseTimeZoneId"] = null;
            var fallback = ExternalMarketFeatureCalculator.ResolveCutoffUtc(row, 5);
            Assert.Equal(new DateTime(2026, 12, 20, 13, 55, 0, DateTimeKind.Utc), fallback);
        }

        [Fact]
        public void ExternalMarketFeaturesAreNeutralWhenNoSnapshotsExist()
        {
            var rows = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["RaceId"] = 1, ["RaceDate"] = new DateTime(2026, 12, 20),
                    ["ScheduledOff"] = new TimeSpan(14, 0, 0), ["CourseName"] = "Lingfield",
                    ["HorseName"] = "Alpha", ["HorseId"] = 1, ["RunnerCount"] = 2,
                    ["FinishPos"] = (short)1, ["MarketImpliedProb"] = 0.5f,
                    ["MarketProbMissing"] = false, ["RaceType"] = "flat",
                    ["Surface"] = "turf", ["Class"] = (byte)5
                },
                new()
                {
                    ["RaceId"] = 2, ["RaceDate"] = new DateTime(2026, 12, 20),
                    ["ScheduledOff"] = new TimeSpan(14, 0, 0), ["CourseName"] = "Lingfield",
                    ["HorseName"] = "Beta", ["HorseId"] = 2, ["RunnerCount"] = 2,
                    ["FinishPos"] = (short)2, ["MarketImpliedProb"] = 0.5f,
                    ["MarketProbMissing"] = false, ["RaceType"] = "flat",
                    ["Surface"] = "turf", ["Class"] = (byte)5
                }
            };
            var cutoff = new DateTime(2026, 12, 20, 13, 55, 0, DateTimeKind.Utc);
            foreach (var row in rows)
            {
                ExternalMarketFeatureCalculator.ApplyMarketBookAndLiquidity(
                    row,
                    ExternalMarketFeatureLookup.Empty,
                    cutoff);
            }
            ExternalMarketFeatureCalculator.ApplyBookmakerOddsFeatures(
                rows,
                ExternalMarketFeatureLookup.Empty,
                cutoff);
            ExternalMarketFeatureCalculator.ApplyIndependentRatingFeatures(
                rows,
                ExternalMarketFeatureLookup.Empty);

            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketBookHasSnapshot"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketBookProjectedSPMissing"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketBookProjectedSPMoveMissing"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketBookSpreadChange"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketBookImbalanceChange"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketBookSteamPerHour"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["BookmakerOddsHasPanel"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["BookmakerOddsMissing"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["BookmakerOddsMoveMissing"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["IndependentRatingHasSnapshot"]));
        }

        [Fact]
        public void SportingLifeParserReadsOddsPanelAndTimeformRatings()
        {
            const string indexJson = """
                <html><head><script id="__NEXT_DATA__" type="application/json">
                {"props":{"pageProps":{"meetings":[{
                  "meeting_summary":{"date":"2026-12-20","course":{"name":"Fakenham","country":{"short_name":"ENG"}}},
                  "races":[{"race_summary_reference":{"id":954208},"name":"Handicap Hurdle","course_name":"Fakenham","date":"2026-12-20","time":"12:15","race_stage":"DORMANT","going":"Good","race_class":"4","age":"3YO plus","distance":"2m","ride_count":2}]
                }]}}}</script></head></html>
                """;
            var races = SportingLifeRacecardClient.ParseRaceIndex(indexJson);
            var race = Assert.Single(races);
            Assert.Equal(954208, race.RaceId);
            Assert.Equal("Fakenham", race.CourseName);
            Assert.Equal("ENG", race.CountryShortName);
            Assert.Equal(new DateTime(2026, 12, 20), race.RaceDate);
            Assert.Equal(new TimeSpan(12, 15, 0), race.RaceTime);

            const string raceJson = """
                <html><head><script id="__NEXT_DATA__" type="application/json">
                {"props":{"pageProps":{"race":{
                  "race_summary":{"race_summary_reference":{"id":954208},"name":"Handicap Hurdle","course_name":"Fakenham","date":"2026-12-20","time":"12:15","race_stage":"DORMANT","going":"Good","race_class":"4","age":"3YO plus","distance":"2m"},
                  "rides":[{
                    "cloth_number":1,"ride_status":"RUNNER","official_rating":112,
                    "horse":{"name":"Alibey","age":5,"sex":{"type":"m"}},
                    "trainer":{"name":"Trainer A"},"jockey":{"name":"Jockey B"},
                    "timeform_stars":4,"rating123":2,
                    "headgear":[{"name":"Hood"}],
                    "bookmakerOdds":[
                      {"bookmakerName":"Betfair Sportsbook","decimalOdds":8,"fractionalOdds":"7/1","bestOdds":false,"outcome":"Win","marketName":"Win Each Way"},
                      {"bookmakerName":"Paddy Power","decimalOdds":8.5,"fractionalOdds":"15/2","bestOdds":true,"outcome":"Win","marketName":"Win or Each Way"}
                    ]
                  }]
                }}}}</script></head></html>
                """;
            var card = SportingLifeRacecardClient.ParseRacecard(raceJson, race);
            Assert.NotNull(card);
            var ride = Assert.Single(card!.Rides);
            Assert.Equal("Alibey", ride.HorseName);
            Assert.Equal(4, ride.TimeformStars);
            Assert.Equal(2, ride.TimeformRating123);
            Assert.Equal("Hood", ride.Headgear);
            Assert.Equal(2, ride.BookmakerOdds.Count);
            Assert.Equal(8.5m, ride.BookmakerOdds.Max(odd => odd.DecimalOdds));
            Assert.True(ride.BookmakerOdds.Single(odd => odd.BookmakerName == "Paddy Power").BestOdds);
        }
    }
}
