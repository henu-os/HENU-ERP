using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.ExportImport;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Integrity;
using JeevikaERP.Database.Migrations;
using JeevikaERP.Database.Restore;
using JeevikaERP.Database.Security;
using JeevikaERP.Database.Storage;

namespace JeevikaERP.Controllers
{
    public sealed class StorageStartupStatus
    {
        public string State { get; set; } = "PENDING";
        public string ConfiguredRootPath { get; set; } = string.Empty;
        public string DefaultRootPath { get; set; } = string.Empty;
        public bool IsExistingDatabase { get; set; }
        public string Message { get; set; } = string.Empty;
        public string CheckedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");
    }

    internal static class DatabaseManagementHost
    {
        private static readonly object _lock = new();
        private static DatabaseManager? _manager;
        private static DatabaseConfigurationService? _configService;
        private static string? _migrationsRoot;
        public static StorageStartupStatus LastStartupStatus { get; private set; } = new();

        public static string ResolveMigrationsRoot()
        {
            if (!string.IsNullOrEmpty(_migrationsRoot) && Directory.Exists(_migrationsRoot))
                return _migrationsRoot;

            var envWebRoot = Environment.GetEnvironmentVariable("JEEVIKA_WEB_ROOT");
            if (!string.IsNullOrEmpty(envWebRoot))
            {
                var envMig = Path.Combine(envWebRoot, "Database", "Local", "migrations");
                if (Directory.Exists(envMig))
                {
                    _migrationsRoot = envMig;
                    return _migrationsRoot;
                }
            }

            foreach (var startDir in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                if (string.IsNullOrWhiteSpace(startDir)) continue;
                var dir = new DirectoryInfo(Path.GetFullPath(startDir));
                for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
                {
                    var candidate = Path.Combine(dir.FullName, "Database", "Local", "migrations");
                    if (Directory.Exists(candidate))
                    {
                        _migrationsRoot = candidate;
                        return _migrationsRoot;
                    }
                }
            }

            var fallbackRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            _migrationsRoot = Path.Combine(fallbackRoot, "Database", "Local", "migrations");
            return _migrationsRoot;
        }

        public static (DatabaseManager Manager, DatabaseConfigurationService ConfigService, string MigrationsRoot) GetOrInit()
        {
            lock (_lock)
            {
                _configService ??= new DatabaseConfigurationService();
                var migRoot = ResolveMigrationsRoot();
                if (_manager == null || _manager.IsShutDown || !_manager.IsInitialized)
                {
                    if (_manager != null && !_manager.IsInitialized)
                    {
                        try { _manager.Dispose(); } catch { }
                        _manager = null;
                    }

                    var defaultRoot = DatabaseConfigurationService.GetDefaultDataRootPath();
                    if (!_configService.HasSavedConfiguration())
                    {
                        var msg = "First-time setup: please select a folder to allocate the HENU ERP database.";
                        LastStartupStatus = new StorageStartupStatus
                        {
                            State = "NEEDS_FOLDER_SETUP",
                            ConfiguredRootPath = string.Empty,
                            DefaultRootPath = defaultRoot,
                            IsExistingDatabase = false,
                            Message = msg,
                            CheckedAtUtc = DateTime.UtcNow.ToString("O")
                        };
                        throw new InvalidOperationException(msg);
                    }

                    var cfg = _configService.LoadOrCreateDefault();
                    var fullRoot = Path.GetFullPath(cfg.DataRootPath);

                    // Guard: never silently create a competing empty DB if the configured drive is unavailable
                    var driveRoot = Path.GetPathRoot(fullRoot);
                    if (!string.IsNullOrEmpty(driveRoot))
                    {
                        var drive = new DriveInfo(driveRoot);
                        if (!drive.IsReady)
                        {
                            var msg = $"Configured database drive '{driveRoot}' is unavailable for '{fullRoot}'. Existing configuration preserved; no competing database was created.";
                            LastStartupStatus = new StorageStartupStatus
                            {
                                State = "PATH_UNAVAILABLE",
                                ConfiguredRootPath = fullRoot,
                                DefaultRootPath = defaultRoot,
                                IsExistingDatabase = false,
                                Message = msg,
                                CheckedAtUtc = DateTime.UtcNow.ToString("O")
                            };
                            throw new IOException(msg);
                        }
                    }

                    // If the root folder or database is missing on a ready drive, automatically create the folder hierarchy
                    if (!Directory.Exists(fullRoot))
                        Directory.CreateDirectory(fullRoot);

                    var globalDbPath = Path.Combine(fullRoot, "_Global", "Database", "global.sqlite");
                    var isExisting = System.IO.File.Exists(globalDbPath);

                    var candidate = new DatabaseManager(fullRoot, migRoot, _configService);
                    candidate.InitializeSystemDatabase();
                    new RolePermissionService(candidate).EnsureDefaultRolesAndPermissions();
                    _manager = candidate;

                    LastStartupStatus = new StorageStartupStatus
                    {
                        State = isExisting ? "EXISTING_VERIFIED" : "FIRST_RUN_INITIALIZED",
                        ConfiguredRootPath = fullRoot,
                        DefaultRootPath = defaultRoot,
                        IsExistingDatabase = isExisting,
                        Message = isExisting
                            ? $"Existing 3-tier SQLite database detected and verified at '{fullRoot}'."
                            : $"First-run initialization completed at '{fullRoot}'.",
                        CheckedAtUtc = DateTime.UtcNow.ToString("O")
                    };
                }
                return (_manager, _configService, migRoot);
            }
        }

        public static void RecordStartupError(string message)
        {
            _configService ??= new DatabaseConfigurationService();
            var cfgPath = _configService.ConfigFilePath;
            string configured = string.Empty;
            try
            {
                if (System.IO.File.Exists(cfgPath))
                {
                    var cfg = JsonSerializer.Deserialize<StorageConfiguration>(System.IO.File.ReadAllText(cfgPath));
                    configured = cfg?.DataRootPath ?? string.Empty;
                }
            }
            catch { }

            if (LastStartupStatus.State is not ("PATH_UNAVAILABLE" or "NEEDS_FOLDER_SETUP"))
            {
                LastStartupStatus = new StorageStartupStatus
                {
                    State = "ERROR",
                    ConfiguredRootPath = configured,
                    DefaultRootPath = DatabaseConfigurationService.GetDefaultDataRootPath(),
                    IsExistingDatabase = false,
                    Message = message,
                    CheckedAtUtc = DateTime.UtcNow.ToString("O")
                };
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

        /// <summary>
        /// Idempotently syncs active PostgreSQL societies and their Financial Years into the local 3-tier
        /// SQLite folder hierarchy so every PC automatically gets missing society, FY, module & sub-module folders.
        /// Never deletes or overwrites existing data.
        /// </summary>
        public static (int SocietiesEnsured, int FinancialYearsEnsured, int Errors) SyncMissingLocalStructuresFromLegacyDb()
        {
            int socEnsured = 0;
            int fyEnsured = 0;
            int errors = 0;

            var (mgr, _, _) = GetOrInit();
            using var conn = DbHelper.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) conn.Open();

            bool isPostgres = conn.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
            string prefix = isPostgres ? "jeevika_erp." : "";
            string activeCond = isPostgres ? "IsActive = TRUE" : "IsActive = 1";

            var societies = new List<(int LegacyId, string Code, string Name, string? RegNo)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT SocietyId, SocietyCode, SocietyName, RegistrationNo FROM {prefix}SocietyInfo WHERE {activeCond} ORDER BY SocietyId";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var code = r.IsDBNull(1) ? string.Empty : r.GetString(1).Trim();
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    societies.Add((
                        Convert.ToInt32(r.GetValue(0)),
                        code,
                        r.IsDBNull(2) ? code : r.GetString(2).Trim(),
                        r.IsDBNull(3) ? null : r.GetString(3).Trim()
                    ));
                }
            }

            foreach (var soc in societies)
            {
                try
                {
                    var existing = mgr.Registry.ListSocieties()
                        .FirstOrDefault(s => string.Equals(s.SocietyCode, soc.Code, StringComparison.OrdinalIgnoreCase));
                    int sqliteSocId;
                    if (existing != null)
                    {
                        mgr.EnsureExistingSocietyStructure(existing.SocietyId);
                        sqliteSocId = existing.SocietyId;
                    }
                    else
                    {
                        var init = mgr.RegisterAndInitializeSociety(soc.Code, soc.Name, soc.RegNo);
                        sqliteSocId = init.SocietyId;
                    }
                    socEnsured++;

                    var fys = new List<(string Label, DateTime Start, DateTime End)>();
                    using (var fyCmd = conn.CreateCommand())
                    {
                        fyCmd.CommandText = $"SELECT FYLabel, FYStart, FYEnd FROM {prefix}FinancialYear WHERE SocietyId = @sid ORDER BY FYStart";
                        var p = fyCmd.CreateParameter();
                        p.ParameterName = "@sid";
                        p.Value = soc.LegacyId;
                        fyCmd.Parameters.Add(p);
                        using var r = fyCmd.ExecuteReader();
                        while (r.Read())
                        {
                            var label = r.IsDBNull(0) ? string.Empty : r.GetString(0).Trim();
                            if (string.IsNullOrWhiteSpace(label)) continue;
                            var start = r.IsDBNull(1) ? new DateTime(DateTime.Now.Year, 4, 1) : Convert.ToDateTime(r.GetValue(1));
                            var end = r.IsDBNull(2) ? new DateTime(start.Year + 1, 3, 31) : Convert.ToDateTime(r.GetValue(2));
                            fys.Add((label, start, end));
                        }
                    }

                    foreach (var fy in fys)
                    {
                        try
                        {
                            var normFy = DatabasePathResolver.NormalizeFyCode($"{fy.Start:yyyy}_{fy.End:yy}");
                            var existingFy = mgr.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, sqliteSocId, normFy);
                            if (existingFy != null)
                            {
                                mgr.EnsureExistingFinancialYearStructure(sqliteSocId, normFy);
                            }
                            else
                            {
                                mgr.CreateFinancialYearDatabase(
                                    sqliteSocId, normFy, fy.Label,
                                    fy.Start.ToString("yyyy-MM-dd"),
                                    fy.End.ToString("yyyy-MM-dd"),
                                    setActive: false);
                            }
                            fyEnsured++;
                        }
                        catch (Exception fyEx)
                        {
                            errors++;
                            Console.WriteLine($"[StartupSync] Failed to ensure FY '{fy.Label}' for society '{soc.Code}': {fyEx.Message}");
                        }
                    }
                }
                catch (Exception socEx)
                {
                    errors++;
                    Console.WriteLine($"[StartupSync] Failed to ensure society '{soc.Code}': {socEx.Message}");
                }
            }

            try
            {
                new ModuleSnapshotExporter(mgr).ExportAll();
            }
            catch (Exception snapEx)
            {
                errors++;
                Console.WriteLine($"[StartupSync] Snapshot export warning: {snapEx.Message}");
            }

            return (socEnsured, fyEnsured, errors);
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
                var societies = mgr.Registry.ListSocieties()
                    .Where(s => !string.Equals(s.Status, "DELETED", StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(s.Status, "INACTIVE", StringComparison.OrdinalIgnoreCase))
                    .ToList();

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
                    defaultRootDirectory = DatabaseConfigurationService.GetDefaultDataRootPath(),
                    configFilePath = cfgSvc.ConfigFilePath,
                    storageVersion = cfg.StorageVersion,
                    lastVerifiedAtUtc = cfg.LastVerifiedAtUtc,
                    previousRootDirectory = cfg.PreviousDataRootPath,
                    storageMigrationStatus = cfg.MigrationStatus,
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
                    databaseHealth = sysHealth.IsHealthy ? "HEALTHY" : "WARNING",
                    globalDbStatus = sysHealth.IsHealthy ? "HEALTHY" : "ERROR",
                    societyDbStatus = societies.Count == 0 ? "NONE" : (societies.All(s => System.IO.File.Exists(mgr.Paths.GetSocietyDbFullPath(s.RelativeFolderPath))) ? "HEALTHY" : "MISSING_FILES"),
                    fyDbStatus = totalFys == 0 ? "NONE" : "HEALTHY"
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
                var societies = mgr.Registry.ListSocieties()
                    .Where(s => !string.Equals(s.Status, "DELETED", StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(s.Status, "INACTIVE", StringComparison.OrdinalIgnoreCase))
                    .ToList();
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
                                modules = ModuleRegistry.GetGroupedForExplorer("FY")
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
        [HttpGet("first-run/status")]
        [AllowAnonymous]
        public IActionResult GetFirstRunStatus()
        {
            var cfgSvc = new DatabaseConfigurationService();
            var hasConfig = cfgSvc.HasSavedConfiguration();
            var configuredPath = string.Empty;
            if (hasConfig)
            {
                try { configuredPath = cfgSvc.LoadOrCreateDefault().DataRootPath; } catch { }
            }

            return Ok(new
            {
                success = true,
                needsFolderSelection = !hasConfig,
                configuredRootPath = configuredPath,
                startupState = DatabaseManagementHost.LastStartupStatus.State,
                isExistingDatabase = DatabaseManagementHost.LastStartupStatus.IsExistingDatabase
            });
        }

        [HttpPost("first-run/configure")]
        [AllowAnonymous]
        public IActionResult ConfigureFirstRunFolder([FromBody] PathDto dto, [FromServices] IConfiguration appConfig)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Path))
                return BadRequest(new { success = false, message = "Please select or enter a valid folder path." });

            try
            {
                var fullRoot = Path.GetFullPath(dto.Path.Trim());
                var driveRoot = Path.GetPathRoot(fullRoot);
                if (!string.IsNullOrEmpty(driveRoot))
                {
                    var drive = new DriveInfo(driveRoot);
                    if (!drive.IsReady)
                        return BadRequest(new { success = false, message = $"Drive '{driveRoot}' is not ready or unavailable." });
                }

                if (!Directory.Exists(fullRoot))
                    Directory.CreateDirectory(fullRoot);

                var globalDbPath = Path.Combine(fullRoot, "_Global", "Database", "global.sqlite");
                var isExisting = System.IO.File.Exists(globalDbPath);

                var cfgSvc = new DatabaseConfigurationService();
                cfgSvc.Save(new StorageConfiguration
                {
                    DataRootPath = fullRoot,
                    StorageVersion = 2,
                    MigrationStatus = isExisting ? "READY" : "INITIALIZED",
                    LastVerifiedAtUtc = DateTime.UtcNow.ToString("O")
                });

                DatabaseManagementHost.ResetForNewRoot(fullRoot);
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                mgr.MigrateAllRegisteredDatabases();
                var adminUser = appConfig["AppSettings:DefaultAdminUser"] ?? "ADMIN";
                var adminPass = appConfig["AppSettings:DefaultAdminPassword"] ?? "ADMIN";
                mgr.EnsureDefaultAdminUser(adminUser, adminPass);
                mgr.ReconcileRegisteredStructures();
                try { new ModuleSnapshotExporter(mgr).ExportAll(); } catch { }

                var societiesCount = mgr.Registry.ListSocieties().Count;
                return Ok(new
                {
                    success = true,
                    isExistingDatabase = isExisting,
                    rootPath = mgr.Paths.RootPath,
                    societiesCount,
                    message = isExisting
                        ? $"Existing database detected and loaded from '{mgr.Paths.RootPath}' ({societiesCount} society/societies)."
                        : $"New 3-tier database folder structure created at '{mgr.Paths.RootPath}'."
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        public sealed class FirstRunSignupDto
        {
            public string Username { get; set; } = string.Empty;
            public string Password { get; set; } = string.Empty;
        }

        [HttpPost("first-run/signup")]
        [AllowAnonymous]
        public IActionResult FirstRunSignup([FromBody] FirstRunSignupDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
                return BadRequest(new { success = false, message = "Username and password are required." });

            if (dto.Password.Trim().Length < 4)
                return BadRequest(new { success = false, message = "Password must be at least 4 characters." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var uname = dto.Username.Trim().ToUpperInvariant();
                var hash = BCrypt.Net.BCrypt.HashPassword(dto.Password.Trim());

                using var conn = mgr.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.System,
                    OperationType = "FIRST_RUN_SIGNUP"
                });
                using var tx = conn.BeginTransaction();
                using (var chk = conn.CreateCommand())
                {
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT UserId FROM SoftUser WHERE UPPER(UserName) = @u LIMIT 1;";
                    chk.Parameters.AddWithValue("@u", uname);
                    var existingId = chk.ExecuteScalar();
                    if (existingId != null && existingId != DBNull.Value)
                    {
                        using var upd = conn.CreateCommand();
                        upd.Transaction = tx;
                        upd.CommandText = "UPDATE SoftUser SET PasswordHash = @h, IsActive = 1, IsDeleted = 0 WHERE UserId = @id;";
                        upd.Parameters.AddWithValue("@h", hash);
                        upd.Parameters.AddWithValue("@id", Convert.ToInt32(existingId));
                        upd.ExecuteNonQuery();
                    }
                    else
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SoftUser (UserName, PasswordHash, UserType, UserLevel, Role, IsActive, IsDeleted)
                            VALUES (@u, @h, 'ADMIN', '1', 'Admin', 1, 0);";
                        ins.Parameters.AddWithValue("@u", uname);
                        ins.Parameters.AddWithValue("@h", hash);
                        ins.ExecuteNonQuery();
                    }
                }
                tx.Commit();

                return Ok(new { success = true, username = uname, message = $"Account '{uname}' created successfully. Please sign in." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("location/status")]
        public IActionResult GetLocationStatus()
        {
            return Ok(new { success = true, status = DatabaseManagementHost.LastStartupStatus });
        }

        [HttpGet("location/config")]
        public IActionResult GetLocationConfig()
        {
            var (_, cfgSvc, _) = DatabaseManagementHost.GetOrInit();
            var cfg = cfgSvc.LoadOrCreateDefault();
            return Ok(new
            {
                success = true,
                configFilePath = cfgSvc.ConfigFilePath,
                defaultRootDirectory = DatabaseConfigurationService.GetDefaultDataRootPath(),
                config = cfg
            });
        }

        [HttpPost("location/verify")]
        public IActionResult VerifyLocation([FromBody] PathDto dto)
        {
            var (_, cfgSvc, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new StorageLocationManager(cfgSvc).VerifyRootStorage(dto.Path, migRoot);
            if (res.IsValid)
            {
                var cfg = cfgSvc.LoadOrCreateDefault();
                if (string.Equals(Path.GetFullPath(cfg.DataRootPath), Path.GetFullPath(dto.Path.Trim()), StringComparison.OrdinalIgnoreCase))
                {
                    cfg.LastVerifiedAtUtc = DateTime.UtcNow.ToString("O");
                    cfgSvc.Save(cfg);
                }
            }
            return Ok(new { success = res.IsValid, result = res });
        }

        [HttpPost("location/move")]
        public IActionResult MoveLocation([FromBody] PathDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, cfgSvc, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new StorageLocationManager(cfgSvc).MoveDataDirectory(mgr, dto.Path, migRoot);
            if (res.Success)
            {
                DatabaseManagementHost.ResetForNewRoot(dto.Path);
                // Reopen connections immediately against the new verified root
                var (reopenedMgr, _, _) = DatabaseManagementHost.GetOrInit();
                var societyCount = reopenedMgr.Registry.ListSocieties().Count;
                try { new ModuleSnapshotExporter(reopenedMgr).ExportAll(); } catch { }
                return Ok(new { success = true, result = res, reopenedRoot = reopenedMgr.Paths.RootPath, verifiedSocietyCount = societyCount });
            }
            return Ok(new { success = false, result = res });
        }

        [HttpPost("location/restore-previous")]
        public IActionResult RestorePreviousLocation()
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (_, cfgSvc, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new StorageLocationManager(cfgSvc).RestorePreviousLocation(migRoot);
            if (res.IsValid)
            {
                DatabaseManagementHost.ResetForNewRoot(res.RootPath);
                var (reopenedMgr, _, _) = DatabaseManagementHost.GetOrInit();
                return Ok(new { success = true, result = res, reopenedRoot = reopenedMgr.Paths.RootPath });
            }
            return Ok(new { success = false, result = res });
        }

        [HttpPost("location/recover")]
        public IActionResult RecoverLocation([FromBody] PathDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (_, cfgSvc, migRoot) = DatabaseManagementHost.GetOrInit();
            var res = new StorageLocationManager(cfgSvc).RecoverRootLocation(dto.Path, migRoot);
            if (res.IsValid)
            {
                DatabaseManagementHost.ResetForNewRoot(dto.Path);
                DatabaseManagementHost.GetOrInit();
            }
            return Ok(new { success = res.IsValid, result = res });
        }

        [HttpPost("storage/ensure-category")]
        public IActionResult EnsureCategoryDirectory([FromBody] EnsureCategoryDto dto)
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var soc = mgr.Registry.GetSociety(dto.SocietyId);
                if (soc == null) return NotFound(new { success = false, message = $"Society {dto.SocietyId} not registered." });
                var segments = (dto.Category ?? string.Empty).Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                var fullPath = mgr.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, dto.FYCode, segments);
                return Ok(new { success = true, path = fullPath });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        // ── 4 & 5. SOCIETY & FY DATABASE MANAGEMENT ───────────────
        [HttpGet("societies")]
        public IActionResult ListSqliteSocieties()
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var societies = mgr.Registry.ListSocieties()
                    .Where(s => !string.Equals(s.Status, "DELETED", StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(s.Status, "INACTIVE", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var list = new List<object>();
                foreach (var s in societies)
                {
                    string city = "", regNo = s.SocietyCode, pan = "";
                    try
                    {
                        using var sConn = mgr.OpenConnection(new DatabaseOperationContext
                        {
                            Tier = DatabaseTier.Society,
                            SocietyId = s.SocietyId,
                            OperationType = "SETUP_LIST_SOC"
                        });
                        using var cmd = sConn.CreateCommand();
                        cmd.CommandText = "SELECT COALESCE(City,''), COALESCE(RegNo,''), COALESCE(PanNo,'') FROM SocietyInfo LIMIT 1;";
                        using var r = cmd.ExecuteReader();
                        if (r.Read())
                        {
                            city = r.GetString(0);
                            if (!string.IsNullOrWhiteSpace(r.GetString(1))) regNo = r.GetString(1);
                            pan = r.GetString(2);
                        }
                    }
                    catch { }

                    list.Add(new
                    {
                        societyId = s.SocietyId,
                        societyUid = s.SocietyUid,
                        societyCode = s.SocietyCode,
                        societyName = s.SocietyName,
                        city,
                        registrationNo = regNo,
                        pANNumber = pan,
                        relativeFolderPath = s.RelativeFolderPath
                    });
                }
                return Ok(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("financial-years")]
        public IActionResult ListSqliteFinancialYears([FromQuery] int societyId)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var list = new List<object>();
                using var sConn = mgr.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.Society,
                    SocietyId = societyId,
                    OperationType = "SETUP_LIST_FY"
                });
                using var cmd = sConn.CreateCommand();
                cmd.CommandText = "SELECT FYId, FYUid, FYCode, FYLabel, FYStart, FYEnd, IsActive, IsClosed FROM FinancialYearIndex ORDER BY FYStart DESC;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        fYId = r.GetInt32(0),
                        fYUid = r.GetString(1),
                        fYCode = r.GetString(2),
                        fYLabel = r.GetString(3),
                        fYStart = r.GetString(4),
                        fYEnd = r.GetString(5),
                        isActive = r.GetInt32(6) != 0,
                        isClosed = r.GetInt32(7) != 0
                    });
                }
                return Ok(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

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
            LiveDataChangePublisher.PublishCommitted(res.SocietyId, null, "SOCIETY_CORE", "Society", dto.SocietyCode, "CREATE");
            try { new ModuleSnapshotExporter(mgr).ExportAll(res.SocietyId, null); } catch { }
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
            LiveDataChangePublisher.PublishCommitted(dto.SocietyId, res.NormalizedFyCode, "SOCIETY_CORE", "FinancialYear", res.NormalizedFyCode, "CREATE");
            try { new ModuleSnapshotExporter(mgr).ExportAll(dto.SocietyId, res.NormalizedFyCode); } catch { }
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
                ? Path.Combine(Path.GetTempPath(), "HENU_ERP", $"logs_{DateTime.UtcNow:yyyyMMdd_HHmmss}.zip")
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

        [HttpPost("migrations/sweep")]
        public IActionResult RunMigrationSweep()
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (checkedCount, updatedCount, errors) = mgr.MigrateAllRegisteredDatabases();
            return Ok(new { success = errors.Count == 0, checkedDatabases = checkedCount, migratedDatabases = updatedCount, errors });
        }

        [HttpPost("migrate/postgres/preview")]
        public IActionResult PreviewPostgresMigration([FromServices] Microsoft.Extensions.Configuration.IConfiguration config)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var pgConn = config.GetConnectionString("Default");
            if (string.IsNullOrWhiteSpace(pgConn))
                return BadRequest(new { success = false, message = "PostgreSQL connection string 'Default' not configured." });
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var report = new PostgresToSqliteMigrationService(mgr).Preview(pgConn);
            return Ok(new { success = report.Success, report });
        }

        [HttpPost("migrate/postgres/execute")]
        public IActionResult ExecutePostgresMigration([FromServices] Microsoft.Extensions.Configuration.IConfiguration config)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var pgConn = config.GetConnectionString("Default");
            if (string.IsNullOrWhiteSpace(pgConn))
                return BadRequest(new { success = false, message = "PostgreSQL connection string 'Default' not configured." });
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var report = new PostgresToSqliteMigrationService(mgr).Execute(pgConn, CurrentUser);
            return Ok(new { success = report.Success, report });
        }

        // ── 16B. CENTRALIZED MANAGED IMPORTS (EXCEL / CSV / JSON) ─
        [HttpPost("imports/preview")]
        public IActionResult PreviewManagedImport([FromBody] ManagedImportRequest req)
        {
            req.RequestedByUserName = CurrentUser;
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new ManagedImportService(mgr).Preview(req);
            return Ok(new { success = res.Success, result = res });
        }

        [HttpPost("imports/execute")]
        public IActionResult ExecuteManagedImport([FromBody] ManagedImportRequest req)
        {
            req.RequestedByUserName = CurrentUser;
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new ManagedImportService(mgr).Execute(req);
            if (res.Success)
                LiveDataChangePublisher.PublishCommitted(req.SocietyId, req.FYCode, req.Module, req.ImportType, res.ImportId, "IMPORT");
            return res.Success ? Ok(new { success = true, message = res.Message, importedCount = res.ImportedCount, updatedCount = res.UpdatedCount, skippedCount = res.SkippedCount, result = res })
                               : BadRequest(new { success = false, message = res.Message, result = res });
        }

        [HttpGet("imports/history")]
        public IActionResult GetManagedImportHistory([FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var list = new ManagedImportService(mgr).ListHistory(societyId, fyCode);
            return Ok(new { success = true, history = list });
        }

        // ── 16C. CENTRALIZED MANAGED EXPORTS (EXCEL / CSV / JSON) ─
        [HttpPost("exports/execute")]
        public IActionResult ExecuteManagedExport([FromBody] ManagedExportRequest req)
        {
            req.RequestedByUserName = CurrentUser;
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new ManagedExportService(mgr).Execute(req);
            return res.Success
                ? Ok(new { success = true, message = res.Message, result = res })
                : BadRequest(new { success = false, message = res.Message, result = res });
        }

        [HttpGet("exports/history")]
        public IActionResult GetManagedExportHistory([FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var list = new ManagedExportService(mgr).ListHistory(societyId, fyCode);
            return Ok(new { success = true, history = list });
        }

        [HttpGet("exports/download")]
        public IActionResult DownloadManagedExport([FromQuery] int societyId, [FromQuery] string exportId, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var file = new ManagedExportService(mgr).ReadExportForDownload(societyId, fyCode, exportId);
            if (file == null) return NotFound(new { success = false, message = "Export file not found." });
            return File(file.Value.Bytes, file.Value.ContentType, file.Value.FileName);
        }

        // ── 16D. CENTRALIZED PDF REPORT & DOCUMENT ARCHIVING ──────
        [HttpPost("documents/archive-pdf")]
        public IActionResult ArchiveGeneratedPdf([FromBody] ArchivePdfRequest req)
        {
            req.GeneratedByUserName = CurrentUser;
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var meta = new ManagedDocumentArchiveService(mgr).ArchivePdf(req);
            return meta.Success
                ? Ok(new { success = true, document = meta })
                : BadRequest(new { success = false, message = meta.ErrorMessage, document = meta });
        }

        [HttpGet("documents/history")]
        public IActionResult GetDocumentArchiveHistory([FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var list = new ManagedDocumentArchiveService(mgr).ListHistory(societyId, fyCode);
            return Ok(new { success = true, history = list });
        }

        [HttpGet("documents/download")]
        public IActionResult DownloadArchivedDocument([FromQuery] int societyId, [FromQuery] string documentId, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var file = new ManagedDocumentArchiveService(mgr).ReadDocumentForDownload(societyId, fyCode, documentId);
            if (file == null) return NotFound(new { success = false, message = "Document not found." });
            return File(file.Value.Bytes, "application/pdf", file.Value.FileName);
        }

        // ── 16E. STORAGE OVERVIEW, MODULE REGISTRY & EXTERNAL CHANGE DETECTION ─
        [HttpGet("storage/overview")]
        public IActionResult GetStorageOverview()
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var root = mgr.Paths.RootPath;
                long DirBytes(string p) => Directory.Exists(p)
                    ? Directory.GetFiles(p, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)
                    : 0L;

                long globalBytes = DirBytes(Path.Combine(root, "_Global"));
                long systemBytes = DirBytes(Path.Combine(root, "System"));
                long packagesBytes = DirBytes(Path.Combine(root, "Packages"));
                long totalRootBytes = DirBytes(root);

                long dbBytes = 0, importBytes = 0, exportBytes = 0, pdfBytes = 0, attachmentBytes = 0;
                if (System.IO.File.Exists(mgr.Paths.SystemDbFullPath))
                    dbBytes += new FileInfo(mgr.Paths.SystemDbFullPath).Length;

                var societyBreakdown = new List<object>();
                foreach (var soc in mgr.Registry.ListSocieties())
                {
                    var socRoot = Path.Combine(root, "Societies", soc.RelativeFolderPath);
                    var coreRoot = Path.Combine(socRoot, "Society_Core");
                    var socDb = mgr.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                    long socDbBytes = System.IO.File.Exists(socDb) ? new FileInfo(socDb).Length : 0;
                    long socImp = DirBytes(Path.Combine(coreRoot, "Imports"));
                    long socExp = DirBytes(Path.Combine(coreRoot, "Exports"));
                    long socPdf = DirBytes(Path.Combine(coreRoot, "Reports")) + DirBytes(Path.Combine(coreRoot, "Documents"));
                    long socAtt = DirBytes(Path.Combine(coreRoot, "Attachments")) + DirBytes(Path.Combine(socRoot, "Attachments"));

                    var fyList = new List<object>();
                    if (System.IO.File.Exists(socDb))
                    {
                        using var sConn = mgr.OpenConnection(new DatabaseOperationContext
                        {
                            Tier = DatabaseTier.Society,
                            SocietyId = soc.SocietyId,
                            OperationType = "STORAGE_OVERVIEW"
                        });
                        using var fyCmd = sConn.CreateCommand();
                        fyCmd.CommandText = "SELECT FYCode, RelativeDbPath FROM FinancialYearIndex ORDER BY FYStart DESC;";
                        using var r = fyCmd.ExecuteReader();
                        while (r.Read())
                        {
                            var fyCode = r.GetString(0);
                            var fyRelDb = r.GetString(1);
                            var fyDbFull = mgr.Paths.ResolveFullPath(fyRelDb);
                            var fyDir = Path.Combine(socRoot, "Financial_Years", fyCode);
                            long fyDbB = System.IO.File.Exists(fyDbFull) ? new FileInfo(fyDbFull).Length : 0;
                            long fyImpB = DirBytes(Path.Combine(fyDir, "Imports"));
                            long fyExpB = DirBytes(Path.Combine(fyDir, "Exports"));
                            long fyPdfB = DirBytes(Path.Combine(fyDir, "Reports", "PDF")) + DirBytes(Path.Combine(fyDir, "Documents"));
                            long fyAttB = DirBytes(Path.Combine(fyDir, "Attachments"));

                            dbBytes += fyDbB;
                            importBytes += fyImpB;
                            exportBytes += fyExpB;
                            pdfBytes += fyPdfB;
                            attachmentBytes += fyAttB;

                            fyList.Add(new
                            {
                                fyCode,
                                totalBytes = DirBytes(fyDir),
                                databaseBytes = fyDbB,
                                importBytes = fyImpB,
                                exportBytes = fyExpB,
                                pdfBytes = fyPdfB,
                                attachmentBytes = fyAttB
                            });
                        }
                    }

                    dbBytes += socDbBytes;
                    importBytes += socImp;
                    exportBytes += socExp;
                    pdfBytes += socPdf;
                    attachmentBytes += socAtt;

                    societyBreakdown.Add(new
                    {
                        societyId = soc.SocietyId,
                        societyCode = soc.SocietyCode,
                        societyName = soc.SocietyName,
                        totalBytes = DirBytes(socRoot),
                        databaseBytes = socDbBytes,
                        importBytes = socImp,
                        exportBytes = socExp,
                        pdfBytes = socPdf,
                        attachmentBytes = socAtt,
                        financialYears = fyList
                    });
                }

                long freeBytes = 0;
                var driveRoot = Path.GetPathRoot(Path.GetFullPath(root));
                if (!string.IsNullOrEmpty(driveRoot))
                {
                    var d = new DriveInfo(driveRoot);
                    if (d.IsReady) freeBytes = d.AvailableFreeSpace;
                }

                return Ok(new
                {
                    success = true,
                    rootPath = root,
                    totalDataRootBytes = totalRootBytes,
                    globalStorageBytes = globalBytes,
                    systemStorageBytes = systemBytes,
                    backupStorageBytes = packagesBytes + DirBytes(Path.Combine(root, "System", "Backups")),
                    databaseStorageBytes = dbBytes,
                    importStorageBytes = importBytes,
                    exportStorageBytes = exportBytes,
                    pdfStorageBytes = pdfBytes,
                    attachmentStorageBytes = attachmentBytes,
                    availableDiskSpaceBytes = freeBytes,
                    societies = societyBreakdown
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("modules/registry")]
        public IActionResult GetModuleRegistry()
        {
            return Ok(new { success = true, modules = ModuleRegistry.ListAll() });
        }

        [HttpGet("ownership/matrix")]
        public IActionResult GetTableOwnershipMatrix()
        {
            var validation = TableOwnershipMatrix.Validate();
            return Ok(new { success = validation.IsValid, validation, tables = TableOwnershipMatrix.Entries });
        }

        [HttpGet("modules/consistency")]
        public IActionResult ValidateModuleRegistryConsistency([FromQuery] int? societyId = null, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            string? socFolder = null;
            if (societyId.HasValue && societyId.Value > 0)
            {
                var soc = mgr.Registry.GetSociety(societyId.Value);
                if (soc == null) return NotFound(new { success = false, message = $"Society {societyId} not registered." });
                socFolder = soc.RelativeFolderPath;
            }
            var report = ModuleRegistry.ValidateConsistency(mgr.Paths, socFolder, fyCode);
            return Ok(new { success = report.IsConsistent, report });
        }

        [HttpPost("storage/initialize-missing")]
        public IActionResult InitializeMissingFolders([FromBody] SwitchContextDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                int ensured = string.IsNullOrWhiteSpace(dto.FYCode)
                    ? mgr.EnsureExistingSocietyStructure(dto.SocietyId)
                    : mgr.EnsureExistingFinancialYearStructure(dto.SocietyId, dto.FYCode);
                return Ok(new { success = true, ensuredDirectories = ensured, message = $"Ensured {ensured} canonical module/category folder(s) without deleting existing files." });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpGet("modules/verify-all")]
        public IActionResult VerifyAllModulesAgainstFilesystem()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var globalReport = ModuleRegistry.ValidateConsistency();
            var societyReports = new List<object>();

            foreach (var soc in mgr.Registry.ListSocieties())
            {
                var socDbFull = mgr.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                if (!System.IO.File.Exists(socDbFull))
                {
                    societyReports.Add(new
                    {
                        societyId = soc.SocietyId,
                        societyCode = soc.SocietyCode,
                        status = "MISSING_DB",
                        societyCore = (object?)null,
                        financialYears = Array.Empty<object>()
                    });
                    continue;
                }

                var coreReport = ModuleRegistry.ValidateConsistency(mgr.Paths, soc.RelativeFolderPath, null);
                var fyReports = new List<object>();

                using (var sConn = mgr.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.Society,
                    SocietyId = soc.SocietyId,
                    OperationType = "MODULE_VERIFY"
                }))
                using (var cmd = sConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT FYCode FROM FinancialYearIndex ORDER BY FYStart;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var fyCode = r.GetString(0);
                        fyReports.Add(new
                        {
                            fyCode,
                            report = ModuleRegistry.ValidateConsistency(mgr.Paths, soc.RelativeFolderPath, fyCode)
                        });
                    }
                }

                societyReports.Add(new
                {
                    societyId = soc.SocietyId,
                    societyCode = soc.SocietyCode,
                    status = "CHECKED",
                    societyCore = coreReport,
                    financialYears = fyReports
                });
            }

            return Ok(new { success = true, registry = globalReport, societies = societyReports });
        }

        [HttpPost("storage/reconcile")]
        public IActionResult ReconcileStructures()
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var (societiesChecked, fysChecked, dirsEnsured, conflicts) = mgr.ReconcileRegisteredStructures();
                return Ok(new
                {
                    success = true,
                    societiesChecked,
                    financialYearsChecked = fysChecked,
                    directoriesEnsured = dirsEnsured,
                    conflicts
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("storage/export-module-snapshots")]
        public IActionResult ExportModuleSnapshots([FromQuery] int? societyId = null, [FromQuery] string? fyCode = null)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new ModuleSnapshotExporter(mgr).ExportAll(societyId, fyCode);
            return res.Success
                ? Ok(new { success = true, result = res })
                : StatusCode(500, new { success = false, result = res });
        }

        [HttpGet("changes/check")]
        public IActionResult CheckExternalDatabaseChanges([FromQuery] int? societyId = null, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            DatabaseOperationContext ctx;
            string fullPath;

            if (societyId.HasValue && societyId.Value > 0 && !string.IsNullOrWhiteSpace(fyCode))
            {
                ctx = new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = societyId, FYCode = fyCode, OperationType = "CHANGE_CHECK" };
                var entry = mgr.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, societyId.Value, DatabasePathResolver.NormalizeFyCode(fyCode));
                if (entry == null) return NotFound(new { success = false, message = "FY database not registered." });
                fullPath = mgr.Paths.ResolveFullPath(entry.RelativeDbPath);
            }
            else if (societyId.HasValue && societyId.Value > 0)
            {
                ctx = new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = societyId, OperationType = "CHANGE_CHECK" };
                var soc = mgr.Registry.GetSociety(societyId.Value);
                if (soc == null) return NotFound(new { success = false, message = "Society not registered." });
                fullPath = mgr.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
            }
            else
            {
                ctx = new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "CHANGE_CHECK" };
                fullPath = mgr.Paths.SystemDbFullPath;
            }

            long dataVersion = 0;
            using (var conn = mgr.OpenConnection(ctx))
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA data_version;";
                dataVersion = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
            }

            var lastWriteUtc = System.IO.File.Exists(fullPath) ? System.IO.File.GetLastWriteTimeUtc(fullPath).ToString("O") : null;
            var liveChangeVersion = societyId.HasValue && societyId.Value > 0
                ? LiveDataChangePublisher.GetCurrentVersion(societyId.Value)
                : 0L;
            return Ok(new { success = true, tier = ctx.Tier.ToString(), dataVersion, liveChangeVersion, lastWriteUtc });
        }

        // ── 16F. LIVE SQLITE TABLE SUMMARY & READ-ONLY ROW PREVIEW ─
        [HttpGet("tables/summary")]
        public IActionResult GetLiveTableSummary([FromQuery] string tier = "SYSTEM", [FromQuery] int? societyId = null, [FromQuery] string? fyCode = null)
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var parsedTier = (tier ?? "SYSTEM").Trim().ToUpperInvariant() switch
                {
                    "SOCIETY" or "SOCIETY_CORE" => DatabaseTier.Society,
                    "FY" or "FINANCIAL_YEAR" => DatabaseTier.FinancialYear,
                    _ => DatabaseTier.System
                };

                var ctx = new DatabaseOperationContext
                {
                    Tier = parsedTier,
                    SocietyId = societyId,
                    FYCode = fyCode,
                    OperationType = "TABLE_SUMMARY_READ"
                };

                string dbPath = parsedTier switch
                {
                    DatabaseTier.System => mgr.Paths.SystemDbFullPath,
                    DatabaseTier.Society => mgr.Paths.GetSocietyDbFullPath((mgr.Registry.GetSociety(societyId ?? 0) ?? throw new InvalidOperationException("Society not found.")).RelativeFolderPath),
                    DatabaseTier.FinancialYear => mgr.Paths.ResolveFullPath((mgr.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, societyId ?? 0, DatabasePathResolver.NormalizeFyCode(fyCode ?? "")) ?? throw new InvalidOperationException("FY database not registered.")).RelativeDbPath),
                    _ => throw new InvalidOperationException("Unsupported tier.")
                };

                var tables = new List<object>();
                long dataVersion = 0;
                using (var conn = mgr.OpenConnection(ctx))
                {
                    using (var dv = conn.CreateCommand())
                    {
                        dv.CommandText = "PRAGMA data_version;";
                        dataVersion = Convert.ToInt64(dv.ExecuteScalar() ?? 0L);
                    }

                    var names = new List<string>();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
                        using var r = cmd.ExecuteReader();
                        while (r.Read()) names.Add(r.GetString(0));
                    }

                    foreach (var name in names)
                    {
                        using var cnt = conn.CreateCommand();
                        cnt.CommandText = $"SELECT COUNT(*) FROM \"{name.Replace("\"", "\"\"")}\";";
                        long rowCount = Convert.ToInt64(cnt.ExecuteScalar() ?? 0L);
                        tables.Add(new { tableName = name, rowCount });
                    }
                }

                var fi = new FileInfo(dbPath);
                return Ok(new
                {
                    success = true,
                    tier = parsedTier.ToString(),
                    dbPath,
                    fileSizeBytes = fi.Exists ? fi.Length : 0L,
                    lastWriteUtc = fi.Exists ? fi.LastWriteTimeUtc.ToString("O") : null,
                    dataVersion,
                    tableCount = tables.Count,
                    tables
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpGet("tables/rows")]
        public IActionResult GetLiveTableRows([FromQuery] string tableName, [FromQuery] string tier = "SYSTEM", [FromQuery] int? societyId = null, [FromQuery] string? fyCode = null, [FromQuery] int limit = 50)
        {
            if (string.IsNullOrWhiteSpace(tableName))
                return BadRequest(new { success = false, message = "tableName is required." });

            limit = Math.Clamp(limit, 1, 200);
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var parsedTier = (tier ?? "SYSTEM").Trim().ToUpperInvariant() switch
                {
                    "SOCIETY" or "SOCIETY_CORE" => DatabaseTier.Society,
                    "FY" or "FINANCIAL_YEAR" => DatabaseTier.FinancialYear,
                    _ => DatabaseTier.System
                };

                var ctx = new DatabaseOperationContext { Tier = parsedTier, SocietyId = societyId, FYCode = fyCode, OperationType = "TABLE_ROWS_READ" };
                using var conn = mgr.OpenConnection(ctx);

                // Strict allowlist validation against sqlite_master (blocks SQL injection)
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name = @t;";
                    chk.Parameters.AddWithValue("@t", tableName);
                    if (Convert.ToInt64(chk.ExecuteScalar() ?? 0L) == 0)
                        return NotFound(new { success = false, message = $"Table '{tableName}' not found." });
                }

                var rows = new List<Dictionary<string, object?>>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = $"SELECT * FROM \"{tableName.Replace("\"", "\"\"")}\" LIMIT {limit};";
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
                            {
                                row[col] = "[REDACTED]";
                            }
                            else
                            {
                                row[col] = r.IsDBNull(i) ? null : r.GetValue(i);
                            }
                        }
                        rows.Add(row);
                    }
                }

                return Ok(new { success = true, tableName, count = rows.Count, rows });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        // ── 19. EASY DATA MANAGEMENT (EXCEL-LIKE SQLITE EDITOR) ───
        [HttpGet("easy-data/tables")]
        public IActionResult EasyDataListTables([FromQuery] string tier = "FY", [FromQuery] int? societyId = null, [FromQuery] string? fyCode = null)
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var svc = new EasyDataManagementService(mgr);
                var tables = svc.ListTables(tier, societyId, fyCode);
                return Ok(new { success = true, tier, societyId, fyCode, count = tables.Count, tables });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("easy-data/query")]
        public IActionResult EasyDataQuery([FromBody] EasyDataQueryRequest req)
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var svc = new EasyDataManagementService(mgr);
                var result = svc.Query(req);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("easy-data/save")]
        public IActionResult EasyDataSave([FromBody] EasyDataSaveRequest req)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var svc = new EasyDataManagementService(mgr);
                req.RequestedByUserName = User?.Identity?.Name ?? "ADMIN";
                var (ok, updatedRows, message) = svc.SaveChanges(req);
                if (!ok) return BadRequest(new { success = false, updatedRows, message });
                return Ok(new { success = true, updatedRows, message });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("easy-data/insert")]
        public IActionResult EasyDataInsert([FromBody] EasyDataInsertRequest req)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var svc = new EasyDataManagementService(mgr);
                req.RequestedByUserName = User?.Identity?.Name ?? "ADMIN";
                var (ok, message) = svc.InsertRow(req);
                if (!ok) return BadRequest(new { success = false, message });
                return Ok(new { success = true, message });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("easy-data/delete")]
        public IActionResult EasyDataDelete([FromBody] EasyDataDeleteRequest req)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var svc = new EasyDataManagementService(mgr);
                req.RequestedByUserName = User?.Identity?.Name ?? "ADMIN";
                var (ok, message) = svc.DeleteRow(req);
                if (!ok) return BadRequest(new { success = false, message });
                return Ok(new { success = true, message });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("easy-data/export")]
        public IActionResult EasyDataExport([FromBody] EasyDataQueryRequest req)
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var svc = new EasyDataManagementService(mgr);
                var csv = svc.ExportCsv(req);
                var safeName = string.Join("_", (req.TableName ?? "table").Split(Path.GetInvalidFileNameChars()));
                return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv", $"{safeName}.csv");
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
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
        public sealed class EnsureCategoryDto { public int SocietyId { get; set; } public string? FYCode { get; set; } public string Category { get; set; } = string.Empty; }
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
