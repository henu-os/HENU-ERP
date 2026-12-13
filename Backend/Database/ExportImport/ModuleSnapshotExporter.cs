using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.ExportImport
{
    public sealed class ModuleSnapshotResult
    {
        public bool Success { get; set; }
        public int SocietiesProcessed { get; set; }
        public int FinancialYearsProcessed { get; set; }
        public int SnapshotFilesWritten { get; set; }
        public int TotalRecordsExported { get; set; }
        public List<string> Errors { get; set; } = new();
    }

    /// <summary>
    /// Exports read-only human-inspectable JSON snapshots (data.json) from the central 3-tier SQLite
    /// databases into every matching registered module/submodule folder so folders visibly reflect
    /// actual saved records without creating duplicate per-module SQLite databases.
    /// SQLite remains the single authoritative source of truth.
    /// </summary>
    public sealed class ModuleSnapshotExporter
    {
        private readonly DatabaseManager _dbManager;

        // Maps registered FY folder paths to their exact authoritative SQLite table(s)
        private static readonly Dictionary<string, string[]> ExtraTableMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["MASTERS/BILLING MASTER"] = new[] { "LegacyBillingMatrix", "SocBillingMatrix", "SocBillingSetting" },
            ["MASTERS/OPENING BALANCES"] = new[] { "SocOpeningBalance", "SocMemberOpBalance" },
            ["MASTERS/GST MASTER"] = new[] { "SocGstMaster", "SocGstCategory" },
            ["MASTERS/BILL TYPE & NOTES MASTER"] = new[] { "SocBillType", "SocBillTypeHead", "SocBillTypeNote" },
            ["ADDITIONAL_REPORTS/FUND REPORTS"] = new[] { "SocFundMaster", "SocFundTransaction" },
            ["ADDITIONAL_REPORTS/TDS REPORT"] = new[] { "SocTdsRule", "SocTdsTransaction" },
            ["ADDITIONAL_REPORTS/MULTI REPORT"] = new[] { "SocMultiReportSetting" },
            ["COMMUNICATION/WHATSAPP/WHATSAPP INBOX"] = new[] { "CommConversation", "CommInboxMessage" },
            ["COMMUNICATION/WHATSAPP/TEMPLATES"] = new[] { "CommTemplate" },
            ["COMMUNICATION/WHATSAPP/QUICK REPLIES"] = new[] { "CommQuickReply" },
            ["COMMUNICATION/WHATSAPP/WHATSAPP LOGS"] = new[] { "CommMessageLog", "CommOutbox" }
        };

        public ModuleSnapshotExporter(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public ModuleSnapshotResult ExportAll(int? filterSocietyId = null, string? filterFyCode = null)
        {
            var res = new ModuleSnapshotResult();
            var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

            try
            {
                var societies = _dbManager.Registry.ListSocieties();
                if (filterSocietyId.HasValue && filterSocietyId.Value > 0)
                    societies = societies.Where(s => s.SocietyId == filterSocietyId.Value).ToList();

                var registryEntries = ModuleRegistry.ListAll();

                foreach (var soc in societies)
                {
                    res.SocietiesProcessed++;

                    // 1. Export Society Core snapshots into Society_Core/
                    using (var socConn = _dbManager.OpenConnection(new DatabaseOperationContext
                    {
                        Tier = DatabaseTier.Society,
                        SocietyId = soc.SocietyId,
                        OperationType = "SNAPSHOT_EXPORT"
                    }))
                    {
                        var socCoreTables = ListExistingTables(socConn);
                        foreach (var entry in registryEntries.Where(e => string.Equals(e.DatabaseOwnership, "SOCIETY_CORE", StringComparison.OrdinalIgnoreCase)))
                        {
                            var matching = entry.Tables.Where(t => socCoreTables.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                            if (matching.Count == 0) continue;

                            var dir = _dbManager.Paths.EnsureReadableCategoryDirectory(soc.RelativeFolderPath, null, entry.FolderPath.Split('/'));
                            var (written, recCount) = WriteSnapshot(socConn, dir, "society-core.sqlite", soc.SocietyCode, null, entry.ModuleName, entry.SubmoduleName, matching, jsonOpts);
                            if (written) { res.SnapshotFilesWritten++; res.TotalRecordsExported += recCount; }
                        }

                        // Mirror Society-Core master tables into matching FY MASTERS folders (MEMBER, COMMITTEE, STAFF, SOCIETY)
                        var fyCodes = new List<string>();
                        using (var fyCmd = socConn.CreateCommand())
                        {
                            fyCmd.CommandText = "SELECT FYCode FROM FinancialYearIndex ORDER BY FYStart;";
                            using var r = fyCmd.ExecuteReader();
                            while (r.Read()) fyCodes.Add(r.GetString(0));
                        }

                        if (!string.IsNullOrWhiteSpace(filterFyCode))
                        {
                            var norm = DatabasePathResolver.NormalizeFyCode(filterFyCode);
                            fyCodes = fyCodes.Where(f => string.Equals(f, norm, StringComparison.OrdinalIgnoreCase)).ToList();
                        }

                        foreach (var fyCode in fyCodes)
                        {
                            res.FinancialYearsProcessed++;
                            using var fyConn = _dbManager.OpenConnection(new DatabaseOperationContext
                            {
                                Tier = DatabaseTier.FinancialYear,
                                SocietyId = soc.SocietyId,
                                FYCode = fyCode,
                                OperationType = "SNAPSHOT_EXPORT"
                            });
                            var fyTables = ListExistingTables(fyConn);

                            foreach (var entry in registryEntries.Where(e => string.Equals(e.DatabaseOwnership, "FY", StringComparison.OrdinalIgnoreCase)))
                            {
                                var candidates = new HashSet<string>(entry.Tables, StringComparer.OrdinalIgnoreCase);
                                if (ExtraTableMap.TryGetValue(entry.FolderPath, out var extras))
                                {
                                    foreach (var ex in extras) candidates.Add(ex);
                                }

                                var fyMatched = candidates.Where(t => fyTables.Contains(t)).ToList();
                                var socMatched = candidates.Where(t => socCoreTables.Contains(t)).ToList();
                                if (fyMatched.Count == 0 && socMatched.Count == 0) continue;

                                var dir = _dbManager.Paths.EnsureReadableCategoryDirectory(soc.RelativeFolderPath, fyCode, entry.FolderPath.Split('/'));
                                var payloadTables = new Dictionary<string, object>();
                                int totalRecs = 0;

                                foreach (var t in socMatched)
                                {
                                    var rows = ReadTableRows(socConn, t);
                                    payloadTables[t] = new { source = "society-core.sqlite", rowCount = rows.Count, rows };
                                    totalRecs += rows.Count;
                                }
                                foreach (var t in fyMatched)
                                {
                                    var rows = ReadTableRows(fyConn, t);
                                    payloadTables[t] = new { source = "financial-year.sqlite", rowCount = rows.Count, rows };
                                    totalRecs += rows.Count;
                                }

                                if (totalRecs == 0 && !entry.FolderPath.StartsWith("MASTERS/", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                var snapshot = new
                                {
                                    note = "Read-only mirror snapshot. Central SQLite database remains the single source of truth.",
                                    societyCode = soc.SocietyCode,
                                    societyName = soc.SocietyName,
                                    fyCode,
                                    module = entry.ModuleName,
                                    submodule = entry.SubmoduleName,
                                    folderPath = entry.FolderPath,
                                    totalRecords = totalRecs,
                                    exportedAtUtc = DateTime.UtcNow.ToString("O"),
                                    tables = payloadTables
                                };

                                File.WriteAllText(Path.Combine(dir, "data.json"), JsonSerializer.Serialize(snapshot, jsonOpts));
                                res.SnapshotFilesWritten++;
                                res.TotalRecordsExported += totalRecs;
                            }
                        }
                    }
                }

                res.Success = true;
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.Errors.Add(ex.Message);
            }

            return res;
        }

        private static (bool Written, int Records) WriteSnapshot(
            SqliteConnection conn, string dir, string sourceDb, string socCode, string? fyCode,
            string module, string submodule, List<string> tables, JsonSerializerOptions opts)
        {
            var dict = new Dictionary<string, object>();
            int total = 0;
            foreach (var t in tables)
            {
                var rows = ReadTableRows(conn, t);
                dict[t] = new { source = sourceDb, rowCount = rows.Count, rows };
                total += rows.Count;
            }
            var snapshot = new
            {
                note = "Read-only mirror snapshot. Central SQLite database remains the single source of truth.",
                societyCode = socCode,
                fyCode,
                module,
                submodule,
                totalRecords = total,
                exportedAtUtc = DateTime.UtcNow.ToString("O"),
                tables = dict
            };
            File.WriteAllText(Path.Combine(dir, "data.json"), JsonSerializer.Serialize(snapshot, opts));
            return (true, total);
        }

        private static HashSet<string> ListExistingTables(SqliteConnection conn)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(r.GetString(0));
            return set;
        }

        private static List<Dictionary<string, object?>> ReadTableRows(SqliteConnection conn, string tableName)
        {
            var rows = new List<Dictionary<string, object?>>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT * FROM \"{tableName.Replace("\"", "\"\"")}\";";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < r.FieldCount; i++)
                {
                    var col = r.GetName(i);
                    if (col.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
                        col.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
                        col.Contains("Token", StringComparison.OrdinalIgnoreCase))
                        row[col] = "[REDACTED]";
                    else
                        row[col] = r.IsDBNull(i) ? null : r.GetValue(i);
                }
                rows.Add(row);
            }
            return rows;
        }
    }
}
