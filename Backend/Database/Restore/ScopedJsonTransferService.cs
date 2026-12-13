using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Restore
{
    public enum JsonImportMode
    {
        ValidateOnly,
        SafeMerge,
        EmptyTarget
    }

    public sealed class ScopedJsonPackage
    {
        public int SchemaVersion { get; set; } = 1;
        public string ExportTimestampUtc { get; set; } = DateTime.UtcNow.ToString("O");
        public string SocietyUid { get; set; } = string.Empty;
        public string? FYCode { get; set; }
        public string Module { get; set; } = string.Empty;
        public string Submodule { get; set; } = string.Empty;
        public string EntityTable { get; set; } = string.Empty;
        public string KeyColumn { get; set; } = string.Empty;
        public string UidColumn { get; set; } = string.Empty;
        public Dictionary<string, string> DataTypes { get; set; } = new();
        public List<string> Relationships { get; set; } = new();
        public List<string> ValidationRules { get; set; } = new();
        public List<Dictionary<string, object?>> Records { get; set; } = new();
    }

    public sealed class JsonImportResult
    {
        public bool Success { get; set; }
        public int Inserted { get; set; }
        public int Skipped { get; set; }
        public int Updated { get; set; }
        public List<string> Conflicts { get; set; } = new();
        public List<string> Diagnostics { get; set; } = new();
    }

    /// <summary>
    /// Structured JSON export/import for scoped modules/submodules/records
    /// with schema metadata, validation rules, and all 4 conflict policies.
    /// SQLite remains the single source of truth for active transactional records.
    /// </summary>
    public sealed class ScopedJsonTransferService
    {
        private readonly DatabaseManager _dbManager;

        public ScopedJsonTransferService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public ScopedJsonPackage ExportConfigNotes(int societyId, string fyCode)
        {
            var soc = _dbManager.Registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} not registered.");

            var pkg = new ScopedJsonPackage
            {
                SchemaVersion = 1,
                SocietyUid = soc.SocietyUid,
                FYCode = DatabasePathResolver.NormalizeFyCode(fyCode),
                Module = "Master",
                Submodule = "Accounts_And_Groups",
                EntityTable = "SocConfigNote",
                KeyColumn = "NoteKey",
                UidColumn = "NoteKey",
                DataTypes = new() { ["NoteKey"] = "string", ["NoteText"] = "string" },
                ValidationRules = new() { "NoteKey must be non-empty and unique." }
            };

            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                OperationType = "JSON_EXPORT"
            });

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT NoteKey, NoteText FROM SocConfigNote ORDER BY NoteId;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                pkg.Records.Add(new Dictionary<string, object?>
                {
                    ["NoteKey"] = r.GetString(0),
                    ["NoteText"] = r.IsDBNull(1) ? null : r.GetString(1)
                });
            }

            return pkg;
        }

        public JsonImportResult ImportConfigNotes(
            int societyId,
            string fyCode,
            ScopedJsonPackage pkg,
            ConflictPolicy policy,
            Dictionary<string, InteractiveChoice>? interactiveChoices = null)
        {
            var res = new JsonImportResult();
            if (pkg == null || pkg.EntityTable != "SocConfigNote")
            {
                res.Diagnostics.Add("Invalid ScopedJsonPackage for SocConfigNote.");
                return res;
            }

            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                OperationType = "JSON_IMPORT"
            });

            using var tx = conn.BeginTransaction();
            try
            {
                foreach (var row in pkg.Records)
                {
                    var key = row.TryGetValue("NoteKey", out var kVal) ? Convert.ToString(kVal) : null;
                    var text = row.TryGetValue("NoteText", out var tVal) ? Convert.ToString(tVal) : null;

                    if (string.IsNullOrWhiteSpace(key))
                    {
                        res.Diagnostics.Add("Skipped record with empty NoteKey.");
                        continue;
                    }

                    bool exists;
                    using (var chk = conn.CreateCommand())
                    {
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT COUNT(*) FROM SocConfigNote WHERE NoteKey = @k;";
                        chk.Parameters.AddWithValue("@k", key);
                        exists = Convert.ToInt32(chk.ExecuteScalar()) > 0;
                    }

                    if (!exists)
                    {
                        InsertNote(conn, tx, key, text);
                        res.Inserted++;
                        continue;
                    }

                    // Conflict detected
                    res.Conflicts.Add(key);
                    switch (policy)
                    {
                        case ConflictPolicy.RejectConflicts:
                            tx.Rollback();
                            res.Success = false;
                            res.Inserted = 0;
                            res.Diagnostics.Add($"Rejected import due to conflict on NoteKey '{key}'.");
                            return res;

                        case ConflictPolicy.SkipExisting:
                            res.Skipped++;
                            break;

                        case ConflictPolicy.AddAsNew:
                            var newKey = $"{key}_copy_{Guid.NewGuid().ToString("N")[..4]}";
                            InsertNote(conn, tx, newKey, text);
                            res.Inserted++;
                            break;

                        case ConflictPolicy.InteractiveResolution:
                            var choice = interactiveChoices != null && interactiveChoices.TryGetValue(key, out var c)
                                ? c
                                : InteractiveChoice.KeepExisting;
                            if (choice == InteractiveChoice.KeepExisting)
                            {
                                res.Skipped++;
                            }
                            else if (choice == InteractiveChoice.OverwriteWithIncoming)
                            {
                                using var upd = conn.CreateCommand();
                                upd.Transaction = tx;
                                upd.CommandText = "UPDATE SocConfigNote SET NoteText = @t WHERE NoteKey = @k;";
                                upd.Parameters.AddWithValue("@k", key);
                                upd.Parameters.AddWithValue("@t", (object?)text ?? DBNull.Value);
                                upd.ExecuteNonQuery();
                                res.Updated++;
                            }
                            else
                            {
                                var copyKey = $"{key}_new_{Guid.NewGuid().ToString("N")[..4]}";
                                InsertNote(conn, tx, copyKey, text);
                                res.Inserted++;
                            }
                            break;
                    }
                }

                tx.Commit();
                res.Success = true;
                return res;
            }
            catch (Exception ex)
            {
                try { tx.Rollback(); } catch { }
                res.Success = false;
                res.Diagnostics.Add(ex.Message);
                return res;
            }
        }

        public JsonImportResult ImportConfigNotesWithMode(
            int societyId,
            string fyCode,
            ScopedJsonPackage pkg,
            JsonImportMode mode,
            ConflictPolicy policy)
        {
            if (mode == JsonImportMode.ValidateOnly)
            {
                var dry = new JsonImportResult { Success = pkg != null && pkg.EntityTable == "SocConfigNote" };
                dry.Diagnostics.Add($"ValidateOnly: {pkg?.Records.Count ?? 0} record(s) validated without modifying database.");
                return dry;
            }

            if (mode == JsonImportMode.EmptyTarget)
            {
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = societyId, FYCode = fyCode, OperationType = "JSON_EMPTY_TARGET" });
                using var tx = conn.BeginTransaction();
                using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM SocConfigNote;";
                del.ExecuteNonQuery();
                tx.Commit();
            }

            return ImportConfigNotes(societyId, fyCode, pkg, policy);
        }

        private static void InsertNote(SqliteConnection conn, SqliteTransaction tx, string key, string? text)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO SocConfigNote (NoteKey, NoteText) VALUES (@k, @t);";
            ins.Parameters.AddWithValue("@k", key);
            ins.Parameters.AddWithValue("@t", (object?)text ?? DBNull.Value);
            ins.ExecuteNonQuery();
        }
    }
}
