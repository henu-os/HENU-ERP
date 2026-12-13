using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Creates and manages per-financial-year SQLite databases (FY_YYYY_YY.sqlite).
    /// </summary>
    public sealed class FinancialYearDatabaseManager
    {
        private readonly DatabasePathResolver _paths;
        private readonly DatabaseVersionManager _versions;
        private readonly DatabaseRegistry _registry;
        private readonly DatabaseInitializationService _initializer;

        public FinancialYearDatabaseManager(
            DatabasePathResolver paths,
            DatabaseVersionManager versions,
            DatabaseRegistry registry,
            DatabaseInitializationService? initializer = null)
        {
            _paths = paths;
            _versions = versions;
            _registry = registry;
            _initializer = initializer ?? new DatabaseInitializationService(versions, new DatabaseHealthService());
        }

        public (int FYId, string FYUid, string NormalizedFyCode, string RelativeDbPath) CreateFinancialYearDatabase(
            int societyId,
            string fyCode,
            string fyLabel,
            string fyStart,
            string fyEnd,
            bool setActive = true)
        {
            var socEntry = _registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} is not registered in global.sqlite.");

            if (!DateTime.TryParse(fyStart, out var startDt) || !DateTime.TryParse(fyEnd, out var endDt) || endDt <= startDt)
                throw new ArgumentException($"Invalid financial year date range: {fyStart} to {fyEnd}.");

            var normFy = DatabasePathResolver.NormalizeFyCode(fyCode);
            var fyUid = Guid.NewGuid().ToString("D");
            var dbUid = Guid.NewGuid().ToString("D");
            _paths.EnsureFinancialYearDirectories(socEntry.RelativeFolderPath, normFy);
            var relFyPath = _paths.GetFinancialYearDbRelativePath(socEntry.RelativeFolderPath, normFy);
            var fullFyPath = _paths.ResolveFullPath(relFyPath);

            if (File.Exists(fullFyPath))
                throw new InvalidOperationException($"Financial year database already exists: {fullFyPath}");

            // 6-step READY verification gate
            var initRes = _initializer.InitializeAndVerifyReady(fullFyPath, DatabaseTier.FinancialYear);
            if (!initRes.IsReady)
                throw new InvalidOperationException($"FY database failed 6-step READY verification: {initRes.ErrorMessage}");

            var fyFactory = new SqliteConnectionFactory($"Data Source={fullFyPath};", allowCreate: false);

            // Write FYMetadata & default TxNumberConfig inside FY DB
            using (var fyConn = fyFactory.CreateOpenSqliteConnection())
            using (var tx = fyConn.BeginTransaction())
            {
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT INTO FYMetadata (Id, SocietyUid, FYUid, DatabaseUid, FYCode, FYLabel, FYStart, FYEnd, SchemaVersion, MigrationVersion, Status, IsClosed, IsLocked)
                        VALUES (1, @suid, @fuid, @duid, @code, @label, @start, @end, @sver, @mver, 'OPEN', 0, 0);";
                    cmd.Parameters.AddWithValue("@suid", socEntry.SocietyUid);
                    cmd.Parameters.AddWithValue("@fuid", fyUid);
                    cmd.Parameters.AddWithValue("@duid", dbUid);
                    cmd.Parameters.AddWithValue("@code", normFy);
                    cmd.Parameters.AddWithValue("@label", fyLabel);
                    cmd.Parameters.AddWithValue("@start", fyStart);
                    cmd.Parameters.AddWithValue("@end", fyEnd);
                    cmd.Parameters.AddWithValue("@sver", initRes.SchemaVersion);
                    cmd.Parameters.AddWithValue("@mver", initRes.SchemaVersion);
                    cmd.ExecuteNonQuery();
                }

                using (var txCfg = fyConn.CreateCommand())
                {
                    txCfg.Transaction = tx;
                    txCfg.CommandText = @"
                        INSERT OR IGNORE INTO TxNumberConfig (VoucherType, Prefix, NextNumber, Padding) VALUES
                            ('RECEIPT', 'RCP/', 1, 4),
                            ('PAYMENT', 'PAY/', 1, 4),
                            ('CONTRA',  'CNT/', 1, 4),
                            ('JV',      'JV/',  1, 4),
                            ('BILL',    'BIL/', 1, 4);";
                    txCfg.ExecuteNonQuery();
                }

                tx.Commit();
            }

            // Register in society.sqlite -> FinancialYearIndex
            var socDbPath = _paths.GetSocietyDbFullPath(socEntry.RelativeFolderPath);
            var socFactory = new SqliteConnectionFactory($"Data Source={socDbPath};", allowCreate: false);
            int fyId;
            using (var socConn = socFactory.CreateOpenSqliteConnection())
            using (var tx = socConn.BeginTransaction())
            {
                if (setActive)
                {
                    using var deactivate = socConn.CreateCommand();
                    deactivate.Transaction = tx;
                    deactivate.CommandText = "UPDATE FinancialYearIndex SET IsActive = 0;";
                    deactivate.ExecuteNonQuery();
                }

                using var ins = socConn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = @"
                    INSERT INTO FinancialYearIndex (FYUid, FYCode, FYLabel, FYStart, FYEnd, RelativeDbPath, IsActive, IsClosed)
                    VALUES (@fuid, @code, @label, @start, @end, @path, @active, 0);
                    SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("@fuid", fyUid);
                ins.Parameters.AddWithValue("@code", normFy);
                ins.Parameters.AddWithValue("@label", fyLabel);
                ins.Parameters.AddWithValue("@start", fyStart);
                ins.Parameters.AddWithValue("@end", fyEnd);
                ins.Parameters.AddWithValue("@path", relFyPath);
                ins.Parameters.AddWithValue("@active", setActive ? 1 : 0);
                fyId = Convert.ToInt32(ins.ExecuteScalar());
                tx.Commit();
            }

            ModuleRegistry.EnsureStorageDirectoriesForRegisteredModules(_paths, socEntry.RelativeFolderPath, normFy);
            _paths.WriteFinancialYearMetadata(socEntry.RelativeFolderPath, societyId, socEntry.SocietyUid, fyId, fyUid, normFy, fyLabel, fyStart, fyEnd, initRes.SchemaVersion);
            // Register in global.sqlite -> DatabaseRegistry (6-step READY already passed)
            var dbId = _registry.RegisterDatabase(societyId, normFy, DatabaseTier.FinancialYear, relFyPath, initRes.SchemaVersion, "INITIALIZING");
            _registry.MarkDatabaseReady(dbId);

            return (fyId, fyUid, normFy, relFyPath);
        }

        /// <summary>
        /// Idempotently ensures all FY folders and all registered ERP module/submodule folders exist
        /// without deleting or overwriting existing data.
        /// </summary>
        public int EnsureExistingFinancialYearStructure(int societyId, string fyCode)
        {
            var soc = _registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} is not registered.");
            var normFy = DatabasePathResolver.NormalizeFyCode(fyCode);
            _paths.EnsureFinancialYearDirectories(soc.RelativeFolderPath, normFy);
            return ModuleRegistry.EnsureStorageDirectoriesForRegisteredModules(_paths, soc.RelativeFolderPath, normFy);
        }
    }
}
