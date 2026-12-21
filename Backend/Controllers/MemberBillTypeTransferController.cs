// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — MemberBillTypeTransferController (3-Tier SQLite)
// Handles Member Bill Type Transfer Entries & Double-Entry Ledger Posting
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/member-bill-type-transfers")]
    [Route("api/member-transfers")]
    [AllowAnonymous]
    public class MemberBillTypeTransferController : ControllerBase
    {
        private sealed record MemberSnap(int MemberId, string MemCode, string MemName, string Wing, string FlatNo);

        // ── GET /api/member-bill-type-transfers?societyId=X&fyId=Y ──
        [HttpGet]
        public IActionResult GetTransfers([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return Ok(new { success = true, data = new List<object>(), count = 0 });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);

                // Load members from Society Core DB
                var members = new List<MemberSnap>();
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_TRANSFER_MEMBERS_READ"))
                {
                    using var mCmd = sConn.CreateCommand();
                    mCmd.CommandText = @"
                        SELECT m.MemberId, COALESCE(m.MemberCode,''), COALESCE(m.MemberName,''), COALESCE(u.Wing,''), COALESCE(u.UnitNo,'')
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE COALESCE(m.IsDeleted, 0) = 0;";
                    using var mr = mCmd.ExecuteReader();
                    while (mr.Read())
                    {
                        members.Add(new MemberSnap(
                            Convert.ToInt32(mr.GetValue(0)),
                            mr.GetString(1),
                            mr.GetString(2),
                            mr.GetString(3),
                            mr.GetString(4)));
                    }
                }

                MemberSnap? MatchMember(string personCode, string refNo, string personName)
                {
                    if (!string.IsNullOrWhiteSpace(personCode))
                    {
                        var byCode = members.FirstOrDefault(m => m.MemCode.Equals(personCode, StringComparison.OrdinalIgnoreCase));
                        if (byCode != null) return byCode;
                        if (int.TryParse(personCode, out var pid))
                        {
                            var byId = members.FirstOrDefault(m => m.MemberId == pid);
                            if (byId != null) return byId;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(refNo))
                    {
                        var byWf = members.FirstOrDefault(m => $"{m.Wing}-{m.FlatNo}".Equals(refNo, StringComparison.OrdinalIgnoreCase));
                        if (byWf != null) return byWf;
                    }
                    if (!string.IsNullOrWhiteSpace(personName))
                    {
                        var byName = members.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.MemName) && personName.Contains(m.MemName, StringComparison.OrdinalIgnoreCase));
                        if (byName != null) return byName;
                    }
                    return null;
                }

                using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_TRANSFERS_READ");
                EnsureTransferColumns(fConn);
                using var cmd = fConn.CreateCommand();
                cmd.CommandText = @"
                    SELECT VoucherId, VoucherNo, VoucherDate, TotalAmount, ReferenceNo, Narration, Status,
                           COALESCE(TransType, ''), COALESCE(ChqNo, ''), COALESCE(ChqDate, ''), COALESCE(BankName, ''), COALESCE(UserRefNo, '')
                    FROM SocVoucherHeader
                    WHERE VoucherType = 'BillTypeTransfer' AND UPPER(COALESCE(Status, '')) != 'DELETED'
                    ORDER BY VoucherDate DESC, VoucherId DESC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var vId = Convert.ToInt32(r["VoucherId"]);
                    var vNo = r["VoucherNo"]?.ToString() ?? "";
                    var vDateRaw = r["VoucherDate"]?.ToString() ?? "";
                    var vDate = DateTime.TryParse(vDateRaw, out var dt) ? dt.ToString("yyyy-MM-dd") : vDateRaw;
                    var amt = r["TotalAmount"] == DBNull.Value ? 0m : Convert.ToDecimal(r["TotalAmount"]);
                    var refStr = r["ReferenceNo"]?.ToString() ?? "";
                    var narr = r["Narration"]?.ToString() ?? "";
                    var status = r["Status"]?.ToString() ?? "Posted";
                    var transType = r.IsDBNull(7) ? "" : r.GetString(7);
                    var chqNo = r.IsDBNull(8) ? "" : r.GetString(8);
                    var chqDate = r.IsDBNull(9) ? "" : r.GetString(9);
                    var bankName = r.IsDBNull(10) ? "" : r.GetString(10);
                    var userRefNo = r.IsDBNull(11) ? "" : r.GetString(11);

                    var parts = refStr.Split('|');
                    var leftBt = parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0]) ? parts[0] : "Major Repair";
                    var leftType = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : "Dr";
                    var rightBt = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : "Maintenance";
                    var rightType = parts.Length > 3 && !string.IsNullOrWhiteSpace(parts[3]) ? parts[3] : "Cr";
                    var flatNo = parts.Length > 4 ? parts[4] : "";
                    var part2 = parts.Length > 5 ? parts[5] : "Approved by Society";

                    var m1IdStr = parts.Length > 6 ? parts[6] : "";
                    var m2IdStr = parts.Length > 7 ? parts[7] : "";
                    var m1CodeStr = parts.Length > 8 ? parts[8] : "";
                    var m2CodeStr = parts.Length > 9 ? parts[9] : "";
                    var m2FlatStr = parts.Length > 10 ? parts[10] : "";
                    var m2NameStr = parts.Length > 11 ? parts[11] : "";

                    var matched = MatchMember(m1CodeStr, flatNo, m2NameStr);

                    var mId = matched != null ? matched.MemberId : (int.TryParse(m1IdStr, out int pM1) ? pM1 : 0);
                    var m2Id = int.TryParse(m2IdStr, out int pM2) && pM2 > 0 ? pM2 : mId;
                    var mCode = matched != null ? matched.MemCode : m1CodeStr;
                    var mName = matched != null ? matched.MemName : "";
                    var m2Name = !string.IsNullOrWhiteSpace(m2NameStr) ? m2NameStr : mName;
                    var m2Code = !string.IsNullOrWhiteSpace(m2CodeStr) ? m2CodeStr : mCode;
                    var m2Flat = !string.IsNullOrWhiteSpace(m2FlatStr) ? m2FlatStr : flatNo;
                    if (string.IsNullOrEmpty(flatNo) && matched != null) flatNo = matched.FlatNo;

                    list.Add(new
                    {
                        trfId = vId,
                        voucherId = vId,
                        transferId = vId,
                        trfNo = vNo,
                        voucherNo = vNo,
                        trfDate = vDate,
                        date = vDate,
                        member1Id = mId,
                        member2Id = m2Id,
                        memberId = mId,
                        memberCode = mCode,
                        member1Code = mCode,
                        memberName = mName,
                        member1Name = mName,
                        memName = mName,
                        member2Id_val = m2Id,
                        member2Name = m2Name,
                        member2Code = m2Code,
                        member2Flat = m2Flat,
                        wing = matched?.Wing ?? "",
                        flatNo = flatNo,
                        leftBillType = leftBt,
                        leftType = leftType,
                        leftPrincipal = amt,
                        leftInterest = 0m,
                        rightBillType = rightBt,
                        rightType = rightType,
                        rightPrincipal = amt,
                        rightInterest = 0m,
                        amount = amt,
                        particular1 = narr,
                        particular2 = part2,
                        narration = narr,
                        transType,
                        chqNo,
                        chqDate,
                        bankName,
                        refNo = userRefNo,
                        status = status
                    });
                }

                return Ok(list);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-bill-type-transfers ──
        [HttpPost]
        public IActionResult CreateTransfer([FromBody] BillTypeTransferModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            if (model.FYId <= 0) return BadRequest(new { success = false, message = "fyId is required." });
            if (model.Amount <= 0)
                return BadRequest(new { success = false, message = "Transfer amount must be greater than 0." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "MEMBER_TRANSFER_CREATE");
                EnsureTransferColumns(conn);
                using var tx = conn.BeginTransaction();

                var existingNos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var checkCmd = conn.CreateCommand())
                {
                    checkCmd.Transaction = tx;
                    checkCmd.CommandText = "SELECT VoucherNo FROM SocVoucherHeader WHERE UPPER(COALESCE(Status, '')) != 'DELETED'";
                    using var reader = checkCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        var n = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        if (!string.IsNullOrWhiteSpace(n)) existingNos.Add(n.Trim());
                    }
                }

                string vNo = model.TrfNo?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(vNo) || existingNos.Contains(vNo))
                {
                    string prefix = $"MTT-B/{resolvedFy}/";
                    int seq = 1;
                    do
                    {
                        vNo = $"{prefix}{seq++:D2}";
                    } while (existingNos.Contains(vNo));
                }

                var memberName = !string.IsNullOrWhiteSpace(model.MemberName) ? model.MemberName : (!string.IsNullOrWhiteSpace(model.Member1Name) ? model.Member1Name : "Member");
                var member2Name = !string.IsNullOrWhiteSpace(model.Member2Name) ? model.Member2Name : memberName;
                var memberCode = !string.IsNullOrWhiteSpace(model.MemberCode) ? model.MemberCode.Trim() : (!string.IsNullOrWhiteSpace(model.MemCode) ? model.MemCode.Trim() : (!string.IsNullOrWhiteSpace(model.Member1Code) ? model.Member1Code.Trim() : ""));
                var member2Code = !string.IsNullOrWhiteSpace(model.Member2Code) ? model.Member2Code.Trim() : memberCode;
                var flatNo = !string.IsNullOrWhiteSpace(model.FlatNo) ? model.FlatNo : (!string.IsNullOrWhiteSpace(model.Member1Flat) ? model.Member1Flat : "");
                var member2Flat = !string.IsNullOrWhiteSpace(model.Member2Flat) ? model.Member2Flat : flatNo;
                var m1Id = model.Member1Id > 0 ? model.Member1Id : (model.MemberId > 0 ? model.MemberId : 0);
                var m2Id = model.Member2Id > 0 ? model.Member2Id : m1Id;

                var narration = !string.IsNullOrWhiteSpace(model.Particulars) ? model.Particulars : (!string.IsNullOrWhiteSpace(model.Particular1) ? model.Particular1 : $"Bill Type Transfer {model.LeftBillType} to {model.RightBillType}");

                string leftName = !string.IsNullOrWhiteSpace(model.LeftBillType) ? model.LeftBillType : "Major Repair";
                string rightName = !string.IsNullOrWhiteSpace(model.RightBillType) ? model.RightBillType : "Maintenance";
                string leftType = !string.IsNullOrWhiteSpace(model.LeftType) ? model.LeftType : "Dr";
                string rightType = !string.IsNullOrWhiteSpace(model.RightType) ? model.RightType : "Cr";
                string part2 = !string.IsNullOrWhiteSpace(model.Particular2) ? model.Particular2 : "Approved by Society";

                string metaRef = $"{leftName}|{leftType}|{rightName}|{rightType}|{flatNo}|{part2}|{m1Id}|{m2Id}|{memberCode}|{member2Code}|{member2Flat}|{member2Name}";

                // Clean up any soft-deleted voucher with same number
                using (var cleanD = conn.CreateCommand())
                {
                    cleanD.Transaction = tx;
                    cleanD.CommandText = @"
                        DELETE FROM SocVoucherDetail
                        WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE VoucherType = 'BillTypeTransfer' AND VoucherNo = @vno AND UPPER(COALESCE(Status, '')) = 'DELETED');";
                    cleanD.Parameters.AddWithValue("@vno", vNo);
                    cleanD.ExecuteNonQuery();
                }
                using (var cleanH = conn.CreateCommand())
                {
                    cleanH.Transaction = tx;
                    cleanH.CommandText = "DELETE FROM SocVoucherHeader WHERE VoucherType = 'BillTypeTransfer' AND VoucherNo = @vno AND UPPER(COALESCE(Status, '')) = 'DELETED';";
                    cleanH.Parameters.AddWithValue("@vno", vNo);
                    cleanH.ExecuteNonQuery();
                }

                var personNameFormatted = (m1Id != m2Id || (!string.IsNullOrWhiteSpace(member2Name) && !member2Name.Equals(memberName, StringComparison.OrdinalIgnoreCase)))
                    ? $"[{memberCode}] {memberName} ({flatNo}) -> [{member2Code}] {member2Name} ({member2Flat})"
                    : (!string.IsNullOrWhiteSpace(memberCode) ? $"[{memberCode}] {memberName} ({flatNo})" : (!string.IsNullOrWhiteSpace(flatNo) ? $"{memberName} ({flatNo})" : memberName));

                var memCodeVal = !string.IsNullOrWhiteSpace(memberCode)
                    ? memberCode
                    : (m1Id > 0 ? m1Id.ToString() : (flatNo ?? ""));

                string p1Text = $"[Transfer: {memberName} ({leftName}) -> {member2Name} ({rightName})]";
                string p2Text = $"M1:{m1Id}:{memberCode} ({leftName} {leftType}) -> M2:{m2Id}:{member2Code} ({rightName} {rightType}) | {part2}";
                var vDate = (model.TransferDate != default ? model.TransferDate : (model.TrfDate != default ? model.TrfDate : DateTime.Today)).ToString("yyyy-MM-dd");
                string transTypeVal = (model.TransType ?? "").Trim();
                string chqNoVal = (model.ChqNo ?? "").Trim();
                string chqDateVal = (model.ChqDate ?? "").Trim();
                string bankNameVal = (model.BankName ?? "").Trim();
                string userRefNoVal = (model.RefNo ?? model.ReferenceNo ?? "").Trim();

                int voucherId;
                using (var vCmd = conn.CreateCommand())
                {
                    vCmd.Transaction = tx;
                    vCmd.CommandText = @"
                        INSERT INTO SocVoucherHeader
                            (VoucherUid, VoucherType, VoucherNo, VoucherDate, EntryDate, ReferenceNo, TransType, ChqNo, ChqDate, BankName, UserRefNo, Narration, TotalAmount, Status, CreatedBy, CreatedAtUtc, UpdatedAtUtc)
                        VALUES
                            (@vuid, 'BillTypeTransfer', @vno, @vdate, @vdate, @ref, @ttype, @cno, @cdate, @bname, @uref, @narr, @amt, 'Posted', @user, datetime('now'), datetime('now'));
                        SELECT last_insert_rowid();";
                    vCmd.Parameters.AddWithValue("@vuid", Guid.NewGuid().ToString("N"));
                    vCmd.Parameters.AddWithValue("@vno", vNo);
                    vCmd.Parameters.AddWithValue("@vdate", vDate);
                    vCmd.Parameters.AddWithValue("@amt", (double)model.Amount);
                    vCmd.Parameters.AddWithValue("@ref", metaRef);
                    vCmd.Parameters.AddWithValue("@ttype", string.IsNullOrEmpty(transTypeVal) ? (object)DBNull.Value : transTypeVal);
                    vCmd.Parameters.AddWithValue("@cno", string.IsNullOrEmpty(chqNoVal) ? (object)DBNull.Value : chqNoVal);
                    vCmd.Parameters.AddWithValue("@cdate", string.IsNullOrEmpty(chqDateVal) ? (object)DBNull.Value : chqDateVal);
                    vCmd.Parameters.AddWithValue("@bname", string.IsNullOrEmpty(bankNameVal) ? (object)DBNull.Value : bankNameVal);
                    vCmd.Parameters.AddWithValue("@uref", string.IsNullOrEmpty(userRefNoVal) ? (object)DBNull.Value : userRefNoVal);
                    vCmd.Parameters.AddWithValue("@narr", narration);
                    vCmd.Parameters.AddWithValue("@user", User.Identity?.Name ?? "ADMIN");
                    voucherId = Convert.ToInt32(vCmd.ExecuteScalar());
                }

                InsertTransferDetails(conn, tx, model.SocietyId, voucherId, model.Amount, leftName, leftType, rightName, rightType, memberName, member2Name, flatNo ?? "", member2Flat ?? "");

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", voucherId.ToString(), "CREATE");

                return Ok(new
                {
                    success = true,
                    message = "Bill Type Transfer recorded successfully.",
                    voucherNo = vNo,
                    voucherId
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── PUT /api/member-bill-type-transfers/{id} ──
        [HttpPut("{id}")]
        public IActionResult UpdateTransfer(string id, [FromBody] BillTypeTransferModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "MEMBER_TRANSFER_UPDATE");
                EnsureTransferColumns(conn);
                using var tx = conn.BeginTransaction();

                var memberName = !string.IsNullOrWhiteSpace(model.MemberName) ? model.MemberName : (!string.IsNullOrWhiteSpace(model.Member1Name) ? model.Member1Name : "Member");
                var member2Name = !string.IsNullOrWhiteSpace(model.Member2Name) ? model.Member2Name : memberName;
                var memberCode = !string.IsNullOrWhiteSpace(model.MemberCode) ? model.MemberCode.Trim() : (!string.IsNullOrWhiteSpace(model.MemCode) ? model.MemCode.Trim() : (!string.IsNullOrWhiteSpace(model.Member1Code) ? model.Member1Code.Trim() : ""));
                var member2Code = !string.IsNullOrWhiteSpace(model.Member2Code) ? model.Member2Code.Trim() : memberCode;
                var flatNo = !string.IsNullOrWhiteSpace(model.FlatNo) ? model.FlatNo : (!string.IsNullOrWhiteSpace(model.Member1Flat) ? model.Member1Flat : "");
                var member2Flat = !string.IsNullOrWhiteSpace(model.Member2Flat) ? model.Member2Flat : flatNo;
                var m1Id = model.Member1Id > 0 ? model.Member1Id : (model.MemberId > 0 ? model.MemberId : 0);
                var m2Id = model.Member2Id > 0 ? model.Member2Id : m1Id;

                var narration = !string.IsNullOrWhiteSpace(model.Particulars) ? model.Particulars : (!string.IsNullOrWhiteSpace(model.Particular1) ? model.Particular1 : $"Bill Type Transfer {model.LeftBillType} to {model.RightBillType}");

                string leftName = !string.IsNullOrWhiteSpace(model.LeftBillType) ? model.LeftBillType : "Major Repair";
                string rightName = !string.IsNullOrWhiteSpace(model.RightBillType) ? model.RightBillType : "Maintenance";
                string leftType = !string.IsNullOrWhiteSpace(model.LeftType) ? model.LeftType : "Dr";
                string rightType = !string.IsNullOrWhiteSpace(model.RightType) ? model.RightType : "Cr";
                string part2 = !string.IsNullOrWhiteSpace(model.Particular2) ? model.Particular2 : "Approved by Society";

                string metaRef = $"{leftName}|{leftType}|{rightName}|{rightType}|{flatNo}|{part2}|{m1Id}|{m2Id}|{memberCode}|{member2Code}|{member2Flat}|{member2Name}";
                var personNameFormatted = (m1Id != m2Id || (!string.IsNullOrWhiteSpace(member2Name) && !member2Name.Equals(memberName, StringComparison.OrdinalIgnoreCase)))
                    ? $"[{memberCode}] {memberName} ({flatNo}) -> [{member2Code}] {member2Name} ({member2Flat})"
                    : (!string.IsNullOrWhiteSpace(memberCode) ? $"[{memberCode}] {memberName} ({flatNo})" : (!string.IsNullOrWhiteSpace(flatNo) ? $"{memberName} ({flatNo})" : memberName));
                var memCodeVal = !string.IsNullOrWhiteSpace(memberCode) ? memberCode : (m1Id > 0 ? m1Id.ToString() : (flatNo ?? ""));
                string p1Text = $"[Transfer: {memberName} ({leftName}) -> {member2Name} ({rightName})]";
                string p2Text = $"M1:{m1Id}:{memberCode} ({leftName} {leftType}) -> M2:{m2Id}:{member2Code} ({rightName} {rightType}) | {part2}";
                var vDate = (model.TransferDate != default ? model.TransferDate : (model.TrfDate != default ? model.TrfDate : DateTime.Today)).ToString("yyyy-MM-dd");
                string transTypeVal = (model.TransType ?? "").Trim();
                string chqNoVal = (model.ChqNo ?? "").Trim();
                string chqDateVal = (model.ChqDate ?? "").Trim();
                string bankNameVal = (model.BankName ?? "").Trim();
                string userRefNoVal = (model.RefNo ?? model.ReferenceNo ?? "").Trim();

                int resolvedVoucherId = 0;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    if (int.TryParse(id, out int numId))
                    {
                        resolvedVoucherId = numId;
                        cmd.CommandText = @"
                            UPDATE SocVoucherHeader
                            SET TotalAmount = @amt, ReferenceNo = @ref,
                                TransType = @ttype, ChqNo = @cno, ChqDate = @cdate, BankName = @bname, UserRefNo = @uref,
                                Narration = @narr,
                                VoucherDate = @vdate, EntryDate = @vdate, UpdatedAtUtc = datetime('now')
                            WHERE (VoucherId = @numId OR VoucherNo = @id) AND VoucherType = 'BillTypeTransfer' AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                        cmd.Parameters.AddWithValue("@numId", numId);
                        cmd.Parameters.AddWithValue("@id", id);
                    }
                    else
                    {
                        cmd.CommandText = @"
                            UPDATE SocVoucherHeader
                            SET TotalAmount = @amt, ReferenceNo = @ref,
                                TransType = @ttype, ChqNo = @cno, ChqDate = @cdate, BankName = @bname, UserRefNo = @uref,
                                Narration = @narr,
                                VoucherDate = @vdate, EntryDate = @vdate, UpdatedAtUtc = datetime('now')
                            WHERE VoucherNo = @id AND VoucherType = 'BillTypeTransfer' AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                        cmd.Parameters.AddWithValue("@id", id);
                    }
                    cmd.Parameters.AddWithValue("@amt", (double)model.Amount);
                    cmd.Parameters.AddWithValue("@ref", metaRef);
                    cmd.Parameters.AddWithValue("@ttype", string.IsNullOrEmpty(transTypeVal) ? (object)DBNull.Value : transTypeVal);
                    cmd.Parameters.AddWithValue("@cno", string.IsNullOrEmpty(chqNoVal) ? (object)DBNull.Value : chqNoVal);
                    cmd.Parameters.AddWithValue("@cdate", string.IsNullOrEmpty(chqDateVal) ? (object)DBNull.Value : chqDateVal);
                    cmd.Parameters.AddWithValue("@bname", string.IsNullOrEmpty(bankNameVal) ? (object)DBNull.Value : bankNameVal);
                    cmd.Parameters.AddWithValue("@uref", string.IsNullOrEmpty(userRefNoVal) ? (object)DBNull.Value : userRefNoVal);
                    cmd.Parameters.AddWithValue("@narr", narration);
                    cmd.Parameters.AddWithValue("@vdate", vDate);
                    cmd.ExecuteNonQuery();
                }

                if (resolvedVoucherId <= 0)
                {
                    using var look = conn.CreateCommand();
                    look.Transaction = tx;
                    look.CommandText = "SELECT VoucherId FROM SocVoucherHeader WHERE VoucherNo = @id AND VoucherType = 'BillTypeTransfer' LIMIT 1;";
                    look.Parameters.AddWithValue("@id", id);
                    var sc = look.ExecuteScalar();
                    if (sc != null && sc != DBNull.Value) resolvedVoucherId = Convert.ToInt32(sc);
                }

                if (resolvedVoucherId > 0)
                {
                    using var delDtl = conn.CreateCommand();
                    delDtl.Transaction = tx;
                    delDtl.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                    delDtl.Parameters.AddWithValue("@vid", resolvedVoucherId);
                    delDtl.ExecuteNonQuery();

                    InsertTransferDetails(conn, tx, model.SocietyId, resolvedVoucherId, model.Amount, leftName, leftType, rightName, rightType, memberName, member2Name, flatNo ?? "", member2Flat ?? "");
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", resolvedVoucherId.ToString(), "UPDATE");

                return Ok(new { success = true, message = "Bill Type Transfer updated successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── DELETE /api/member-bill-type-transfers/{*id} ──
        [HttpDelete("{*id}")]
        public IActionResult DeleteTransfer(string id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null, [FromQuery] string? voucherNo = null)
        {
            var target = !string.IsNullOrWhiteSpace(voucherNo) ? voucherNo : id;
            if (string.IsNullOrWhiteSpace(target))
                return BadRequest(new { success = false, message = "Invalid transfer ID." });
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            target = System.Net.WebUtility.UrlDecode(target).Trim();

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_TRANSFER_DELETE");
                using var tx = conn.BeginTransaction();

                bool isNum = int.TryParse(target, out int numId);
                using (var dCmd = conn.CreateCommand())
                {
                    dCmd.Transaction = tx;
                    dCmd.CommandText = isNum
                        ? "DELETE FROM SocVoucherDetail WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE VoucherType = 'BillTypeTransfer' AND (VoucherId = @numId OR VoucherNo = @id));"
                        : "DELETE FROM SocVoucherDetail WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE VoucherType = 'BillTypeTransfer' AND VoucherNo = @id);";
                    dCmd.Parameters.AddWithValue("@id", target);
                    if (isNum) dCmd.Parameters.AddWithValue("@numId", numId);
                    dCmd.ExecuteNonQuery();
                }

                int rows;
                using (var hCmd = conn.CreateCommand())
                {
                    hCmd.Transaction = tx;
                    hCmd.CommandText = isNum
                        ? "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherType = 'BillTypeTransfer' AND (VoucherId = @numId OR VoucherNo = @id) AND UPPER(COALESCE(Status, '')) != 'DELETED';"
                        : "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherType = 'BillTypeTransfer' AND VoucherNo = @id AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                    hCmd.Parameters.AddWithValue("@id", target);
                    if (isNum) hCmd.Parameters.AddWithValue("@numId", numId);
                    rows = hCmd.ExecuteNonQuery();
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", target, "DELETE");

                return Ok(new { success = true, message = "Bill Type Transfer deleted successfully.", deletedCount = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-bill-type-transfers/batch-delete ──
        [HttpPost("batch-delete")]
        public IActionResult BatchDelete([FromBody] List<int> ids, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (ids == null || ids.Count == 0)
                return BadRequest(new { success = false, message = "No IDs provided." });
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_TRANSFER_BATCH_DELETE");
                using var cmd = conn.CreateCommand();
                var placeholders = string.Join(",", ids.Select((_, i) => $"@id{i}"));
                cmd.CommandText = $"UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId IN ({placeholders}) AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                for (int i = 0; i < ids.Count; i++)
                    cmd.Parameters.AddWithValue($"@id{i}", ids[i]);

                int rows = cmd.ExecuteNonQuery();
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", string.Join(",", ids), "BATCH_DELETE");

                return Ok(new { success = true, message = $"{rows} transfer(s) deleted successfully.", deletedCount = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("purge-all")]
        [HttpPost("purge-all")]
        public IActionResult PurgeAllTransfers([FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_TRANSFER_PURGE");
                using var tx = conn.BeginTransaction();

                using (var dCmd = conn.CreateCommand())
                {
                    dCmd.Transaction = tx;
                    dCmd.CommandText = @"
                        DELETE FROM SocVoucherDetail
                        WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE VoucherType = 'BillTypeTransfer');";
                    dCmd.ExecuteNonQuery();
                }
                using (var hCmd = conn.CreateCommand())
                {
                    hCmd.Transaction = tx;
                    hCmd.CommandText = "DELETE FROM SocVoucherHeader WHERE VoucherType = 'BillTypeTransfer';";
                    hCmd.ExecuteNonQuery();
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", "PURGE", "DELETE");
                return Ok(new { success = true, message = "All bill type transfers purged successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static void InsertTransferDetails(
            SqliteConnection conn, SqliteTransaction tx, int societyId, int voucherId, decimal amount,
            string leftName, string leftType, string rightName, string rightType,
            string memberName, string member2Name, string flatNo, string member2Flat)
        {
            int duesAccId = 0;
            string duesCode = "ASS-1025";
            string duesName = "Dues From Members";

            using (var accCmd = conn.CreateCommand())
            {
                accCmd.Transaction = tx;
                accCmd.CommandText = @"
                    SELECT AccountId, AccountCode, AccountName
                    FROM SocAccount
                    WHERE (AccountCode = 'ASS-1025' OR LOWER(AccountName) LIKE 'dues from members%') AND COALESCE(IsDeleted, 0) = 0
                    LIMIT 1;";
                using var rA = accCmd.ExecuteReader();
                if (rA.Read())
                {
                    duesAccId = Convert.ToInt32(rA["AccountId"]);
                    duesCode = rA["AccountCode"]?.ToString() ?? "ASS-1025";
                    duesName = rA["AccountName"]?.ToString() ?? "Dues From Members";
                }
            }

            if (duesAccId <= 0)
            {
                using var fbCmd = conn.CreateCommand();
                fbCmd.Transaction = tx;
                fbCmd.CommandText = "SELECT AccountId, AccountCode, AccountName FROM SocAccount WHERE COALESCE(IsDeleted, 0) = 0 ORDER BY AccountId LIMIT 1;";
                using var rFb = fbCmd.ExecuteReader();
                if (rFb.Read())
                {
                    duesAccId = Convert.ToInt32(rFb["AccountId"]);
                    duesCode = rFb["AccountCode"]?.ToString() ?? "ASS-1025";
                    duesName = rFb["AccountName"]?.ToString() ?? "Dues From Members";
                }
            }

            if (duesAccId <= 0) return;

            decimal d1Amt = leftType.Equals("Dr", StringComparison.OrdinalIgnoreCase) ? amount : 0m;
            decimal c1Amt = leftType.Equals("Cr", StringComparison.OrdinalIgnoreCase) ? amount : (d1Amt == 0 ? amount : 0m);
            decimal d2Amt = rightType.Equals("Dr", StringComparison.OrdinalIgnoreCase) ? amount : (c1Amt > 0 && leftType != rightType ? amount : 0m);
            decimal c2Amt = rightType.Equals("Cr", StringComparison.OrdinalIgnoreCase) ? amount : (d2Amt == 0 ? amount : 0m);

            using (var d1 = conn.CreateCommand())
            {
                d1.Transaction = tx;
                d1.CommandText = @"
                    INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, DrAmount, CrAmount, Narration)
                    VALUES (@vid, 1, @aid, @dr, @cr, @narr);";
                d1.Parameters.AddWithValue("@vid", voucherId);
                d1.Parameters.AddWithValue("@aid", duesAccId);
                d1.Parameters.AddWithValue("@dr", (double)d1Amt);
                d1.Parameters.AddWithValue("@cr", (double)c1Amt);
                d1.Parameters.AddWithValue("@narr", $"Transfer ({leftType}) {leftName} for {memberName} ({flatNo}) to {member2Name}");
                d1.ExecuteNonQuery();
            }

            using (var d2 = conn.CreateCommand())
            {
                d2.Transaction = tx;
                d2.CommandText = @"
                    INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, DrAmount, CrAmount, Narration)
                    VALUES (@vid, 2, @aid, @dr, @cr, @narr);";
                d2.Parameters.AddWithValue("@vid", voucherId);
                d2.Parameters.AddWithValue("@aid", duesAccId);
                d2.Parameters.AddWithValue("@dr", (double)d2Amt);
                d2.Parameters.AddWithValue("@cr", (double)c2Amt);
                d2.Parameters.AddWithValue("@narr", $"Transfer ({rightType}) {rightName} for {member2Name} ({member2Flat}) from {memberName}");
                d2.ExecuteNonQuery();
            }
        }

        private static void EnsureTransferColumns(SqliteConnection conn)
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var p = conn.CreateCommand())
            {
                p.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var r = p.ExecuteReader();
                while (r.Read()) existing.Add(r.GetString(1));
            }
            foreach (var col in new[] { "TransType TEXT", "ChqNo TEXT", "ChqDate TEXT", "BankName TEXT", "UserRefNo TEXT" })
            {
                var name = col.Split(' ')[0];
                if (!existing.Contains(name))
                {
                    using var a = conn.CreateCommand();
                    a.CommandText = $"ALTER TABLE SocVoucherHeader ADD COLUMN {col};";
                    a.ExecuteNonQuery();
                }
            }
        }
    }

    public class BillTypeTransferModel
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public int VoucherId { get; set; } = 0;
        public string? TrfNo { get; set; }
        public DateTime TransferDate { get; set; } = DateTime.Today;
        public DateTime TrfDate { get; set; } = DateTime.Today;
        public decimal Amount { get; set; } = 0;
        public int MemberId { get; set; } = 0;
        public int Member1Id { get; set; } = 0;
        public int Member2Id { get; set; } = 0;
        public string? MemberName { get; set; }
        public string? MemName { get; set; }
        public string? MemberCode { get; set; }
        public string? MemCode { get; set; }
        public string? Member1Name { get; set; }
        public string? Member2Name { get; set; }
        public string? Member1Code { get; set; }
        public string? Member2Code { get; set; }
        public string? Member1Flat { get; set; }
        public string? Member2Flat { get; set; }
        public string? LeftBillType { get; set; }
        public string? RightBillType { get; set; }
        public string? TransType { get; set; }
        public string? ChqNo { get; set; }
        public string? ChqDate { get; set; }
        public string? BankName { get; set; }
        public string? ReferenceNo { get; set; }
        public string? RefNo { get; set; }
        public string? Particulars { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
        public string? FlatNo { get; set; }
        public string? LeftType { get; set; }
        public string? RightType { get; set; }
    }
}
