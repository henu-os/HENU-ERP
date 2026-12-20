using System;
using System.Linq;
using JeevikaERP.Database.Migrations;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Wraps MigrationRunner for each tier (System, Society, FinancialYear)
    /// and reports current schema version.
    /// </summary>
    public sealed class DatabaseVersionManager
    {
        private readonly DatabasePathResolver _paths;

        public DatabaseVersionManager(DatabasePathResolver paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }

        public MigrationResult ApplyMigrations(IDbConnectionFactory factory, DatabaseTier tier)
        {
            var migDir = _paths.GetMigrationsDirectory(tier);
            var options = new MigrationOptions
            {
                PreMigrationBackupDirectory = System.IO.Path.Combine(_paths.RootPath, "System", "Backups", "Pre_Migration"),
                // Existing client 3-tier SQLite DBs from earlier releases may have older checksums
                // (or CRLF/LF differences) for already-applied migrations; never block startup on them.
                VerifyAppliedChecksums = false
            };
            var runner = new MigrationRunner(factory, migDir, options);
            return runner.Execute();
        }

        public int GetCurrentSchemaVersion(IDbConnectionFactory factory)
        {
            using var conn = factory.CreateOpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
            var result = cmd.ExecuteScalar();
            return result == null || result == DBNull.Value ? 0 : Convert.ToInt32(result);
        }
    }
}
