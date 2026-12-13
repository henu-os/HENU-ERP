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

        private readonly DatabasePathResolver _paths;
        private readonly DatabaseConfigurationService _configService;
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
            _versionManager = new DatabaseVersionManager(_paths);
            _healthService = new DatabaseHealthService();
            _txManager = new DatabaseTransactionManager();
            _lockService = new DatabaseLockService();
            _contextService = new DatabaseContextService();
            _initService = new DatabaseInitializationService(_versionManager, _healthService);
        }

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

                var sysFactory = new SqliteConnectionFactory($"Data Source={sysPath};", allowCreate: false);
                _systemFactory = sysFactory;
                _factoryPool[_paths.SystemDbRelativePath] = sysFactory;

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
        /// Opens a validated SQLite connection for the requested context.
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

                var health = _healthService.ValidateRegisteredDatabaseFile(fullPath);
                if (!health.IsHealthy)
                    throw new InvalidOperationException(health.ErrorMessage);

                _healthService.ValidateSocietyIdentity(fullPath, soc.SocietyUid);
                var factory = _factoryPool.GetOrAdd(relPath, _ => new SqliteConnectionFactory($"Data Source={fullPath};", allowCreate: false));
                return factory.CreateOpenSqliteConnection();
            }

            // FinancialYear tier
            var normFy = DatabasePathResolver.NormalizeFyCode(context.FYCode!);
            var socEntry = _registry!.GetSociety(context.SocietyId!.Value)
                ?? throw new InvalidOperationException($"Society {context.SocietyId} is not registered.");
            var dbEntry = _registry.GetDatabaseEntry(DatabaseTier.FinancialYear, context.SocietyId.Value, normFy)
                ?? throw new InvalidOperationException($"FY '{normFy}' not registered for society {context.SocietyId}.");

            var fyFullPath = _paths.ResolveFullPath(dbEntry.RelativeDbPath);
            var fyHealth = _healthService.ValidateRegisteredDatabaseFile(fyFullPath);
            if (!fyHealth.IsHealthy)
                throw new InvalidOperationException(fyHealth.ErrorMessage);

            _healthService.ValidateFinancialYearIdentity(fyFullPath, socEntry.SocietyUid, normFy);
            var fyFactory = _factoryPool.GetOrAdd(dbEntry.RelativeDbPath, _ => new SqliteConnectionFactory($"Data Source={fyFullPath};", allowCreate: false));
            return fyFactory.CreateOpenSqliteConnection();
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
