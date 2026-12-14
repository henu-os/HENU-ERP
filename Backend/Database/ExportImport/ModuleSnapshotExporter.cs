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
        public int SnapshotFilesUnchanged { get; set; }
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
                    var socDbFull = _dbManager.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                    if (!File.Exists(socDbFull))
                    {
                        res.Errors.Add($"Society '{soc.SocietyCode}' skipped: missing society-core.sqlite.");
                        continue;
                    }

                    res.SocietiesProcessed++;

                    try
                    {
                        // 1. Export Society Core snapshots into Society_Core/ (including zero-record modules)
                        using (var socConn = _dbManager.OpenConnection(new DatabaseOperationContext
                        {
                            Tier = DatabaseTier.Society,
                            SocietyId = soc.SocietyId,
                            OperationType = "SNAPSHOT_EXPORT"
                        }))
                        {
                            var socCoreTables = ListExistingTables(socConn);
                            var socSchemaVer = GetSchemaVersion(socConn);

                            foreach (var entry in registryEntries.Where(e => string.Equals(e.DatabaseOwnership, "SOCIETY_CORE", StringComparison.OrdinalIgnoreCase)))
                            {
                                try
                                {
                                    var matching = entry.Tables.Where(t => socCoreTables.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                                    var dir = _dbManager.Paths.EnsureReadableCategoryDirectory(soc.RelativeFolderPath, null, entry.FolderPath.Split('/'));
                                    var (written, unchanged, recCount) = WriteSnapshot(
                                        socConn, dir, "society-core.sqlite", "SOCIETY_CORE", soc.SocietyId, soc.SocietyCode, soc.SocietyName,
                                        null, entry, socSchemaVer, matching, jsonOpts);
                                    if (written) res.SnapshotFilesWritten++;
                                    else if (unchanged) res.SnapshotFilesUnchanged++;
                                    res.TotalRecordsExported += recCount;
                                }
                                catch (Exception modEx)
                                {
                                    res.Errors.Add($"SocietyCore {soc.SocietyCode}/{entry.FolderPath}: {modEx.Message}");
                                }
                            }

                            // Mirror Society-Core + FY tables into every registered FY module/submodule folder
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
                                try
                                {
                                    var fyEntry = _dbManager.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, soc.SocietyId, DatabasePathResolver.NormalizeFyCode(fyCode));
                                    if (fyEntry == null || !File.Exists(_dbManager.Paths.ResolveFullPath(fyEntry.RelativeDbPath)))
                                    {
                                        res.Errors.Add($"FY {soc.SocietyCode}/{fyCode} skipped: missing financial-year.sqlite.");
                                        continue;
                                    }

                                    res.FinancialYearsProcessed++;
                                    using var fyConn = _dbManager.OpenConnection(new DatabaseOperationContext
                                    {
                                        Tier = DatabaseTier.FinancialYear,
                                        SocietyId = soc.SocietyId,
                                        FYCode = fyCode,
                                        OperationType = "SNAPSHOT_EXPORT"
                                    });
                                    var fyTables = ListExistingTables(fyConn);
                                    var fySchemaVer = GetSchemaVersion(fyConn);

                                    foreach (var entry in registryEntries.Where(e => string.Equals(e.DatabaseOwnership, "FY", StringComparison.OrdinalIgnoreCase)))
                                    {
                                        try
                                        {
                                            var candidates = new HashSet<string>(entry.Tables, StringComparer.OrdinalIgnoreCase);
                                            if (ExtraTableMap.TryGetValue(entry.FolderPath, out var extras))
                                            {
                                                foreach (var ex in extras) candidates.Add(ex);
                                            }

                                            var fyMatched = candidates.Where(t => fyTables.Contains(t)).ToList();
                                            var socMatched = candidates.Where(t => socCoreTables.Contains(t)).ToList();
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

                                            var sourceTables = socMatched.Concat(fyMatched).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                                            var contentObj = new
                                            {
                                                note = "Read-only mirror snapshot. Central SQLite database remains the single source of truth.",
                                                snapshotFormatVersion = "2.0",
                                                societyId = soc.SocietyId,
                                                societyCode = soc.SocietyCode,
                                                societyName = soc.SocietyName,
                                                fyCode,
                                                moduleId = entry.ModuleId,
                                                submoduleId = entry.SubmoduleId,
                                                module = entry.ModuleName,
                                                submodule = entry.SubmoduleName,
                                                folderPath = entry.FolderPath,
                                                sourceTier = "FY",
                                                sourceTables,
                                                schemaVersion = fySchemaVer,
                                                totalRecords = totalRecs,
                                                tables = payloadTables
                                            };

                                            var (written, unchanged) = WriteAtomicIfChanged(dir, contentObj, jsonOpts);
                                            if (written) res.SnapshotFilesWritten++;
                                            else if (unchanged) res.SnapshotFilesUnchanged++;
                                            res.TotalRecordsExported += totalRecs;
                                        }
                                        catch (Exception modEx)
                                        {
                                            res.Errors.Add($"FY {soc.SocietyCode}/{fyCode}/{entry.FolderPath}: {modEx.Message}");
                                        }
                                    }
                                }
                                catch (Exception fyEx)
                                {
                                    res.Errors.Add($"FY {soc.SocietyCode}/{fyCode}: {fyEx.Message}");
                                }
                            }
                        }
                    }
                    catch (Exception socEx)
                    {
                        res.Errors.Add($"Society {soc.SocietyCode}: {socEx.Message}");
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

        private static (bool Written, bool Unchanged, int Records) WriteSnapshot(
            SqliteConnection conn, string dir, string sourceDb, string sourceTier, int societyId, string socCode, string socName, string? fyCode,
            ModuleRegistryEntry entry, int schemaVer, List<string> tables, JsonSerializerOptions opts)
        {
            var dict = new Dictionary<string, object>();
            int total = 0;
            foreach (var t in tables)
            {
                var rows = ReadTableRows(conn, t);
                dict[t] = new { source = sourceDb, rowCount = rows.Count, rows };
                total += rows.Count;
            }
            var contentObj = new
            {
                note = "Read-only mirror snapshot. Central SQLite database remains the single source of truth.",
                snapshotFormatVersion = "2.0",
                societyId,
                societyCode = socCode,
                societyName = socName,
                fyCode,
                moduleId = entry.ModuleId,
                submoduleId = entry.SubmoduleId,
                module = entry.ModuleName,
                submodule = entry.SubmoduleName,
                folderPath = entry.FolderPath,
                sourceTier,
                sourceTables = tables,
                schemaVersion = schemaVer,
                totalRecords = total,
                tables = dict
            };
            var (written, unchanged) = WriteAtomicIfChanged(dir, contentObj, opts);
            return (written, unchanged, total);
        }

        private static (bool Written, bool Unchanged) WriteAtomicIfChanged(string dir, object contentWithoutTimestamp, JsonSerializerOptions opts)
        {
            var targetPath = Path.Combine(dir, "data.json");
            var newCanonical = JsonSerializer.Serialize(contentWithoutTimestamp, opts);

            if (File.Exists(targetPath))
            {
                try
                {
                    var existingJson = File.ReadAllText(targetPath);
                    using var doc = JsonDocument.Parse(existingJson);
                    // Strip exportedAtUtc for content-equality check so unchanged snapshots are not rewritten
                    var stripped = new Dictionary<string, JsonElement>();
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (!string.Equals(prop.Name, "exportedAtUtc", StringComparison.OrdinalIgnoreCase))
                            stripped[prop.Name] = prop.Value;
                    }
                    var existingCanonical = JsonSerializer.Serialize(stripped, opts);
                    if (string.Equals(existingCanonical, newCanonical, StringComparison.Ordinal))
                        return (false, true);
                }
                catch { }
            }

            // Inject exportedAtUtc into the serialized object before atomic write
            var fullMap = JsonSerializer.Deserialize<Dictionary<string, object?>>(newCanonical) ?? new();
            fullMap["exportedAtUtc"] = DateTime.UtcNow.ToString("O");
            var finalJson = JsonSerializer.Serialize(fullMap, opts);

            var tmpPath = targetPath + ".tmp";
            File.WriteAllText(tmpPath, finalJson);
            File.Move(tmpPath, targetPath, overwrite: true);
            return (true, false);
        }

        private static int GetSchemaVersion(SqliteConnection conn)
        {
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
                return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
            }
            catch { return 0; }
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
                        col.Contains("Token", StringComparison.OrdinalIgnoreCase) ||
                        col.Contains("KeyHash", StringComparison.OrdinalIgnoreCase))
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
