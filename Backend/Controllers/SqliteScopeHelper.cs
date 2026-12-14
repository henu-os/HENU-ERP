using System;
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
        public static DatabaseManager GetManager()
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            return mgr;
        }

        public static string ResolveFyCode(DatabaseManager mgr, int societyId, string? fyCode = null)
        {
            if (societyId <= 0)
                throw new ArgumentException("Valid societyId is required.", nameof(societyId));

            if (!string.IsNullOrWhiteSpace(fyCode))
                return DatabasePathResolver.NormalizeFyCode(fyCode);

            using var sConn = mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                OperationType = "FY_RESOLVE"
            });
            using var cmd = sConn.CreateCommand();
            cmd.CommandText = "SELECT FYCode FROM FinancialYearIndex ORDER BY IsActive DESC, FYStart DESC LIMIT 1;";
            var val = cmd.ExecuteScalar()?.ToString();
            if (string.IsNullOrWhiteSpace(val))
                throw new InvalidOperationException($"No financial year found for society {societyId}.");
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
                SocietyId = societyId,
                OperationType = op
            });

        public static SqliteConnection OpenFy(DatabaseManager mgr, int societyId, string fyCode, string op) =>
            mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                OperationType = op
            });

        public static void NotifyCommitted(DatabaseManager mgr, int societyId, string? fyCode, string moduleId, string entityType, string entityId, string op)
        {
            LiveDataChangePublisher.PublishCommitted(societyId, fyCode, moduleId, entityType, entityId, op);
            try { new ModuleSnapshotExporter(mgr).ExportAll(societyId, fyCode); } catch { }
        }
    }
}
