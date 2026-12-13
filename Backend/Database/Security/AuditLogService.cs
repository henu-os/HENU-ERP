using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Security
{
    public sealed class AuditEventRecord
    {
        public int? UserId { get; set; }
        public string UserName { get; set; } = "SYSTEM";
        public int? SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string Operation { get; set; } = string.Empty;
        public string Module { get; set; } = string.Empty;
        public string Submodule { get; set; } = string.Empty;
        public string? RecordRef { get; set; }
        public string Result { get; set; } = "SUCCESS";
        public string? BeforeSummary { get; set; }
        public string CorrelationId { get; set; } = Guid.NewGuid().ToString("N")[..12];
        public Dictionary<string, object?>? BeforeValues { get; set; }
        public Dictionary<string, object?>? AfterValues { get; set; }
        public string? FailureReason { get; set; }
    }

    /// <summary>
    /// Append-only, hash-chained audit logger backed by system.sqlite -> GlobalAuditLog.
    /// Automatically redacts sensitive credentials and blocks edit/delete operations.
    /// </summary>
    public sealed class AuditLogService
    {
        private readonly DatabaseManager _dbManager;
        private readonly OperationalLogService? _opLogs;
        private readonly object _chainLock = new();

        public AuditLogService(DatabaseManager dbManager, OperationalLogService? opLogs = null)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
            _opLogs = opLogs;
        }

        public string RecordEvent(AuditEventRecord evt)
        {
            if (evt == null) throw new ArgumentNullException(nameof(evt));

            var eventUid = Guid.NewGuid().ToString("D");
            var createdAt = DateTime.UtcNow.ToString("O");

            var details = new Dictionary<string, object?>
            {
                ["correlationId"] = evt.CorrelationId,
                ["module"] = evt.Module,
                ["submodule"] = evt.Submodule,
                ["recordRef"] = evt.RecordRef,
                ["result"] = evt.Result,
                ["before"] = SensitiveDataRedactor.RedactDictionary(evt.BeforeValues),
                ["after"] = SensitiveDataRedactor.RedactDictionary(evt.AfterValues),
                ["failureReason"] = SensitiveDataRedactor.RedactText(evt.FailureReason)
            };
            var detailsJson = JsonSerializer.Serialize(details);

            lock (_chainLock)
            {
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.System,
                    UserName = evt.UserName,
                    OperationType = "AUDIT_APPEND"
                });

                using var tx = conn.BeginTransaction();
                string prevHash = "GENESIS";
                using (var prevCmd = conn.CreateCommand())
                {
                    prevCmd.Transaction = tx;
                    prevCmd.CommandText = "SELECT EntryHash FROM GlobalAuditLog ORDER BY AuditId DESC LIMIT 1;";
                    var val = prevCmd.ExecuteScalar();
                    if (val != null && val != DBNull.Value)
                        prevHash = Convert.ToString(val) ?? "GENESIS";
                }

                var entryHash = ComputeEntryHash(prevHash, eventUid, evt.UserId, evt.Operation, evt.Module, evt.RecordRef, detailsJson, createdAt);

                using (var ins = conn.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = @"
                        INSERT INTO GlobalAuditLog
                            (EventUid, UserId, UserName, SocietyId, FYCode, Action, EntityType, EntityId, DetailsJson, PrevHash, EntryHash, CreatedAtUtc)
                        VALUES
                            (@euid, @uid, @uname, @sid, @fy, @act, @etype, @eid, @det, @prev, @hash, @ts);";
                    ins.Parameters.AddWithValue("@euid", eventUid);
                    ins.Parameters.AddWithValue("@uid", (object?)evt.UserId ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@uname", evt.UserName);
                    ins.Parameters.AddWithValue("@sid", (object?)evt.SocietyId ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@fy", (object?)evt.FYCode ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@act", evt.Operation);
                    ins.Parameters.AddWithValue("@etype", $"{evt.Module}/{evt.Submodule}");
                    ins.Parameters.AddWithValue("@eid", (object?)evt.RecordRef ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@det", detailsJson);
                    ins.Parameters.AddWithValue("@prev", prevHash);
                    ins.Parameters.AddWithValue("@hash", entryHash);
                    ins.Parameters.AddWithValue("@ts", createdAt);
                    ins.ExecuteNonQuery();
                }

                tx.Commit();
            }

            _opLogs?.Write(LogCategory.Audit, evt.Result == "SUCCESS" ? "INFO" : "WARN",
                $"{evt.Operation} [{evt.Module}/{evt.Submodule}] by {evt.UserName}", details);

            return eventUid;
        }

        public (bool IsValid, int TotalEntries, string? TamperDetails) VerifyAuditChain()
        {
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.System,
                OperationType = "AUDIT_VERIFY"
            });

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT AuditId, EventUid, UserId, Action, EntityType, EntityId, DetailsJson, PrevHash, EntryHash, CreatedAtUtc
                FROM GlobalAuditLog
                ORDER BY AuditId ASC;";
            using var r = cmd.ExecuteReader();

            string expectedPrev = "GENESIS";
            int count = 0;
            while (r.Read())
            {
                count++;
                var auditId = r.GetInt32(0);
                var eventUid = r.GetString(1);
                int? userId = r.IsDBNull(2) ? null : r.GetInt32(2);
                var action = r.GetString(3);
                var entityType = r.GetString(4);
                var module = entityType.Split('/')[0];
                var recordRef = r.IsDBNull(5) ? null : r.GetString(5);
                var detailsJson = r.IsDBNull(6) ? "" : r.GetString(6);
                var prevHash = r.GetString(7);
                var entryHash = r.GetString(8);
                var createdAt = r.GetString(9);

                if (!string.Equals(prevHash, expectedPrev, StringComparison.Ordinal))
                    return (false, count, $"AuditId {auditId} PrevHash mismatch.");

                var recomputed = ComputeEntryHash(prevHash, eventUid, userId, action, module, recordRef, detailsJson, createdAt);
                if (!string.Equals(recomputed, entryHash, StringComparison.Ordinal))
                    return (false, count, $"AuditId {auditId} EntryHash tampering detected.");

                expectedPrev = entryHash;
            }

            return (true, count, null);
        }

        public void RejectMutationAttempt(string userRole, string attemptedAction)
        {
            throw new UnauthorizedAccessException(
                $"Audit logs are append-only and immutable. Role '{userRole}' is not permitted to {attemptedAction} historical audit records.");
        }

        private static string ComputeEntryHash(
            string prevHash, string eventUid, int? userId, string operation,
            string module, string? recordRef, string detailsJson, string createdAt)
        {
            var payload = $"{prevHash}|{eventUid}|{userId?.ToString() ?? ""}|{operation}|{module}|{recordRef ?? ""}|{detailsJson}|{createdAt}";
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }
    }
}
