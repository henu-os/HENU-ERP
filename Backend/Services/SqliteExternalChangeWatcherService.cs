using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using JeevikaERP.Controllers;
using JeevikaERP.Database.ExportImport;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Services
{
    /// <summary>
    /// Detects external commits made to SQLite databases (e.g. via DB Browser for SQLite or DBeaver)
    /// using one persistent read-only connection per database file and polling PRAGMA data_version.
    /// Regenerates only the affected society/FY read-only data.json snapshot and broadcasts a SignalR
    /// DataChanged event. Never imports JSON back into SQLite (zero loop risk).
    /// </summary>
    public sealed class SqliteExternalChangeWatcherService : BackgroundService
    {
        private sealed class WatchedDb : IDisposable
        {
            public string FullPath { get; init; } = string.Empty;
            public int SocietyId { get; init; }
            public string? FYCode { get; init; }
            public string Tier { get; init; } = string.Empty;
            public SqliteConnection? Connection { get; set; }
            public long LastDataVersion { get; set; } = -1;
            public DateTime LastEventUtc { get; set; } = DateTime.MinValue;

            public void Dispose()
            {
                try { Connection?.Dispose(); } catch { }
                Connection = null;
            }
        }

        private readonly ConcurrentDictionary<string, WatchedDb> _watchers = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan DebounceWindow = TimeSpan.FromSeconds(4);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Small initial delay so startup initialization finishes first
            try { await Task.Delay(TimeSpan.FromSeconds(4), stoppingToken); } catch { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    PollRegisteredDatabases();
                }
                catch
                {
                    // Never crash background host if storage path is temporarily unavailable
                }

                try { await Task.Delay(PollInterval, stoppingToken); } catch { break; }
            }

            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
        }

        private void PollRegisteredDatabases()
        {
            var st = DatabaseManagementHost.LastStartupStatus;
            if (st.State is "PATH_UNAVAILABLE" or "ERROR" or "PENDING")
            {
                // Release handles if root became unavailable
                foreach (var w in _watchers.Values) w.Dispose();
                _watchers.Clear();
                return;
            }

            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var activeTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Discover all existing Society Core & Financial Year DBs
            foreach (var soc in mgr.Registry.ListSocieties())
            {
                var socDbFull = mgr.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                if (!File.Exists(socDbFull)) continue;
                activeTargets.Add(socDbFull);
                CheckTarget(mgr, socDbFull, soc.SocietyId, null, "SOCIETY_CORE");

                try
                {
                    using var sConn = mgr.OpenConnection(new DatabaseOperationContext
                    {
                        Tier = DatabaseTier.Society,
                        SocietyId = soc.SocietyId,
                        OperationType = "WATCHER_DISCOVER"
                    });
                    using var cmd = sConn.CreateCommand();
                    cmd.CommandText = "SELECT FYCode, RelativeDbPath FROM FinancialYearIndex;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var fyCode = r.IsDBNull(0) ? string.Empty : r.GetString(0);
                        var relDb = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                        if (string.IsNullOrWhiteSpace(fyCode) || string.IsNullOrWhiteSpace(relDb)) continue;
                        var fyFull = mgr.Paths.ResolveFullPath(relDb);
                        if (!File.Exists(fyFull)) continue;
                        activeTargets.Add(fyFull);
                        CheckTarget(mgr, fyFull, soc.SocietyId, fyCode, "FY");
                    }
                }
                catch { }
            }

            // Dispose watchers for removed or moved DBs
            foreach (var key in _watchers.Keys)
            {
                if (!activeTargets.Contains(key) && _watchers.TryRemove(key, out var stale))
                    stale.Dispose();
            }
        }

        private void CheckTarget(DatabaseManager mgr, string fullPath, int societyId, string? fyCode, string tier)
        {
            var entry = _watchers.GetOrAdd(fullPath, p => new WatchedDb
            {
                FullPath = p,
                SocietyId = societyId,
                FYCode = fyCode,
                Tier = tier
            });

            if (entry.Connection == null || entry.Connection.State != System.Data.ConnectionState.Open)
            {
                entry.Dispose();
                var cs = new SqliteConnectionStringBuilder
                {
                    DataSource = fullPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Shared,
                    DefaultTimeout = 2
                }.ToString();
                var conn = new SqliteConnection(cs);
                conn.Open();
                entry.Connection = conn;
                entry.LastDataVersion = ReadDataVersion(conn);
                return;
            }

            var currentVersion = ReadDataVersion(entry.Connection);
            if (currentVersion < 0 || entry.LastDataVersion < 0)
            {
                entry.LastDataVersion = currentVersion;
                return;
            }

            if (currentVersion == entry.LastDataVersion) return;
            entry.LastDataVersion = currentVersion;

            // Ignore app-originated writes and debounce rapid multi-commit bursts
            if (LiveDataChangePublisher.WasRecentlyWrittenByApp(societyId, fyCode, TimeSpan.FromSeconds(5)))
                return;
            if ((DateTime.UtcNow - entry.LastEventUtc) < DebounceWindow)
                return;

            entry.LastEventUtc = DateTime.UtcNow;

            try
            {
                new ModuleSnapshotExporter(mgr).ExportAll(societyId, fyCode);
                LiveDataChangePublisher.PublishCommitted(
                    societyId, fyCode, "EXTERNAL_SQLITE", tier, Path.GetFileName(fullPath), "EXTERNAL_UPDATE");
                Console.WriteLine($"[ExternalWatcher] Detected external SQLite commit: society={societyId} fy={fyCode ?? "CORE"} file=\"{Path.GetFileName(fullPath)}\" dataVersion={currentVersion}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ExternalWatcher] Warning handling external commit for '{fullPath}': {ex.Message}");
            }
        }

        private static long ReadDataVersion(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA data_version;";
            return Convert.ToInt64(cmd.ExecuteScalar() ?? -1L);
        }

        public override void Dispose()
        {
            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
            base.Dispose();
        }
    }
}
