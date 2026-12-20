// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — MigrationRunner
// Executes versioned database migrations with deterministic ordering,
// SHA256 checksum validation, transaction isolation, and history tracking.
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace JeevikaERP.Database.Migrations
{
    public class MigrationResult
    {
        public bool Success { get; set; }
        public int AppliedCount { get; set; }
        public List<string> AppliedMigrations { get; set; } = new();
        public string? PreMigrationBackupPath { get; set; }
        public string? RecoveryGuidance { get; set; }
        public string? ErrorMessage { get; set; }
    }

    public class MigrationOptions
    {
        public string? PreMigrationBackupDirectory { get; set; }
        public bool VerifyAppliedChecksums { get; set; } = true;
        public int MinSupportedVersion { get; set; } = 1;
    }

    public class MigrationInfo
    {
        public int Version { get; set; }
        public string Name { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string Checksum { get; set; } = string.Empty;
        public string ScriptContent { get; set; } = string.Empty;
    }

    public class MigrationRunner
    {
        private readonly IDbConnectionFactory _connectionFactory;
        private readonly string _migrationsDirectory;
        private readonly MigrationOptions _options;

        public MigrationRunner(IDbConnectionFactory connectionFactory, string migrationsDirectory, MigrationOptions? options = null)
        {
            _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
            _migrationsDirectory = migrationsDirectory;
            _options = options ?? new MigrationOptions();
        }

        public MigrationResult Execute()
        {
            var result = new MigrationResult();

            try
            {
                if (!Directory.Exists(_migrationsDirectory))
                {
                    result.Success = true;
                    result.ErrorMessage = $"Migrations directory not found: {_migrationsDirectory}";
                    return result;
                }

                using var conn = _connectionFactory.CreateOpenConnection();

                // 1. Ensure schema_migrations table exists
                EnsureMigrationTable(conn);

                // 2. Fetch applied versions
                var appliedVersions = GetAppliedMigrations(conn);

                // 3. Discover migration files
                var availableMigrations = DiscoverMigrations(_migrationsDirectory);

                // 3a. Verify checksums of already-applied migrations
                if (_options.VerifyAppliedChecksums)
                {
                    foreach (var applied in appliedVersions)
                    {
                        var match = availableMigrations.FirstOrDefault(m => m.Version == applied.Key);
                        if (match != null &&
                            !string.Equals(match.Checksum, applied.Value, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ComputeSha256(match.ScriptContent.Replace("\r\n", "\n")), applied.Value, StringComparison.OrdinalIgnoreCase))
                        {
                            result.Success = false;
                            result.ErrorMessage = $"Migration checksum mismatch for V{match.Version}__{match.Name}. Already-applied migration was modified on disk.";
                            result.RecoveryGuidance = "Restore the original migration script or inspect schema_migrations before retrying.";
                            return result;
                        }
                    }
                }

                // 3b. Compatibility check
                if (appliedVersions.Count > 0 && appliedVersions.Keys.Max() < _options.MinSupportedVersion)
                {
                    result.Success = false;
                    result.ErrorMessage = $"Database schema version {appliedVersions.Keys.Max()} is below minimum supported version {_options.MinSupportedVersion}.";
                    result.RecoveryGuidance = "Upgrade using a compatible intermediate release or restore from a supported backup.";
                    return result;
                }

                var pendingMigrations = availableMigrations
                    .Where(m => !appliedVersions.ContainsKey(m.Version))
                    .OrderBy(m => m.Version)
                    .ToList();

                if (pendingMigrations.Count == 0)
                {
                    result.Success = true;
                    return result;
                }

                // 3c. Create pre-migration backup for SQLite before executing pending migrations
                if (_connectionFactory.ProviderName == "SQLite" &&
                    !string.IsNullOrWhiteSpace(_options.PreMigrationBackupDirectory) &&
                    appliedVersions.Count > 0)
                {
                    result.PreMigrationBackupPath = TryCreatePreMigrationBackup(conn, _options.PreMigrationBackupDirectory);
                }

                // 4. Apply each pending migration inside a transaction
                foreach (var migration in pendingMigrations)
                {
                    using var tx = conn.BeginTransaction();
                    try
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = migration.ScriptContent;
                        cmd.ExecuteNonQuery();

                        // Record migration history
                        using var recordCmd = conn.CreateCommand();
                        recordCmd.Transaction = tx;
                        recordCmd.CommandText = _connectionFactory.ProviderName == "PostgreSQL"
                            ? "INSERT INTO jeevika_erp.schema_migrations (version, name, checksum, applied_at) VALUES (@v, @n, @c, NOW()) ON CONFLICT (version) DO NOTHING;"
                            : "INSERT OR REPLACE INTO schema_migrations (version, name, checksum, applied_at, status) VALUES (@v, @n, @c, datetime('now'), 'APPLIED');";

                        var pV = recordCmd.CreateParameter();
                        pV.ParameterName = "@v";
                        pV.Value = migration.Version;
                        recordCmd.Parameters.Add(pV);

                        var pN = recordCmd.CreateParameter();
                        pN.ParameterName = "@n";
                        pN.Value = migration.Name;
                        recordCmd.Parameters.Add(pN);

                        var pC = recordCmd.CreateParameter();
                        pC.ParameterName = "@c";
                        pC.Value = migration.Checksum;
                        recordCmd.Parameters.Add(pC);

                        recordCmd.ExecuteNonQuery();

                        tx.Commit();
                        result.AppliedCount++;
                        result.AppliedMigrations.Add($"V{migration.Version}__{migration.Name}");
                    }
                    catch (Exception ex)
                    {
                        tx.Rollback();
                        result.Success = false;
                        result.ErrorMessage = $"Failed executing migration V{migration.Version}__{migration.Name}: {ex.Message}";
                        result.RecoveryGuidance = string.IsNullOrEmpty(result.PreMigrationBackupPath)
                            ? "Transaction rolled back cleanly; database remains at previous version."
                            : $"Transaction rolled back cleanly. Pre-migration backup available at: {result.PreMigrationBackupPath}";
                        return result;
                    }
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = $"Migration runner exception: {ex.Message}";
                return result;
            }
        }

        private void EnsureMigrationTable(DbConnection conn)
        {
            using var cmd = conn.CreateCommand();
            if (_connectionFactory.ProviderName == "PostgreSQL")
            {
                cmd.CommandText = @"
                    CREATE SCHEMA IF NOT EXISTS jeevika_erp;
                    CREATE TABLE IF NOT EXISTS jeevika_erp.schema_migrations (
                        version INT PRIMARY KEY,
                        name VARCHAR(255) NOT NULL,
                        checksum VARCHAR(64) NOT NULL,
                        applied_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                    );";
            }
            else
            {
                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        checksum TEXT NOT NULL,
                        applied_at TEXT NOT NULL DEFAULT (datetime('now')),
                        status TEXT NOT NULL DEFAULT 'APPLIED'
                    );";
            }
            cmd.ExecuteNonQuery();

            // Additive column guard for existing SQLite databases created before status column
            if (_connectionFactory.ProviderName != "PostgreSQL")
            {
                try
                {
                    using var infoCmd = conn.CreateCommand();
                    infoCmd.CommandText = "PRAGMA table_info(schema_migrations);";
                    bool hasStatus = false;
                    using (var r = infoCmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if (string.Equals(Convert.ToString(r["name"]), "status", StringComparison.OrdinalIgnoreCase))
                            {
                                hasStatus = true;
                                break;
                            }
                        }
                    }
                    if (!hasStatus)
                    {
                        using var alter = conn.CreateCommand();
                        alter.CommandText = "ALTER TABLE schema_migrations ADD COLUMN status TEXT NOT NULL DEFAULT 'APPLIED';";
                        alter.ExecuteNonQuery();
                    }
                }
                catch { }
            }
        }

        private static string? TryCreatePreMigrationBackup(DbConnection conn, string backupDir)
        {
            try
            {
                var dbPath = conn.DataSource;
                if (string.IsNullOrWhiteSpace(dbPath) || dbPath == ":memory:" || !File.Exists(dbPath))
                    return null;

                using (var cp = conn.CreateCommand())
                {
                    cp.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    cp.ExecuteNonQuery();
                }

                Directory.CreateDirectory(backupDir);
                var name = Path.GetFileNameWithoutExtension(dbPath);
                var dest = Path.Combine(backupDir, $"{name}_premig_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.sqlite");
                File.Copy(dbPath, dest, overwrite: true);
                return dest;
            }
            catch
            {
                return null;
            }
        }

        private Dictionary<int, string> GetAppliedMigrations(DbConnection conn)
        {
            var dict = new Dictionary<int, string>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = _connectionFactory.ProviderName == "PostgreSQL"
                ? "SELECT version, checksum FROM jeevika_erp.schema_migrations ORDER BY version ASC"
                : "SELECT version, checksum FROM schema_migrations ORDER BY version ASC";

            try
            {
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var ver = Convert.ToInt32(reader[0]);
                    var check = Convert.ToString(reader[1]) ?? string.Empty;
                    dict[ver] = check;
                }
            }
            catch
            {
                // Table may have just been created
            }

            return dict;
        }

        public static List<MigrationInfo> DiscoverMigrations(string directory)
        {
            var list = new List<MigrationInfo>();
            if (!Directory.Exists(directory)) return list;

            var files = Directory.GetFiles(directory, "*.sql");
            var regex = new Regex(@"^V(\d+)__(.+)\.sql$", RegexOptions.IgnoreCase);

            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                var match = regex.Match(fileName);
                if (!match.Success) continue;

                var version = int.Parse(match.Groups[1].Value);
                var name = match.Groups[2].Value;
                var content = File.ReadAllText(file);
                var checksum = ComputeSha256(content);

                list.Add(new MigrationInfo
                {
                    Version = version,
                    Name = name,
                    FilePath = file,
                    ScriptContent = content,
                    Checksum = checksum
                });
            }

            return list.OrderBy(m => m.Version).ToList();
        }

        private static string ComputeSha256(string raw)
        {
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            var sb = new StringBuilder();
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
