using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using JeevikaERP.Hubs;

namespace JeevikaERP.Database.Foundation
{
    public sealed class DataChangedEvent
    {
        public int SocietyId { get; init; }
        public string? FYCode { get; init; }
        public string ModuleId { get; init; } = string.Empty;
        public string EntityType { get; init; } = string.Empty;
        public string EntityId { get; init; } = string.Empty;
        public string OperationType { get; init; } = string.Empty; // CREATE, UPDATE, DELETE, IMPORT, RESTORE, INIT
        public long ChangeVersion { get; init; }
        public string TimestampUtc { get; init; } = DateTime.UtcNow.ToString("O");
    }

    /// <summary>
    /// Post-commit live change broadcaster reusing the existing ASP.NET Core SignalR CommunicationHub.
    /// Scopes every notification strictly to society_{societyId} and tracks monotonic per-society versions
    /// so disconnected/restarted clients can detect missed events and refresh safely.
    /// </summary>
    public static class LiveDataChangePublisher
    {
        private static IHubContext<CommunicationHub>? _hub;
        private static readonly ConcurrentDictionary<int, long> _societyVersions = new();
        private static readonly ConcurrentDictionary<string, DateTime> _lastAppWriteUtc = new(StringComparer.OrdinalIgnoreCase);

        public static void Configure(IHubContext<CommunicationHub> hubContext)
        {
            _hub = hubContext;
        }

        public static long GetCurrentVersion(int societyId) =>
            _societyVersions.TryGetValue(societyId, out var v) ? v : 0L;

        public static bool WasRecentlyWrittenByApp(int societyId, string? fyCode, TimeSpan window)
        {
            var key = $"{societyId}:{fyCode ?? ""}";
            if (_lastAppWriteUtc.TryGetValue(key, out var dt))
                return (DateTime.UtcNow - dt) <= window;
            return false;
        }

        /// <summary>
        /// Must be invoked ONLY after the underlying SQLite transaction has committed.
        /// Never throws back into the caller's committed response path.
        /// </summary>
        public static DataChangedEvent PublishCommitted(
            int societyId,
            string? fyCode,
            string moduleId,
            string entityType,
            string entityId,
            string operationType)
        {
            if (!string.Equals(moduleId, "EXTERNAL_SQLITE", StringComparison.OrdinalIgnoreCase))
            {
                _lastAppWriteUtc[$"{societyId}:{fyCode ?? ""}"] = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(fyCode))
                    _lastAppWriteUtc[$"{societyId}:"] = DateTime.UtcNow;
            }

            long version = _societyVersions.AddOrUpdate(societyId, 1L, (_, prev) => prev + 1L);
            var evt = new DataChangedEvent
            {
                SocietyId = societyId,
                FYCode = fyCode,
                ModuleId = moduleId,
                EntityType = entityType,
                EntityId = entityId,
                OperationType = operationType,
                ChangeVersion = version
            };

            try
            {
                if (_hub != null && societyId > 0)
                {
                    _ = _hub.Clients.Group($"society_{societyId}").SendAsync("DataChanged", evt);
                }
            }
            catch
            {
                // Delivery failure must never roll back or misreport a committed SQLite transaction.
                // Clients recover missed events using GET /api/database-management/changes/check.
            }

            return evt;
        }
    }
}
