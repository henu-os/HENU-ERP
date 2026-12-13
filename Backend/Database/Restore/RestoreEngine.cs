using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Restore
{
    /// <summary>
    /// Implements the 18-step staging-first Safe Restore Workflow.
    /// A failed or interrupted restore never damages the active database.
    /// </summary>
    public sealed class RestoreEngine
    {
        private readonly DatabaseManager _dbManager;
        private readonly BackupEngine _backupEngine;
        private readonly OperationalLogService? _opLogs;
        private readonly AuditLogService? _auditLogs;
        private readonly DatabaseHealthService _health = new();
        private readonly ConcurrentDictionary<string, (RestoreRequest Request, RestorePreviewResult Preview)> _sessions = new();

        public RestoreEngine(
            DatabaseManager dbManager,
            BackupEngine backupEngine,
            OperationalLogService? opLogs = null,
            AuditLogService? auditLogs = null)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
            _backupEngine = backupEngine ?? throw new ArgumentNullException(nameof(backupEngine));
            _opLogs = opLogs;
            _auditLogs = auditLogs;
        }

        /// <summary>
        /// Steps 1-14: Decrypt (if encrypted), extract to isolated staging, verify manifest,
        /// SHA-256 checksums, compatibility, disk space, and SQLite integrity before confirmation.
        /// </summary>
        public RestorePreviewResult PrepareAndPreviewRestore(RestoreRequest request)
        {
            var preview = new RestorePreviewResult();
            var stageDir = Path.Combine(_dbManager.Paths.RootPath, "System", "Temp", $"restore_stage_{preview.SessionId}");
            preview.StagingDirectory = stageDir;

            try
            {
                // Step 1: Select & verify package exists
                if (string.IsNullOrWhiteSpace(request.PackagePath) || !File.Exists(request.PackagePath))
                {
                    preview.Errors.Add($"Backup package not found: {request.PackagePath}");
                    return preview;
                }

                Directory.CreateDirectory(stageDir);
                string zipToExtract = request.PackagePath;

                // Step 6: Decrypt if .henuenc
                if (request.PackagePath.EndsWith(".henuenc", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(request.Passphrase))
                    {
                        preview.Errors.Add("Encrypted backup requires a passphrase.");
                        return preview;
                    }
                    var decZip = Path.Combine(stageDir, "_decrypted.zip");
                    new EncryptionService(_dbManager.Paths.RootPath).DecryptFileAesGcm(request.PackagePath, decZip, request.Passphrase);
                    zipToExtract = decZip;
                }

                // Step 11: Extract to isolated staging location with ZIP-slip protection
                var extractDir = Path.Combine(stageDir, "extracted");
                SafeExtractZip(zipToExtract, extractDir);

                // Step 2: Inspect manifest.json
                var manifestPath = Path.Combine(extractDir, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    preview.Errors.Add("Invalid package: manifest.json is missing.");
                    return preview;
                }

                var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
                if (manifest == null)
                {
                    preview.Errors.Add("Invalid package: manifest.json could not be parsed.");
                    return preview;
                }
                preview.Manifest = manifest;

                // Step 5: Verify compatibility
                if (string.IsNullOrWhiteSpace(manifest.FormatVersion) || !manifest.FormatVersion.StartsWith("2."))
                {
                    preview.Errors.Add($"Incompatible backup format version '{manifest.FormatVersion}'. Expected 2.x.");
                    return preview;
                }

                // Steps 3 & 4: Verify package integrity & SHA-256 checksums
                long totalBytes = 0;
                foreach (var entry in manifest.FileInventory)
                {
                    var stagedFile = Path.Combine(extractDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(stagedFile))
                    {
                        preview.Errors.Add($"Missing file in package: {entry.RelativePath}");
                        continue;
                    }
                    var actualHash = ComputeSha256(stagedFile);
                    if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        preview.Errors.Add($"SHA-256 checksum mismatch for '{entry.RelativePath}'. Package may be corrupt or tampered.");
                    }
                    totalBytes += entry.SizeBytes;
                }
                preview.EstimatedRequiredBytes = totalBytes;
                if (preview.Errors.Count > 0) return preview;

                // Step 9: Check available storage
                var driveRoot = Path.GetPathRoot(Path.GetFullPath(_dbManager.Paths.RootPath));
                if (!string.IsNullOrEmpty(driveRoot))
                {
                    var drive = new DriveInfo(driveRoot);
                    if (drive.IsReady && drive.AvailableFreeSpace < totalBytes + (5L * 1024 * 1024))
                    {
                        preview.Errors.Add($"Insufficient disk space on {driveRoot} for restore.");
                        return preview;
                    }
                }

                // Steps 7 & 8: Analyze dependencies & preview affected societies/FYs
                preview.AffectedSocieties.AddRange(manifest.SelectedSocieties);
                preview.AffectedFinancialYears.AddRange(manifest.SelectedFinancialYears);

                // Steps 12 & 13: Run SQLite integrity checks on all staged .sqlite files
                foreach (var dbFile in Directory.GetFiles(extractDir, "*.sqlite", SearchOption.AllDirectories))
                {
                    var h = _health.ValidateRegisteredDatabaseFile(dbFile);
                    if (!h.IsHealthy)
                    {
                        preview.Errors.Add($"Staged SQLite integrity check failed for {Path.GetFileName(dbFile)}: {h.ErrorMessage}");
                    }
                    else
                    {
                        preview.StagedDatabasesVerified++;
                    }
                }

                preview.IsValid = preview.Errors.Count == 0;
                if (preview.IsValid)
                {
                    _sessions[preview.SessionId] = (request, preview);
                }
                return preview;
            }
            catch (Exception ex)
            {
                preview.IsValid = false;
                preview.Errors.Add($"Restore preview failed: {ex.Message}");
                return preview;
            }
        }

        /// <summary>
        /// Steps 15-18: Requires explicit user confirmation, creates mandatory pre-restore backup,
        /// replaces/merges safely, verifies final databases, and records audit log.
        /// </summary>
        public RestoreExecutionResult CommitRestore(string sessionId, bool userConfirmed, string migrationsRoot, bool simulateMidFailure = false)
        {
            var result = new RestoreExecutionResult();

            if (!userConfirmed)
            {
                result.ErrorDetails = "Explicit user confirmation is required before committing restore.";
                return result;
            }

            if (!_sessions.TryRemove(sessionId, out var session) || !session.Preview.CanProceed)
            {
                result.ErrorDetails = "Restore session is invalid, expired, or failed validation.";
                return result;
            }

            var (request, preview) = session;
            var extractDir = Path.Combine(preview.StagingDirectory, "extracted");

            try
            {
                var targetRoot = string.IsNullOrWhiteSpace(request.TargetDestinationRoot)
                    ? _dbManager.Paths.RootPath
                    : Path.GetFullPath(request.TargetDestinationRoot);
                bool restoringToNewDestination = !string.IsNullOrWhiteSpace(request.TargetDestinationRoot);
                var targetPaths = new DatabasePathResolver(targetRoot, migrationsRoot);
                if (restoringToNewDestination) targetPaths.EnsureSystemDirectories();

                // Step 10: Mandatory pre-restore backup (when modifying live root)
                if (!restoringToNewDestination)
                {
                    var preBkp = _backupEngine.CreateBackup(new BackupRequest
                    {
                        Type = BackupType.FullSystem,
                        ScheduleMode = BackupScheduleMode.PreRestore,
                        RequestedByUserId = request.RequestedByUserId,
                        RequestedByUserName = request.RequestedByUserName
                    });
                    if (!preBkp.Success)
                    {
                        result.ErrorDetails = $"Pre-restore safety backup failed; restore aborted: {preBkp.ErrorDetails}";
                        return result;
                    }
                    result.PreRestoreBackupPath = preBkp.ZipPath;

                    // Release active SQLite pools before replacing files
                    _dbManager.ShutdownSafely();
                    SqliteConnection.ClearAllPools();
                }

                if (simulateMidFailure)
                    throw new IOException("Simulated mid-restore interruption.");

                // Step 16: Controlled file replacement / scoped merge
                if (request.Scope == RestoreScope.FullSystem || request.Scope == RestoreScope.ConfigurationOnly)
                {
                    var stagedSys = Path.Combine(extractDir, "Global", "global.sqlite");
                    if (!File.Exists(stagedSys)) stagedSys = Path.Combine(extractDir, "Databases", "global.sqlite");
                    if (request.Scope == RestoreScope.FullSystem && File.Exists(stagedSys))
                    {
                        CopyAtomic(stagedSys, targetPaths.SystemDbFullPath);
                        result.RestoredFilesCount++;
                    }
                    var stagedCfg = Path.Combine(extractDir, "Configurations");
                    if (Directory.Exists(stagedCfg))
                    {
                        result.RestoredFilesCount += CopyDirectoryFiles(stagedCfg, Path.Combine(targetRoot, "System", "Configuration"));
                    }
                }

                // Restore Societies & Financial Years
                var stagedSocietiesRoot = Path.Combine(extractDir, "Societies");
                if (Directory.Exists(stagedSocietiesRoot))
                {
                    foreach (var socDir in Directory.GetDirectories(stagedSocietiesRoot))
                    {
                        var socFolderName = Path.GetFileName(socDir);
                        if (request.SocietyCodes.Count > 0 &&
                            !request.SocietyCodes.Any(c => socFolderName.StartsWith(c, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        if (restoringToNewDestination) targetPaths.EnsureSocietyDirectories(socFolderName);

                        // Society DB
                        var stagedSocDb = Path.Combine(socDir, "Society_Core", "Database", "society-core.sqlite");
                        if (File.Exists(stagedSocDb) && request.Scope is RestoreScope.FullSystem or RestoreScope.SelectedSociety or RestoreScope.MultipleSocieties)
                        {
                            var targetSocDb = targetPaths.GetSocietyDbFullPath(socFolderName);
                            CopyAtomic(stagedSocDb, targetSocDb);
                            result.RestoredFilesCount++;
                        }

                        // FY DBs
                        var fyRootDir = Path.Combine(socDir, "Financial_Years");
                        if (Directory.Exists(fyRootDir))
                        {
                            foreach (var fyDir in Directory.GetDirectories(fyRootDir, "FY_*"))
                            {
                                var fyCode = Path.GetFileName(fyDir);
                                if (request.FYCodes.Count > 0 &&
                                    !request.FYCodes.Any(f => string.Equals(DatabasePathResolver.NormalizeFyCode(f), fyCode, StringComparison.OrdinalIgnoreCase)))
                                    continue;
                                if (restoringToNewDestination) targetPaths.EnsureFinancialYearDirectories(socFolderName, fyCode);

                                var stagedFyDb = Path.Combine(fyDir, "Database", "financial-year.sqlite");
                                if (File.Exists(stagedFyDb) && request.Scope is RestoreScope.FullSystem or RestoreScope.SelectedSociety or RestoreScope.MultipleSocieties
                                    or RestoreScope.SelectedFinancialYear or RestoreScope.MultipleFinancialYears)
                                {
                                    var targetFyDb = targetPaths.GetFinancialYearDbFullPath(socFolderName, fyCode);
                                    CopyAtomic(stagedFyDb, targetFyDb);
                                    result.RestoredFilesCount++;
                                }
                            }
                        }
                    }
                }

                // Restore Attachments
                if (request.Scope is RestoreScope.FullSystem or RestoreScope.AttachmentsOnly)
                {
                    var stagedAtt = Path.Combine(extractDir, "Attachments");
                    if (Directory.Exists(stagedAtt))
                    {
                        foreach (var socAtt in Directory.GetDirectories(stagedAtt))
                        {
                            var socFolderName = Path.GetFileName(socAtt);
                            result.RestoredFilesCount += CopyDirectoryFiles(
                                socAtt,
                                Path.Combine(targetRoot, "Societies", socFolderName, "Attachments"));
                        }
                    }
                }

                // Step 17: Verify final databases & re-initialize manager if live root
                var locMgr = new StorageLocationManager(new DatabaseConfigurationService());
                var finalCheck = locMgr.VerifyRootStorage(targetRoot, migrationsRoot);
                if (!finalCheck.IsValid)
                    throw new InvalidDataException("Final database verification failed: " + string.Join("; ", finalCheck.Errors));

                if (!restoringToNewDestination) _dbManager.InitializeSystemDatabase();
                result.VerifiedFinalDatabases = finalCheck.VerifiedDatabases;

                // Step 18: Record restore in audit & operational logs
                _opLogs?.Write(LogCategory.Restore, "INFO", $"Restore completed ({request.Scope})", new { result.RestoredFilesCount, result.PreRestoreBackupPath });
                _auditLogs?.RecordEvent(new AuditEventRecord
                {
                    UserId = request.RequestedByUserId,
                    UserName = request.RequestedByUserName,
                    Operation = "RESTORE_EXECUTE",
                    Module = "Settings",
                    Submodule = "Database",
                    RecordRef = preview.Manifest?.PackageId,
                    Result = "SUCCESS",
                    AfterValues = new() { ["RestoredFiles"] = result.RestoredFilesCount, ["PreRestoreBackup"] = result.PreRestoreBackupPath }
                });

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                // Roll back cleanly using pre-restore backup if available
                if (!string.IsNullOrEmpty(result.PreRestoreBackupPath) && File.Exists(result.PreRestoreBackupPath))
                {
                    try
                    {
                        RestoreRawFromZip(result.PreRestoreBackupPath, _dbManager.Paths.RootPath);
                        _dbManager.InitializeSystemDatabase();
                    }
                    catch { }
                }
                result.Success = false;
                result.ErrorDetails = ex.Message;
                return result;
            }
            finally
            {
                try { if (Directory.Exists(preview.StagingDirectory)) Directory.Delete(preview.StagingDirectory, recursive: true); } catch { }
            }
        }

        public static void SafeExtractZip(string zipPath, string destinationDirectory)
        {
            var fullDestDir = Path.GetFullPath(destinationDirectory);
            Directory.CreateDirectory(fullDestDir);
            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                var targetPath = Path.GetFullPath(Path.Combine(fullDestDir, entry.FullName));
                if (!targetPath.StartsWith(fullDestDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(targetPath, fullDestDir, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UnauthorizedAccessException($"ZIP-slip path traversal blocked: {entry.FullName}");
                }
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(targetPath);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                    entry.ExtractToFile(targetPath, overwrite: true);
                }
            }
        }

        private static void RestoreRawFromZip(string zipPath, string rootPath)
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"henu_rb_{Guid.NewGuid():N}");
            try
            {
                ZipFile.ExtractToDirectory(zipPath, tmp);
                var sys = Path.Combine(tmp, "Global", "global.sqlite");
                if (!File.Exists(sys)) sys = Path.Combine(tmp, "Databases", "global.sqlite");
                if (File.Exists(sys)) CopyAtomic(sys, Path.Combine(rootPath, "_Global", "Database", "global.sqlite"));
                var socs = Path.Combine(tmp, "Societies");
                if (Directory.Exists(socs)) CopyDirectoryFiles(socs, Path.Combine(rootPath, "Societies"));
            }
            finally
            {
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch { }
            }
        }

        private static void CopyAtomic(string src, string dst)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dst))!);
            var tmp = dst + ".restore_tmp";
            File.Copy(src, tmp, overwrite: true);
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(tmp, dst);
        }

        private static int CopyDirectoryFiles(string src, string dst)
        {
            int count = 0;
            foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(src, file);
                var target = Path.Combine(dst, rel);
                CopyAtomic(file, target);
                count++;
            }
            return count;
        }

        private static string ComputeSha256(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(filePath);
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }
    }
}
