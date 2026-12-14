using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    public sealed class StorageVerificationResult
    {
        public bool IsValid { get; set; }
        public string RootPath { get; set; } = string.Empty;
        public int VerifiedDatabases { get; set; }
        public List<string> Errors { get; set; } = new();
    }

    public sealed class MoveManifestEntry
    {
        public string RelativePath { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; } = string.Empty;
    }

    public sealed class MoveDataManifest
    {
        public string ManifestId { get; set; } = Guid.NewGuid().ToString("D");
        public string SourceRoot { get; set; } = string.Empty;
        public string DestinationRoot { get; set; } = string.Empty;
        public string CreatedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");
        public long TotalBytes { get; set; }
        public List<MoveManifestEntry> Files { get; set; } = new();
    }

    public sealed class MoveDataResult
    {
        public bool Success { get; set; }
        public string SourceRoot { get; set; } = string.Empty;
        public string DestinationRoot { get; set; } = string.Empty;
        public string? ManifestPath { get; set; }
        public string? PreMoveBackupPath { get; set; }
        public int FilesCopied { get; set; }
        public int DatabasesVerified { get; set; }
        public bool RecordCountsMatched { get; set; }
        public bool OriginalRetained { get; set; } = true;
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Manages root storage verification, recovery, and the 8-step safe data directory move.
    /// </summary>
    public sealed class StorageLocationManager
    {
        private readonly DatabaseConfigurationService _configService;
        private readonly DatabaseHealthService _healthService = new();

        public StorageLocationManager(DatabaseConfigurationService configService)
        {
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        }

        public StorageVerificationResult VerifyRootStorage(string rootPath, string migrationsRoot)
        {
            var result = new StorageVerificationResult { RootPath = rootPath };

            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                result.Errors.Add($"Storage root directory does not exist: {rootPath}");
                return result;
            }

            // Check writability
            try
            {
                var probe = Path.Combine(rootPath, $".write_probe_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"Storage root is not writable: {ex.Message}");
                return result;
            }

            var paths = new DatabasePathResolver(rootPath, migrationsRoot);
            var sysHealth = _healthService.ValidateRegisteredDatabaseFile(paths.SystemDbFullPath);
            if (!sysHealth.IsHealthy)
            {
                result.Errors.Add($"System DB invalid or missing: {sysHealth.ErrorMessage}");
                return result;
            }
            result.VerifiedDatabases++;

            // Verify all registered Society & FY databases
            var sysFactory = new SqliteConnectionFactory($"Data Source={paths.SystemDbFullPath};", allowCreate: false);
            var registry = new DatabaseRegistry(sysFactory);

            foreach (var soc in registry.ListSocieties())
            {
                var socDbPath = paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                var socHealth = _healthService.ValidateRegisteredDatabaseFile(socDbPath);
                if (!socHealth.IsHealthy)
                {
                    result.Errors.Add($"Society '{soc.SocietyCode}' DB error: {socHealth.ErrorMessage}");
                    continue;
                }
                try
                {
                    _healthService.ValidateSocietyIdentity(socDbPath, soc.SocietyUid);
                    result.VerifiedDatabases++;
                }
                catch (Exception ex)
                {
                    result.Errors.Add(ex.Message);
                }

                // Check FY databases listed in society.sqlite
                try
                {
                    var socFactory = new SqliteConnectionFactory($"Data Source={socDbPath};", allowCreate: false);
                    using var socConn = socFactory.CreateOpenSqliteConnection();
                    using var fyCmd = socConn.CreateCommand();
                    fyCmd.CommandText = "SELECT FYCode, RelativeDbPath FROM FinancialYearIndex;";
                    using var r = fyCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var fyCode = r.GetString(0);
                        var relFy = r.GetString(1);
                        var fullFy = paths.ResolveFullPath(relFy);
                        var fyHealth = _healthService.ValidateRegisteredDatabaseFile(fullFy);
                        if (!fyHealth.IsHealthy)
                        {
                            result.Errors.Add($"FY '{fyCode}' ({soc.SocietyCode}) DB error: {fyHealth.ErrorMessage}");
                            continue;
                        }
                        try
                        {
                            _healthService.ValidateFinancialYearIdentity(fullFy, soc.SocietyUid, fyCode);
                            result.VerifiedDatabases++;
                        }
                        catch (Exception ex)
                        {
                            result.Errors.Add(ex.Message);
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"Society '{soc.SocietyCode}' FY index read failed: {ex.Message}");
                }
            }

            result.IsValid = result.Errors.Count == 0;
            return result;
        }

        public long EstimateRequiredStorage(string rootPath)
        {
            if (!Directory.Exists(rootPath)) return 0;
            return Directory.GetFiles(rootPath, "*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                .Sum(f => new FileInfo(f).Length);
        }

        public MoveDataResult CopyDataRoot(DatabaseManager activeManager, string destinationRoot, string migrationsRoot) =>
            MoveDataDirectory(activeManager, destinationRoot, migrationsRoot, updateConfig: false, simulateInterruption: false);

        /// <summary>
        /// Executes the 11-step safe data directory move:
        /// 1. Validate destination  2. Check available space  3. Prevent conflicting writes
        /// 4. Close DB connections  5. SQLite WAL checkpoint  6. Copy DBs & attachments
        /// 7. Verify checksums  8. Reopen & verify DBs  9. Verify attachment refs
        /// 10. Update configuration only after verification  11. Preserve original.
        /// </summary>
        public MoveDataResult MoveDataDirectory(
            DatabaseManager activeManager,
            string destinationRoot,
            string migrationsRoot,
            bool updateConfig = true,
            bool simulateInterruption = false)
        {
            var result = new MoveDataResult { SourceRoot = activeManager.Paths.RootPath, DestinationRoot = destinationRoot, OriginalRetained = true };
            var sourceRoot = activeManager.Paths.RootPath;

            try
            {
                // Step 1: Validate destination (supports spaces, Unicode, removable drives)
                if (string.IsNullOrWhiteSpace(destinationRoot))
                    throw new ArgumentException("Destination root path cannot be empty.");

                var fullDest = Path.GetFullPath(destinationRoot.Trim());
                var fullSrc = Path.GetFullPath(sourceRoot);
                if (string.Equals(fullDest.TrimEnd(Path.DirectorySeparatorChar), fullSrc.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Destination cannot be the same as the current data root.");

                if (fullDest.StartsWith(fullSrc + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Destination cannot be nested inside the current data root.");

                var driveRoot = Path.GetPathRoot(fullDest);
                if (!string.IsNullOrEmpty(driveRoot))
                {
                    var checkDrive = new DriveInfo(driveRoot);
                    if (!checkDrive.IsReady)
                        throw new IOException($"Destination drive '{driveRoot}' is not available or ready.");
                }

                Directory.CreateDirectory(fullDest);
                var probe = Path.Combine(fullDest, $".move_probe_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);

                // Step 2b: Create verified pre-move backup using BackupEngine before modifying handles
                if (updateConfig && activeManager.IsInitialized && !activeManager.IsShutDown)
                {
                    try
                    {
                        var backupRes = new JeevikaERP.Database.Backup.BackupEngine(activeManager)
                            .CreateBackup(new JeevikaERP.Database.Backup.BackupRequest
                            {
                                Type = JeevikaERP.Database.Backup.BackupType.FullSystem,
                                ScheduleMode = JeevikaERP.Database.Backup.BackupScheduleMode.PreHighRiskOperation,
                                IncludeSystem = true,
                                IncludeSocietyCore = true
                            });
                        if (!backupRes.Success)
                            throw new IOException($"Pre-move backup failed: {backupRes.ErrorDetails}");
                        result.PreMoveBackupPath = backupRes.ZipPath;
                    }
                    catch (Exception bkpEx)
                    {
                        throw new IOException($"Pre-move backup failed; aborting move safely: {bkpEx.Message}", bkpEx);
                    }
                }

                // Step 3-5: Prevent conflicting writes, checkpoint ALL SQLite files (not just pooled ones), and close handles
                activeManager.Locks.ExecuteLocked(activeManager.Paths.SystemDbFullPath, () =>
                {
                    if (activeManager.IsInitialized && !activeManager.IsShutDown)
                        activeManager.ShutdownSafely();
                    SqliteConnection.ClearAllPools();
                    CheckpointAllSqliteFiles(fullSrc);
                    SqliteConnection.ClearAllPools();
                });

                // Snapshot source SQLite record counts after WAL checkpoint & handle close
                var srcDbCounts = CollectSqliteRecordCounts(fullSrc);

                // Enumerate all source files (excluding transient WAL/SHM after clean checkpoint)
                var allFiles = Directory.GetFiles(fullSrc, "*", SearchOption.AllDirectories)
                    .Where(f => !f.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) &&
                                !f.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                long totalBytes = allFiles.Sum(f => new FileInfo(f).Length);

                // Step 2: Check available disk space (require source size + 10 MB buffer)
                if (!string.IsNullOrEmpty(driveRoot))
                {
                    var drive = new DriveInfo(driveRoot);
                    if (drive.IsReady && drive.AvailableFreeSpace < totalBytes + (10L * 1024 * 1024))
                        throw new IOException($"Insufficient disk space at {driveRoot}. Required: {totalBytes} bytes, Available: {drive.AvailableFreeSpace} bytes.");
                }

                // Create migration manifest
                var manifest = new MoveDataManifest
                {
                    SourceRoot = fullSrc,
                    DestinationRoot = fullDest,
                    TotalBytes = totalBytes
                };

                foreach (var file in allFiles)
                {
                    var rel = Path.GetRelativePath(fullSrc, file);
                    manifest.Files.Add(new MoveManifestEntry
                    {
                        RelativePath = rel,
                        SizeBytes = new FileInfo(file).Length,
                        Sha256 = ComputeSha256(file)
                    });
                }

                var manifestFileName = $"move_manifest_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{manifest.ManifestId[..8]}.json";
                var srcManifestPath = Path.Combine(fullSrc, "System", "Metadata", manifestFileName);
                Directory.CreateDirectory(Path.GetDirectoryName(srcManifestPath)!);
                File.WriteAllText(srcManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

                // Step 6: Safely copy databases and supporting files
                foreach (var entry in manifest.Files)
                {
                    var srcFile = Path.Combine(fullSrc, entry.RelativePath);
                    var dstFile = Path.Combine(fullDest, entry.RelativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                    File.Copy(srcFile, dstFile, overwrite: true);
                    result.FilesCopied++;
                }

                if (simulateInterruption)
                    throw new IOException("Simulated interrupted directory movement.");

                // Step 7: Verify checksums at destination
                foreach (var entry in manifest.Files)
                {
                    var dstFile = Path.Combine(fullDest, entry.RelativePath);
                    var actualHash = ComputeSha256(dstFile);
                    if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Checksum mismatch after copy for '{entry.RelativePath}'.");
                }

                // Step 8 & 9: Verify database integrity, record counts, & attachment references at destination
                var verify = VerifyRootStorage(fullDest, migrationsRoot);
                if (!verify.IsValid)
                    throw new InvalidDataException("Destination database verification failed: " + string.Join("; ", verify.Errors));

                var dstDbCounts = CollectSqliteRecordCounts(fullDest);
                foreach (var kv in srcDbCounts)
                {
                    if (!dstDbCounts.TryGetValue(kv.Key, out var dstCount) || dstCount != kv.Value)
                        throw new InvalidDataException($"Record count mismatch for '{kv.Key}': source={kv.Value}, destination={(dstDbCounts.ContainsKey(kv.Key) ? dstDbCounts[kv.Key].ToString() : "missing")}.");
                }
                result.RecordCountsMatched = true;

                var portCheck = new JeevikaERP.Database.Restore.PortabilityValidator().ValidateTransferredDataRoot(fullDest, migrationsRoot);
                if (!portCheck.IsPortableAndValid)
                    throw new InvalidDataException("Destination attachment/portability verification failed: " + string.Join("; ", portCheck.Errors));

                result.DatabasesVerified = verify.VerifiedDatabases;

                // Copy manifest to destination as well
                var dstManifestPath = Path.Combine(fullDest, "System", "Metadata", manifestFileName);
                Directory.CreateDirectory(Path.GetDirectoryName(dstManifestPath)!);
                File.Copy(srcManifestPath, dstManifestPath, overwrite: true);
                result.ManifestPath = dstManifestPath;

                // Step 10: Update configuration only after full verification (if moving, not copying)
                if (updateConfig)
                {
                    var cfg = _configService.LoadOrCreateDefault();
                    cfg.PreviousDataRootPath = fullSrc;
                    cfg.DataRootPath = fullDest;
                    cfg.LastVerifiedAtUtc = DateTime.UtcNow.ToString("O");
                    cfg.MigrationStatus = "VERIFIED";
                    _configService.Save(cfg);
                }

                // Step 11: Preserve original until confirmed operational
                result.OriginalRetained = Directory.Exists(fullSrc);
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        public StorageVerificationResult RecoverRootLocation(string candidateRootPath, string migrationsRoot)
        {
            var verify = VerifyRootStorage(candidateRootPath, migrationsRoot);
            if (verify.IsValid)
            {
                var cfg = _configService.LoadOrCreateDefault();
                var fullCandidate = Path.GetFullPath(candidateRootPath.Trim());
                if (!string.Equals(cfg.DataRootPath, fullCandidate, StringComparison.OrdinalIgnoreCase))
                    cfg.PreviousDataRootPath = cfg.DataRootPath;
                cfg.DataRootPath = fullCandidate;
                cfg.LastVerifiedAtUtc = DateTime.UtcNow.ToString("O");
                cfg.MigrationStatus = "RECOVERED";
                _configService.Save(cfg);
            }
            return verify;
        }

        public StorageVerificationResult RestorePreviousLocation(string migrationsRoot)
        {
            var cfg = _configService.LoadOrCreateDefault();
            if (string.IsNullOrWhiteSpace(cfg.PreviousDataRootPath))
            {
                return new StorageVerificationResult
                {
                    IsValid = false,
                    Errors = { "No previous database location is recorded in storage configuration." }
                };
            }

            var prevPath = Path.GetFullPath(cfg.PreviousDataRootPath);
            var verify = VerifyRootStorage(prevPath, migrationsRoot);
            if (verify.IsValid)
            {
                var currentPath = cfg.DataRootPath;
                cfg.DataRootPath = prevPath;
                cfg.PreviousDataRootPath = currentPath;
                cfg.LastVerifiedAtUtc = DateTime.UtcNow.ToString("O");
                cfg.MigrationStatus = "RESTORED";
                _configService.Save(cfg);
            }
            return verify;
        }

        private static void CheckpointAllSqliteFiles(string rootPath)
        {
            if (!Directory.Exists(rootPath)) return;
            foreach (var dbFile in Directory.GetFiles(rootPath, "*.sqlite", SearchOption.AllDirectories))
            {
                try
                {
                    var cs = new SqliteConnectionStringBuilder { DataSource = dbFile, Mode = SqliteOpenMode.ReadWrite }.ToString();
                    using var conn = new SqliteConnection(cs);
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    cmd.ExecuteNonQuery();
                }
                catch { }
            }
        }

        private static Dictionary<string, long> CollectSqliteRecordCounts(string rootPath)
        {
            var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(rootPath)) return result;

            foreach (var dbFile in Directory.GetFiles(rootPath, "*.sqlite", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(rootPath, dbFile);
                if (rel.StartsWith(Path.Combine("System", "Backups"), StringComparison.OrdinalIgnoreCase))
                    continue;

                var cs = new SqliteConnectionStringBuilder { DataSource = dbFile, Mode = SqliteOpenMode.ReadOnly }.ToString();
                using var conn = new SqliteConnection(cs);
                conn.Open();
                var tables = new List<string>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) tables.Add(r.GetString(0));
                }
                long total = 0;
                foreach (var t in tables)
                {
                    using var cnt = conn.CreateCommand();
                    cnt.CommandText = $"SELECT COUNT(*) FROM \"{t.Replace("\"", "\"\"")}\";";
                    total += Convert.ToInt64(cnt.ExecuteScalar() ?? 0L);
                }
                result[rel] = total;
            }
            return result;
        }

        private static string ComputeSha256(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var hash = sha.ComputeHash(fs);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
    }
}
