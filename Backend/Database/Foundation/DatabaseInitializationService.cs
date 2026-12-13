using System;
using System.IO;
using JeevikaERP.Database.Migrations;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    public sealed class InitializationVerificationResult
    {
        public bool IsReady { get; set; }
        public int SchemaVersion { get; set; }
        public bool FileCreated { get; set; }
        public bool SchemaInitialized { get; set; }
        public bool MigrationVerified { get; set; }
        public bool ForeignKeysVerified { get; set; }
        public bool IntegrityVerified { get; set; }
        public bool TestTransactionPassed { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Enforces disk-space checks and the 6-step READY verification gate before any database
    /// is marked READY in DatabaseRegistry.
    /// </summary>
    public sealed class DatabaseInitializationService
    {
        private readonly DatabaseVersionManager _versionManager;
        private readonly DatabaseHealthService _healthService;

        public DatabaseInitializationService(DatabaseVersionManager versionManager, DatabaseHealthService healthService)
        {
            _versionManager = versionManager ?? throw new ArgumentNullException(nameof(versionManager));
            _healthService = healthService ?? throw new ArgumentNullException(nameof(healthService));
        }

        public static void EnsureSufficientDiskSpace(string targetPath, long minRequiredBytes = 5L * 1024 * 1024)
        {
            var root = Path.GetPathRoot(Path.GetFullPath(targetPath));
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < minRequiredBytes)
            {
                throw new IOException($"Insufficient disk space on {root}. Available={drive.AvailableFreeSpace} bytes, Required>={minRequiredBytes} bytes.");
            }
        }

        public InitializationVerificationResult InitializeAndVerifyReady(string fullDbPath, DatabaseTier tier)
        {
            var res = new InitializationVerificationResult();
            try
            {
                EnsureSufficientDiskSpace(fullDbPath);

                // Step 1: Database file creation
                var factory = new SqliteConnectionFactory($"Data Source={fullDbPath};", allowCreate: true);
                using (var conn = factory.CreateOpenSqliteConnection()) { }
                res.FileCreated = File.Exists(fullDbPath);
                if (!res.FileCreated)
                    throw new IOException($"Database file was not created: {fullDbPath}");

                // Step 2: Schema initialization
                var migRes = _versionManager.ApplyMigrations(factory, tier);
                if (!migRes.Success)
                    throw new InvalidOperationException($"Schema initialization failed: {migRes.ErrorMessage}");
                res.SchemaInitialized = true;

                // Step 3: Migration verification
                res.SchemaVersion = _versionManager.GetCurrentSchemaVersion(factory);
                if (res.SchemaVersion < 1)
                    throw new InvalidOperationException("Migration verification failed: schema_migrations version < 1.");
                res.MigrationVerified = true;

                // Step 4 & 5: Foreign-key & Integrity verification
                var health = _healthService.ValidateRegisteredDatabaseFile(fullDbPath);
                res.ForeignKeysVerified = health.ForeignKeysEnabled;
                res.IntegrityVerified = health.IntegrityPassed;
                if (!health.IsHealthy || !health.ForeignKeysEnabled || !health.IntegrityPassed)
                    throw new InvalidDataException($"Integrity/FK verification failed: {health.ErrorMessage}");

                using (var conn = factory.CreateOpenSqliteConnection())
                {
                    using (var fkCheck = conn.CreateCommand())
                    {
                        fkCheck.CommandText = "PRAGMA foreign_key_check;";
                        using var r = fkCheck.ExecuteReader();
                        if (r.Read())
                            throw new InvalidDataException("PRAGMA foreign_key_check reported violations.");
                    }

                    // Step 6: Successful test transaction
                    using var tx = conn.BeginTransaction();
                    using (var testCmd = conn.CreateCommand())
                    {
                        testCmd.Transaction = tx;
                        testCmd.CommandText = "CREATE TEMP TABLE _ready_probe (Id INTEGER); INSERT INTO _ready_probe VALUES (1); DROP TABLE _ready_probe;";
                        testCmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                    res.TestTransactionPassed = true;
                }

                res.IsReady = res.FileCreated && res.SchemaInitialized && res.MigrationVerified &&
                              res.ForeignKeysVerified && res.IntegrityVerified && res.TestTransactionPassed;
                return res;
            }
            catch (Exception ex)
            {
                res.IsReady = false;
                res.ErrorMessage = ex.Message;
                return res;
            }
        }
    }
}
