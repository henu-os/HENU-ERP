// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — GroupController (SQLite Financial Year)
// GET    /api/groups?societyId=X&fyCode=FY_YYYY_YY
// GET    /api/groups/{id}?societyId=X&fyCode=FY_YYYY_YY
// GET    /api/groups/next-code?societyId=X&mainId=Y&fyCode=FY_YYYY_YY
// POST   /api/groups
// PUT    /api/groups/{id}
// DELETE /api/groups/{id}?societyId=X&fyCode=FY_YYYY_YY
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/groups")]
    [AllowAnonymous]
    public class GroupController : ControllerBase
    {
        private static readonly (string name, int mainId, string code)[] DefaultGroups = new[]
        {
            ("Cost of Land", 1, "AS-01"),
            ("Cash & Bank Balance", 1, "AS-02"),
            ("Investments", 1, "AS-03"),
            ("Sundry Debtors", 1, "AS-04"),
            ("Dues from Members", 1, "AS-05"),
            ("Fixed Assets", 1, "AS-06"),
            ("Current Assets", 1, "AS-07"),
            ("Cost of Construction", 1, "AS-08"),
            ("Misc.Assets", 1, "AS-09"),
            ("Accrued Interest", 1, "AS-10"),
            ("Income & Expenditure", 1, "AS-11"),
            ("Advance & Deposit", 1, "AS-12"),
            ("INPUT GST", 1, "AS-13"),

            ("Current Liabilities & Provisions", 2, "LI-01"),
            ("Advances & Deposits", 2, "LI-02"),
            ("Issued, Sub. & Paid Up Captial", 2, "LI-03"),
            ("Cost of Construction", 2, "LI-04"),
            ("Common Welfare Fund", 2, "LI-05"),
            ("Ammenity Fund", 2, "LI-06"),
            ("Building Repair Fund", 2, "LI-07"),
            ("Income & Expenditure", 2, "LI-08"),
            ("Sinking Fund", 2, "LI-09"),
            ("Reserve Fund", 2, "LI-10"),
            ("Sundry Creditors", 2, "LI-11"),
            ("Education Fund", 2, "LI-12"),
            ("Major Repair Fund", 2, "LI-13"),
            ("Advance from Members", 2, "LI-14"),
            ("OUTPUT GST", 2, "LI-15"),

            ("Maintenance & Service Charges", 3, "IN-01"),
            ("Interest Received From", 3, "IN-02"),
            ("Other Sources", 3, "IN-03"),
            ("Rent & Taxes", 3, "IN-04"),

            ("Rent, Rates & Taxes", 4, "EX-01"),
            ("Establishment Expenses", 4, "EX-02"),
            ("Maintenance", 4, "EX-03"),
            ("Others", 4, "EX-04")
        };

        private static string MainIdToNature(int mainId) => mainId switch
        {
            1 => "ASSET",
            2 => "LIABILITY",
            3 => "INCOME",
            4 => "EXPENSE",
            _ => "ASSET"
        };

        private static int NatureToMainId(string? nature, string? mainGroup)
        {
            if (int.TryParse(mainGroup, out var parsed) && parsed is >= 1 and <= 4) return parsed;
            return (nature ?? "").Trim().ToUpperInvariant() switch
            {
                "LIABILITY" => 2,
                "INCOME" => 3,
                "EXPENSE" or "EXPENDITURE" => 4,
                _ => 1
            };
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll([FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return Ok(new { success = true, data = new List<object>(), count = 0 });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "GROUP_LIST");
                EnsureDefaultGroups(conn);

                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT GroupId, GroupUid, GroupCode, GroupName, ParentGroupId,
                           Nature, IsActive, RegionalName, MainGroup, GroupType, SubtotalFlag, IsSystemDefault, UpdatedAtUtc
                    FROM SocGroup
                    WHERE IsActive = 1
                      AND NOT (
                          GroupCode = 'MIG_DEFAULT'
                          AND NOT EXISTS (
                              SELECT 1 FROM SocAccount a
                              WHERE a.GroupId = SocGroup.GroupId AND a.IsDeleted = 0
                          )
                      )
                    ORDER BY
                        CASE UPPER(Nature)
                            WHEN 'INCOME' THEN 1
                            WHEN 'EXPENSE' THEN 2
                            WHEN 'EXPENDITURE' THEN 2
                            WHEN 'ASSET' THEN 3
                            WHEN 'LIABILITY' THEN 4
                            ELSE 5
                        END, GroupCode, GroupName;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(MapGroup(r, societyId));

                return Ok(new { success = true, data = list, count = list.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "GROUP_GET");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT GroupId, GroupUid, GroupCode, GroupName, ParentGroupId,
                           Nature, IsActive, RegionalName, MainGroup, GroupType, SubtotalFlag, IsSystemDefault, UpdatedAtUtc
                    FROM SocGroup
                    WHERE GroupId = @id AND IsActive = 1 LIMIT 1;";
                cmd.Parameters.AddWithValue("@id", id);

                using var r = cmd.ExecuteReader();
                if (!r.Read()) return NotFound(new { success = false, message = "Group not found." });

                return Ok(new { success = true, data = MapGroup(r, societyId) });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("next-code")]
        public IActionResult GetNextCode([FromQuery] int societyId, [FromQuery] int mainId, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0 || mainId <= 0)
                return BadRequest(new { success = false, message = "societyId and mainId are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "GROUP_NEXT_CODE");
                return Ok(new { success = true, nextCode = AutoGenerateCode(conn, mainId) });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] GroupModel model)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            if (string.IsNullOrWhiteSpace(model.GrpName)) return BadRequest(new { success = false, message = "GrpName is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, model.FyCode);
                int newId;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "GROUP_CREATE"))
                {
                    var mainId = model.GrpMainId <= 0 ? 1 : model.GrpMainId;
                    if (string.IsNullOrWhiteSpace(model.GrpCode))
                        model.GrpCode = AutoGenerateCode(conn, mainId);

                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        INSERT INTO SocGroup
                            (GroupUid, GroupCode, GroupName, ParentGroupId, Nature, IsActive, RegionalName, MainGroup, GroupType, SubtotalFlag, IsSystemDefault, UpdatedAtUtc)
                        VALUES
                            (@uid, @code, @name, @parentId, @nature, 1, @marname, @mainGrp, @gtype, @sub, @sysDef, datetime('now'));
                        SELECT last_insert_rowid();";
                    AddGroupParams(cmd, model, mainId);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocGroup", newId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Group created successfully.", groupId = newId, grpCode = model.GrpCode });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Group code already exists in this society." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] GroupModel model)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, model.FyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "GROUP_UPDATE"))
                {
                    bool isSysDef = false;
                    string curCode = "";
                    string curName = "";
                    int curMainId = 1;
                    using (var chk = conn.CreateCommand())
                    {
                        chk.CommandText = "SELECT IsSystemDefault, GroupType, GroupCode, GroupName, Nature, MainGroup FROM SocGroup WHERE GroupId = @id AND IsActive = 1;";
                        chk.Parameters.AddWithValue("@id", id);
                        using var r = chk.ExecuteReader();
                        if (!r.Read())
                            return NotFound(new { success = false, message = "Group not found." });
                        var sysFlag = !r.IsDBNull(0) && Convert.ToInt32(r.GetValue(0)) != 0;
                        var gTypeStr = r.IsDBNull(1) ? "" : r.GetValue(1).ToString();
                        isSysDef = sysFlag || gTypeStr == "2" || string.Equals(gTypeStr, "SYSTEM", StringComparison.OrdinalIgnoreCase);
                        curCode = r.IsDBNull(2) ? "" : r.GetString(2);
                        curName = r.IsDBNull(3) ? "" : r.GetString(3);
                        curMainId = NatureToMainId(r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5));
                    }

                    var mainId = model.GrpMainId <= 0 ? 1 : model.GrpMainId;
                    if (isSysDef)
                    {
                        var reqCode = (model.GrpCode ?? "").Trim();
                        var reqName = (model.GrpName ?? "").Trim();
                        if ((!string.IsNullOrEmpty(reqCode) && !string.Equals(reqCode, curCode, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(reqName) && !string.Equals(reqName, curName, StringComparison.OrdinalIgnoreCase)) ||
                            mainId != curMainId)
                        {
                            return BadRequest(new { success = false, message = "Default system groups cannot be renamed, recoded, or moved to another Main Group." });
                        }
                        model.GrpType = 2;
                    }

                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        UPDATE SocGroup SET
                            GroupCode     = COALESCE(@code, GroupCode),
                            GroupName     = @name,
                            ParentGroupId = @parentId,
                            Nature        = @nature,
                            RegionalName  = @marname,
                            MainGroup     = @mainGrp,
                            SubtotalFlag  = @sub,
                            UpdatedAtUtc  = datetime('now')
                        WHERE GroupId = @id AND IsActive = 1;";
                    AddGroupParams(cmd, model, mainId);
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Group not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocGroup", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Group updated successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "GROUP_DELETE"))
                {
                    using (var chkDef = conn.CreateCommand())
                    {
                        chkDef.CommandText = "SELECT IsSystemDefault, GroupType FROM SocGroup WHERE GroupId = @id AND IsActive = 1;";
                        chkDef.Parameters.AddWithValue("@id", id);
                        using var r = chkDef.ExecuteReader();
                        if (!r.Read()) return NotFound(new { success = false, message = "Group not found." });
                        var sysDef = !r.IsDBNull(0) && Convert.ToInt32(r.GetValue(0)) != 0;
                        var gType = r.IsDBNull(1) ? "" : r.GetValue(1).ToString();
                        if (sysDef || gType == "2" || string.Equals(gType, "SYSTEM", StringComparison.OrdinalIgnoreCase))
                            return BadRequest(new { success = false, message = "Default system groups cannot be deleted at any cost." });
                    }

                    using (var chkAcc = conn.CreateCommand())
                    {
                        chkAcc.CommandText = "SELECT COUNT(*) FROM SocAccount WHERE GroupId = @id AND IsDeleted = 0;";
                        chkAcc.Parameters.AddWithValue("@id", id);
                        var count = Convert.ToInt64(chkAcc.ExecuteScalar() ?? 0L);
                        if (count > 0)
                            return Conflict(new { success = false, message = $"Cannot delete: {count} account ledgers belong to this group." });
                    }

                    using var delCmd = conn.CreateCommand();
                    delCmd.CommandText = "DELETE FROM SocGroup WHERE GroupId = @id;";
                    delCmd.Parameters.AddWithValue("@id", id);
                    delCmd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocGroup", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Group deleted successfully from database." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [Obsolete("Legacy PostgreSQL shim kept only for unmigrated SocietyController. Remove when SocietyController migrates to SQLite.")]
        public static void EnsureDefaultGroups(Npgsql.NpgsqlConnection conn, int societyId)
        {
            if (societyId <= 0) return;
            foreach (var g in DefaultGroups)
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = @"
                    INSERT INTO jeevika_erp.SocGroup
                        (SocietyId, GrpCode, GrpName, GrpMainId, GrpPrimaryName, GrpType, GrpSubtotal, IsDeleted, CreatedAt)
                    SELECT @sid, @code, @name, @mainId, @name, 2, FALSE, FALSE, NOW()
                    WHERE NOT EXISTS (
                        SELECT 1 FROM jeevika_erp.SocGroup
                        WHERE SocietyId = @sid AND GrpCode = @code
                    );";
                ins.Parameters.AddWithValue("@sid", societyId);
                ins.Parameters.AddWithValue("@code", g.code);
                ins.Parameters.AddWithValue("@name", g.name);
                ins.Parameters.AddWithValue("@mainId", g.mainId);
                ins.ExecuteNonQuery();
            }
        }

        public static void EnsureDefaultGroups(SqliteConnection conn)
        {
            using var tx = conn.BeginTransaction();
            foreach (var g in DefaultGroups)
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = @"
                    INSERT OR IGNORE INTO SocGroup
                        (GroupUid, GroupCode, GroupName, Nature, IsActive, MainGroup, GroupType, SubtotalFlag, IsSystemDefault, UpdatedAtUtc)
                    VALUES
                        (@uid, @code, @name, @nature, 1, @mainGrp, 'SYSTEM', 0, 1, datetime('now'));";
                ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@code", g.code);
                ins.Parameters.AddWithValue("@name", g.name);
                ins.Parameters.AddWithValue("@nature", MainIdToNature(g.mainId));
                ins.Parameters.AddWithValue("@mainGrp", g.mainId.ToString());
                ins.ExecuteNonQuery();

                // Ensure migrated/existing default groups carry SYSTEM / IsSystemDefault = 1 so (D) badge appears
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = @"
                    UPDATE SocGroup
                    SET GroupType = 'SYSTEM',
                        IsSystemDefault = 1
                    WHERE GroupCode = @code
                      AND (IsSystemDefault = 0 OR GroupType IS NULL OR UPPER(GroupType) != 'SYSTEM');";
                upd.Parameters.AddWithValue("@code", g.code);
                upd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        private static string AutoGenerateCode(SqliteConnection conn, int mainId)
        {
            string pfx = mainId switch { 1 => "AS", 2 => "LI", 3 => "IN", 4 => "EX", _ => "AS" };
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT GroupCode FROM SocGroup WHERE GroupCode LIKE @pfx AND IsActive = 1 ORDER BY GroupCode DESC;";
            cmd.Parameters.AddWithValue("@pfx", $"{pfx}-%");
            int max = 0;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var numPart = r.GetString(0).Replace($"{pfx}-", "").Trim();
                if (int.TryParse(numPart, out int n) && n > max) max = n;
            }
            int next = max + 1;
            return $"{pfx}-{(next < 10 ? "0" + next : next.ToString())}";
        }

        private static object MapGroup(SqliteDataReader r, int societyId)
        {
            string S(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? ""; }
            int I(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i)); }
            bool B(string col) { var i = r.GetOrdinal(col); return !r.IsDBNull(i) && Convert.ToInt32(r.GetValue(i)) != 0; }

            var id = I("GroupId");
            var code = S("GroupCode");
            var sysDef = B("IsSystemDefault") || string.Equals(S("GroupType"), "SYSTEM", StringComparison.OrdinalIgnoreCase) || S("GroupType") == "2";
            var typeInt = sysDef ? 2 : 1;
            var mainId = NatureToMainId(S("Nature"), S("MainGroup"));

            return new
            {
                socGroupId = id,
                groupId = id,
                societyId,
                grpCode = code,
                _code = sysDef ? $"{code} (D)" : code,
                grpName = S("GroupName"),
                grpMarName = S("RegionalName"),
                grpMainId = mainId,
                grpPrimaryId = r.IsDBNull(r.GetOrdinal("ParentGroupId")) ? (int?)null : Convert.ToInt32(r["ParentGroupId"]),
                grpPrimaryName = S("GroupName"),
                grpType = typeInt,
                grpSubtotal = B("SubtotalFlag") ? "True" : "False",
                isDeleted = !B("IsActive"),
                createdAt = S("UpdatedAtUtc")
            };
        }

        private static void AddGroupParams(SqliteCommand cmd, GroupModel m, int mainId)
        {
            var isSys = m.GrpType == 2;
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@code", (object?)m.GrpCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@name", m.GrpName.Trim());
            cmd.Parameters.AddWithValue("@parentId", m.GrpPrimaryId.HasValue ? (object)m.GrpPrimaryId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@nature", MainIdToNature(mainId));
            cmd.Parameters.AddWithValue("@marname", (object?)m.GrpMarName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mainGrp", mainId.ToString());
            cmd.Parameters.AddWithValue("@gtype", isSys ? "SYSTEM" : "USER");
            cmd.Parameters.AddWithValue("@sub", m.GrpSubtotal ? 1 : 0);
            cmd.Parameters.AddWithValue("@sysDef", isSys ? 1 : 0);
        }
    }

    public class GroupModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public string? GrpCode { get; set; }
        public string GrpName { get; set; } = "";
        public string? GrpMarName { get; set; }
        public int GrpMainId { get; set; } = 1;
        public int? GrpPrimaryId { get; set; }
        public string? GrpPrimaryName { get; set; }
        public int GrpType { get; set; } = 1;
        public bool GrpSubtotal { get; set; } = false;
    }
}
