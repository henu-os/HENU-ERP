// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — SqliteConnectionFactory
// Location: Backend/Database/Local/SqliteConnectionFactory.cs
// SQLite connection provider implementation for local / offline mode
// Ensures PRAGMA foreign_keys = ON on all opened connections.
// ═══════════════════════════════════════════════════════════

using System;
using System.Data.Common;
using System.IO;
using Microsoft.Data.Sqlite;

namespace JeevikaERP
{
    public class SqliteConnectionFactory : IDbConnectionFactory
    {
        private readonly string _connectionString;
        private readonly bool _allowCreate;
        private readonly string _journalMode;
        private readonly string _synchronousMode;
        private readonly int _busyTimeoutMs;

        public SqliteConnectionFactory(
            string connectionString,
            bool allowCreate = true,
            string journalMode = "WAL",
            string synchronousMode = "NORMAL",
            int busyTimeoutMs = 5000)
        {
            _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
            _allowCreate = allowCreate;
            _journalMode = NormalizeJournalMode(journalMode);
            _synchronousMode = NormalizeSynchronousMode(synchronousMode);
            _busyTimeoutMs = busyTimeoutMs > 0 ? busyTimeoutMs : 5000;
            if (_allowCreate)
            {
                EnsureDirectoryExists(_connectionString);
            }
        }

        private static string NormalizeJournalMode(string? mode) =>
            (mode ?? "WAL").Trim().ToUpperInvariant() switch
            {
                "WAL" => "WAL",
                "DELETE" => "DELETE",
                "TRUNCATE" => "TRUNCATE",
                "PERSIST" => "PERSIST",
                "MEMORY" => "MEMORY",
                "OFF" => "OFF",
                _ => "WAL"
            };

        private static string NormalizeSynchronousMode(string? mode) =>
            (mode ?? "NORMAL").Trim().ToUpperInvariant() switch
            {
                "OFF" => "OFF",
                "NORMAL" => "NORMAL",
                "FULL" => "FULL",
                "EXTRA" => "EXTRA",
                _ => "NORMAL"
            };

        public string ProviderName => "SQLite";

        public DbConnection CreateConnection()
        {
            var builder = new SqliteConnectionStringBuilder(_connectionString);
            if (!_allowCreate && builder.DataSource != ":memory:")
            {
                builder.Mode = SqliteOpenMode.ReadWrite;
            }
            return new SqliteConnection(builder.ConnectionString);
        }

        public DbConnection CreateOpenConnection()
        {
            var conn = (SqliteConnection)CreateConnection();
            conn.Open();

            // Enable foreign key enforcement and apply configured SQLite operational PRAGMAs
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"PRAGMA foreign_keys = ON; PRAGMA journal_mode = {_journalMode}; PRAGMA synchronous = {_synchronousMode}; PRAGMA busy_timeout = {_busyTimeoutMs};";
                cmd.ExecuteNonQuery();
            }

            return conn;
        }

        public SqliteConnection CreateOpenSqliteConnection()
        {
            return (SqliteConnection)CreateOpenConnection();
        }

        private static void EnsureDirectoryExists(string connectionString)
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder(connectionString);
                var dataSource = builder.DataSource;
                if (!string.IsNullOrWhiteSpace(dataSource) && dataSource != ":memory:")
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(dataSource));
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                }
            }
            catch
            {
                // In-memory or invalid path handled during Open()
            }
        }
    }
}
