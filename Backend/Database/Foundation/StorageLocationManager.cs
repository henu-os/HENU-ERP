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
        public string DestinationRoot { get; set; } = string.Empty;
        public string? ManifestPath { get; set; }
        public int FilesCopied { get; set; }
        public int DatabasesVerified { get; set; }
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
            var result = new MoveDataResult { DestinationRoot = destinationRoot, OriginalRetained = true };
            var sourceRoot = activeManager.Paths.RootPath;

            try
            {
                // Step 1: Validate destination
                if (string.IsNullOrWhiteSpace(destinationRoot))
                    throw new ArgumentException("Destination root path cannot be empty.");

                var fullDest = Path.GetFullPath(destinationRoot);
                var fullSrc = Path.GetFullPath(sourceRoot);
                if (string.Equals(fullDest.TrimEnd(Path.DirectorySeparatorChar), fullSrc.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Destination cannot be the same as the current data root.");

                if (fullDest.StartsWith(fullSrc + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Destination cannot be nested inside the current data root.");

                Directory.CreateDirectory(fullDest);
                var probe = Path.Combine(fullDest, $".move_probe_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);

                // Step 3-5: Prevent conflicting writes, checkpoint WAL, and close active SQLite handles
                activeManager.Locks.ExecuteLocked(activeManager.Paths.SystemDbFullPath, () =>
                {
                    activeManager.ShutdownSafely();
                    SqliteConnection.ClearAllPools();
                });

                // Enumerate all source files (excluding transient WAL/SHM if checkpointed)
                var allFiles = Directory.GetFiles(fullSrc, "*", SearchOption.AllDirectories)
                    .Where(f => !f.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) &&
                                !f.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                long totalBytes = allFiles.Sum(f => new FileInfo(f).Length);

                // Step 2: Check available disk space (require source size + 10 MB buffer)
                var driveRoot = Path.GetPathRoot(fullDest);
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

                // Step 8 & 9: Verify database integrity & attachment references at destination
                var verify = VerifyRootStorage(fullDest, migrationsRoot);
                if (!verify.IsValid)
                    throw new InvalidDataException("Destination database verification failed: " + string.Join("; ", verify.Errors));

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
                    cfg.DataRootPath = fullDest;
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
                cfg.DataRootPath = Path.GetFullPath(candidateRootPath);
                _configService.Save(cfg);
            }
            return verify;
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
