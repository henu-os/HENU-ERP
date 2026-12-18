// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — MemberReceiptReversalController (SQLite FY)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/receipt-reversals")]
    [Route("api/member-receipt-reversals")]
    [AllowAnonymous]
    public class MemberReceiptReversalController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetReversals([FromQuery] int societyId = 0, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return Ok(new List<object>());

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                var membersByUid = new Dictionary<string, (string Code, string Name, string Flat)>(StringComparer.OrdinalIgnoreCase);
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "REV_LIST_MEM"))
                using (var mCmd = sConn.CreateCommand())
                {
                    mCmd.CommandText = @"
                        SELECT COALESCE(m.MemberUid, ''), COALESCE(m.MemberCode, ''), COALESCE(m.MemberName, ''), COALESCE(u.Wing, ''), COALESCE(u.UnitNo, '')
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE COALESCE(m.IsDeleted, 0) = 0;";
                    using var mr = mCmd.ExecuteReader();
                    while (mr.Read())
                    {
                        var uid = mr.GetString(0).Trim();
                        var code = mr.GetString(1).Trim();
                        var name = mr.GetString(2).Trim();
                        var w = mr.GetString(3).Trim();
                        var u = mr.GetString(4).Trim();
                        var flat = !string.IsNullOrEmpty(w) ? $"{w}-{u}" : u;
                        if (!string.IsNullOrEmpty(uid) && !membersByUid.ContainsKey(uid)) membersByUid[uid] = (code, name, flat);
                    }
                }

                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "REV_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT vh.VoucherId, vh.VoucherNo, vh.VoucherDate, vh.TotalAmount, vh.ReferenceNo, vh.Narration, vh.ReversalReason, vh.Status,
                           COALESCE(mr.MemberUid, ''), COALESCE(a.AccountName, ''), COALESCE(mr.InstrumentNo, ''), COALESCE(mr.InstrumentDate, ''), COALESCE(mr.ReferenceNo, '')
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocMemberReceipt mr ON mr.ReceiptNo = vh.ReferenceNo
                    LEFT JOIN SocAccount a ON a.AccountId = mr.CashBankAccountId
                    WHERE UPPER(vh.VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV')
                      AND UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                    ORDER BY vh.VoucherDate DESC, vh.VoucherId DESC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var mUid = r.IsDBNull(8) ? "" : r.GetString(8);
                    membersByUid.TryGetValue(mUid, out var mem);
                    var narr = r.IsDBNull(5) ? "" : r.GetString(5);
                    string bType = "Maintenance";
                    if (narr.IndexOf("clubhouse", StringComparison.OrdinalIgnoreCase) >= 0) bType = "Clubhouse";
                    else if (narr.IndexOf("major repair", StringComparison.OrdinalIgnoreCase) >= 0) bType = "Major Repair";
                    else if (narr.IndexOf("sinking", StringComparison.OrdinalIgnoreCase) >= 0) bType = "Sinking Fund";

                    list.Add(new
                    {
                        reversalId = r.GetInt32(0),
                        reversalNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        reversalDate = r.IsDBNull(2) ? "" : r.GetString(2),
                        billType = bType,
                        cashBank = r.IsDBNull(9) ? "" : r.GetString(9),
                        personName = string.IsNullOrEmpty(mem.Name) ? "" : $"{mem.Name} ({mem.Flat})",
                        memberName = mem.Name ?? "",
                        flatNo = mem.Flat ?? "",
                        wingFlat = mem.Flat ?? "",
                        amount = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3)),
                        chqNo = r.IsDBNull(10) ? "" : r.GetString(10),
                        chqDate = r.IsDBNull(11) ? "" : r.GetString(11),
                        billNo = r.IsDBNull(12) ? "" : r.GetString(12),
                        receiptNo = r.IsDBNull(4) ? "" : r.GetString(4),
                        particular1 = narr,
                        narration = narr,
                        reason = r.IsDBNull(6) ? "" : r.GetString(6),
                        status = r.IsDBNull(7) ? "POSTED" : r.GetString(7)
                    });
                }

                return Ok(list);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult CreateReversal([FromBody] ReceiptReversalModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || model.Amount <= 0)
                return BadRequest(new { success = false, message = "SocietyId and positive Amount are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int voucherId;
                string revNo = string.IsNullOrWhiteSpace(model.ReversalNo) ? $"REV-{DateTime.UtcNow:yyyyMMddHHmmss}" : model.ReversalNo.Trim();

                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "REV_CREATE"))
                using (var tx = conn.BeginTransaction())
                {
                    using (var cleanCmd = conn.CreateCommand())
                    {
                        cleanCmd.Transaction = tx;
                        cleanCmd.CommandText = @"
                            DELETE FROM SocVoucherDetail WHERE VoucherId IN (
                                SELECT VoucherId FROM SocVoucherHeader
                                WHERE VoucherNo = @vno AND UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV')
                                  AND UPPER(COALESCE(Status, '')) = 'DELETED'
                            );
                            DELETE FROM SocVoucherHeader
                            WHERE VoucherNo = @vno AND UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV')
                              AND UPPER(COALESCE(Status, '')) = 'DELETED';";
                        cleanCmd.Parameters.AddWithValue("@vno", revNo);
                        cleanCmd.ExecuteNonQuery();
                    }

                    using (var ins = conn.CreateCommand())
                    {
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (VoucherUid, VoucherType, VoucherNo, VoucherDate, TotalAmount, ReferenceNo, Narration, ReversalReason, Status, CreatedBy)
                            VALUES
                                (@uid, 'MemberReceiptReversal', @vno, @vdt, @amt, @ref, @narr, @reason, 'POSTED', 'ADMIN');
                            SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                        ins.Parameters.AddWithValue("@vno", revNo);
                        ins.Parameters.AddWithValue("@vdt", model.ReversalDate.ToString("yyyy-MM-dd"));
                        ins.Parameters.AddWithValue("@amt", model.Amount);
                        ins.Parameters.AddWithValue("@ref", (object?)(model.ReceiptNo ?? model.BillNo) ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@narr", (object?)(model.Narration ?? model.Particular1) ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@reason", (object?)(model.ReturnReason ?? model.Reason) ?? DBNull.Value);
                        voucherId = Convert.ToInt32(ins.ExecuteScalar());
                    }

                    // Mark original receipt as REVERSED if supplied
                    if (!string.IsNullOrWhiteSpace(model.ReceiptNo))
                    {
                        using var updR = conn.CreateCommand();
                        updR.Transaction = tx;
                        updR.CommandText = "UPDATE SocMemberReceipt SET Status = 'REVERSED' WHERE ReceiptNo = @rno;";
                        updR.Parameters.AddWithValue("@rno", model.ReceiptNo.Trim());
                        updR.ExecuteNonQuery();
                    }

                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", voucherId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Receipt reversal created.", reversalId = voucherId, reversalNo = revNo });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult UpdateReversal(int id, [FromBody] ReceiptReversalModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || model.Amount <= 0)
                return BadRequest(new { success = false, message = "SocietyId and positive Amount are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int rows = 0;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "REV_UPDATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocVoucherHeader
                        SET VoucherDate = @vdt, TotalAmount = @amt, ReferenceNo = @ref,
                            Narration = @narr, ReversalReason = @reason, UpdatedAtUtc = datetime('now')
                        WHERE VoucherId = @id AND UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV')
                          AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@vdt", model.ReversalDate.ToString("yyyy-MM-dd"));
                    cmd.Parameters.AddWithValue("@amt", model.Amount);
                    cmd.Parameters.AddWithValue("@ref", (object?)(model.ReceiptNo ?? model.BillNo) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@narr", (object?)(model.Narration ?? model.Particular1) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@reason", (object?)(model.ReturnReason ?? model.Reason) ?? DBNull.Value);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Member receipt reversal not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Receipt reversal updated.", reversalId = id });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{*id}")]
        public IActionResult DeleteReversal(string id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows = 0;
                var decodedId = Uri.UnescapeDataString(id ?? "").Trim();
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "REV_DELETE"))
                using (var tx = conn.BeginTransaction())
                {
                    bool isNum = int.TryParse(decodedId, out int numId);
                    var matchedIds = new List<int>();
                    using (var fCmd = conn.CreateCommand())
                    {
                        fCmd.Transaction = tx;
                        fCmd.CommandText = isNum
                            ? "SELECT VoucherId FROM SocVoucherHeader WHERE (VoucherId = @numId OR VoucherNo = @vno) AND UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV') AND UPPER(COALESCE(Status, '')) != 'DELETED';"
                            : "SELECT VoucherId FROM SocVoucherHeader WHERE VoucherNo = @vno AND UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV') AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                        if (isNum) fCmd.Parameters.AddWithValue("@numId", numId);
                        fCmd.Parameters.AddWithValue("@vno", decodedId);
                        using var r = fCmd.ExecuteReader();
                        while (r.Read()) matchedIds.Add(r.GetInt32(0));
                    }

                    foreach (var vid in matchedIds)
                    {
                        using (var dCmd = conn.CreateCommand())
                        {
                            dCmd.Transaction = tx;
                            dCmd.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                            dCmd.Parameters.AddWithValue("@vid", vid);
                            dCmd.ExecuteNonQuery();
                        }
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId = @vid;";
                            cmd.Parameters.AddWithValue("@vid", vid);
                            rows += cmd.ExecuteNonQuery();
                        }
                    }
                    tx.Commit();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Member receipt reversal not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", decodedId, "DELETE");
                return Ok(new { success = true, message = "Member receipt reversal deleted successfully.", rowsAffected = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("purge-all")]
        [HttpPost("purge-all")]
        public IActionResult PurgeAllReversals([FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "REV_PURGE"))
                using (var tx = conn.BeginTransaction())
                {
                    using (var d = conn.CreateCommand())
                    {
                        d.Transaction = tx;
                        d.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV'));";
                        d.ExecuteNonQuery();
                    }
                    using (var h = conn.CreateCommand())
                    {
                        h.Transaction = tx;
                        h.CommandText = "DELETE FROM SocVoucherHeader WHERE UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV');";
                        h.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", "REV_PURGE", "DELETE");
                return Ok(new { success = true, message = "All receipt reversals purged successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class ReceiptReversalModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; }
        public int MemberId { get; set; }
        public string? ReversalNo { get; set; }
        public string? ReceiptNo { get; set; }
        public string? BillType { get; set; }
        public DateTime ReversalDate { get; set; } = DateTime.Today;
        public decimal Amount { get; set; } = 0;
        public decimal PrincipalRestored { get; set; } = 0;
        public decimal InterestRestored { get; set; } = 0;
        public string? CashBankCode { get; set; }
        public string? CashBankName { get; set; }
        public string? CashBank { get; set; }
        public string? ChqNo { get; set; }
        public DateTime? ChqDate { get; set; }
        public string? BankName { get; set; }
        public string? PersonName { get; set; }
        public string? MemberName { get; set; }
        public string? MemberCode { get; set; }
        public string? FlatNo { get; set; }
        public string? BillNo { get; set; }
        public string? ReturnReason { get; set; }
        public string? Reason { get; set; }
        public string? Narration { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
    }
}
