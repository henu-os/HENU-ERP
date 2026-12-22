using System;
using System.Collections.Concurrent;
using System.IO;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Central Database Foundation Engine orchestrating System, Society, and Financial-Year SQLite databases.
    /// </summary>
    public sealed class DatabaseManager : IDisposable
    {
        private readonly object _lifecycleLock = new();
        private readonly ConcurrentDictionary<string, SqliteConnectionFactory> _factoryPool = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, bool> _validatedPaths = new(StringComparer.OrdinalIgnoreCase);

        private readonly DatabasePathResolver _paths;
        private readonly DatabaseConfigurationService _configService;
        private readonly StorageConfiguration _storageConfig;
        private readonly DatabaseVersionManager _versionManager;
        private readonly DatabaseHealthService _healthService;
        private readonly DatabaseTransactionManager _txManager;
        private readonly DatabaseLockService _lockService;
        private readonly DatabaseContextService _contextService;
        private readonly DatabaseInitializationService _initService;

        private SqliteConnectionFactory? _systemFactory;
        private DatabaseRegistry? _registry;
        private SocietyDatabaseManager? _societyManager;
        private FinancialYearDatabaseManager? _fyManager;

        public int? ActiveSocietyId { get; private set; }
        public string? ActiveFYCode { get; private set; }
        public bool IsInitialized { get; private set; }
        public bool IsShutDown { get; private set; }

        public DatabaseManager(string dataRootPath, string migrationsRootPath, DatabaseConfigurationService? configService = null)
        {
            _paths = new DatabasePathResolver(dataRootPath, migrationsRootPath);
            _configService = configService ?? new DatabaseConfigurationService();
            _storageConfig = _configService.LoadOrCreateDefault();
            _versionManager = new DatabaseVersionManager(_paths);
            _healthService = new DatabaseHealthService();
            _txManager = new DatabaseTransactionManager();
            _lockService = new DatabaseLockService();
            _contextService = new DatabaseContextService();
            _initService = new DatabaseInitializationService(_versionManager, _healthService);
        }

        private SqliteConnectionFactory CreateConfiguredFactory(string fullPath, bool allowCreate = false) =>
            new(
                $"Data Source={fullPath};",
                allowCreate: allowCreate,
                journalMode: _storageConfig.JournalMode,
                synchronousMode: _storageConfig.SynchronousMode,
                busyTimeoutMs: _storageConfig.BusyTimeoutMs);

        public DatabasePathResolver Paths => _paths;
        public DatabaseHealthService Health => _healthService;
        public DatabaseTransactionManager Transactions => _txManager;
        public DatabaseLockService Locks => _lockService;
        public DatabaseContextService ContextService => _contextService;
        public DatabaseInitializationService Initializer => _initService;
        public DatabaseRegistry Registry => _registry ?? throw new InvalidOperationException("DatabaseManager is not initialized.");

        public void InitializeSystemDatabase()
        {
            lock (_lifecycleLock)
            {
                _paths.EnsureSystemDirectories();
                var sysPath = _paths.SystemDbFullPath;
                var initRes = _initService.InitializeAndVerifyReady(sysPath, DatabaseTier.System);
                if (!initRes.IsReady)
                    throw new InvalidOperationException($"Global database failed 6-step READY verification: {initRes.ErrorMessage}");

                var sysFactory = CreateConfiguredFactory(sysPath, allowCreate: false);
                _systemFactory = sysFactory;
                _factoryPool[_paths.SystemDbRelativePath] = sysFactory;
                _validatedPaths[_paths.SystemDbRelativePath] = true;

                _registry = new DatabaseRegistry(sysFactory);
                var dbId = _registry.RegisterDatabase(null, null, DatabaseTier.System, _paths.SystemDbRelativePath, initRes.SchemaVersion, "INITIALIZING");
                _registry.MarkDatabaseReady(dbId);

                _societyManager = new SocietyDatabaseManager(_paths, _versionManager, _registry, _initService);
                _fyManager = new FinancialYearDatabaseManager(_paths, _versionManager, _registry, _initService);

                IsInitialized = true;
                IsShutDown = false;
            }
        }

        public (int SocietyId, string SocietyUid, string RelativeFolderPath) RegisterAndInitializeSociety(
            string societyCode, string societyName, string? regNo = null)
        {
            EnsureReady();
            return _societyManager!.InitializeSocietyDatabase(societyCode, societyName, regNo);
        }

        public (int FYId, string FYUid, string NormalizedFyCode, string RelativeDbPath) CreateFinancialYearDatabase(
            int societyId, string fyCode, string fyLabel, string fyStart, string fyEnd, bool setActive = true)
        {
            EnsureReady();
            return _fyManager!.CreateFinancialYearDatabase(societyId, fyCode, fyLabel, fyStart, fyEnd, setActive);
        }

        public int EnsureExistingSocietyStructure(int societyId)
        {
            EnsureReady();
            return _societyManager!.EnsureExistingSocietyStructure(societyId);
        }

        public int EnsureExistingFinancialYearStructure(int societyId, string fyCode)
        {
            EnsureReady();
            return _fyManager!.EnsureExistingFinancialYearStructure(societyId, fyCode);
        }

        /// <summary>
        /// Safely reconciles directory structures for all existing SQLite-registered societies and
        /// financial years without depending on PostgreSQL. Never recreates missing databases,
        /// never deletes unknown files, and reports invalid/orphan registry entries without altering them.
        /// </summary>
        public (int SocietiesChecked, int FinancialYearsChecked, int DirectoriesEnsured, List<string> Conflicts) ReconcileRegisteredStructures()
        {
            EnsureReady();
            int societiesChecked = 0;
            int fysChecked = 0;
            int dirsEnsured = 0;
            var conflicts = new List<string>();

            foreach (var soc in _registry!.ListSocieties())
            {
                if (string.IsNullOrWhiteSpace(soc.SocietyCode) || string.IsNullOrWhiteSpace(soc.RelativeFolderPath))
                {
                    conflicts.Add($"Invalid SocietyRegistry entry id={soc.SocietyId}: empty SocietyCode or RelativeFolderPath (skipped without modifying registry).");
                    continue;
                }

                var socDbFull = _paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                if (!File.Exists(socDbFull))
                {
                    conflicts.Add($"Orphan SocietyRegistry entry id={soc.SocietyId} ('{soc.SocietyCode}'): missing '{_paths.GetSocietyDbRelativePath(soc.RelativeFolderPath)}' (skipped without recreating DB).");
                    continue;
                }

                societiesChecked++;
                dirsEnsured += EnsureExistingSocietyStructure(soc.SocietyId);

                try
                {
                    using var socConn = OpenConnection(new DatabaseOperationContext
                    {
                        Tier = DatabaseTier.Society,
                        SocietyId = soc.SocietyId,
                        OperationType = "STRUCTURE_RECONCILE"
                    });
                    var fyRows = new List<(string FyCode, string RelDbPath)>();
                    using (var cmd = socConn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT FYCode, RelativeDbPath FROM FinancialYearIndex ORDER BY FYStart;";
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                        {
                            var fyCode = r.IsDBNull(0) ? string.Empty : r.GetString(0).Trim();
                            var relPath = r.IsDBNull(1) ? string.Empty : r.GetString(1).Trim();
                            fyRows.Add((fyCode, relPath));
                        }
                    }

                    foreach (var (fyCode, relDbPath) in fyRows)
                    {
                        if (string.IsNullOrWhiteSpace(fyCode) || string.IsNullOrWhiteSpace(relDbPath))
                        {
                            conflicts.Add($"Invalid FinancialYearIndex entry in society '{soc.SocietyCode}': empty FYCode or RelativeDbPath (skipped).");
                            continue;
                        }

                        var fyFull = _paths.ResolveFullPath(relDbPath);
                        if (!File.Exists(fyFull))
                        {
                            conflicts.Add($"Missing FY DB for society '{soc.SocietyCode}', FY '{fyCode}': '{relDbPath}' (skipped without recreating DB).");
                            continue;
                        }

                        fysChecked++;
                        dirsEnsured += EnsureExistingFinancialYearStructure(soc.SocietyId, fyCode);
                    }
                }
                catch (Exception ex)
                {
                    conflicts.Add($"Error reconciling society '{soc.SocietyCode}': {ex.Message}");
                }
            }

            return (societiesChecked, fysChecked, dirsEnsured, conflicts);
        }

        public void SwitchSociety(int societyId)
        {
            EnsureReady();
            var entry = _registry!.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} is not registered.");

            var fullPath = _paths.GetSocietyDbFullPath(entry.RelativeFolderPath);
            var health = _healthService.ValidateRegisteredDatabaseFile(fullPath);
            if (!health.IsHealthy)
                throw new FileNotFoundException(health.ErrorMessage, fullPath);

            _healthService.ValidateSocietyIdentity(fullPath, entry.SocietyUid);

            lock (_lifecycleLock)
            {
                ActiveSocietyId = societyId;
                ActiveFYCode = null;
            }
        }

        public void SwitchFinancialYear(int societyId, string fyCode)
        {
            EnsureReady();
            var normFy = DatabasePathResolver.NormalizeFyCode(fyCode);
            var socEntry = _registry!.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} is not registered.");
            var dbEntry = _registry.GetDatabaseEntry(DatabaseTier.FinancialYear, societyId, normFy)
                ?? throw new InvalidOperationException($"Financial year '{normFy}' is not registered for society {societyId}.");

            var fullFyPath = _paths.ResolveFullPath(dbEntry.RelativeDbPath);
            var health = _healthService.ValidateRegisteredDatabaseFile(fullFyPath);
            if (!health.IsHealthy)
                throw new FileNotFoundException(health.ErrorMessage, fullFyPath);

            _healthService.ValidateFinancialYearIdentity(fullFyPath, socEntry.SocietyUid, normFy);

            lock (_lifecycleLock)
            {
                ActiveSocietyId = societyId;
                ActiveFYCode = normFy;
            }
        }

        /// <summary>
        /// Opens a connection using the current request-scoped AsyncLocal context (never mutable singleton state).
        /// Throws DatabaseContextException if no context is active or tier does not match.
        /// </summary>
        public SqliteConnection OpenRequestScopedConnection(DatabaseTier expectedTier)
        {
            var ctx = _contextService.RequireContext(expectedTier);
            return OpenConnection(ctx);
        }

        /// <summary>
        /// Opens a pooled, validated SQLite connection for the requested context.
        /// Full PRAGMA integrity_check and identity validation run once per database path
        /// (on first open, switch, or explicit maintenance check) instead of on every query.
        /// Never creates a blank file if a registered Society/FY database is missing.
        /// </summary>
        public SqliteConnection OpenConnection(DatabaseOperationContext context)
        {
            EnsureReady();
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.Validate();

            if (context.Tier == DatabaseTier.System)
            {
                return _systemFactory!.CreateOpenSqliteConnection();
            }

            if (context.Tier == DatabaseTier.Society)
            {
                var soc = _registry!.GetSociety(context.SocietyId!.Value)
                    ?? throw new InvalidOperationException($"Society {context.SocietyId} is not registered.");
                var relPath = _paths.GetSocietyDbRelativePath(soc.RelativeFolderPath);
                var fullPath = _paths.ResolveFullPath(relPath);

                if (!File.Exists(fullPath))
                    throw new FileNotFoundException($"Registered society database file is missing: {fullPath}", fullPath);

                if (!_validatedPaths.ContainsKey(relPath))
                {
                    var health = _healthService.ValidateRegisteredDatabaseFile(fullPath);
                    if (!health.IsHealthy)
                        throw new InvalidOperationException(health.ErrorMessage);
                    _healthService.ValidateSocietyIdentity(fullPath, soc.SocietyUid);
                    _validatedPaths[relPath] = true;
                }

                var factory = _factoryPool.GetOrAdd(relPath, _ => CreateConfiguredFactory(fullPath, allowCreate: false));
                return factory.CreateOpenSqliteConnection();
            }

            // FinancialYear tier
            var normFy = DatabasePathResolver.NormalizeFyCode(context.FYCode!);
            var socEntry = _registry!.GetSociety(context.SocietyId!.Value)
                ?? throw new InvalidOperationException($"Society {context.SocietyId} is not registered.");
            var dbEntry = _registry.GetDatabaseEntry(DatabaseTier.FinancialYear, context.SocietyId.Value, normFy)
                ?? throw new InvalidOperationException($"FY '{normFy}' not registered for society {context.SocietyId}.");

            var fyFullPath = _paths.ResolveFullPath(dbEntry.RelativeDbPath);
            if (!File.Exists(fyFullPath))
                throw new FileNotFoundException($"Registered financial-year database file is missing: {fyFullPath}", fyFullPath);

            if (!_validatedPaths.ContainsKey(dbEntry.RelativeDbPath))
            {
                var fyHealth = _healthService.ValidateRegisteredDatabaseFile(fyFullPath);
                if (!fyHealth.IsHealthy)
                    throw new InvalidOperationException(fyHealth.ErrorMessage);
                _healthService.ValidateFinancialYearIdentity(fyFullPath, socEntry.SocietyUid, normFy);
                _validatedPaths[dbEntry.RelativeDbPath] = true;
            }

            var fyFactory = _factoryPool.GetOrAdd(dbEntry.RelativeDbPath, _ => CreateConfiguredFactory(fyFullPath, allowCreate: false));
            return fyFactory.CreateOpenSqliteConnection();
        }

        /// <summary>
        /// Checks and applies pending migrations across Global, all registered Society Core,
        /// and all registered Financial Year databases. Returns a summary of checked/updated DBs.
        /// </summary>
        public (int Checked, int Updated, List<string> Errors) MigrateAllRegisteredDatabases()
        {
            EnsureReady();
            int checkedCount = 0;
            int updatedCount = 0;
            var errors = new List<string>();

            // 1. System DB
            try
            {
                checkedCount++;
                var sysRes = _versionManager.ApplyMigrations(_systemFactory!, DatabaseTier.System);
                if (!sysRes.Success) errors.Add($"global.sqlite: {sysRes.ErrorMessage}");
                else if (sysRes.AppliedCount > 0) updatedCount++;
            }
            catch (Exception ex) { errors.Add($"global.sqlite: {ex.Message}"); }

            // 2. Society & FY DBs
            foreach (var soc in _registry!.ListSocieties())
            {
                var socRel = _paths.GetSocietyDbRelativePath(soc.RelativeFolderPath);
                var socFull = _paths.ResolveFullPath(socRel);
                if (!File.Exists(socFull))
                {
                    errors.Add($"Society {soc.SocietyCode}: missing {socRel}");
                    continue;
                }

                try
                {
                    checkedCount++;
                    var socFactory = _factoryPool.GetOrAdd(socRel, _ => CreateConfiguredFactory(socFull, allowCreate: false));
                    var socMig = _versionManager.ApplyMigrations(socFactory, DatabaseTier.Society);
                    if (!socMig.Success) errors.Add($"Society {soc.SocietyCode}: {socMig.ErrorMessage}");
                    else if (socMig.AppliedCount > 0) updatedCount++;

                    var socVer = _versionManager.GetCurrentSchemaVersion(socFactory);
                    var socDbEntry = _registry.GetDatabaseEntry(DatabaseTier.Society, soc.SocietyId, null);
                    if (socDbEntry != null)
                        _registry.RegisterDatabase(soc.SocietyId, null, DatabaseTier.Society, socDbEntry.RelativeDbPath, socVer, "READY");

                    using var sConn = socFactory.CreateOpenSqliteConnection();
                    using var fyCmd = sConn.CreateCommand();
                    fyCmd.CommandText = "SELECT FYCode, RelativeDbPath FROM FinancialYearIndex;";
                    var fyRows = new List<(string FyCode, string RelPath)>();
                    using (var r = fyCmd.ExecuteReader())
                    {
                        while (r.Read()) fyRows.Add((r.GetString(0), r.GetString(1)));
                    }

                    foreach (var (fyCode, relFy) in fyRows)
                    {
                        var fyFull = _paths.ResolveFullPath(relFy);
                        if (!File.Exists(fyFull))
                        {
                            errors.Add($"Society {soc.SocietyCode} / {fyCode}: missing {relFy}");
                            continue;
                        }
                        try
                        {
                            checkedCount++;
                            var fyFactory = _factoryPool.GetOrAdd(relFy, _ => CreateConfiguredFactory(fyFull, allowCreate: false));
                            var fyMig = _versionManager.ApplyMigrations(fyFactory, DatabaseTier.FinancialYear);
                            if (!fyMig.Success) errors.Add($"{soc.SocietyCode}/{fyCode}: {fyMig.ErrorMessage}");
                            else if (fyMig.AppliedCount > 0) updatedCount++;

                            var fyVer = _versionManager.GetCurrentSchemaVersion(fyFactory);
                            _registry.RegisterDatabase(soc.SocietyId, fyCode, DatabaseTier.FinancialYear, relFy, fyVer, "READY");
                        }
                        catch (Exception ex) { errors.Add($"{soc.SocietyCode}/{fyCode}: {ex.Message}"); }
                    }
                }
                catch (Exception ex) { errors.Add($"Society {soc.SocietyCode}: {ex.Message}"); }
            }

            return (checkedCount, updatedCount, errors);
        }

        /// <summary>
        /// Ensures a BCrypt-hashed default admin user exists in global.sqlite SoftUser table.
        /// Never overwrites an existing user's password.
        /// </summary>
        public void EnsureDefaultAdminUser(string userName, string password)
        {
            EnsureReady();
            var normalized = (userName ?? "ADMIN").Trim().ToUpperInvariant();
            using var conn = _systemFactory!.CreateOpenSqliteConnection();
            using var check = conn.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM SoftUser WHERE UPPER(UserName) = @uname AND IsDeleted = 0;";
            check.Parameters.AddWithValue("@uname", normalized);
            var exists = Convert.ToInt64(check.ExecuteScalar() ?? 0) > 0;
            if (exists) return;

            var hash = BCrypt.Net.BCrypt.HashPassword(password);
            using var roleCmd = conn.CreateCommand();
            roleCmd.CommandText = "SELECT RoleId FROM SysRole WHERE RoleCode = 'SUPER_ADMIN' LIMIT 1;";
            var roleIdObj = roleCmd.ExecuteScalar();
            var roleId = roleIdObj == null || roleIdObj == DBNull.Value ? (object)DBNull.Value : Convert.ToInt32(roleIdObj);

            using var ins = conn.CreateCommand();
            ins.CommandText = @"
                INSERT INTO SoftUser (UserUid, UserName, PasswordHash, UserType, UserLevel, Role, RoleId, IsActive, IsDeleted)
                VALUES (@uid, @uname, @hash, 'ADMIN', '9', 'SUPER_ADMIN', @rid, 1, 0);";
            ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            ins.Parameters.AddWithValue("@uname", normalized);
            ins.Parameters.AddWithValue("@hash", hash);
            ins.Parameters.AddWithValue("@rid", roleId);
            ins.ExecuteNonQuery();
        }

        /// <summary>
        /// Explicit maintenance integrity verification (scheduled / on-demand), bypassing the validation cache.
        /// </summary>
        public DatabaseHealthReport RunMaintenanceIntegrityCheck(string relativeDbPath)
        {
            EnsureReady();
            var fullPath = _paths.ResolveFullPath(relativeDbPath);
            var report = _healthService.ValidateRegisteredDatabaseFile(fullPath);
            _validatedPaths[relativeDbPath] = report.IsHealthy;
            return report;
        }

        /// <summary>
        /// Flushes WAL checkpoints and releases pooled SQLite connections for a society folder
        /// so its directory can be moved or archived cleanly on Windows.
        /// </summary>
        public void ReleaseSocietyConnections(string relativeFolderPath)
        {
            if (string.IsNullOrWhiteSpace(relativeFolderPath)) return;
            var prefix = relativeFolderPath.Replace('\\', '/').TrimEnd('/') + "/";
            lock (_lifecycleLock)
            {
                foreach (var key in _factoryPool.Keys)
                {
                    var normKey = key.Replace('\\', '/');
                    if (normKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (_factoryPool.TryRemove(key, out var factory))
                        {
                            try
                            {
                                using var conn = factory.CreateOpenSqliteConnection();
                                using var cmd = conn.CreateCommand();
                                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                                cmd.ExecuteNonQuery();
                            }
                            catch
                            {
                                // Best-effort WAL flush before folder move
                            }
                        }
                        _validatedPaths.TryRemove(key, out _);
                    }
                }
                SqliteConnection.ClearAllPools();
            }
        }

        public void ShutdownSafely()
        {
            lock (_lifecycleLock)
            {
                foreach (var kvp in _factoryPool)
                {
                    try
                    {
                        using var conn = kvp.Value.CreateOpenSqliteConnection();
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                        cmd.ExecuteNonQuery();
                    }
                    catch
                    {
                        // Best-effort checkpoint during shutdown
                    }
                }

                SqliteConnection.ClearAllPools();
                _factoryPool.Clear();
                _validatedPaths.Clear();
                _systemFactory = null;
                IsInitialized = false;
                IsShutDown = true;
            }
        }

        private void EnsureReady()
        {
            if (!IsInitialized || IsShutDown)
                throw new InvalidOperationException("DatabaseManager is not initialized or has been shut down.");
        }

        public void Dispose() => ShutdownSafely();
    }
}
