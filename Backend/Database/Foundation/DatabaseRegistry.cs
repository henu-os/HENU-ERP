using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    public sealed class SocietyRegistryEntry
    {
        public int SocietyId { get; set; }
        public string SocietyUid { get; set; } = string.Empty;
        public string SocietyCode { get; set; } = string.Empty;
        public string SocietyName { get; set; } = string.Empty;
        public string RelativeFolderPath { get; set; } = string.Empty;
        public string Status { get; set; } = "ACTIVE";
    }

    public sealed class DatabaseRegistryEntry
    {
        public int DbId { get; set; }
        public string DbUid { get; set; } = string.Empty;
        public int? SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string DbTier { get; set; } = string.Empty;
        public string RelativeDbPath { get; set; } = string.Empty;
        public int SchemaVersion { get; set; }
        public bool IsEncrypted { get; set; }
        public string Status { get; set; } = "ACTIVE";
    }

    /// <summary>
    /// Manages SocietyRegistry and DatabaseRegistry inside system.sqlite.
    /// </summary>
    public sealed class DatabaseRegistry
    {
        private readonly SqliteConnectionFactory _systemFactory;

        public DatabaseRegistry(SqliteConnectionFactory systemFactory)
        {
            _systemFactory = systemFactory ?? throw new ArgumentNullException(nameof(systemFactory));
        }

        public int RegisterSociety(string societyUid, string societyCode, string societyName, string relativeFolderPath)
        {
            using var conn = _systemFactory.CreateOpenSqliteConnection();
            using var tx = conn.BeginTransaction();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocietyRegistry (SocietyUid, SocietyCode, SocietyName, RelativeFolderPath, Status, IsActive)
                    VALUES (@uid, @code, @name, @folder, 'ACTIVE', 1);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", societyUid);
                cmd.Parameters.AddWithValue("@code", societyCode);
                cmd.Parameters.AddWithValue("@name", societyName);
                cmd.Parameters.AddWithValue("@folder", relativeFolderPath);

                var id = Convert.ToInt32(cmd.ExecuteScalar());
                tx.Commit();
                return id;
            }
        }

        public int RegisterDatabase(int? societyId, string? fyCode, DatabaseTier tier, string relativeDbPath, int schemaVersion, string initialStatus = "INITIALIZING")
        {
            var tierName = tier switch
            {
                DatabaseTier.System => "SYSTEM",
                DatabaseTier.Society => "SOCIETY",
                DatabaseTier.FinancialYear => "FY",
                _ => throw new ArgumentOutOfRangeException(nameof(tier))
            };

            using var conn = _systemFactory.CreateOpenSqliteConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO DatabaseRegistry (DbUid, SocietyId, FYCode, DbTier, RelativeDbPath, SchemaVersion, Status)
                VALUES (@uid, @sid, @fy, @tier, @path, @ver, @st)
                ON CONFLICT(RelativeDbPath) DO UPDATE SET SchemaVersion = @ver, Status = @st;
                SELECT DbId FROM DatabaseRegistry WHERE RelativeDbPath = @path;";
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@sid", (object?)societyId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@fy", (object?)fyCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tier", tierName);
            cmd.Parameters.AddWithValue("@path", relativeDbPath);
            cmd.Parameters.AddWithValue("@ver", schemaVersion);
            cmd.Parameters.AddWithValue("@st", initialStatus);

            var id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
            return id;
        }

        public void MarkDatabaseReady(int dbId)
        {
            using var conn = _systemFactory.CreateOpenSqliteConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE DatabaseRegistry SET Status = 'READY', LastIntegrityCheckUtc = @ts WHERE DbId = @id;";
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("@id", dbId);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public SocietyRegistryEntry? GetSociety(int societyId)
        {
            using var conn = _systemFactory.CreateOpenSqliteConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT SocietyId, SocietyUid, SocietyCode, SocietyName, RelativeFolderPath, Status FROM SocietyRegistry WHERE SocietyId = @sid LIMIT 1;";
            cmd.Parameters.AddWithValue("@sid", societyId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new SocietyRegistryEntry
            {
                SocietyId = r.GetInt32(0),
                SocietyUid = r.GetString(1),
                SocietyCode = r.GetString(2),
                SocietyName = r.GetString(3),
                RelativeFolderPath = r.GetString(4),
                Status = r.GetString(5)
            };
        }

        public DatabaseRegistryEntry? GetDatabaseEntry(DatabaseTier tier, int? societyId, string? fyCode)
        {
            var tierName = tier switch
            {
                DatabaseTier.System => "SYSTEM",
                DatabaseTier.Society => "SOCIETY",
                DatabaseTier.FinancialYear => "FY",
                _ => throw new ArgumentOutOfRangeException(nameof(tier))
            };

            using var conn = _systemFactory.CreateOpenSqliteConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT DbId, DbUid, SocietyId, FYCode, DbTier, RelativeDbPath, SchemaVersion, IsEncrypted, Status
                FROM DatabaseRegistry
                WHERE DbTier = @tier
                  AND (@sid IS NULL OR SocietyId = @sid)
                  AND (@fy IS NULL OR FYCode = @fy)
                LIMIT 1;";
            cmd.Parameters.AddWithValue("@tier", tierName);
            cmd.Parameters.AddWithValue("@sid", (object?)societyId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@fy", (object?)fyCode ?? DBNull.Value);

            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new DatabaseRegistryEntry
            {
                DbId = r.GetInt32(0),
                DbUid = r.GetString(1),
                SocietyId = r.IsDBNull(2) ? null : r.GetInt32(2),
                FYCode = r.IsDBNull(3) ? null : r.GetString(3),
                DbTier = r.GetString(4),
                RelativeDbPath = r.GetString(5),
                SchemaVersion = r.GetInt32(6),
                IsEncrypted = r.GetInt32(7) == 1,
                Status = r.GetString(8)
            };
        }

        public List<SocietyRegistryEntry> ListSocieties()
        {
            var list = new List<SocietyRegistryEntry>();
            using var conn = _systemFactory.CreateOpenSqliteConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT SocietyId, SocietyUid, SocietyCode, SocietyName, RelativeFolderPath, Status FROM SocietyRegistry ORDER BY SocietyId;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SocietyRegistryEntry
                {
                    SocietyId = r.GetInt32(0),
                    SocietyUid = r.GetString(1),
                    SocietyCode = r.GetString(2),
                    SocietyName = r.GetString(3),
                    RelativeFolderPath = r.GetString(4),
                    Status = r.GetString(5)
                });
            }
            return list;
        }
    }
}
