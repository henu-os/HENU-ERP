using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Foundation
{
    public sealed class EasyDataColumnInfo
    {
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = "TEXT";
        public bool IsPrimaryKey { get; set; }
        public bool NotNull { get; set; }
        public bool IsEditable { get; set; }
        public bool IsRedacted { get; set; }
    }

    public sealed class EasyDataTableInfo
    {
        public string TableName { get; set; } = string.Empty;
        public string Tier { get; set; } = string.Empty;
        public long RowCount { get; set; }
        public bool IsEditable { get; set; }
        public string ProtectionReason { get; set; } = string.Empty;
        public string PrimaryKeyColumn { get; set; } = string.Empty;
    }

    public sealed class EasyDataQueryRequest
    {
        public string Tier { get; set; } = "FY";
        public int? SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string TableName { get; set; } = string.Empty;
        public string? Search { get; set; }
        public string? SortColumn { get; set; }
        public string SortDir { get; set; } = "ASC";
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 50;
    }

    public sealed class EasyDataCellChange
    {
        public string PrimaryKeyValue { get; set; } = string.Empty;
        public Dictionary<string, JsonElement> UpdatedFields { get; set; } = new();
    }

    public sealed class EasyDataSaveRequest
    {
        public string Tier { get; set; } = "FY";
        public int? SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string TableName { get; set; } = string.Empty;
        public List<EasyDataCellChange> Changes { get; set; } = new();
        public string RequestedByUserName { get; set; } = "ADMIN";
    }

    /// <summary>
    /// Safe, allowlisted, parameterized Excel-like grid backend for the existing 3-tier SQLite databases.
    /// Defaults tables to READ-ONLY unless explicitly approved as editable non-accounting tables.
    /// Never executes arbitrary raw SQL and never exposes passwords, secrets, or tokens.
    /// </summary>
    public sealed class EasyDataManagementService
    {
        // Only these non-accounting configuration/directory tables allow inline edits.
        // All accounting vouchers, bills, receipts, notes, audit logs, auth, and migration tables stay READ-ONLY.
        private static readonly HashSet<string> EditableAllowlist = new(StringComparer.OrdinalIgnoreCase)
        {
            "SysSetting",
            "UserQuickNote",
            "SocConfig",
            "SocConfigNote",
            "SocDefaultGroupSetting",
            "SocVendor",
            "SocStaff",
            "SocCommittee",
            "SocBillTypeNote",
            "SocBillPrintSetup",
            "SocMultiReportSetting",
            "CommTemplate",
            "CommQuickReply",
            "SocGstMaster",
            "SocGstCategory",
            "SocTdsRule"
        };

        private readonly DatabaseManager _dbManager;

        public EasyDataManagementService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public List<EasyDataTableInfo> ListTables(string tier, int? societyId, string? fyCode)
        {
            var (parsedTier, ctx) = BuildContext(tier, societyId, fyCode, "EASY_DATA_LIST");
            var list = new List<EasyDataTableInfo>();

            using var conn = _dbManager.OpenConnection(ctx);
            var tableNames = GetValidTables(conn);

            foreach (var name in tableNames)
            {
                var cols = GetColumns(conn, name);
                var pkCol = cols.FirstOrDefault(c => c.IsPrimaryKey)?.Name ?? string.Empty;
                bool editable = !string.IsNullOrEmpty(pkCol) && EditableAllowlist.Contains(name);

                using var cnt = conn.CreateCommand();
                cnt.CommandText = $"SELECT COUNT(*) FROM \"{EscId(name)}\";";
                long rowCount = Convert.ToInt64(cnt.ExecuteScalar() ?? 0L);

                list.Add(new EasyDataTableInfo
                {
                    TableName = name,
                    Tier = parsedTier.ToString(),
                    RowCount = rowCount,
                    IsEditable = editable,
                    PrimaryKeyColumn = pkCol,
                    ProtectionReason = editable
                        ? string.Empty
                        : "Protected table — read-only in Easy Data Management. Modify through its original ERP module."
                });
            }

            return list;
        }

        public object Query(EasyDataQueryRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.TableName))
                throw new ArgumentException("TableName is required.");

            var (parsedTier, ctx) = BuildContext(req.Tier, req.SocietyId, req.FYCode, "EASY_DATA_QUERY");
            int page = Math.Max(1, req.Page);
            int pageSize = Math.Clamp(req.PageSize, 10, 200);
            int offset = (page - 1) * pageSize;

            using var conn = _dbManager.OpenConnection(ctx);
            var validTables = GetValidTables(conn);
            var actualTable = validTables.FirstOrDefault(t => string.Equals(t, req.TableName, StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyNotFoundException($"Table '{req.TableName}' does not exist in tier {parsedTier}.");

            var cols = GetColumns(conn, actualTable);
            var pkCol = cols.FirstOrDefault(c => c.IsPrimaryKey)?.Name ?? string.Empty;
            bool isTableEditable = !string.IsNullOrEmpty(pkCol) && EditableAllowlist.Contains(actualTable);

            foreach (var c in cols)
                c.IsEditable = isTableEditable && !c.IsPrimaryKey && !c.IsRedacted;

            // Parameterized global search across non-redacted columns
            string whereClause = string.Empty;
            var searchParams = new List<(string Name, string Val)>();
            if (!string.IsNullOrWhiteSpace(req.Search))
            {
                var searchable = cols.Where(c => !c.IsRedacted).ToList();
                if (searchable.Count > 0)
                {
                    var parts = searchable.Select(c => $"CAST(\"{EscId(c.Name)}\" AS TEXT) LIKE @q");
                    whereClause = "WHERE " + string.Join(" OR ", parts);
                    searchParams.Add(("@q", $"%{req.Search.Trim()}%"));
                }
            }

            // Strict sort column allowlist
            string orderClause = string.Empty;
            if (!string.IsNullOrWhiteSpace(req.SortColumn))
            {
                var matchCol = cols.FirstOrDefault(c => string.Equals(c.Name, req.SortColumn, StringComparison.OrdinalIgnoreCase) && !c.IsRedacted);
                if (matchCol != null)
                {
                    var dir = string.Equals(req.SortDir, "DESC", StringComparison.OrdinalIgnoreCase) ? "DESC" : "ASC";
                    orderClause = $"ORDER BY \"{EscId(matchCol.Name)}\" {dir}";
                }
            }

            long totalFiltered;
            using (var cnt = conn.CreateCommand())
            {
                cnt.CommandText = $"SELECT COUNT(*) FROM \"{EscId(actualTable)}\" {whereClause};";
                foreach (var p in searchParams) cnt.Parameters.AddWithValue(p.Name, p.Val);
                totalFiltered = Convert.ToInt64(cnt.ExecuteScalar() ?? 0L);
            }

            var rows = new List<Dictionary<string, object?>>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT * FROM \"{EscId(actualTable)}\" {whereClause} {orderClause} LIMIT {pageSize} OFFSET {offset};";
                foreach (var p in searchParams) cmd.Parameters.AddWithValue(p.Name, p.Val);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < r.FieldCount; i++)
                    {
                        var colName = r.GetName(i);
                        if (IsSensitiveColumn(colName))
                            row[colName] = "[REDACTED]";
                        else
                            row[colName] = r.IsDBNull(i) ? null : r.GetValue(i);
                    }
                    rows.Add(row);
                }
            }

            return new
            {
                success = true,
                tier = parsedTier.ToString(),
                tableName = actualTable,
                primaryKeyColumn = pkCol,
                isEditable = isTableEditable,
                protectionReason = isTableEditable ? "" : "Protected table — read-only in Easy Data Management. Modify through its original ERP module.",
                page,
                pageSize,
                totalRows = totalFiltered,
                columns = cols,
                rows,
                refreshedAtUtc = DateTime.UtcNow.ToString("O")
            };
        }

        public (bool Success, int UpdatedRows, string Message) SaveChanges(EasyDataSaveRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.TableName))
                return (false, 0, "TableName is required.");
            if (req.Changes == null || req.Changes.Count == 0)
                return (false, 0, "No pending cell changes to save.");

            var (parsedTier, ctx) = BuildContext(req.Tier, req.SocietyId, req.FYCode, "EASY_DATA_SAVE");
            using var conn = _dbManager.OpenConnection(ctx);

            var validTables = GetValidTables(conn);
            var actualTable = validTables.FirstOrDefault(t => string.Equals(t, req.TableName, StringComparison.OrdinalIgnoreCase));
            if (actualTable == null)
                return (false, 0, $"Table '{req.TableName}' not found.");

            if (!EditableAllowlist.Contains(actualTable))
                return (false, 0, $"Table '{actualTable}' is protected and read-only. Modify it through its original ERP module.");

            var cols = GetColumns(conn, actualTable);
            var pkCol = cols.FirstOrDefault(c => c.IsPrimaryKey)?.Name;
            if (string.IsNullOrEmpty(pkCol))
                return (false, 0, $"Table '{actualTable}' has no primary key and cannot be edited safely.");

            var editableCols = cols
                .Where(c => !c.IsPrimaryKey && !c.IsRedacted)
                .ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);

            int updated = 0;
            using var tx = conn.BeginTransaction();
            try
            {
                foreach (var change in req.Changes)
                {
                    if (string.IsNullOrWhiteSpace(change.PrimaryKeyValue) || change.UpdatedFields.Count == 0)
                        continue;

                    var sets = new List<string>();
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;

                    int pIdx = 0;
                    foreach (var kv in change.UpdatedFields)
                    {
                        if (!editableCols.TryGetValue(kv.Key, out var colInfo))
                            throw new InvalidOperationException($"Column '{kv.Key}' is protected or invalid.");

                        var pName = $"@v{pIdx++}";
                        sets.Add($"\"{EscId(colInfo.Name)}\" = {pName}");
                        cmd.Parameters.AddWithValue(pName, ConvertJsonValue(kv.Value));
                    }

                    cmd.CommandText = $"UPDATE \"{EscId(actualTable)}\" SET {string.Join(", ", sets)} WHERE \"{EscId(pkCol)}\" = @pk;";
                    cmd.Parameters.AddWithValue("@pk", change.PrimaryKeyValue);

                    int affected = cmd.ExecuteNonQuery();
                    if (affected == 0)
                        throw new InvalidOperationException($"Row with {pkCol}={change.PrimaryKeyValue} not found (stale record).");
                    updated += affected;
                }

                tx.Commit();
            }
            catch (Exception ex)
            {
                try { tx.Rollback(); } catch { }
                return (false, 0, "Save rolled back: " + ex.Message);
            }

            // Record audit & publish post-commit live change
            try
            {
                new AuditLogService(_dbManager, new OperationalLogService(_dbManager.Paths.RootPath)).RecordEvent(new AuditEventRecord
                {
                    UserName = req.RequestedByUserName,
                    SocietyId = req.SocietyId,
                    FYCode = req.FYCode,
                    Operation = "EASY_DATA_UPDATE",
                    Module = "Settings",
                    Submodule = "EasyDataManagement",
                    RecordRef = $"{actualTable} ({updated} row(s))"
                });

                if (req.SocietyId.HasValue && req.SocietyId.Value > 0)
                {
                    LiveDataChangePublisher.PublishCommitted(
                        req.SocietyId.Value, req.FYCode, "EASY_DATA", actualTable, $"{updated}_rows", "UPDATE");
                }
            }
            catch { }

            return (true, updated, $"Saved {updated} row(s) in {actualTable}.");
        }

        private static (DatabaseTier Tier, DatabaseOperationContext Ctx) BuildContext(string tier, int? societyId, string? fyCode, string op)
        {
            var parsed = (tier ?? "FY").Trim().ToUpperInvariant() switch
            {
                "SYSTEM" or "GLOBAL" => DatabaseTier.System,
                "SOCIETY" or "SOCIETY_CORE" => DatabaseTier.Society,
                _ => DatabaseTier.FinancialYear
            };

            return (parsed, new DatabaseOperationContext
            {
                Tier = parsed,
                SocietyId = parsed == DatabaseTier.System ? null : societyId,
                FYCode = parsed == DatabaseTier.FinancialYear ? fyCode : null,
                OperationType = op
            });
        }

        private static List<string> GetValidTables(SqliteConnection conn)
        {
            var list = new List<string>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
            return list;
        }

        private static List<EasyDataColumnInfo> GetColumns(SqliteConnection conn, string tableName)
        {
            var cols = new List<EasyDataColumnInfo>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info(\"{EscId(tableName)}\");";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var name = r.GetString(1);
                cols.Add(new EasyDataColumnInfo
                {
                    Name = name,
                    Type = r.IsDBNull(2) ? "TEXT" : r.GetString(2),
                    NotNull = r.GetInt32(3) == 1,
                    IsPrimaryKey = r.GetInt32(5) > 0,
                    IsRedacted = IsSensitiveColumn(name)
                });
            }
            return cols;
        }

        private static bool IsSensitiveColumn(string name) =>
            name.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Token", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("KeyHash", StringComparison.OrdinalIgnoreCase);

        private static object ConvertJsonValue(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => DBNull.Value,
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDecimal(),
            _ => el.GetString() ?? string.Empty
        };

        private static string EscId(string id) => id.Replace("\"", "\"\"");
    }
}
