using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Integrity;
using JeevikaERP.Database.Restore;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Controllers
{
    internal static class DatabaseManagementHost
    {
        private static readonly object _lock = new();
        private static DatabaseManager? _manager;
        private static DatabaseConfigurationService? _configService;
        private static string? _migrationsRoot;

        public static string ResolveMigrationsRoot()
        {
            if (!string.IsNullOrEmpty(_migrationsRoot) && Directory.Exists(_migrationsRoot))
                return _migrationsRoot;

            var baseDir = AppContext.BaseDirectory;
            var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
            if (!Directory.Exists(Path.Combine(rootDir, "Database")))
                rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));

            var envWebRoot = Environment.GetEnvironmentVariable("JEEVIKA_WEB_ROOT");
            if (!string.IsNullOrEmpty(envWebRoot) && Directory.Exists(Path.Combine(envWebRoot, "Database")))
                rootDir = envWebRoot;

            _migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
            return _migrationsRoot;
        }

        public static (DatabaseManager Manager, DatabaseConfigurationService ConfigService, string MigrationsRoot) GetOrInit()
        {
            lock (_lock)
            {
                _configService ??= new DatabaseConfigurationService();
                var migRoot = ResolveMigrationsRoot();
                if (_manager == null || _manager.IsShutDown)
                {
                    var cfg = _configService.LoadOrCreateDefault();
                    _manager = new DatabaseManager(cfg.DataRootPath, migRoot, _configService);
                    _manager.InitializeSystemDatabase();
                    new RolePermissionService(_manager).EnsureDefaultRolesAndPermissions();
                }
                return (_manager, _configService, migRoot);
            }
        }

        public static void ResetForNewRoot(string newRoot)
        {
            lock (_lock)
            {
                _manager?.ShutdownSafely();
                _manager = null;
            }
        }
    }

    [ApiController]
    [Route("api/database-management")]
    [Authorize]
    public class DatabaseManagementController : ControllerBase
    {
        private string CurrentUser => User?.Identity?.Name ?? "ADMIN";
        private string CurrentRole => User?.FindFirst(ClaimTypes.Role)?.Value ?? "SUPER_ADMIN";

        private bool IsPrivilegedAdmin()
        {
            var r = CurrentRole.ToUpperInvariant();
            return r is "SUPER_ADMIN" or "SUPERADMIN" or "ADMIN";
        }

        // ── 1. DATABASE OVERVIEW ──────────────────────────────────
        [HttpGet("overview")]
        public IActionResult GetOverview()
        {
            try
            {
                var (mgr, cfgSvc, _) = DatabaseManagementHost.GetOrInit();
                var cfg = cfgSvc.LoadOrCreateDefault();
                var societies = mgr.Registry.ListSocieties();

                int totalFys = 0;
                long dbBytes = System.IO.File.Exists(mgr.Paths.SystemDbFullPath) ? new FileInfo(mgr.Paths.SystemDbFullPath).Length : 0;
                long attBytes = 0;

                foreach (var soc in societies)
                {
                    var socDb = mgr.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                    if (System.IO.File.Exists(socDb))
                    {
                        dbBytes += new FileInfo(socDb).Length;
                        using var sConn = mgr.OpenConnection(new DatabaseOperationContext
                        {
                            Tier = DatabaseTier.Society,
                            SocietyId = soc.SocietyId,
                            OperationType = "OVERVIEW_READ"
                        });
                        using var fyCmd = sConn.CreateCommand();
                        fyCmd.CommandText = "SELECT RelativeDbPath FROM FinancialYearIndex;";
                        using var r = fyCmd.ExecuteReader();
                        while (r.Read())
                        {
                            totalFys++;
                            var fyPath = mgr.Paths.ResolveFullPath(r.GetString(0));
                            if (System.IO.File.Exists(fyPath)) dbBytes += new FileInfo(fyPath).Length;
                        }
                    }

                    var attDir = Path.Combine(mgr.Paths.RootPath, "Societies", soc.RelativeFolderPath, "Attachments");
                    if (Directory.Exists(attDir))
                        attBytes += Directory.GetFiles(attDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                }

                long bkpBytes = 0;
                var bkpDir = Path.Combine(mgr.Paths.RootPath, "System", "Backups");
                if (Directory.Exists(bkpDir))
                    bkpBytes += Directory.GetFiles(bkpDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

                long freeBytes = 0;
                var driveRoot = Path.GetPathRoot(Path.GetFullPath(mgr.Paths.RootPath));
                if (!string.IsNullOrEmpty(driveRoot))
                {
                    var d = new DriveInfo(driveRoot);
                    if (d.IsReady) freeBytes = d.AvailableFreeSpace;
                }

                var history = new BackupEngine(mgr).ListHistory();
                var lastBackup = history.FirstOrDefault();
                var encStatus = new EncryptionService(mgr.Paths.RootPath).VerifyDatabaseEncryptionStatus(mgr.Paths.SystemDbFullPath);
                var sysHealth = mgr.Health.ValidateRegisteredDatabaseFile(mgr.Paths.SystemDbFullPath);

                int schemaVer = 0;
                using (var sysConn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "OVERVIEW_SCHEMA" }))
                using (var cmd = sysConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
                    schemaVer = Convert.ToInt32(cmd.ExecuteScalar());
                }

                return Ok(new
                {
                    success = true,
                    activeRootDirectory = cfg.DataRootPath,
                    totalSocieties = societies.Count,
                    totalFinancialYears = totalFys,
                    activeSocietyId = mgr.ActiveSocietyId,
                    activeFYCode = mgr.ActiveFYCode,
                    databaseEngine = "SQLite 3 (WAL + FK)",
                    schemaVersion = schemaVer,
                    totalDatabaseStorageBytes = dbBytes,
                    attachmentStorageBytes = attBytes,
                    backupStorageBytes = bkpBytes,
                    availableDiskSpaceBytes = freeBytes,
                    backupCount = history.Count,
                    lastSuccessfulBackup = lastBackup?.CreatedAtUtc,
                    lastBackupPath = lastBackup?.ZipPath,
                    lastIntegrityCheck = DateTime.UtcNow.ToString("O"),
                    migrationStatus = $"UP_TO_DATE (v{schemaVer})",
                    encryptionStatus = encStatus.IsDatabaseFileEncrypted ? "ENCRYPTED" : "UNENCRYPTED",
                    encryptionDetails = encStatus.VerificationDetails,
                    databaseHealth = sysHealth.IsHealthy ? "HEALTHY" : "WARNING"
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── 2. DATABASE EXPLORER (Society -> FY -> Module -> Submodule) ──
        [HttpGet("explorer")]
        public IActionResult GetExplorer()
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var societies = mgr.Registry.ListSocieties();
                var tree = new List<object>();

                foreach (var soc in societies)
                {
                    var socDb = mgr.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                    long socSize = System.IO.File.Exists(socDb) ? new FileInfo(socDb).Length : 0;
                    var fys = new List<object>();

                    if (System.IO.File.Exists(socDb))
                    {
                        using var sConn = mgr.OpenConnection(new DatabaseOperationContext
                        {
                            Tier = DatabaseTier.Society,
                            SocietyId = soc.SocietyId,
                            OperationType = "EXPLORER_READ"
                        });
                        using var fyCmd = sConn.CreateCommand();
                        fyCmd.CommandText = "SELECT FYId, FYCode, FYLabel, FYStart, FYEnd, RelativeDbPath, IsActive, IsClosed FROM FinancialYearIndex ORDER BY FYStart DESC;";
                        using var r = fyCmd.ExecuteReader();
                        while (r.Read())
                        {
                            var fyCode = r.GetString(1);
                            var fyPath = mgr.Paths.ResolveFullPath(r.GetString(5));
                            long fySize = System.IO.File.Exists(fyPath) ? new FileInfo(fyPath).Length : 0;

                            fys.Add(new
                            {
                                fyId = r.GetInt32(0),
                                fyCode,
                                fyLabel = r.GetString(2),
                                fyStart = r.GetString(3),
                                fyEnd = r.GetString(4),
                                dbSizeBytes = fySize,
                                isActive = r.GetInt32(6) == 1,
                                isClosed = r.GetInt32(7) == 1,
                                backupEligible = System.IO.File.Exists(fyPath),
                                modules = new[]
                                {
                                    new { module = "Master", submodules = new[] { "Accounts_And_Groups", "Billing_Setup", "Vendors_And_Assets", "Opening_State" } },
                                    new { module = "Transaction", submodules = new[] { "Member_Billing_Receipts", "Accounting_Vouchers", "Banking_And_FD", "Purchase_Orders" } },
                                    new { module = "Billing_And_Interest", submodules = new[] { "Bill_Rules", "Interest_Calculator" } },
                                    new { module = "Statutory_FY", submodules = new[] { "Investment_Register", "Sinking_Fund_Ledger", "Audit_Forms" } },
                                    new { module = "Communication", submodules = new[] { "Email_WhatsApp_Config", "Message_Logs" } },
                                    new { module = "Utilities_Config", submodules = new[] { "Voucher_Types", "Default_Groups" } }
                                }
                            });
                        }
                    }

                    tree.Add(new
                    {
                        societyId = soc.SocietyId,
                        societyUid = soc.SocietyUid,
                        societyCode = soc.SocietyCode,
                        societyName = soc.SocietyName,
                        folderName = soc.RelativeFolderPath,
                        societyDbSizeBytes = socSize,
                        backupEligible = System.IO.File.Exists(socDb),
                        financialYears = fys
                    });
                }

                return Ok(new { success = true, societies = tree });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── 3. LOCATION MANAGEMENT ────────────────────────────────
        [HttpPost("location/verify")]
        public IActionResult VerifyLocation([FromBody] PathDto dto)
        {
            var (_, cfgSvc, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new StorageLocationManager(cfgSvc).VerifyRootStorage(dto.Path, migRoot);
            return Ok(new { success = res.IsValid, result = res });
        }

        [HttpPost("location/move")]
        public IActionResult MoveLocation([FromBody] PathDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, cfgSvc, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new StorageLocationManager(cfgSvc).MoveDataDirectory(mgr, dto.Path, migRoot);
            if (res.Success) DatabaseManagementHost.ResetForNewRoot(dto.Path);
            return Ok(new { success = res.Success, result = res });
        }

        [HttpPost("location/recover")]
        public IActionResult RecoverLocation([FromBody] PathDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (_, cfgSvc, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new StorageLocationManager(cfgSvc).RecoverRootLocation(dto.Path, migRoot);
            if (res.IsValid) DatabaseManagementHost.ResetForNewRoot(dto.Path);
            return Ok(new { success = res.IsValid, result = res });
        }

        // ── 4 & 5. SOCIETY & FY DATABASE MANAGEMENT ───────────────
        [HttpPost("societies")]
        public IActionResult CreateSociety([FromBody] CreateSocietyDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = mgr.RegisterAndInitializeSociety(dto.SocietyCode, dto.SocietyName, dto.RegNo);
            new AuditLogService(mgr, new OperationalLogService(mgr.Paths.RootPath)).RecordEvent(new AuditEventRecord
            {
                UserName = CurrentUser,
                SocietyId = res.SocietyId,
                Operation = "SOCIETY_CREATE",
                Module = "Settings",
                Submodule = "Database",
                RecordRef = dto.SocietyCode
            });
            return Ok(new { success = true, societyId = res.SocietyId, societyUid = res.SocietyUid, folder = res.RelativeFolderPath });
        }

        [HttpPost("financial-years")]
        public IActionResult CreateFinancialYear([FromBody] CreateFyDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = mgr.CreateFinancialYearDatabase(dto.SocietyId, dto.FYCode, dto.FYLabel, dto.FYStart, dto.FYEnd, dto.SetActive);
            new AuditLogService(mgr, new OperationalLogService(mgr.Paths.RootPath)).RecordEvent(new AuditEventRecord
            {
                UserName = CurrentUser,
                SocietyId = dto.SocietyId,
                FYCode = res.NormalizedFyCode,
                Operation = "FY_CREATE",
                Module = "Settings",
                Submodule = "Database",
                RecordRef = res.NormalizedFyCode
            });
            return Ok(new { success = true, fyId = res.FYId, fyCode = res.NormalizedFyCode, relativePath = res.RelativeDbPath });
        }

        [HttpPost("context/switch")]
        public IActionResult SwitchContext([FromBody] SwitchContextDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            if (!string.IsNullOrWhiteSpace(dto.FYCode))
                mgr.SwitchFinancialYear(dto.SocietyId, dto.FYCode);
            else
                mgr.SwitchSociety(dto.SocietyId);

            return Ok(new { success = true, activeSocietyId = mgr.ActiveSocietyId, activeFYCode = mgr.ActiveFYCode });
        }

        // ── 6, 7 & 10. BACKUP MANAGER, CUSTOM BACKUP & ZIP PACKAGES ─
        [HttpPost("backup/analyze")]
        public IActionResult AnalyzeBackup([FromBody] BackupRequest req)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new BackupEngine(mgr).AnalyzeDependencies(req);
            return Ok(new { success = true, analysis = res });
        }

        [HttpPost("backup/create")]
        public IActionResult CreateBackup([FromBody] BackupRequest req)
        {
            req.RequestedByUserName = CurrentUser;
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var opLogs = new OperationalLogService(mgr.Paths.RootPath);
            var audit = new AuditLogService(mgr, opLogs);
            var res = new BackupEngine(mgr, opLogs, audit).CreateBackup(req);
            return Ok(new { success = res.Success, result = res });
        }

        [HttpGet("backup/history")]
        public IActionResult GetBackupHistory()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var list = new BackupEngine(mgr).ListHistory();
            return Ok(new { success = true, history = list });
        }

        [HttpPost("backup/verify")]
        public IActionResult VerifyBackup([FromBody] PathDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (ok, err) = new BackupEngine(mgr).VerifyBackupPackage(dto.Path);
            return Ok(new { success = ok, isValid = ok, error = err });
        }

        [HttpPost("backup/schedule")]
        public IActionResult SaveBackupSchedule([FromBody] BackupScheduleDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var sched = new BackupSchedulerService(mgr);
            sched.SaveScheduleConfig(dto.Mode, dto.RetentionCount, dto.EncryptBackups, dto.IsEnabled);
            return Ok(new { success = true });
        }

        // ── 8. RESTORE MANAGER ────────────────────────────────────
        [HttpPost("restore/preview")]
        public IActionResult PreviewRestore([FromBody] RestoreRequest req)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            req.RequestedByUserName = CurrentUser;
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var opLogs = new OperationalLogService(mgr.Paths.RootPath);
            var engine = new RestoreEngine(mgr, new BackupEngine(mgr, opLogs), opLogs, new AuditLogService(mgr, opLogs));
            var preview = engine.PrepareAndPreviewRestore(req);
            return Ok(new { success = preview.IsValid, preview });
        }

        [HttpPost("restore/commit")]
        public IActionResult CommitRestore([FromBody] RestoreCommitDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, _, migRoot) = DatabaseManagementHost.GetOrInit();
            var opLogs = new OperationalLogService(mgr.Paths.RootPath);
            var bkp = new BackupEngine(mgr, opLogs);
            var engine = new RestoreEngine(mgr, bkp, opLogs, new AuditLogService(mgr, opLogs));
            var res = engine.CommitRestore(dto.SessionId, dto.UserConfirmed, migRoot);
            return Ok(new { success = res.Success, result = res });
        }

        // ── 9 & 11. JSON & PORTABILITY ────────────────────────────
        [HttpPost("json/export")]
        public IActionResult ExportJson([FromBody] JsonExportDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var pkg = new ScopedJsonTransferService(mgr).ExportConfigNotes(dto.SocietyId, dto.FYCode);
            return Ok(new { success = true, package = pkg });
        }

        [HttpPost("json/import")]
        public IActionResult ImportJson([FromBody] JsonImportDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new ScopedJsonTransferService(mgr).ImportConfigNotes(dto.SocietyId, dto.FYCode, dto.Package, dto.Policy);
            return Ok(new { success = res.Success, result = res });
        }

        [HttpPost("portability/validate")]
        public IActionResult ValidatePortability([FromBody] PathDto dto)
        {
            var (_, _, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new PortabilityValidator().ValidateTransferredDataRoot(dto.Path, migRoot);
            return Ok(new { success = res.IsPortableAndValid, result = res });
        }

        // ── 12. ENCRYPTION & SECURITY ─────────────────────────────
        [HttpGet("security/encryption-status")]
        public IActionResult GetEncryptionStatus()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var enc = new EncryptionService(mgr.Paths.RootPath);
            var meta = enc.LoadMetadata();
            var sysStatus = enc.VerifyDatabaseEncryptionStatus(mgr.Paths.SystemDbFullPath);
            return Ok(new { success = true, metadata = meta, systemDbStatus = sysStatus });
        }

        [HttpPost("security/configure-key")]
        public IActionResult ConfigureKey([FromBody] PassphraseDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (meta, recoveryKey) = new EncryptionService(mgr.Paths.RootPath).ConfigureKey(dto.Passphrase);
            return Ok(new { success = true, metadata = meta, recoveryKeyOnce = recoveryKey });
        }

        [HttpPost("security/verify-key")]
        public IActionResult VerifyKey([FromBody] PassphraseDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            bool valid = new EncryptionService(mgr.Paths.RootPath).VerifyPassphrase(dto.Passphrase);
            return Ok(new { success = valid, valid });
        }

        // ── 13 & 14. AUDIT LOGS & DATABASE LOGS ───────────────────
        [HttpGet("audit-logs")]
        public IActionResult GetAuditLogs()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var list = new List<object>();
            using var conn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "AUDIT_READ" });
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT AuditId, EventUid, UserName, SocietyId, FYCode, Action, EntityType, EntityId, CreatedAtUtc FROM GlobalAuditLog ORDER BY AuditId DESC LIMIT 200;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new
                {
                    auditId = r.GetInt32(0),
                    eventUid = r.GetString(1),
                    userName = r.IsDBNull(2) ? "SYSTEM" : r.GetString(2),
                    societyId = r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                    fyCode = r.IsDBNull(4) ? null : r.GetString(4),
                    action = r.GetString(5),
                    entityType = r.GetString(6),
                    entityId = r.IsDBNull(7) ? null : r.GetString(7),
                    createdAtUtc = r.GetString(8)
                });
            }
            return Ok(new { success = true, logs = list });
        }

        [HttpPost("audit-logs/verify")]
        public IActionResult VerifyAuditChain()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (valid, total, tamper) = new AuditLogService(mgr).VerifyAuditChain();
            return Ok(new { success = valid, isValid = valid, totalEntries = total, tamperDetails = tamper });
        }

        [HttpGet("logs/list")]
        public IActionResult ListOperationalLogs()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var logsRoot = Path.Combine(mgr.Paths.RootPath, "System", "Logs");
            var files = Directory.Exists(logsRoot)
                ? Directory.GetFiles(logsRoot, "*.log", SearchOption.AllDirectories)
                    .Select(f => new { category = Path.GetFileName(Path.GetDirectoryName(f)), file = Path.GetFileName(f), sizeBytes = new FileInfo(f).Length })
                    .ToList()
                : new();
            return Ok(new { success = true, files });
        }

        [HttpPost("logs/export-zip")]
        public IActionResult ExportLogsZip([FromBody] PathDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var outPath = string.IsNullOrWhiteSpace(dto.Path)
                ? Path.Combine(mgr.Paths.RootPath, "System", "Temp", $"logs_{DateTime.UtcNow:yyyyMMdd_HHmmss}.zip")
                : dto.Path;
            var zip = new OperationalLogService(mgr.Paths.RootPath).ExportDiagnosticsZip(outPath);
            return Ok(new { success = true, zipPath = zip });
        }

        // ── 15 & 16. INTEGRITY DIAGNOSTICS & MIGRATIONS ───────────
        [HttpPost("diagnostics/run")]
        public IActionResult RunDiagnostics([FromBody] SwitchContextDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var report = new IntegrityDiagnosticsEngine().RunFullDiagnostics(mgr, dto.SocietyId, dto.FYCode ?? "");
            return Ok(new { success = report.IsHealthy, report });
        }

        [HttpGet("migrations/status")]
        public IActionResult GetMigrationStatus()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var list = new List<object>();
            using var conn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "MIGRATION_STATUS" });
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT version, name, checksum, applied_at, status FROM schema_migrations ORDER BY version;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new { version = r.GetInt32(0), name = r.GetString(1), checksum = r.GetString(2), appliedAt = r.GetString(3), status = r.GetString(4) });
            }
            return Ok(new { success = true, migrations = list });
        }

        // ── 17 & 18. STORAGE & ADVANCED SETTINGS ──────────────────
        [HttpGet("settings/advanced")]
        public IActionResult GetAdvancedSettings()
        {
            var (_, cfgSvc, _) = DatabaseManagementHost.GetOrInit();
            return Ok(new { success = true, settings = cfgSvc.LoadOrCreateDefault() });
        }

        [HttpPost("settings/advanced")]
        public IActionResult SaveAdvancedSettings([FromBody] StorageConfiguration dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (_, cfgSvc, _) = DatabaseManagementHost.GetOrInit();
            var current = cfgSvc.LoadOrCreateDefault();
            current.BusyTimeoutMs = Math.Clamp(dto.BusyTimeoutMs, 1000, 60000);
            current.JournalMode = dto.JournalMode;
            current.SynchronousMode = dto.SynchronousMode;
            cfgSvc.Save(current);
            return Ok(new { success = true, settings = current });
        }

        public sealed class PathDto { public string Path { get; set; } = string.Empty; }
        public sealed class CreateSocietyDto { public string SocietyCode { get; set; } = ""; public string SocietyName { get; set; } = ""; public string? RegNo { get; set; } }
        public sealed class CreateFyDto { public int SocietyId { get; set; } public string FYCode { get; set; } = ""; public string FYLabel { get; set; } = ""; public string FYStart { get; set; } = ""; public string FYEnd { get; set; } = ""; public bool SetActive { get; set; } = true; }
        public sealed class SwitchContextDto { public int SocietyId { get; set; } public string? FYCode { get; set; } }
        public sealed class BackupScheduleDto { public BackupScheduleMode Mode { get; set; } public int RetentionCount { get; set; } = 10; public bool EncryptBackups { get; set; } public bool IsEnabled { get; set; } = true; }
        public sealed class RestoreCommitDto { public string SessionId { get; set; } = ""; public bool UserConfirmed { get; set; } }
        public sealed class JsonExportDto { public int SocietyId { get; set; } public string FYCode { get; set; } = ""; }
        public sealed class JsonImportDto { public int SocietyId { get; set; } public string FYCode { get; set; } = ""; public ScopedJsonPackage Package { get; set; } = new(); public ConflictPolicy Policy { get; set; } }
        public sealed class PassphraseDto { public string Passphrase { get; set; } = ""; }
    }
}
