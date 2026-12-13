using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Backup
{
    /// <summary>
    /// Production ZIP backup engine using SQLite's consistent BackupDatabase() API,
    /// SHA-256 verification, dependency validation, and optional AES-256-GCM encryption.
    /// </summary>
    public sealed class BackupEngine
    {
        private readonly DatabaseManager _dbManager;
        private readonly BackupDependencyAnalyzer _analyzer;
        private readonly OperationalLogService? _opLogs;
        private readonly AuditLogService? _auditLogs;
        private readonly SemaphoreSlim _jobGate = new(1, 1);

        public BackupEngine(
            DatabaseManager dbManager,
            OperationalLogService? opLogs = null,
            AuditLogService? auditLogs = null)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
            _analyzer = new BackupDependencyAnalyzer(_dbManager);
            _opLogs = opLogs;
            _auditLogs = auditLogs;
        }

        public DependencyAnalysisResult AnalyzeDependencies(BackupRequest request) =>
            _analyzer.Analyze(request);

        public BackupExecutionResult CreateBackup(BackupRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            if (!_jobGate.Wait(0))
            {
                return new BackupExecutionResult
                {
                    Success = false,
                    VerificationStatus = "REJECTED_DUPLICATE",
                    ErrorDetails = "Another backup job is already in progress. Duplicate backup prevented."
                };
            }

            var backupUid = Guid.NewGuid().ToString("D");
            var stageDir = Path.Combine(_dbManager.Paths.RootPath, "System", "Temp", $"bkp_stage_{backupUid}");

            try
            {
                var deps = _analyzer.Analyze(request);
                var result = new BackupExecutionResult
                {
                    BackupUid = backupUid,
                    Dependencies = deps
                };

                if (deps.HasMissingReferences)
                {
                    result.Success = false;
                    result.VerificationStatus = "FAILED_MISSING_REFS";
                    result.ErrorDetails = string.Join("; ", deps.MissingReferences);
                    return result;
                }

                // Auto-include required dependencies when configured
                bool includeSocCore = request.IncludeSocietyCore ||
                    request.Type is BackupType.FullSystem or BackupType.SelectedSociety or BackupType.MultipleSocieties ||
                    (request.AutoIncludeRequiredDependencies && deps.RequiredDependencies.Any(d => d.StartsWith("Society_Core")));

                bool includeSystem = request.IncludeSystem ||
                    request.Type is BackupType.FullSystem or BackupType.ConfigAndLogs;

                // Prepare documented ZIP staging directories
                foreach (var dir in new[] { "Global", "Societies", "Attachments", "Documents", "Configurations", "Logs", "Audit_Logs", "Export_Metadata", "checksums" })
                {
                    Directory.CreateDirectory(Path.Combine(stageDir, dir));
                }

                var manifest = new BackupManifest
                {
                    PackageId = backupUid,
                    BackupType = request.Type.ToString(),
                    ScheduleMode = request.ScheduleMode.ToString(),
                    SelectedModules = new List<string>(request.Modules),
                    IncludedDependencies = request.AutoIncludeRequiredDependencies ? new List<string>(deps.RequiredDependencies) : new List<string>(),
                    IsEncrypted = !string.IsNullOrEmpty(request.EncryptWithPassphrase),
                    EncryptionAlgorithm = !string.IsNullOrEmpty(request.EncryptWithPassphrase) ? "AES-256-GCM" : null
                };

                // 1. Snapshot Global DB using SQLite BackupDatabase()
                if (includeSystem)
                {
                    var sysStage = Path.Combine(stageDir, "Global", "global.sqlite");
                    BackupSqliteDatabase(_dbManager.Paths.SystemDbFullPath, sysStage);
                    manifest.SchemaVersions["system"] = GetSchemaVersion(sysStage);
                }

                // 2. Configurations & Logs (excluded for DatabaseOnly)
                if (request.Type != BackupType.DatabaseOnly)
                {
                    if (request.IncludeConfigurations || request.Type is BackupType.FullSystem or BackupType.ConfigAndLogs)
                    {
                        CopyDirectoryIfExists(
                            Path.Combine(_dbManager.Paths.RootPath, "System", "Configuration"),
                            Path.Combine(stageDir, "Configurations"));
                    }

                    if (request.IncludeAppLogs || request.Type is BackupType.FullSystem or BackupType.ConfigAndLogs)
                    {
                        CopyDirectoryIfExists(
                            Path.Combine(_dbManager.Paths.RootPath, "System", "Logs"),
                            Path.Combine(stageDir, "Logs"));
                    }

                    if (request.IncludeAuditLogs || request.Type is BackupType.FullSystem)
                    {
                        CopyDirectoryIfExists(
                            Path.Combine(_dbManager.Paths.RootPath, "System", "Logs", "Audit"),
                            Path.Combine(stageDir, "Audit_Logs"));
                    }
                }

                // 3. Societies, FY DBs, Modules, Attachments, Documents
                var societies = ResolveSocieties(request);
                foreach (var soc in societies)
                {
                    manifest.SelectedSocieties.Add(soc.SocietyCode);
                    var socDbPath = _dbManager.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);

                    if (includeSocCore && File.Exists(socDbPath))
                    {
                        var socStage = Path.Combine(stageDir, "Societies", soc.RelativeFolderPath, "Society_Core", "Database", "society-core.sqlite");
                        BackupSqliteDatabase(socDbPath, socStage);
                        manifest.SchemaVersions[$"{soc.SocietyCode}:society"] = GetSchemaVersion(socStage);
                    }

                    // FY Databases or Module/DateRange JSON slices
                    bool includeFys = request.Type is BackupType.FullSystem or BackupType.SelectedSociety or BackupType.MultipleSocieties
                                      or BackupType.SelectedFinancialYear or BackupType.MultipleFinancialYears or BackupType.Custom
                                      or BackupType.DatabaseOnly;
                    bool isModuleSlice = request.Type is BackupType.SelectedModule or BackupType.SelectedSubmodule;
                    bool isDateRange = request.Type == BackupType.DateRangeExport;

                    if ((includeFys || isModuleSlice || isDateRange) && File.Exists(socDbPath))
                    {
                        foreach (var fyCode in ResolveFys(request, socDbPath))
                        {
                            if (!manifest.SelectedFinancialYears.Contains(fyCode))
                                manifest.SelectedFinancialYears.Add(fyCode);

                            var fyDbPath = _dbManager.Paths.GetFinancialYearDbFullPath(soc.RelativeFolderPath, fyCode);
                            if (!File.Exists(fyDbPath)) continue;

                            if (includeFys)
                            {
                                var fyStage = Path.Combine(stageDir, "Societies", soc.RelativeFolderPath, "Financial_Years", fyCode, "Database", "financial-year.sqlite");
                                BackupSqliteDatabase(fyDbPath, fyStage);
                                manifest.SchemaVersions[$"{soc.SocietyCode}:{fyCode}"] = GetSchemaVersion(fyStage);
                            }
                            else if (isModuleSlice)
                            {
                                ExportModuleSliceJson(fyDbPath, request, Path.Combine(stageDir, "Societies", soc.RelativeFolderPath, fyCode, "ModuleData"));
                            }
                            else if (isDateRange)
                            {
                                ExportDateRangeJson(fyDbPath, request.FromDate, request.ToDate, Path.Combine(stageDir, "Societies", soc.RelativeFolderPath, fyCode, "Transaction"));
                            }
                        }
                    }

                    if (request.Type != BackupType.DatabaseOnly)
                    {
                        if (request.IncludeAttachments || request.Type is BackupType.FullSystem or BackupType.AttachmentsOnly)
                        {
                            CopyDirectoryIfExists(
                                Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath, "Attachments"),
                                Path.Combine(stageDir, "Attachments", soc.RelativeFolderPath));
                        }

                        if (request.IncludeDocuments || request.Type is BackupType.FullSystem or BackupType.DocumentsOnly)
                        {
                            CopyDirectoryIfExists(
                                Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath, "Documents"),
                                Path.Combine(stageDir, "Documents", soc.RelativeFolderPath));
                        }
                    }
                }

                // 4. Compute SHA-256 inventory & Checksums/sha256sums.txt
                var stagedFiles = Directory.GetFiles(stageDir, "*", SearchOption.AllDirectories)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var sumLines = new List<string>();
                foreach (var file in stagedFiles)
                {
                    var rel = Path.GetRelativePath(stageDir, file).Replace('\\', '/');
                    var hash = ComputeSha256(file);
                    manifest.FileInventory.Add(new BackupFileInventoryEntry
                    {
                        RelativePath = rel,
                        SizeBytes = new FileInfo(file).Length,
                        Sha256 = hash
                    });
                    sumLines.Add($"{hash}  {rel}");
                }
                File.WriteAllLines(Path.Combine(stageDir, "checksums", "sha256sums.txt"), sumLines);

                // 5. Write manifest.json & backup_info.json
                var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(Path.Combine(stageDir, "manifest.json"), JsonSerializer.Serialize(manifest, jsonOpts));
                File.WriteAllText(Path.Combine(stageDir, "Export_Metadata", "backup_info.json"), JsonSerializer.Serialize(new
                {
                    packageId = manifest.PackageId,
                    createdAtUtc = manifest.BackupTimestampUtc,
                    backupType = manifest.BackupType,
                    scheduleMode = manifest.ScheduleMode,
                    societies = manifest.SelectedSocieties,
                    financialYears = manifest.SelectedFinancialYears,
                    fileCount = manifest.FileInventory.Count
                }, jsonOpts));

                // 6. Create ZIP atomically (.tmp -> final)
                var targetZip = ResolveDestinationZipPath(request);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetZip))!);
                var tempZip = targetZip + ".tmp";
                if (File.Exists(tempZip)) File.Delete(tempZip);
                ZipFile.CreateFromDirectory(stageDir, tempZip, CompressionLevel.Optimal, includeBaseDirectory: false);

                if (!string.IsNullOrEmpty(request.EncryptWithPassphrase))
                {
                    var encService = new EncryptionService(_dbManager.Paths.RootPath);
                    var encTarget = targetZip.EndsWith(".henuenc", StringComparison.OrdinalIgnoreCase) ? targetZip : targetZip + ".henuenc";
                    var tempEnc = encTarget + ".tmp";
                    encService.EncryptFileAesGcm(tempZip, tempEnc, request.EncryptWithPassphrase);
                    File.Delete(tempZip);
                    if (File.Exists(encTarget)) File.Delete(encTarget);
                    File.Move(tempEnc, encTarget);
                    targetZip = encTarget;
                }
                else
                {
                    if (File.Exists(targetZip)) File.Delete(targetZip);
                    File.Move(tempZip, targetZip);
                }

                // 7. Independent verification of created package
                var verified = string.IsNullOrEmpty(request.EncryptWithPassphrase)
                    ? VerifyBackupPackage(targetZip)
                    : (IsValid: File.Exists(targetZip) && new FileInfo(targetZip).Length > 52, Error: (string?)null);

                var finalHash = ComputeSha256(targetZip);
                var finalSize = new FileInfo(targetZip).Length;

                // 8. Record in system.sqlite -> BackupHistory (never deletes manual backups)
                RecordHistory(request, backupUid, targetZip, finalSize, finalHash, manifest.IsEncrypted);

                _opLogs?.Write(LogCategory.Backup, "INFO", $"Created {request.Type} backup ({request.ScheduleMode})", new { backupUid, targetZip, finalSize });
                _auditLogs?.RecordEvent(new AuditEventRecord
                {
                    UserId = request.RequestedByUserId,
                    UserName = request.RequestedByUserName,
                    SocietyId = request.SocietyIds.Count == 1 ? request.SocietyIds[0] : null,
                    Operation = "BACKUP_CREATE",
                    Module = "Settings",
                    Submodule = "Database",
                    RecordRef = backupUid,
                    Result = verified.IsValid ? "SUCCESS" : "FAILED"
                });

                result.Success = verified.IsValid;
                result.ZipPath = targetZip;
                result.SizeBytes = finalSize;
                result.ChecksumSha256 = finalHash;
                result.VerificationStatus = verified.IsValid ? "VERIFIED" : $"FAILED: {verified.Error}";
                result.Manifest = manifest;
                return result;
            }
            catch (Exception ex)
            {
                _opLogs?.Write(LogCategory.Backup, "ERROR", $"Backup failed: {ex.Message}");
                return new BackupExecutionResult
                {
                    Success = false,
                    BackupUid = backupUid,
                    VerificationStatus = "ERROR",
                    ErrorDetails = ex.Message
                };
            }
            finally
            {
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
                _jobGate.Release();
            }
        }

        public (bool IsValid, string? Error) VerifyBackupPackage(string zipPath)
        {
            if (!File.Exists(zipPath)) return (false, "Backup ZIP does not exist.");

            var tempDir = Path.Combine(Path.GetTempPath(), $"henu_bkp_verify_{Guid.NewGuid():N}");
            try
            {
                ZipFile.ExtractToDirectory(zipPath, tempDir);
                var manifestPath = Path.Combine(tempDir, "manifest.json");
                if (!File.Exists(manifestPath)) return (false, "manifest.json missing in backup package.");

                var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
                if (manifest == null) return (false, "Failed to parse manifest.json.");

                foreach (var entry in manifest.FileInventory)
                {
                    var filePath = Path.Combine(tempDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(filePath)) return (false, $"Missing file in ZIP: {entry.RelativePath}");
                    var actualHash = ComputeSha256(filePath);
                    if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        return (false, $"SHA-256 mismatch for {entry.RelativePath}");
                }
                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        public List<BackupHistoryEntry> ListHistory()
        {
            var list = new List<BackupHistoryEntry>();
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "BACKUP_HISTORY_READ" });
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT BackupId, BackupUid, Scope, SocietyId, FYCode, BackupType, ZipPath, SizeBytes, ChecksumSha256, IsEncrypted, CreatedAtUtc FROM BackupHistory ORDER BY BackupId DESC;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new BackupHistoryEntry
                {
                    BackupId = r.GetInt32(0),
                    BackupUid = r.GetString(1),
                    Scope = r.GetString(2),
                    SocietyId = r.IsDBNull(3) ? null : r.GetInt32(3),
                    FYCode = r.IsDBNull(4) ? null : r.GetString(4),
                    BackupType = r.GetString(5),
                    ZipPath = r.GetString(6),
                    SizeBytes = r.GetInt64(7),
                    ChecksumSha256 = r.IsDBNull(8) ? null : r.GetString(8),
                    IsEncrypted = r.GetInt32(9) == 1,
                    CreatedAtUtc = r.GetString(10)
                });
            }
            return list;
        }

        private static void BackupSqliteDatabase(string sourcePath, string destPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destPath))!);
            using var src = new SqliteConnection($"Data Source={sourcePath};Mode=ReadOnly;");
            using var dst = new SqliteConnection($"Data Source={destPath};Pooling=False;");
            src.Open();
            dst.Open();
            src.BackupDatabase(dst);
        }

        private static int GetSchemaVersion(string sqlitePath)
        {
            using var conn = new SqliteConnection($"Data Source={sqlitePath};Mode=ReadOnly;Pooling=False;");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private static void ExportModuleSliceJson(string fyDbPath, BackupRequest req, string outDir)
        {
            Directory.CreateDirectory(outDir);
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var sub in req.Submodules.Concat(req.Modules))
            {
                if (sub.Contains("Accounts_And_Groups", StringComparison.OrdinalIgnoreCase) || sub.Equals("Master", StringComparison.OrdinalIgnoreCase))
                {
                    tables.UnionWith(new[] { "SocGroup", "SocAccount", "SocGstMaster", "SocConfigNote" });
                }
                if (sub.Contains("Accounting_Vouchers", StringComparison.OrdinalIgnoreCase) || sub.Equals("Transaction", StringComparison.OrdinalIgnoreCase))
                {
                    tables.UnionWith(new[] { "SocVoucherHeader", "SocVoucherDetail", "TxNumberConfig" });
                }
                if (sub.Contains("Member_Billing_Receipts", StringComparison.OrdinalIgnoreCase))
                {
                    tables.UnionWith(new[] { "SocMemberBill", "SocMemberBillItem", "SocMemberNote" });
                }
                if (sub.Contains("Opening_State", StringComparison.OrdinalIgnoreCase))
                {
                    tables.UnionWith(new[] { "SocOpeningBalance", "SocOpeningBankReco" });
                }
            }

            if (tables.Count == 0) tables.Add("FYMetadata");

            using var conn = new SqliteConnection($"Data Source={fyDbPath};Mode=ReadOnly;");
            conn.Open();
            var exported = new Dictionary<string, List<Dictionary<string, object?>>>();
            foreach (var table in tables)
            {
                var rows = new List<Dictionary<string, object?>>();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT * FROM {table};";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var row = new Dictionary<string, object?>();
                    for (int i = 0; i < r.FieldCount; i++)
                        row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                    rows.Add(row);
                }
                exported[table] = rows;
            }
            File.WriteAllText(Path.Combine(outDir, "module_slice.json"), JsonSerializer.Serialize(exported, new JsonSerializerOptions { WriteIndented = true }));
        }

        private static void ExportDateRangeJson(string fyDbPath, string? fromDate, string? toDate, string outDir)
        {
            Directory.CreateDirectory(outDir);
            using var conn = new SqliteConnection($"Data Source={fyDbPath};Mode=ReadOnly;Pooling=False;");
            conn.Open();
            var rows = new List<Dictionary<string, object?>>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = (!string.IsNullOrEmpty(fromDate) && !string.IsNullOrEmpty(toDate))
                ? "SELECT * FROM SocVoucherHeader WHERE VoucherDate BETWEEN @fd AND @td ORDER BY VoucherDate;"
                : "SELECT * FROM SocVoucherHeader ORDER BY VoucherDate;";
            if (!string.IsNullOrEmpty(fromDate) && !string.IsNullOrEmpty(toDate))
            {
                cmd.Parameters.AddWithValue("@fd", fromDate);
                cmd.Parameters.AddWithValue("@td", toDate);
            }
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var row = new Dictionary<string, object?>();
                for (int i = 0; i < r.FieldCount; i++)
                    row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                rows.Add(row);
            }
            File.WriteAllText(Path.Combine(outDir, "date_range_export.json"), JsonSerializer.Serialize(new { fromDate, toDate, vouchers = rows }, new JsonSerializerOptions { WriteIndented = true }));
        }

        private List<SocietyRegistryEntry> ResolveSocieties(BackupRequest req)
        {
            var all = _dbManager.Registry.ListSocieties();
            if (req.Type == BackupType.FullSystem || req.SocietyIds.Count == 0) return all;
            return all.Where(s => req.SocietyIds.Contains(s.SocietyId)).ToList();
        }

        private static List<string> ResolveFys(BackupRequest req, string socDbPath)
        {
            var list = new List<string>();
            using var conn = new SqliteConnection($"Data Source={socDbPath};Mode=ReadOnly;");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FYCode FROM FinancialYearIndex ORDER BY FYStart;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var code = r.GetString(0);
                if (req.FinancialYearCodes.Count == 0 ||
                    req.FinancialYearCodes.Any(f => string.Equals(DatabasePathResolver.NormalizeFyCode(f), code, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(code);
                }
            }
            return list;
        }

        private string ResolveDestinationZipPath(BackupRequest req)
        {
            if (!string.IsNullOrWhiteSpace(req.CustomOutputPath)) return req.CustomOutputPath;

            var folder = req.ScheduleMode switch
            {
                BackupScheduleMode.PreMigration => Path.Combine(_dbManager.Paths.RootPath, "System", "Backups", "Pre_Migration"),
                BackupScheduleMode.Daily or BackupScheduleMode.Weekly or BackupScheduleMode.Monthly or BackupScheduleMode.OnAppClose
                    => Path.Combine(_dbManager.Paths.RootPath, "System", "Backups", "Automatic"),
                _ => Path.Combine(_dbManager.Paths.RootPath, "System", "Backups", "Manual")
            };

            return Path.Combine(folder, $"HENU_ERP_BACKUP_{req.Type}_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.zip");
        }

        private void RecordHistory(BackupRequest req, string backupUid, string zipPath, long size, string sha256, bool isEnc)
        {
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "BACKUP_HISTORY_WRITE" });
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO BackupHistory (BackupUid, Scope, SocietyId, FYCode, BackupType, ZipPath, SizeBytes, ChecksumSha256, IsEncrypted, CreatedByUserId)
                VALUES (@uid, @scope, @sid, @fy, @btype, @path, @size, @hash, @enc, @by);";
            cmd.Parameters.AddWithValue("@uid", backupUid);
            cmd.Parameters.AddWithValue("@scope", req.Type.ToString());
            cmd.Parameters.AddWithValue("@sid", req.SocietyIds.Count == 1 ? req.SocietyIds[0] : DBNull.Value);
            cmd.Parameters.AddWithValue("@fy", req.FinancialYearCodes.Count == 1 ? req.FinancialYearCodes[0] : DBNull.Value);
            cmd.Parameters.AddWithValue("@btype", req.ScheduleMode == BackupScheduleMode.Manual ? "MANUAL" : "AUTOMATIC");
            cmd.Parameters.AddWithValue("@path", zipPath);
            cmd.Parameters.AddWithValue("@size", size);
            cmd.Parameters.AddWithValue("@hash", sha256);
            cmd.Parameters.AddWithValue("@enc", isEnc ? 1 : 0);
            cmd.Parameters.AddWithValue("@by", (object?)req.RequestedByUserId ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        private static void CopyDirectoryIfExists(string src, string dst)
        {
            if (!Directory.Exists(src)) return;
            foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(src, file);
                var outPath = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                File.Copy(file, outPath, overwrite: true);
            }
        }

        private static string ComputeSha256(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(filePath);
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }
    }
}
