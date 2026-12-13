using System;
using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    public sealed class DatabaseHealthReport
    {
        public bool IsHealthy { get; set; }
        public bool Exists { get; set; }
        public bool IsValidSqliteFormat { get; set; }
        public bool IntegrityPassed { get; set; }
        public bool ForeignKeysEnabled { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Validates database file existence, SQLite header magic bytes, PRAGMA integrity_check,
    /// foreign-key enforcement, and database identity before opening.
    /// </summary>
    public sealed class DatabaseHealthService
    {
        private static readonly byte[] SqliteMagic = Encoding.ASCII.GetBytes("SQLite format 3\0");

        public DatabaseHealthReport ValidateRegisteredDatabaseFile(string fullDbPath)
        {
            var report = new DatabaseHealthReport();

            if (!File.Exists(fullDbPath))
            {
                report.IsHealthy = false;
                report.Exists = false;
                report.ErrorMessage = $"Registered database file is missing: {fullDbPath}";
                return report;
            }
            report.Exists = true;

            if (!HasValidSqliteHeader(fullDbPath))
            {
                report.IsHealthy = false;
                report.IsValidSqliteFormat = false;
                report.ErrorMessage = $"File is not a valid SQLite database: {fullDbPath}";
                return report;
            }
            report.IsValidSqliteFormat = true;

            try
            {
                var factory = new SqliteConnectionFactory($"Data Source={fullDbPath};", allowCreate: false);
                using var conn = factory.CreateOpenSqliteConnection();

                using (var fkCmd = conn.CreateCommand())
                {
                    fkCmd.CommandText = "PRAGMA foreign_keys;";
                    var fkVal = Convert.ToInt32(fkCmd.ExecuteScalar() ?? 0);
                    report.ForeignKeysEnabled = fkVal == 1;
                }

                using (var intCmd = conn.CreateCommand())
                {
                    intCmd.CommandText = "PRAGMA integrity_check;";
                    var res = Convert.ToString(intCmd.ExecuteScalar());
                    report.IntegrityPassed = string.Equals(res, "ok", StringComparison.OrdinalIgnoreCase);
                    if (!report.IntegrityPassed)
                    {
                        report.IsHealthy = false;
                        report.ErrorMessage = $"SQLite integrity_check failed: {res}";
                        return report;
                    }
                }

                report.IsHealthy = report.IntegrityPassed && report.ForeignKeysEnabled;
                return report;
            }
            catch (Exception ex)
            {
                report.IsHealthy = false;
                report.ErrorMessage = $"Database validation error: {ex.Message}";
                return report;
            }
        }

        public void ValidateSocietyIdentity(string societyDbPath, string expectedSocietyUid)
        {
            var factory = new SqliteConnectionFactory($"Data Source={societyDbPath};", allowCreate: false);
            using var conn = factory.CreateOpenSqliteConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT SocietyUid FROM SocietyInfo LIMIT 1;";
            var actual = Convert.ToString(cmd.ExecuteScalar());
            if (!string.Equals(actual, expectedSocietyUid, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Society database identity mismatch. Expected '{expectedSocietyUid}', found '{actual}'.");
        }

        public void ValidateFinancialYearIdentity(string fyDbPath, string expectedSocietyUid, string expectedFyCode)
        {
            var factory = new SqliteConnectionFactory($"Data Source={fyDbPath};", allowCreate: false);
            using var conn = factory.CreateOpenSqliteConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT SocietyUid, FYCode FROM FYMetadata WHERE Id = 1 LIMIT 1;";
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                throw new InvalidDataException($"FYMetadata missing in {fyDbPath}.");

            var actualSoc = r.GetString(0);
            var actualFy = r.GetString(1);
            if (!string.Equals(actualSoc, expectedSocietyUid, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(actualFy, expectedFyCode, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"FY database identity mismatch. Expected ({expectedSocietyUid}, {expectedFyCode}), found ({actualSoc}, {actualFy}).");
            }
        }

        private static bool HasValidSqliteHeader(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length < 100) return false;
                var buffer = new byte[16];
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var read = fs.Read(buffer, 0, 16);
                if (read < 16) return false;
                for (int i = 0; i < 16; i++)
                {
                    if (buffer[i] != SqliteMagic[i]) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
