using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using HorseRacingML.Models;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    public sealed class StewardReportRepository
    {
        private readonly string _connectionString;

        public StewardReportRepository(string connectionString)
        {
            _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
        }

        public int SaveBatch(IEnumerable<BhaStewardReportInfo> reports)
        {
            var list = (reports ?? Enumerable.Empty<BhaStewardReportInfo>())
                .Where(report => report is not null && report.FixtureId > 0)
                .ToList();
            if (list.Count == 0)
            {
                return 0;
            }

            using var connection = new SqlConnection(_connectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();
            int changed = 0;
            foreach (var report in list)
            {
                string hash = ComputeHash(report);
                int affected = connection.Execute(@"
MERGE dbo.StewardReport AS target
USING (SELECT @Source AS Source, @FixtureYear AS FixtureYear, @FixtureId AS FixtureId) AS source
ON target.Source = source.Source AND
   target.FixtureYear = source.FixtureYear AND
   target.FixtureId = source.FixtureId
WHEN MATCHED THEN
    UPDATE SET
        ReportDate = @ReportDate,
        CourseName = @CourseName,
        PdfReportUrl = @PdfReportUrl,
        AbandonedReason = @AbandonedReason,
        FixtureComments = @FixtureComments,
        EnquiryHtml = @EnquiryHtml,
        ContentHash = @ContentHash,
        LastObservedUtc = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (Source, FixtureYear, FixtureId, ReportDate, CourseName, PdfReportUrl,
            AbandonedReason, FixtureComments, EnquiryHtml, ContentHash,
            FirstObservedUtc, LastObservedUtc)
    VALUES (@Source, @FixtureYear, @FixtureId, @ReportDate, @CourseName, @PdfReportUrl,
            @AbandonedReason, @FixtureComments, @EnquiryHtml, @ContentHash,
            SYSUTCDATETIME(), SYSUTCDATETIME());",
                    new
                    {
                        Source = "BHA",
                        report.FixtureYear,
                        report.FixtureId,
                        ReportDate = report.ReportDate == DateTime.MinValue
                            ? (DateTime?)null
                            : report.ReportDate.Date,
                        CourseName = report.CourseName ?? string.Empty,
                        report.PdfReportUrl,
                        report.AbandonedReason,
                        report.FixtureComments,
                        report.EnquiryHtml,
                        ContentHash = hash
                    },
                    transaction);
                if (affected > 0)
                {
                    changed++;
                }
            }

            transaction.Commit();
            return changed;
        }

        private static string ComputeHash(BhaStewardReportInfo report)
        {
            string payload = string.Join("|",
                report.FixtureYear,
                report.FixtureId,
                report.ReportDate.ToString("yyyy-MM-dd"),
                report.CourseName,
                report.PdfReportUrl,
                report.AbandonedReason,
                report.FixtureComments,
                report.EnquiryHtml);
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
    }
}
