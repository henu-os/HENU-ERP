// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — BillingMasterController (SQLite FY + Society Core)
// Manages Member Billing Matrix & Billing Settings
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/billing-master")]
    [AllowAnonymous]
    public class BillingMasterController : ControllerBase
    {
        private static int GetOrCreateBillTypeId(SqliteConnection conn, string billTypeName)
        {
            var btName = string.IsNullOrWhiteSpace(billTypeName) ? "Maintenance" : billTypeName.Trim();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT BillTypeId FROM SocBillType WHERE LOWER(BillTypeName) = LOWER(@n) OR LOWER(BillTypeCode) = LOWER(@n) LIMIT 1;";
                cmd.Parameters.AddWithValue("@n", btName);
                var obj = cmd.ExecuteScalar();
                if (obj != null && obj != DBNull.Value) return Convert.ToInt32(obj);
            }

            using (var ins = conn.CreateCommand())
            {
                var code = btName.ToUpperInvariant().Replace(" ", "_");
                ins.CommandText = @"
                    INSERT INTO SocBillType (BillTypeCode, BillTypeName, IsActive, SequenceNo)
                    VALUES (@c, @n, 1, 1);
                    SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("@c", code);
                ins.Parameters.AddWithValue("@n", btName);
                return Convert.ToInt32(ins.ExecuteScalar());
            }
        }

        [HttpGet]
        public IActionResult GetMatrix([FromQuery] string billType = "Maintenance", [FromQuery] int societyId = 1, [FromQuery] int billTypeId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);

                var members = new List<(int Id, string Uid, string Code, string Name)>();
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "BM_MEMBERS"))
                using (var mCmd = socConn.CreateCommand())
                {
                    mCmd.CommandText = "SELECT MemberId, MemberUid, MemberCode, MemberName FROM SocMember WHERE IsDeleted = 0 ORDER BY MemberCode, MemberName;";
                    using var r = mCmd.ExecuteReader();
                    while (r.Read())
                        members.Add((r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3)));
                }

                using var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BM_MATRIX");
                int btId = billTypeId > 0 ? billTypeId : GetOrCreateBillTypeId(fyConn, billType);

                var heads = new List<object>();
                using (var hCmd = fyConn.CreateCommand())
                {
                    hCmd.CommandText = @"
                        SELECT h.AccountId, COALESCE(a.AccountCode, '') AS Code, COALESCE(h.DisplayName, a.AccountName, '') AS Name
                        FROM SocBillTypeHead h
                        LEFT JOIN SocAccount a ON h.AccountId = a.AccountId
                        WHERE h.BillTypeId = @btId
                        ORDER BY h.SrNo, h.HeadId;";
                    hCmd.Parameters.AddWithValue("@btId", btId);
                    using var r = hCmd.ExecuteReader();
                    while (r.Read())
                        heads.Add(new { accountId = r.IsDBNull(0) ? 0 : r.GetInt32(0), code = r.GetString(1), name = r.GetString(2) });
                }

                var matrixMap = new Dictionary<string, Dictionary<string, decimal>>(StringComparer.OrdinalIgnoreCase);
                using (var mxCmd = fyConn.CreateCommand())
                {
                    mxCmd.CommandText = "SELECT MemberUid, AccountCode, Amount FROM LegacyBillingMatrix WHERE BillTypeId = @btId;";
                    mxCmd.Parameters.AddWithValue("@btId", btId);
                    using var r = mxCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var uid = r.IsDBNull(0) ? "" : r.GetString(0);
                        var acc = r.IsDBNull(1) ? "" : r.GetString(1);
                        var amt = r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2));
                        if (!matrixMap.TryGetValue(uid, out var d))
                            matrixMap[uid] = d = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                        d[acc] = amt;
                    }
                }

                var opMap = new Dictionary<string, (decimal Prin, decimal Int)>(StringComparer.OrdinalIgnoreCase);
                using (var opCmd = fyConn.CreateCommand())
                {
                    opCmd.CommandText = "SELECT MemberUid, COALESCE(OpPrincipal, 0), COALESCE(OpInterest, 0) FROM SocMemberOpBalance WHERE LOWER(COALESCE(BillType, '')) = LOWER(@bt);";
                    opCmd.Parameters.AddWithValue("@bt", billType);
                    using var r = opCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var uid = r.IsDBNull(0) ? "" : r.GetString(0);
                        if (!string.IsNullOrEmpty(uid))
                            opMap[uid] = (Convert.ToDecimal(r.GetValue(1)), Convert.ToDecimal(r.GetValue(2)));
                    }
                }

                var rows = new List<MemberMatrixRow>();
                foreach (var m in members)
                {
                    var (prin, obInt) = opMap.TryGetValue(m.Uid, out var b) ? b : (0m, 0m);
                    rows.Add(new MemberMatrixRow
                    {
                        MemberId = m.Id,
                        MemNo = m.Code,
                        FlatNo = m.Code,
                        Name = m.Name,
                        Op_Prin = prin,
                        Op_Int = obInt,
                        OpDrCr = prin < 0 ? "Cr" : "Dr",
                        Amounts = matrixMap.TryGetValue(m.Uid, out var aMap) ? aMap : new Dictionary<string, decimal>()
                    });
                }

                return Ok(new { success = true, billTypeId = btId, billType, fyCode = resolvedFy, heads, data = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult SaveMatrix([FromBody] List<SaveMatrixRowModel> rows, [FromQuery] string billType = "Maintenance", [FromQuery] int societyId = 1, [FromQuery] int billTypeId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0 || rows == null)
                return BadRequest(new { success = false, message = "societyId and rows are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                var idToUid = LoadMemberUidMap(mgr, societyId);

                int btId;
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BM_SAVE"))
                using (var tx = fyConn.BeginTransaction())
                {
                    btId = billTypeId > 0 ? billTypeId : GetOrCreateBillTypeId(fyConn, billType);
                    foreach (var row in rows)
                    {
                        if (!idToUid.TryGetValue(row.MemberId, out var memUid)) continue;
                        if (row.Amounts == null) continue;
                        foreach (var kv in row.Amounts)
                        {
                            using var del = fyConn.CreateCommand();
                            del.Transaction = tx;
                            del.CommandText = "DELETE FROM LegacyBillingMatrix WHERE BillTypeId = @btId AND MemberUid = @uid AND AccountCode = @code;";
                            del.Parameters.AddWithValue("@btId", btId);
                            del.Parameters.AddWithValue("@uid", memUid);
                            del.Parameters.AddWithValue("@code", kv.Key);
                            del.ExecuteNonQuery();

                            using var ins = fyConn.CreateCommand();
                            ins.Transaction = tx;
                            ins.CommandText = @"
                                INSERT INTO LegacyBillingMatrix (BillTypeId, MemberUid, AccountCode, Amount, UpdatedAtUtc)
                                VALUES (@btId, @uid, @code, @amt, datetime('now'));";
                            ins.Parameters.AddWithValue("@btId", btId);
                            ins.Parameters.AddWithValue("@uid", memUid);
                            ins.Parameters.AddWithValue("@code", kv.Key);
                            ins.Parameters.AddWithValue("@amt", kv.Value);
                            ins.ExecuteNonQuery();
                        }
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "LegacyBillingMatrix", btId.ToString(), "UPDATE");
                return Ok(new { success = true, message = $"Saved billing matrix for {rows.Count} members." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("bulk-import")]
        public IActionResult BulkImport([FromBody] BulkImportRequestModel model)
        {
            if (model == null || model.SocietyId <= 0 || model.Rows == null)
                return BadRequest(new { success = false, message = "SocietyId and Rows are required." });

            var rows = new List<SaveMatrixRowModel>();
            foreach (var r in model.Rows)
                rows.Add(new SaveMatrixRowModel { MemberId = r.MemberId, Amounts = r.Amounts });

            return SaveMatrix(rows, model.BillType ?? "Maintenance", model.SocietyId, model.BillTypeId, model.FyCode);
        }

        [HttpGet("settings")]
        public IActionResult GetSettings([FromQuery] string billType = "Maintenance", [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BM_SETTINGS_GET");
                int btId = GetOrCreateBillTypeId(conn, billType);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT RoundingMode FROM SocBillingSetting WHERE BillTypeId = @btId LIMIT 1;";
                cmd.Parameters.AddWithValue("@btId", btId);
                var raw = cmd.ExecuteScalar()?.ToString() ?? "";
                var parts = raw.Split('|');
                return Ok(new
                {
                    success = true,
                    gstCalc = parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0]) ? parts[0] : "MANUAL",
                    interestCalc = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : "MANUAL"
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("settings")]
        public IActionResult SaveSettings([FromBody] BillingSettingModel model, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode ?? model.FyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BM_SETTINGS_SAVE"))
                using (var tx = conn.BeginTransaction())
                {
                    int btId = GetOrCreateBillTypeId(conn, model.BillType ?? "Maintenance");
                    var encoded = $"{model.GSTCalc ?? "MANUAL"}|{model.InterestCalc ?? "MANUAL"}";

                    using (var del = conn.CreateCommand())
                    {
                        del.Transaction = tx;
                        del.CommandText = "DELETE FROM SocBillingSetting WHERE BillTypeId = @btId;";
                        del.Parameters.AddWithValue("@btId", btId);
                        del.ExecuteNonQuery();
                    }
                    using (var ins = conn.CreateCommand())
                    {
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO SocBillingSetting (BillTypeId, DueDays, GraceDays, RoundingMode) VALUES (@btId, 15, 0, @mode);";
                        ins.Parameters.AddWithValue("@btId", btId);
                        ins.Parameters.AddWithValue("@mode", encoded);
                        ins.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocBillingSetting", model.BillType ?? "Maintenance", "UPDATE");
                return Ok(new { success = true, message = "Calculation settings saved successfully!" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static Dictionary<int, string> LoadMemberUidMap(Database.Foundation.DatabaseManager mgr, int societyId)
        {
            var map = new Dictionary<int, string>();
            using var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "BM_MEMBER_MAP");
            using var cmd = socConn.CreateCommand();
            cmd.CommandText = "SELECT MemberId, MemberUid FROM SocMember WHERE IsDeleted = 0;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetInt32(0)] = r.GetString(1);
            return map;
        }
    }

    public class MemberMatrixRow
    {
        public int MemberId { get; set; }
        public string MemNo { get; set; } = "";
        public string FlatNo { get; set; } = "";
        public string Name { get; set; } = "";
        public string Wing { get; set; } = "";
        public decimal Sqft { get; set; }
        public decimal Op_Prin { get; set; }
        public string OpDrCr { get; set; } = "Dr";
        public decimal Op_Int { get; set; }
        public Dictionary<string, decimal> Amounts { get; set; } = new();
    }

    public class SaveMatrixRowModel
    {
        public int MemberId { get; set; }
        public string MemNo { get; set; } = "";
        public string Wing { get; set; } = "";
        public string Name { get; set; } = "";
        public decimal Sqft { get; set; }
        public decimal Op_Prin { get; set; }
        public decimal Op_Int { get; set; }
        public Dictionary<string, decimal>? Amounts { get; set; }
        public bool Checked { get; set; }
    }

    public class BillingSettingModel
    {
        public string? FyCode { get; set; }
        public string? BillType { get; set; }
        public string? GSTCalc { get; set; }
        public string? InterestCalc { get; set; }
    }

    public class BulkImportRowModel
    {
        public int MemberId { get; set; }
        public string? MemberCode { get; set; }
        public string? MemNo { get; set; }
        public Dictionary<string, decimal>? Amounts { get; set; }
    }

    public class BulkImportRequestModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int BillTypeId { get; set; }
        public string? BillType { get; set; }
        public List<BulkImportRowModel> Rows { get; set; } = new();
    }
}
