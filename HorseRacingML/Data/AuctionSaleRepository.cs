using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    public sealed class AuctionSaleRepository
    {
        private readonly string _connectionString;

        public AuctionSaleRepository(string connectionString)
        {
            _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
        }

        public int SaveBatch(IEnumerable<TattersallsSaleInfo> sales)
        {
            var list = (sales ?? Enumerable.Empty<TattersallsSaleInfo>())
                .Where(sale => sale is not null &&
                               !string.IsNullOrWhiteSpace(sale.HorseName) &&
                               !string.IsNullOrWhiteSpace(sale.LotNumber))
                .ToList();
            if (list.Count == 0)
            {
                return 0;
            }

            using var connection = new SqlConnection(_connectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();
            int changed = 0;
            foreach (var sale in list)
            {
                string normalized = RunnerMatcher.NormalizeHorseName(sale.HorseName);
                string hash = ComputeHash(sale);
                int affected = connection.Execute(@"
MERGE dbo.AuctionSale AS target
USING (SELECT @Source AS Source, @SaleCode AS SaleCode,
              @LotNumber AS LotNumber, @NormalizedHorseName AS NormalizedHorseName) AS source
ON target.Source = source.Source AND
   ISNULL(target.SaleCode, '') = ISNULL(source.SaleCode, '') AND
   ISNULL(target.LotNumber, '') = ISNULL(source.LotNumber, '') AND
   target.NormalizedHorseName = source.NormalizedHorseName
WHEN MATCHED THEN
    UPDATE SET
        HorseName = @HorseName,
        Type = @Type,
        Consignor = @Consignor,
        Purchaser = @Purchaser,
        Price = @Price,
        Currency = @Currency,
        SourceUrl = @SourceUrl,
        RawText = @RawText,
        ContentHash = @ContentHash,
        LastObservedUtc = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (Source, SaleCode, LotNumber, HorseName, NormalizedHorseName,
            Type, Consignor, Purchaser, Price, Currency, SourceUrl, RawText,
            ContentHash, FirstObservedUtc, LastObservedUtc)
    VALUES (@Source, @SaleCode, @LotNumber, @HorseName, @NormalizedHorseName,
            @Type, @Consignor, @Purchaser, @Price, @Currency, @SourceUrl, @RawText,
            @ContentHash, SYSUTCDATETIME(), SYSUTCDATETIME());",
                    new
                    {
                        Source = sale.Source ?? "Tattersalls",
                        sale.SaleCode,
                        sale.LotNumber,
                        sale.HorseName,
                        NormalizedHorseName = normalized,
                        sale.Type,
                        sale.Consignor,
                        sale.Purchaser,
                        sale.Price,
                        sale.Currency,
                        sale.SourceUrl,
                        sale.RawText,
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

        private static string ComputeHash(TattersallsSaleInfo sale)
        {
            string payload = string.Join("|",
                sale.Source,
                sale.SaleCode,
                sale.LotNumber,
                sale.HorseName,
                sale.Type,
                sale.Consignor,
                sale.Purchaser,
                sale.Price?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                sale.Currency);
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
    }
}
