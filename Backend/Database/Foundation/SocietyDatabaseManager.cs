using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Initializes and manages per-society permanent SQLite databases (society.sqlite).
    /// </summary>
    public sealed class SocietyDatabaseManager
    {
        private readonly DatabasePathResolver _paths;
        private readonly DatabaseVersionManager _versions;
        private readonly DatabaseRegistry _registry;
        private readonly DatabaseInitializationService _initializer;

        public SocietyDatabaseManager(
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

        public (int SocietyId, string SocietyUid, string RelativeFolderPath) InitializeSocietyDatabase(
            string societyCode,
            string societyName,
            string? regNo = null)
        {
            var societyUid = Guid.NewGuid().ToString("D");
            var folderName = _paths.GetSocietyFolderName(societyCode, societyUid);
            _paths.EnsureSocietyDirectories(folderName);
            var relDbPath = _paths.GetSocietyDbRelativePath(folderName);
            var fullDbPath = _paths.ResolveFullPath(relDbPath);

            // 6-step READY verification gate
            var initRes = _initializer.InitializeAndVerifyReady(fullDbPath, DatabaseTier.Society);
            if (!initRes.IsReady)
                throw new InvalidOperationException($"Society database failed 6-step READY verification: {initRes.ErrorMessage}");

            var factory = new SqliteConnectionFactory($"Data Source={fullDbPath};", allowCreate: false);

            // Register in system.sqlite as INITIALIZING, seed SocietyInfo, then mark READY
            int societyId;
            int dbId;
            try
            {
                societyId = _registry.RegisterSociety(societyUid, societyCode, societyName, folderName);
                dbId = _registry.RegisterDatabase(societyId, null, DatabaseTier.Society, relDbPath, initRes.SchemaVersion, "INITIALIZING");
            }
            catch
            {
                try
                {
                    var socDir = Path.Combine(_paths.RootPath, "Societies", folderName);
                    if (Directory.Exists(socDir)) Directory.Delete(socDir, recursive: true);
                }
                catch { }
                throw;
            }

            // Seed SocietyInfo inside society-core.sqlite
            using (var conn = factory.CreateOpenSqliteConnection())
            using (var tx = conn.BeginTransaction())
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocietyInfo (SocietyId, SocietyUid, SocietyCode, SocietyName, RegNo, IsActive)
                    VALUES (@sid, @uid, @code, @name, @reg, 1);";
                cmd.Parameters.AddWithValue("@sid", societyId);
                cmd.Parameters.AddWithValue("@uid", societyUid);
                cmd.Parameters.AddWithValue("@code", societyCode);
                cmd.Parameters.AddWithValue("@name", societyName);
                cmd.Parameters.AddWithValue("@reg", (object?)regNo ?? DBNull.Value);
                cmd.ExecuteNonQuery();
                tx.Commit();
            }

            ModuleRegistry.EnsureStorageDirectoriesForRegisteredModules(_paths, folderName, null);
            _paths.WriteSocietyMetadata(folderName, societyId, societyUid, societyCode, societyName, regNo, initRes.SchemaVersion);
            _registry.MarkDatabaseReady(dbId);
            return (societyId, societyUid, folderName);
        }

        /// <summary>
        /// Idempotently ensures all Society Core and registered module folders exist without deleting existing files.
        /// </summary>
        public int EnsureExistingSocietyStructure(int societyId)
        {
            var soc = _registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} is not registered.");
            _paths.EnsureSocietyDirectories(soc.RelativeFolderPath);
            return ModuleRegistry.EnsureStorageDirectoriesForRegisteredModules(_paths, soc.RelativeFolderPath, null);
        }
    }
}
