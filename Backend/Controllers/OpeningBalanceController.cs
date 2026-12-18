// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — OpeningBalanceController (SQLite FY + Society Core)
// Manages Opening Balances for accounts and members per FY & Bill Type
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/opening-balances")]
    [AllowAnonymous]
    public class OpeningBalanceController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OPBAL_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT a.AccountId, a.AccountCode, a.AccountName, COALESCE(g.GroupName, '') AS GroupName,
                           COALESCE(ob.OpeningId, 0) AS OpeningId,
                           COALESCE(ob.DrAmount, 0) AS DrAmount,
                           COALESCE(ob.CrAmount, 0) AS CrAmount,
                           COALESCE(ob.DrCrNature, a.DrCrNature, 'DR') AS DrCrNature,
                           COALESCE(a.OpeningBalance, 0) AS AccountOpBal
                    FROM SocAccount a
                    LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                    LEFT JOIN SocOpeningBalance ob ON a.AccountId = ob.AccountId AND ob.MemberUid IS NULL
                    WHERE a.IsDeleted = 0
                    ORDER BY g.GroupName, a.AccountName;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var dr = Convert.ToDecimal(r["DrAmount"]);
                    var cr = Convert.ToDecimal(r["CrAmount"]);
                    var accBal = Convert.ToDecimal(r["AccountOpBal"]);
                    var drcr = r["DrCrNature"]?.ToString() ?? "DR";
                    var openBal = dr > 0 ? dr : (cr > 0 ? cr : accBal);
                    if (cr > 0 && dr == 0) drcr = "Cr";
                    else if (dr > 0) drcr = "Dr";

                    list.Add(new
                    {
                        openBalId = Convert.ToInt32(r["OpeningId"]),
                        accountId = Convert.ToInt32(r["AccountId"]),
                        accCode = r["AccountCode"]?.ToString() ?? "",
                        accName = r["AccountName"]?.ToString() ?? "",
                        groupName = r["GroupName"]?.ToString() ?? "",
                        openBal,
                        drCr = drcr,
                        drAmount = dr,
                        crAmount = cr,
                        entryDate = (string?)null
                    });
                }

                return Ok(new { success = true, data = list, count = list.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("member-summary")]
        public IActionResult GetMemberOpeningSummary([FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OPBAL_MEM_SUM");
                using var cmd = fyConn.CreateCommand();
                cmd.CommandText = @"
                    WITH MemberTotals AS (
                        SELECT MemberUid, SUM(COALESCE(OpPrincipal, 0) + COALESCE(OpInterest, 0)) AS NetBalance
                        FROM SocMemberOpBalance
                        GROUP BY MemberUid
                    )
                    SELECT
                        COALESCE(SUM(CASE WHEN NetBalance > 0 THEN NetBalance ELSE 0 END), 0) AS TotalDues,
                        COALESCE(SUM(CASE WHEN NetBalance < 0 THEN ABS(NetBalance) ELSE 0 END), 0) AS TotalAdvance
                    FROM MemberTotals;";

                decimal totalDues = 0m, totalAdvance = 0m;
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    totalDues = Convert.ToDecimal(r["TotalDues"]);
                    totalAdvance = Convert.ToDecimal(r["TotalAdvance"]);
                }

                return Ok(new { success = true, totalDues, totalAdvance, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("member")]
        public IActionResult GetMemberOpeningBalances([FromQuery] int societyId, [FromQuery] string? billType, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            var bt = string.IsNullOrWhiteSpace(billType) ? "Maintenance" : billType.Trim();

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);

                // Read existing FY opening balances keyed by MemberUid
                var opMap = new Dictionary<string, (decimal Prin, decimal Int)>(StringComparer.OrdinalIgnoreCase);
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OPBAL_MEM_READ"))
                using (var fyCmd = fyConn.CreateCommand())
                {
                    fyCmd.CommandText = @"
                        SELECT MemberUid, COALESCE(OpPrincipal, 0), COALESCE(OpInterest, 0)
                        FROM SocMemberOpBalance
                        WHERE LOWER(COALESCE(BillType, '')) = LOWER(@bt);";
                    fyCmd.Parameters.AddWithValue("@bt", bt);
                    using var r = fyCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var uid = r.IsDBNull(0) ? "" : r.GetString(0);
                        if (!string.IsNullOrEmpty(uid))
                            opMap[uid] = (Convert.ToDecimal(r.GetValue(1)), Convert.ToDecimal(r.GetValue(2)));
                    }
                }

                // Read society members from Society Core
                var list = new List<object>();
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "OPBAL_MEM_LIST"))
                using (var socCmd = socConn.CreateCommand())
                {
                    socCmd.CommandText = @"
                        SELECT MemberId, MemberUid, MemberCode, MemberName
                        FROM SocMember
                        WHERE IsDeleted = 0
                          AND IsActive = 1
                          AND MemberCode NOT LIKE '%\_del\_%' ESCAPE '\'
                        ORDER BY MemberCode, MemberName;";
                    using var r = socCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var memId = r.GetInt32(0);
                        var memUid = r.IsDBNull(1) ? "" : r.GetString(1);
                        var code = r.IsDBNull(2) ? "" : r.GetString(2);
                        var name = r.IsDBNull(3) ? "" : r.GetString(3);
                        var (prin, obInt) = opMap.TryGetValue(memUid, out var b) ? b : (0m, 0m);
                        list.Add(new
                        {
                            type = "row",
                            id = memId,
                            memberUid = memUid,
                            code = string.IsNullOrWhiteSpace(code) ? $"M-{memId}" : code,
                            name,
                            prin,
                            @int = obInt,
                            total = prin + obInt
                        });
                    }
                }

                return Ok(new { success = true, data = list, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("member")]
        public IActionResult SaveMemberOpeningBalances([FromQuery] int societyId, [FromQuery] string? billType, [FromBody] List<MemberOpBalDto> list, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0 || list == null)
                return BadRequest(new { success = false, message = "societyId and payload are required." });

            var bt = string.IsNullOrWhiteSpace(billType) ? "Maintenance" : billType.Trim();

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);

                // Resolve MemberId -> MemberUid from Society Core
                var idToUid = new Dictionary<int, string>();
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "OPBAL_MEM_UIDS"))
                using (var socCmd = socConn.CreateCommand())
                {
                    socCmd.CommandText = "SELECT MemberId, MemberUid FROM SocMember WHERE IsDeleted = 0 AND IsActive = 1 AND MemberCode NOT LIKE '%\\_del\\_%' ESCAPE '\\';";
                    using var r = socCmd.ExecuteReader();
                    while (r.Read()) idToUid[r.GetInt32(0)] = r.GetString(1);
                }

                int saved = 0;
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OPBAL_MEM_SAVE"))
                using (var tx = fyConn.BeginTransaction())
                {
                    int btId = 0;
                    using (var btCmd = fyConn.CreateCommand())
                    {
                        btCmd.Transaction = tx;
                        btCmd.CommandText = "SELECT BillTypeId FROM SocBillType WHERE LOWER(TRIM(BillTypeName)) = LOWER(TRIM(@bt)) LIMIT 1;";
                        btCmd.Parameters.AddWithValue("@bt", bt);
                        var obj = btCmd.ExecuteScalar();
                        if (obj != null && obj != DBNull.Value) btId = Convert.ToInt32(obj);
                    }

                    foreach (var item in list)
                    {
                        if (!idToUid.TryGetValue(item.Id, out var memUid)) continue;

                        using var del = fyConn.CreateCommand();
                        del.Transaction = tx;
                        del.CommandText = "DELETE FROM SocMemberOpBalance WHERE MemberUid = @uid AND (BillTypeId = @btId OR LOWER(COALESCE(BillType, '')) = LOWER(@bt));";
                        del.Parameters.AddWithValue("@uid", memUid);
                        del.Parameters.AddWithValue("@btId", btId);
                        del.Parameters.AddWithValue("@bt", bt);
                        del.ExecuteNonQuery();

                        using var ins = fyConn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SocMemberOpBalance (SourceSocietyId, MemberUid, BillTypeId, BillType, OpPrincipal, OpInterest)
                            VALUES (@sid, @uid, @btId, @bt, @prin, @intr);";
                        ins.Parameters.AddWithValue("@sid", societyId);
                        ins.Parameters.AddWithValue("@uid", memUid);
                        ins.Parameters.AddWithValue("@btId", btId);
                        ins.Parameters.AddWithValue("@bt", bt);
                        ins.Parameters.AddWithValue("@prin", item.Prin);
                        ins.Parameters.AddWithValue("@intr", item.Int);
                        ins.ExecuteNonQuery();
                        saved++;
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocMemberOpBalance", bt, "UPDATE");
                return Ok(new { success = true, message = $"Saved {saved} member opening balances.", fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("ledger")]
        public IActionResult SaveLedgerOpeningBalances([FromQuery] int societyId, [FromQuery] string? category, [FromQuery] int fyId = 0, [FromBody] List<LedgerOpBalDto>? list = null, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0 || list == null)
                return BadRequest(new { success = false, message = "societyId and payload are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int saved = 0;

                bool isIe = string.Equals(category, "IE", StringComparison.OrdinalIgnoreCase);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OPBAL_LEDGER_SAVE"))
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var item in list)
                    {
                        if (item.Id <= 0) continue;

                        if (isIe)
                        {
                            var prevIsCr = item.PCr > item.PDr;
                            var prevAmt = prevIsCr ? item.PCr : item.PDr;
                            var prevDrcr = prevIsCr ? "CR" : "DR";

                            using var updIe = conn.CreateCommand();
                            updIe.Transaction = tx;
                            updIe.CommandText = @"
                                UPDATE SocAccount SET
                                    PrevYearBalance = @prevAmt,
                                    PrevYearDrCr = @prevDrcr,
                                    UpdatedAtUtc = datetime('now')
                                WHERE AccountId = @accId;";
                            updIe.Parameters.AddWithValue("@prevAmt", prevAmt);
                            updIe.Parameters.AddWithValue("@prevDrcr", prevDrcr);
                            updIe.Parameters.AddWithValue("@accId", item.Id);
                            updIe.ExecuteNonQuery();
                        }
                        else
                        {
                            var isCr = item.Cr > item.Dr;
                            var amt = isCr ? item.Cr : item.Dr;
                            var drcr = isCr ? "CR" : "DR";

                            using var del = conn.CreateCommand();
                            del.Transaction = tx;
                            del.CommandText = "DELETE FROM SocOpeningBalance WHERE AccountId = @accId AND MemberUid IS NULL;";
                            del.Parameters.AddWithValue("@accId", item.Id);
                            del.ExecuteNonQuery();

                            using var ins = conn.CreateCommand();
                            ins.Transaction = tx;
                            ins.CommandText = @"
                                INSERT INTO SocOpeningBalance (AccountId, MemberUid, DrAmount, CrAmount, DrCrNature, SourceFYCode, VerificationStatus)
                                VALUES (@accId, NULL, @dr, @cr, @drcr, @sfy, 'VERIFIED');";
                            ins.Parameters.AddWithValue("@accId", item.Id);
                            ins.Parameters.AddWithValue("@dr", item.Dr);
                            ins.Parameters.AddWithValue("@cr", item.Cr);
                            ins.Parameters.AddWithValue("@drcr", drcr);
                            ins.Parameters.AddWithValue("@sfy", resolvedFy);
                            ins.ExecuteNonQuery();

                            using var updBs = conn.CreateCommand();
                            updBs.Transaction = tx;
                            updBs.CommandText = @"
                                UPDATE SocAccount SET
                                    OpeningBalance = @amt,
                                    DrCrNature = @drcr,
                                    UpdatedAtUtc = datetime('now')
                                WHERE AccountId = @accId;";
                            updBs.Parameters.AddWithValue("@amt", amt);
                            updBs.Parameters.AddWithValue("@drcr", drcr);
                            updBs.Parameters.AddWithValue("@accId", item.Id);
                            updBs.ExecuteNonQuery();
                        }
                        saved++;
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocOpeningBalance", category ?? "LEDGER", "UPDATE");
                return Ok(new { success = true, message = $"Saved opening balances for {saved} ledger accounts.", fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("bulk-save")]
        public IActionResult BulkSave([FromBody] List<OpeningBalModel> list, [FromQuery] string? fyCode = null)
        {
            if (list == null || list.Count == 0)
                return BadRequest(new { success = false, message = "No opening balances provided." });

            var sid = list[0].SocietyId;
            if (sid <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "OPBAL_BULK_SAVE"))
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var item in list)
                    {
                        var isCr = string.Equals(item.DrCr, "Cr", StringComparison.OrdinalIgnoreCase);
                        var dr = isCr ? 0m : item.OpenBal;
                        var cr = isCr ? item.OpenBal : 0m;
                        var drcr = isCr ? "CR" : "DR";

                        using var del = conn.CreateCommand();
                        del.Transaction = tx;
                        del.CommandText = "DELETE FROM SocOpeningBalance WHERE AccountId = @accId AND MemberUid IS NULL;";
                        del.Parameters.AddWithValue("@accId", item.AccountId);
                        del.ExecuteNonQuery();

                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SocOpeningBalance (AccountId, MemberUid, DrAmount, CrAmount, DrCrNature, SourceFYCode, VerificationStatus)
                            VALUES (@accId, NULL, @dr, @cr, @drcr, @sfy, 'VERIFIED');";
                        ins.Parameters.AddWithValue("@accId", item.AccountId);
                        ins.Parameters.AddWithValue("@dr", dr);
                        ins.Parameters.AddWithValue("@cr", cr);
                        ins.Parameters.AddWithValue("@drcr", drcr);
                        ins.Parameters.AddWithValue("@sfy", resolvedFy);
                        ins.ExecuteNonQuery();

                        using var upd = conn.CreateCommand();
                        upd.Transaction = tx;
                        upd.CommandText = "UPDATE SocAccount SET OpeningBalance = @amt, DrCrNature = @drcr, UpdatedAtUtc = datetime('now') WHERE AccountId = @accId;";
                        upd.Parameters.AddWithValue("@amt", item.OpenBal);
                        upd.Parameters.AddWithValue("@drcr", drcr);
                        upd.Parameters.AddWithValue("@accId", item.AccountId);
                        upd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "MASTERS", "SocOpeningBalance", "BULK", "UPDATE");
                return Ok(new { success = true, message = $"Saved opening balances for {list.Count} accounts.", fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class MemberOpBalDto
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public string? Name { get; set; }
        public decimal Prin { get; set; } = 0;
        public decimal Int { get; set; } = 0;
    }

    public class LedgerOpBalDto
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public string? Name { get; set; }
        public decimal Dr { get; set; } = 0;
        public decimal Cr { get; set; } = 0;
        public decimal PDr { get; set; } = 0;
        public decimal PCr { get; set; } = 0;
    }

    public class OpeningBalModel
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public int AccountId { get; set; }
        public decimal OpenBal { get; set; } = 0;
        public string DrCr { get; set; } = "Dr";
        public DateTime? EntryDate { get; set; }
    }
}
