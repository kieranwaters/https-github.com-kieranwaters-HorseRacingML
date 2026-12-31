using System;
using System.Text.Json;
using HorseRacingML.Scraping;
using Xunit;

namespace HorseRacingML.Tests
{
    public class DataImportParserTests
    {
        [Fact]
        public void BhaStewardReportParserReadsReports()
        {
            const string json = """
                {
                  "total": 1,
                  "last_page": 1,
                  "data": [
                    {
                      "fixtureId": 10180,
                      "year": "2026",
                      "date": "2026-12-22",
                      "course": "LINGFIELD PARK",
                      "pdfReportUrl": "https://example.test/report.pdf",
                      "abandonedReason": null,
                      "fixtureComments": "<p>Fixture comment</p>",
                      "enquiry": "<p>Race 1 - 12:30pm</p><p>Veterinary Officer reported TOUQUET lost a shoe.</p>"
                    }
                  ]
                }
                """;
            using var document = JsonDocument.Parse(json);
            var reports = BhaStewardReportParser.Parse(document.RootElement);
            var report = Assert.Single(reports);
            Assert.Equal(10180, report.FixtureId);
            Assert.Equal(2026, report.FixtureYear);
            Assert.Equal(new DateTime(2026, 12, 22), report.ReportDate);
            Assert.Equal("LINGFIELD PARK", report.CourseName);
            Assert.Contains("TOUQUET", report.EnquiryHtml);
            Assert.Null(report.AbandonedReason);
        }

        [Fact]
        public void TattersallsSaleParserReadsQuickfindRows()
        {
            const string html = """
                <table>
                  <tr>
                    <td class='lot '>
                      <a href="#" onClick='goToLot("JUL23","582")' title="View Lot" class="ll">582</a>
                      JUL&nbsp;23
                    </td>
                    <td class='tdh'>
                      <a href="#" onClick='goToLot("JUL23","582")' class="hn">Polyphonic (IRE)</a>
                      HIT B.G. <span>BY Sea The Stars (IRE)</span> <span>EX Aim To Please (FR)</span>
                    </td>
                    <td class="col2type">HIT</td>
                    <td>The Beeches Stables (M. Harris)</td>
                    <td>James Owen Racing</td>
                    <td class='price'>20,000</td>
                  </tr>
                  <tr>
                    <td class='lot '>
                      <a href="#" onClick='goToLot("OC120","13")' class="ll hg">13</a>
                      OC1&nbsp;20
                    </td>
                    <td class='tdh'>
                      <span class="hnCurrent">Polyphonic (IRE) </span>
                      Sea The Stars (IRE) / Aim To Please (FR) B.C.
                    </td>
                    <td class="col2type">YRL</td>
                    <td>Salcey Forest Stud</td>
                    <td>Lot Withdrawn</td>
                    <td class='price hg'></td>
                  </tr>
                </table>
                """;
            var lots = TattersallsSaleParser.ParseQuickfind(html, "https://example.test");
            Assert.Equal(2, lots.Count);

            Assert.Equal("JUL23", lots[0].SaleCode);
            Assert.Equal("582", lots[0].LotNumber);
            Assert.Equal("Polyphonic (IRE)", lots[0].HorseName);
            Assert.Equal("HIT", lots[0].Type);
            Assert.Equal("The Beeches Stables (M. Harris)", lots[0].Consignor);
            Assert.Equal("James Owen Racing", lots[0].Purchaser);
            Assert.Equal(20000m, lots[0].Price);

            Assert.Equal("OC120", lots[1].SaleCode);
            Assert.Equal("13", lots[1].LotNumber);
            Assert.Equal("Polyphonic (IRE)", lots[1].HorseName);
            Assert.Equal("Lot Withdrawn", lots[1].Purchaser);
            Assert.Null(lots[1].Price);
        }
    }
}
