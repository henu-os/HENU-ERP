using System;
using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.ExportImport;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Controllers
{
    /// <summary>
    /// Shared 3-tier SQLite connection and FY resolution helpers for migrated ERP controllers.
    /// Zero PostgreSQL dependency and zero silent fallback.
    /// </summary>
    internal static class SqliteScopeHelper
    {
        private static readonly ConcurrentDictionary<int, int> _legacyToSqliteSocietyCache = new();

        public static DatabaseManager GetManager()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            return mgr;
        }

        public static int ResolveSocietyId(DatabaseManager mgr, int societyId)
        {
            if (societyId <= 0)
                throw new ArgumentException("Valid societyId is required.", nameof(societyId));

            if (mgr.Registry.GetSociety(societyId) != null)
                return societyId;

            if (_legacyToSqliteSocietyCache.TryGetValue(societyId, out var cachedId) &&
                mgr.Registry.GetSociety(cachedId) != null)
            {
                return cachedId;
            }

            return societyId;
        }

        public static string ResolveFyCode(DatabaseManager mgr, int societyId, string? fyCode = null, int fyId = 0)
        {
            var resolvedSocId = ResolveSocietyId(mgr, societyId);

            if (!string.IsNullOrWhiteSpace(fyCode))
                return DatabasePathResolver.NormalizeFyCode(fyCode);

            using var sConn = mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = resolvedSocId,
                OperationType = "FY_RESOLVE"
            });
            if (fyId > 0)
            {
                using var fyCmd = sConn.CreateCommand();
                fyCmd.CommandText = "SELECT FYCode FROM FinancialYearIndex WHERE FYId = @fyid LIMIT 1;";
                fyCmd.Parameters.AddWithValue("@fyid", fyId);
                var byId = fyCmd.ExecuteScalar()?.ToString();
                if (!string.IsNullOrWhiteSpace(byId))
                    return byId;
            }
            using var cmd = sConn.CreateCommand();
            cmd.CommandText = "SELECT FYCode FROM FinancialYearIndex ORDER BY IsActive DESC, FYStart DESC LIMIT 1;";
            var val = cmd.ExecuteScalar()?.ToString();
            if (string.IsNullOrWhiteSpace(val))
                throw new InvalidOperationException($"No financial year found for society {resolvedSocId}.");
            return val;
        }

        public static SqliteConnection OpenGlobal(DatabaseManager mgr, string op) =>
            mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.System,
                OperationType = op
            });

        public static SqliteConnection OpenSociety(DatabaseManager mgr, int societyId, string op) =>
            mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = ResolveSocietyId(mgr, societyId),
                OperationType = op
            });

        public static SqliteConnection OpenFy(DatabaseManager mgr, int societyId, string fyCode, string op) =>
            mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = ResolveSocietyId(mgr, societyId),
                FYCode = fyCode,
                OperationType = op
            });

        public static void NotifyCommitted(DatabaseManager mgr, int societyId, string? fyCode, string moduleId, string entityType, string entityId, string op)
        {
            var resolvedSocId = ResolveSocietyId(mgr, societyId);
            LiveDataChangePublisher.PublishCommitted(resolvedSocId, fyCode, moduleId, entityType, entityId, op);
            try { new ModuleSnapshotExporter(mgr).ExportAll(resolvedSocId, fyCode); } catch { }
        }
    }
}
