// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — MemberReceiptController
// Handles Member Receipt Entries & Bill Settlement
// Creates Voucher + Updates SocMemberBill balance
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/member-receipts")]
    [AllowAnonymous]
    public class MemberReceiptController : ControllerBase
    {
        // ── GET /api/member-receipts/member-due?societyId=X&memberId=Y&billType=Z ─
        [HttpGet("member-due")]
        public IActionResult GetMemberDue([FromQuery] int societyId, [FromQuery] int fyId, [FromQuery] int memberId, [FromQuery] string? billType, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0 || memberId <= 0)
                return BadRequest(new { success = false, message = "societyId and memberId are required." });

            if (string.IsNullOrWhiteSpace(billType))
                billType = "Maintenance";

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MR_DUE_SOC");
                using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MR_DUE_FY");
                var result = CalculateMemberDueSqlite(sConn, fConn, societyId, memberId, billType);

                return Ok(new
                {
                    success = true,
                    billType = result.BillType,
                    opPrincipal = result.OpPrincipal,
                    opInterest = result.OpInterest,
                    principalDue = result.PrincipalDue,
                    interestDue = result.InterestDue,
                    netDue = result.NetDue,
                    currentBillInterest = result.CurrentBillInterest,
                    currentBillPrincipal = result.CurrentBillPrincipal,
                    unpaidBills = result.UnpaidBills,
                    recentTransactions = result.RecentTransactions,
                    fyCode = resolvedFy
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        public static MemberDueResult CalculateMemberDueSqlite(SqliteConnection sConn, SqliteConnection fConn, int societyId, int memberId, string? billType)
        {
            var res = new MemberDueResult();
            res.BillType = string.IsNullOrWhiteSpace(billType) ? "Maintenance" : billType.Trim();

            string memUid = "";
            string memCode = "";
            string memName = "";
            string flat = "";
            using (var mCmd = sConn.CreateCommand())
            {
                mCmd.CommandText = @"
                    SELECT m.MemberUid, m.MemberCode, m.MemberName, COALESCE(u.Wing, ''), COALESCE(u.UnitNo, '')
                    FROM SocMember m
                    LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                    WHERE m.MemberId = @mid LIMIT 1;";
                mCmd.Parameters.AddWithValue("@mid", memberId);
                using var mr = mCmd.ExecuteReader();
                if (mr.Read())
                {
                    memUid = mr.IsDBNull(0) ? "" : mr.GetString(0);
                    memCode = mr.IsDBNull(1) ? "" : mr.GetString(1);
                    memName = mr.IsDBNull(2) ? "" : mr.GetString(2);
                    var w = mr.IsDBNull(3) ? "" : mr.GetString(3);
                    var u = mr.IsDBNull(4) ? "" : mr.GetString(4);
                    flat = !string.IsNullOrEmpty(w) ? $"{w}-{u}" : u;
                }
            }

            if (!string.IsNullOrWhiteSpace(memUid))
            {
                using var opCmd = fConn.CreateCommand();
                opCmd.CommandText = @"
                    SELECT COALESCE(SUM(OpPrincipal), 0), COALESCE(SUM(OpInterest), 0)
                    FROM SocMemberOpBalance
                    WHERE MemberUid = @uid AND LOWER(COALESCE(BillType, 'Maintenance')) = LOWER(@btype);";
                opCmd.Parameters.AddWithValue("@uid", memUid);
                opCmd.Parameters.AddWithValue("@btype", res.BillType);
                using var rOp = opCmd.ExecuteReader();
                if (rOp.Read())
                {
                    res.OpPrincipal = rOp.IsDBNull(0) ? 0m : Convert.ToDecimal(rOp.GetValue(0));
                    res.OpInterest = rOp.IsDBNull(1) ? 0m : Convert.ToDecimal(rOp.GetValue(1));
                }
            }

            decimal billedPrin = 0m, billedInt = 0m;
            if (!string.IsNullOrWhiteSpace(memUid))
            {
                using var bCmd = fConn.CreateCommand();
                bCmd.CommandText = @"
                    SELECT b.BillId,
                           COALESCE(b.BillNo, ''),
                           COALESCE(b.BillDate, ''),
                           (COALESCE(b.SubTotal, 0) + COALESCE(b.TaxAmount, 0)) AS PrincipalAmount,
                           COALESCE(b.InterestAmount, 0) AS InterestAmount,
                           COALESCE(b.TotalAmount, 0) AS TotalAmount,
                           MAX(0, COALESCE(b.TotalAmount, 0) - COALESCE(b.PaidAmount, 0)) AS BalanceAmount,
                           COALESCE(b.Status, 'POSTED') AS Status
                    FROM SocMemberBill b
                    LEFT JOIN SocBillType bt ON bt.BillTypeId = b.BillTypeId
                    WHERE b.MemberUid = @uid
                      AND LOWER(COALESCE(bt.BillTypeName, 'Maintenance')) = LOWER(@btype)
                      AND UPPER(COALESCE(b.Status, '')) != 'DELETED'
                    ORDER BY b.BillDate ASC, b.BillId ASC;";
                bCmd.Parameters.AddWithValue("@uid", memUid);
                bCmd.Parameters.AddWithValue("@btype", res.BillType);
                using var rB = bCmd.ExecuteReader();
                while (rB.Read())
                {
                    var bId = rB.GetInt32(0);
                    var bNo = string.IsNullOrWhiteSpace(rB.GetString(1)) ? $"BILL-{bId}" : rB.GetString(1);
                    var bDate = rB.GetString(2);
                    var bPrin = Convert.ToDecimal(rB.GetValue(3));
                    var bInt = Convert.ToDecimal(rB.GetValue(4));
                    var bTot = Convert.ToDecimal(rB.GetValue(5));
                    var bBal = Convert.ToDecimal(rB.GetValue(6));
                    var status = rB.GetString(7);
                    billedPrin += bPrin;
                    billedInt += bInt;
                    res.UnpaidBills.Add(new
                    {
                        billId = bId,
                        billNo = bNo,
                        billDate = bDate,
                        principalAmount = bPrin,
                        interestAmount = bInt,
                        totalAmount = bTot,
                        balanceAmount = bBal,
                        status
                    });
                }
            }
            res.CurrentBillPrincipal = billedPrin;
            res.CurrentBillInterest = billedInt;

            var vhCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pCmd = fConn.CreateCommand())
            {
                pCmd.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var pr = pCmd.ExecuteReader();
                while (pr.Read()) vhCols.Add(pr.GetString(1));
            }

            string amtExpr = vhCols.Contains("Amount") ? "COALESCE(Amount, 0)" : (vhCols.Contains("TotalAmount") ? "COALESCE(TotalAmount, 0)" : "0");
            string refExpr = vhCols.Contains("RefNo") ? "COALESCE(RefNo, '')" : (vhCols.Contains("ReferenceNo") ? "COALESCE(ReferenceNo, '')" : "''");
            string personCond = vhCols.Contains("PersonName")
                ? "OR (@mname != '' AND LOWER(COALESCE(PersonName, '')) LIKE LOWER(@mnamePat)) OR (@flat != '' AND LOWER(COALESCE(PersonName, '')) LIKE LOWER(@flatPat))"
                : "OR (@mname != '' AND LOWER(COALESCE(Narration, '')) LIKE LOWER(@mnameLike)) OR (@flat != '' AND LOWER(COALESCE(Narration, '')) LIKE LOWER(@flatPat))";
            string part1Cond = vhCols.Contains("Particular1")
                ? "LOWER(COALESCE(Particular1, '')) LIKE '%' || LOWER(@btype) || '%' OR "
                : "";
            string notMajPart1 = vhCols.Contains("Particular1")
                ? "LOWER(COALESCE(Particular1, '')) NOT LIKE '%major repair%' AND "
                : "";
            string socFilter = vhCols.Contains("SocietyId") ? "SocietyId = @sid AND " : "";
            string delFilter = vhCols.Contains("IsDeleted")
                ? "COALESCE(IsDeleted, 0) = 0 AND UPPER(COALESCE(Status, '')) != 'DELETED'"
                : "UPPER(COALESCE(Status, '')) != 'DELETED'";

            decimal settledAmount = 0m;
            using (var rCmd = fConn.CreateCommand())
            {
                rCmd.CommandText = $@"
                    SELECT COALESCE(SUM(CASE WHEN VoucherType IN ('MemberReceipt', 'Receipt') THEN {amtExpr}
                                             WHEN VoucherType IN ('MemberReceiptReversal', 'ReceiptReversal') THEN -{amtExpr}
                                             ELSE 0 END), 0)
                    FROM SocVoucherHeader
                    WHERE {socFilter}{delFilter}
                      AND VoucherType IN ('MemberReceipt', 'Receipt', 'MemberReceiptReversal', 'ReceiptReversal')
                      AND (LOWER({refExpr}) = LOWER(@mcode) {personCond})
                      AND ({part1Cond}LOWER(COALESCE(Narration, '')) LIKE '%' || LOWER(@btype) || '%'
                           OR (LOWER(@btype) = 'maintenance' AND {notMajPart1}LOWER(COALESCE(Narration, '')) NOT LIKE '%major repair%'));";
                rCmd.Parameters.AddWithValue("@sid", societyId);
                rCmd.Parameters.AddWithValue("@btype", res.BillType);
                rCmd.Parameters.AddWithValue("@mcode", memCode);
                rCmd.Parameters.AddWithValue("@mname", memName);
                rCmd.Parameters.AddWithValue("@mnamePat", string.IsNullOrEmpty(memName) ? "__NONE__" : $"{memName}%");
                rCmd.Parameters.AddWithValue("@mnameLike", string.IsNullOrEmpty(memName) ? "__NONE__" : $"%{memName}%");
                rCmd.Parameters.AddWithValue("@flat", flat);
                rCmd.Parameters.AddWithValue("@flatPat", string.IsNullOrEmpty(flat) ? "__NONE__" : $"%({flat})%");
                var scalar = rCmd.ExecuteScalar();
                if (scalar != null && scalar != DBNull.Value) settledAmount = Convert.ToDecimal(scalar);
            }
            res.SettledAmount = settledAmount;

            // Read InterestPriority ("Interest First" vs "Principal First") from SocBillTypeNote
            bool isPrincipalFirst = false;
            try
            {
                using var pCmd = fConn.CreateCommand();
                pCmd.CommandText = @"
                    SELECT COALESCE(n.Note4, '')
                    FROM SocBillType bt
                    LEFT JOIN SocBillTypeNote n ON n.BillTypeId = bt.BillTypeId
                    WHERE LOWER(bt.BillTypeName) = LOWER(@btype)
                      AND COALESCE(bt.IsActive, 1) = 1
                    LIMIT 1;";
                pCmd.Parameters.AddWithValue("@btype", res.BillType);
                var note4 = pCmd.ExecuteScalar()?.ToString()?.Trim() ?? "";
                if (!string.IsNullOrEmpty(note4) && note4.StartsWith("{"))
                {
                    using var jdoc = JsonDocument.Parse(note4);
                    if (jdoc.RootElement.TryGetProperty("InterestPriority", out var ip) ||
                        jdoc.RootElement.TryGetProperty("interestPriority", out ip))
                    {
                        var pVal = ip.GetString()?.Trim() ?? "";
                        isPrincipalFirst = pVal.Equals("Principal First", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch { }

            decimal totalPrin = res.OpPrincipal + billedPrin;
            decimal totalInt = res.OpInterest + billedInt;
            decimal rem = settledAmount;
            decimal curInt = totalInt;
            decimal curPrin = totalPrin;
            if (rem > 0)
            {
                if (isPrincipalFirst)
                {
                    if (curPrin > 0)
                    {
                        if (rem <= curPrin) { curPrin -= rem; rem = 0; }
                        else { rem -= curPrin; curPrin = 0; curInt = Math.Max(0, curInt - rem); }
                    }
                    else curInt = Math.Max(0, curInt - rem);
                }
                else
                {
                    if (curInt > 0)
                    {
                        if (rem <= curInt) { curInt -= rem; rem = 0; }
                        else { rem -= curInt; curInt = 0; curPrin = Math.Max(0, curPrin - rem); }
                    }
                    else curPrin = Math.Max(0, curPrin - rem);
                }
            }
            res.PrincipalDue = curPrin;
            res.InterestDue = curInt;
            res.NetDue = curPrin + curInt;

            using (var txCmd = fConn.CreateCommand())
            {
                txCmd.CommandText = $@"
                    SELECT BillDate AS TxDate, BillNo AS VchNo, TotalAmount AS Dr, 0.0 AS Cr
                    FROM SocMemberBill
                    WHERE MemberUid = @uid AND UPPER(COALESCE(Status, '')) != 'DELETED'
                    UNION ALL
                    SELECT VoucherDate AS TxDate, VoucherNo AS VchNo,
                           CASE WHEN VoucherType IN ('DebitNote', 'MemberDebitNote', 'MemberReceiptReversal', 'ReceiptReversal') THEN {amtExpr} ELSE 0.0 END AS Dr,
                           CASE WHEN VoucherType IN ('MemberReceipt', 'Receipt', 'CreditNote', 'MemberCreditNote') THEN {amtExpr} ELSE 0.0 END AS Cr
                    FROM SocVoucherHeader
                    WHERE {socFilter}{delFilter}
                      AND VoucherType IN ('MemberReceipt', 'Receipt', 'MemberReceiptReversal', 'ReceiptReversal', 'CreditNote', 'MemberCreditNote', 'DebitNote', 'MemberDebitNote')
                      AND (LOWER({refExpr}) = LOWER(@mcode) {personCond})
                    ORDER BY TxDate DESC
                    LIMIT 5;";
                txCmd.Parameters.AddWithValue("@uid", memUid ?? "");
                txCmd.Parameters.AddWithValue("@sid", societyId);
                txCmd.Parameters.AddWithValue("@mid", memberId);
                txCmd.Parameters.AddWithValue("@mcode", memCode);
                txCmd.Parameters.AddWithValue("@mname", memName);
                txCmd.Parameters.AddWithValue("@mnamePat", string.IsNullOrEmpty(memName) ? "__NONE__" : $"{memName}%");
                txCmd.Parameters.AddWithValue("@mnameLike", string.IsNullOrEmpty(memName) ? "__NONE__" : $"%{memName}%");
                txCmd.Parameters.AddWithValue("@flat", flat);
                txCmd.Parameters.AddWithValue("@flatPat", string.IsNullOrEmpty(flat) ? "__NONE__" : $"%({flat})%");
                using var rTx = txCmd.ExecuteReader();
                while (rTx.Read())
                {
                    var dStr = rTx.IsDBNull(0) ? "" : rTx.GetString(0);
                    if (DateTime.TryParse(dStr, out var dt)) dStr = dt.ToString("dd/MM/yyyy");
                    res.RecentTransactions.Add(new
                    {
                        date = dStr,
                        vchNo = rTx.IsDBNull(1) ? "—" : rTx.GetString(1),
                        dr = rTx.IsDBNull(2) ? 0m : Convert.ToDecimal(rTx.GetValue(2)),
                        cr = rTx.IsDBNull(3) ? 0m : Convert.ToDecimal(rTx.GetValue(3))
                    });
                }
            }
            return res;
        }

        public static MemberDueResult CalculateMemberDueInternal(Npgsql.NpgsqlConnection conn, int societyId, int memberId, string? billType, Npgsql.NpgsqlTransaction? tx = null)
        {
            var res = new MemberDueResult();
            if (string.IsNullOrWhiteSpace(billType)) billType = "Maintenance";
            res.BillType = billType.Trim();

            // 1. Fetch Opening Balances for this member & bill type
            using (var opCmd = conn.CreateCommand())
            {
                if (tx != null) opCmd.Transaction = tx;
                opCmd.CommandText = @"
                    SELECT 
                        COALESCE(ob.OpPrincipal, CASE WHEN LOWER(@btype) = 'maintenance' THEN m.OpPrincipal ELSE 0 END) AS OpPrin,
                        COALESCE(ob.OpInterest, CASE WHEN LOWER(@btype) = 'maintenance' THEN m.OpInterest ELSE 0 END) AS OpInt
                    FROM jeevika_erp.SocMember m
                    LEFT JOIN jeevika_erp.SocMemberOpBalance ob 
                           ON m.MemberId = ob.MemberId AND ob.SocietyId = @sid AND LOWER(ob.BillType) = LOWER(@btype)
                    WHERE m.SocietyId = @sid AND m.MemberId = @mid AND m.IsDeleted = FALSE";
                opCmd.Parameters.AddWithValue("@sid",   societyId);
                opCmd.Parameters.AddWithValue("@mid",   memberId);
                opCmd.Parameters.AddWithValue("@btype", res.BillType);

                using var rOp = opCmd.ExecuteReader();
                if (rOp.Read())
                {
                    res.OpPrincipal = Convert.ToDecimal(rOp["OpPrin"]);
                    res.OpInterest  = Convert.ToDecimal(rOp["OpInt"]);
                }
            }

            // 2. Fetch Unpaid / Outstanding Bills for this member and bill type
            decimal billedPrin = 0;
            decimal billedInt = 0;

            using (var bCmd = conn.CreateCommand())
            {
                if (tx != null) bCmd.Transaction = tx;
                bCmd.CommandText = @"
                    SELECT b.BillId, b.BillNo, b.BillDate, b.PrincipalAmount, b.InterestAmount, b.TotalAmount, b.BalanceAmount, b.Status
                    FROM jeevika_erp.SocMemberBill b
                    LEFT JOIN jeevika_erp.SocBillType bt ON b.BillTypeId = bt.BillTypeId
                    WHERE b.SocietyId = @sid AND b.MemberId = @mid 
                      AND (bt.BillTypeName ILIKE @btype OR (b.BillTypeId IS NULL AND LOWER(@btype) = 'maintenance')) 
                      AND b.IsDeleted = FALSE
                    ORDER BY b.BillDate ASC, b.BillId ASC";
                bCmd.Parameters.AddWithValue("@sid",   societyId);
                bCmd.Parameters.AddWithValue("@mid",   memberId);
                bCmd.Parameters.AddWithValue("@btype", res.BillType);

                using var rB = bCmd.ExecuteReader();
                while (rB.Read())
                {
                    var bId = Convert.ToInt32(rB["BillId"]);
                    var bNo = rB["BillNo"]?.ToString() ?? $"BILL-{bId}";
                    var bPrin = Convert.ToDecimal(rB["PrincipalAmount"]);
                    var bInt = Convert.ToDecimal(rB["InterestAmount"]);
                    var bTot = Convert.ToDecimal(rB["TotalAmount"]);
                    var bBal = Convert.ToDecimal(rB["BalanceAmount"]);
                    var bDate = rB["BillDate"] != DBNull.Value ? ((DateTime)rB["BillDate"]).ToString("yyyy-MM-dd") : "";
                    var status = rB["Status"]?.ToString() ?? "Generated";

                    billedPrin += bPrin;
                    billedInt  += bInt;

                    res.UnpaidBills.Add(new
                    {
                        billId = bId,
                        billNo = bNo,
                        billDate = bDate,
                        principalAmount = bPrin,
                        interestAmount = bInt,
                        totalAmount = bTot,
                        balanceAmount = bBal,
                        status
                    });
                }
            }

            res.CurrentBillPrincipal = billedPrin;
            res.CurrentBillInterest  = billedInt;

            // 3. Fetch Total Prior Receipts for this member & bill type
            decimal settledAmount = 0;
            using (var rCmd = conn.CreateCommand())
            {
                if (tx != null) rCmd.Transaction = tx;
                rCmd.CommandText = @"
                    SELECT COALESCE(SUM(CASE WHEN vh.VoucherType = 'MemberReceipt' THEN vh.Amount 
                                             WHEN vh.VoucherType IN ('MemberReceiptReversal', 'ReceiptReversal') THEN -vh.Amount 
                                             ELSE 0 END), 0) AS SettledAmt
                    FROM jeevika_erp.SocVoucherHeader vh
                    WHERE vh.SocietyId = @sid 
                      AND vh.VoucherType IN ('MemberReceipt', 'MemberReceiptReversal', 'ReceiptReversal')
                      AND (vh.PersonName ILIKE @midPattern OR vh.RefNo ILIKE @midPattern2)
                      AND (vh.Particular1 ILIKE '%' || @btype || '%' OR vh.Narration ILIKE '%' || @btype || '%' 
                           OR (LOWER(@btype) = 'maintenance' AND vh.Particular1 NOT ILIKE '%major repair%' AND vh.Narration NOT ILIKE '%major repair%'))
                      AND vh.IsDeleted = FALSE";
                rCmd.Parameters.AddWithValue("@sid", societyId);
                rCmd.Parameters.AddWithValue("@btype", res.BillType);
                rCmd.Parameters.AddWithValue("@midPattern", $"%({memberId})%");
                rCmd.Parameters.AddWithValue("@midPattern2", $"%M-{memberId}%");

                var scalarRes = rCmd.ExecuteScalar();
                if (scalarRes != null && scalarRes != DBNull.Value) settledAmount = Convert.ToDecimal(scalarRes);
            }

            res.SettledAmount = settledAmount;

            // 4. Waterfall calculation: Total Due = (OpPrin + BilledPrin) + (OpInt + BilledInt) - SettledAmt
            decimal totalPrin = res.OpPrincipal + billedPrin;
            decimal totalInt  = res.OpInterest  + billedInt;

            decimal remainingSettled = settledAmount;
            decimal currentIntDue = totalInt;
            decimal currentPrinDue = totalPrin;

            if (remainingSettled > 0)
            {
                if (currentIntDue > 0)
                {
                    if (remainingSettled <= currentIntDue)
                    {
                        currentIntDue -= remainingSettled;
                        remainingSettled = 0;
                    }
                    else
                    {
                        remainingSettled -= currentIntDue;
                        currentIntDue = 0;
                        currentPrinDue = Math.Max(0, currentPrinDue - remainingSettled);
                    }
                }
                else
                {
                    currentPrinDue = Math.Max(0, currentPrinDue - remainingSettled);
                }
            }

            res.PrincipalDue = currentPrinDue;
            res.InterestDue  = currentIntDue;
            res.NetDue       = currentPrinDue + currentIntDue;

            // 5. Fetch Recent Transactions for this member (Bills, Receipts, Debit/Credit Notes, Reversals)
            using (var txCmd = conn.CreateCommand())
            {
                if (tx != null) txCmd.Transaction = tx;
                txCmd.CommandText = @"
                    SELECT b.BillDate AS TxDate, b.BillNo AS VchNo, b.TotalAmount AS Dr, 0.00 AS Cr
                    FROM jeevika_erp.SocMemberBill b
                    WHERE b.SocietyId = @sid AND b.MemberId = @mid AND b.IsDeleted = FALSE
                    UNION ALL
                    SELECT vh.VoucherDate AS TxDate, vh.VoucherNo AS VchNo, 
                           CASE WHEN vh.VoucherType IN ('DebitNote', 'MemberDebitNote', 'MemberReceiptReversal', 'ReceiptReversal') THEN vh.Amount ELSE 0.00 END AS Dr,
                           CASE WHEN vh.VoucherType IN ('MemberReceipt', 'Receipt', 'CreditNote', 'MemberCreditNote') THEN vh.Amount ELSE 0.00 END AS Cr
                    FROM jeevika_erp.SocVoucherHeader vh
                    WHERE vh.SocietyId = @sid 
                      AND (vh.PersonName ILIKE @midPattern OR vh.RefNo ILIKE @midPattern2)
                      AND vh.VoucherType IN ('MemberReceipt', 'Receipt', 'MemberReceiptReversal', 'ReceiptReversal', 'CreditNote', 'MemberCreditNote', 'DebitNote', 'MemberDebitNote')
                      AND vh.IsDeleted = FALSE
                    ORDER BY TxDate DESC
                    LIMIT 5";
                txCmd.Parameters.AddWithValue("@sid", societyId);
                txCmd.Parameters.AddWithValue("@mid", memberId);
                txCmd.Parameters.AddWithValue("@midPattern", $"%({memberId})%");
                txCmd.Parameters.AddWithValue("@midPattern2", $"%M-{memberId}%");

                using var rTx = txCmd.ExecuteReader();
                while (rTx.Read())
                {
                    var txDate = rTx["TxDate"] != DBNull.Value ? ((DateTime)rTx["TxDate"]).ToString("dd/MM/yyyy") : "";
                    var vchNo = rTx["VchNo"]?.ToString() ?? "—";
                    var dr = Convert.ToDecimal(rTx["Dr"]);
                    var cr = Convert.ToDecimal(rTx["Cr"]);

                    res.RecentTransactions.Add(new
                    {
                        date = txDate,
                        vchNo = vchNo,
                        dr = dr,
                        cr = cr
                    });
                }
            }

            return res;
        }

        // ── GET /api/member-receipts?societyId=X&fyId=Y ────────────
        [HttpGet]
        public IActionResult GetReceipts([FromQuery] int societyId = 0, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);

                var membersByCode = new Dictionary<string, (int Id, string Code, string Name, string Flat)>(StringComparer.OrdinalIgnoreCase);
                var membersByName = new Dictionary<string, (int Id, string Code, string Name, string Flat)>(StringComparer.OrdinalIgnoreCase);
                var membersByUid = new Dictionary<string, (int Id, string Code, string Name, string Flat)>(StringComparer.OrdinalIgnoreCase);
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MR_LIST_MEM"))
                using (var mCmd = sConn.CreateCommand())
                {
                    mCmd.CommandText = @"
                        SELECT m.MemberId, COALESCE(m.MemberCode, ''), COALESCE(m.MemberName, ''), COALESCE(u.Wing, ''), COALESCE(u.UnitNo, ''), COALESCE(m.MemberUid, '')
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE m.IsDeleted = 0;";
                    using var mr = mCmd.ExecuteReader();
                    while (mr.Read())
                    {
                        var mid = mr.GetInt32(0);
                        var code = mr.GetString(1).Trim();
                        var name = mr.GetString(2).Trim();
                        var w = mr.GetString(3).Trim();
                        var u = mr.GetString(4).Trim();
                        var uid = mr.GetString(5).Trim();
                        var flat = !string.IsNullOrEmpty(w) ? $"{w}-{u}" : u;
                        if (!string.IsNullOrEmpty(code) && !membersByCode.ContainsKey(code)) membersByCode[code] = (mid, code, name, flat);
                        if (!string.IsNullOrEmpty(name) && !membersByName.ContainsKey(name)) membersByName[name] = (mid, code, name, flat);
                        if (!string.IsNullOrEmpty(uid) && !membersByUid.ContainsKey(uid)) membersByUid[uid] = (mid, code, name, flat);
                    }
                }

                var list = new List<object>();
                using (var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MR_LIST"))
                {
                    EnsureReceiptColumns(fConn);
                    using var cmd = fConn.CreateCommand();
                    cmd.CommandText = @"
                        SELECT vh.VoucherId,
                               COALESCE(vh.VoucherNo, ''),
                               COALESCE(vh.VoucherDate, ''),
                               COALESCE(a.AccountName, 'Cash In Hand'),
                               COALESCE(vh.TotalAmount, 0),
                               COALESCE(d.InstrumentNo, ''),
                               COALESCE(d.InstrumentDate, ''),
                               COALESCE(vh.ReferenceNo, ''),
                               COALESCE(vh.Narration, ''),
                               COALESCE(vh.Status, 'Posted'),
                               COALESCE(d.MemberUid, ''),
                               COALESCE(vh.UserRefNo, ''),
                               COALESCE(vh.BankName, '')
                        FROM SocVoucherHeader vh
                        LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                        LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                        WHERE vh.VoucherType IN ('MemberReceipt', 'Receipt')
                          AND UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                        ORDER BY vh.VoucherDate DESC, vh.VoucherId DESC;";

                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var refNo = r.GetString(7);
                        var narrStr = r.GetString(8);
                        var memUid = r.GetString(10);
                        var userRefNo = r.GetString(11);
                        var bankNameStr = r.GetString(12);

                        string billType = "Maintenance";
                        var btMatch = System.Text.RegularExpressions.Regex.Match(narrStr, @"\[BillType:\s*([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (btMatch.Success) billType = btMatch.Groups[1].Value.Trim();
                        else if (narrStr.IndexOf("major repair", StringComparison.OrdinalIgnoreCase) >= 0) billType = "Major Repair";
                        else if (narrStr.IndexOf("sinking", StringComparison.OrdinalIgnoreCase) >= 0) billType = "Sinking Fund";

                        int? resolvedMemberId = null;
                        string resolvedCode = refNo;
                        string parsedMemberName = "";
                        string parsedFlat = "";
                        if (!string.IsNullOrEmpty(memUid) && membersByUid.TryGetValue(memUid, out var mByU))
                        {
                            resolvedMemberId = mByU.Id;
                            resolvedCode = mByU.Code;
                            parsedMemberName = mByU.Name;
                            parsedFlat = mByU.Flat;
                        }
                        else if (!string.IsNullOrEmpty(refNo) && membersByCode.TryGetValue(refNo, out var mByC))
                        {
                            resolvedMemberId = mByC.Id;
                            resolvedCode = mByC.Code;
                            parsedMemberName = mByC.Name;
                            parsedFlat = mByC.Flat;
                        }
                        string personStr = string.IsNullOrWhiteSpace(parsedFlat) ? parsedMemberName : $"{parsedMemberName} ({parsedFlat})";

                        var amt = Convert.ToDecimal(r.GetValue(4));
                        decimal parsedPrinAmt = amt;
                        decimal parsedIntAmt = 0m;
                        var mBif = System.Text.RegularExpressions.Regex.Match(narrStr, @"\[Bifurcation:\s*Principal=([\d\.]+),\s*Interest=([\d\.]+)\]");
                        if (mBif.Success)
                        {
                            if (decimal.TryParse(mBif.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal pVal)) parsedPrinAmt = pVal;
                            if (decimal.TryParse(mBif.Groups[2].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal iVal)) parsedIntAmt = iVal;
                        }

                        var cleanPart1 = CleanReceiptText(narrStr);

                        list.Add(new
                        {
                            receiptId = r.GetInt32(0),
                            receiptNo = r.GetString(1),
                            receiptDate = r.GetString(2),
                            billType,
                            cashBank = r.GetString(3),
                            memberId = resolvedMemberId,
                            personCode = resolvedCode,
                            personName = personStr,
                            memberName = parsedMemberName,
                            flatNo = parsedFlat,
                            wingFlat = parsedFlat,
                            amount = amt,
                            principalAmount = parsedPrinAmt,
                            interestAmount = parsedIntAmt,
                            chqNo = r.GetString(5),
                            chqDate = r.GetString(6),
                            refNo = userRefNo,
                            bankName = bankNameStr,
                            billNo = refNo,
                            particular1 = cleanPart1,
                            particular2 = "",
                            narration = cleanPart1,
                            status = r.GetString(9)
                        });
                    }
                }

                return Ok(list);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult CreateReceipt([FromBody] MemberReceiptModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null)
                return BadRequest(new { success = false, message = "Invalid receipt payload." });

            try
            {
                int sid = model.SocietyId.HasValue && model.SocietyId.Value > 0 ? model.SocietyId.Value : 1;
                int fyid = model.FYId.HasValue && model.FYId.Value > 0 ? model.FYId.Value : 1;
                int memberId = model.MemberId.HasValue && model.MemberId.Value > 0 ? model.MemberId.Value : 0;

                if (sid <= 0 || memberId <= 0 || model.Amount <= 0)
                    return BadRequest(new { success = false, message = "SocietyId, MemberId and Amount (> 0) are required." });

                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode ?? model.FyCode);

                // Fetch Member from SocietyCore SQLite
                string memCode = "", memName = "", flat = "", memUid = "";
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, sid, "MR_MEM"))
                using (var memCmd = sConn.CreateCommand())
                {
                    memCmd.CommandText = @"
                        SELECT m.MemberCode, m.MemberName, COALESCE(u.Wing, ''), COALESCE(u.UnitNo, ''), COALESCE(m.MemberUid, '')
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE m.MemberId = @mid AND COALESCE(m.IsDeleted, 0) = 0 LIMIT 1;";
                    memCmd.Parameters.AddWithValue("@mid", memberId);
                    using var rM = memCmd.ExecuteReader();
                    if (rM.Read())
                    {
                        memCode = rM.IsDBNull(0) ? "" : rM.GetString(0);
                        memName = rM.IsDBNull(1) ? "" : rM.GetString(1);
                        var w = rM.IsDBNull(2) ? "" : rM.GetString(2);
                        var u = rM.IsDBNull(3) ? "" : rM.GetString(3);
                        memUid = rM.IsDBNull(4) ? "" : rM.GetString(4);
                        flat = !string.IsNullOrEmpty(w) ? $"{w}-{u}" : u;
                    }
                }

                string bType = !string.IsNullOrWhiteSpace(model.BillType) ? model.BillType.Trim() : "Maintenance";
                string rawP1 = CleanReceiptText(model.Particular1 ?? "");
                string rawNarr = CleanReceiptText(model.Narration ?? "");
                string cleanP1 = !string.IsNullOrWhiteSpace(rawP1) ? rawP1 : $"{bType} Receipt";
                string formattedNarration = !string.IsNullOrWhiteSpace(rawNarr) ? rawNarr : cleanP1;
                string formattedParticular1 = $"[BillType: {bType}] {cleanP1}";

                decimal intAmt = model.InterestAmount.HasValue && model.InterestAmount.Value >= 0 ? model.InterestAmount.Value : 0m;
                decimal prinAmt = model.PrincipalAmount.HasValue && model.PrincipalAmount.Value >= 0 ? model.PrincipalAmount.Value : Math.Max(0m, model.Amount - intAmt);
                if (prinAmt + intAmt != model.Amount && intAmt > 0)
                    prinAmt = Math.Max(0m, model.Amount - intAmt);

                string bifTag = $"[Bifurcation: Principal={prinAmt:F2}, Interest={intAmt:F2}]";
                string cleanP2 = CleanReceiptText(model.Particular2 ?? "");
                string formattedParticular2 = string.IsNullOrWhiteSpace(cleanP2) ? bifTag : $"{cleanP2} {bifTag}";

                string receiptNo = model.ReceiptNo?.Trim() ?? "";
                int voucherId = 0;
                int existingVoucherId = 0;

                using (var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "MR_CREATE"))
                {
                    EnsureReceiptColumns(conn);
                    using var tx = conn.BeginTransaction();
                    if (string.IsNullOrWhiteSpace(receiptNo))
                    {
                        using var countCmd = conn.CreateCommand();
                        countCmd.Transaction = tx;
                        countCmd.CommandText = "SELECT VoucherNo FROM SocVoucherHeader WHERE VoucherType IN ('MemberReceipt', 'Receipt') AND UPPER(COALESCE(Status, '')) != 'DELETED' AND (VoucherNo LIKE @prefix OR VoucherNo LIKE @altPrefix);";
                        countCmd.Parameters.AddWithValue("@prefix", $"MRV/{resolvedFy}/%");
                        countCmd.Parameters.AddWithValue("@altPrefix", $"REC/{resolvedFy}/%");

                        int maxSeq = 0;
                        using (var r = countCmd.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                var v = r.IsDBNull(0) ? "" : r.GetString(0);
                                var match = System.Text.RegularExpressions.Regex.Match(v, @"(\d+)$");
                                if (match.Success && int.TryParse(match.Groups[1].Value, out int s) && s > maxSeq) maxSeq = s;
                            }
                        }
                        receiptNo = $"MRV/{resolvedFy}/{(maxSeq + 1):D2}";
                    }

                    int checkVid = (model.VoucherId.HasValue && model.VoucherId.Value > 0 && model.VoucherId.Value < 2000000000) ? (int)model.VoucherId.Value : 0;
                    if (checkVid <= 0 && model.ReceiptId.HasValue && model.ReceiptId.Value > 0 && model.ReceiptId.Value < 2000000000)
                        checkVid = (int)model.ReceiptId.Value;

                    using (var checkCmd = conn.CreateCommand())
                    {
                        checkCmd.Transaction = tx;
                        checkCmd.CommandText = "SELECT VoucherId, VoucherNo FROM SocVoucherHeader WHERE ((@vid > 0 AND VoucherId = @vid) OR VoucherNo = @vno) AND UPPER(COALESCE(Status, '')) != 'DELETED' LIMIT 1;";
                        checkCmd.Parameters.AddWithValue("@vid", checkVid);
                        checkCmd.Parameters.AddWithValue("@vno", receiptNo);
                        using var foundR = checkCmd.ExecuteReader();
                        if (foundR.Read())
                        {
                            existingVoucherId = foundR.GetInt32(0);
                            receiptNo = foundR.IsDBNull(1) ? receiptNo : foundR.GetString(1);
                        }
                    }

                    string personLabel = string.IsNullOrWhiteSpace(flat) ? memName : $"{memName} ({flat})";
                    string refNo = !string.IsNullOrWhiteSpace(model.BillNo) ? model.BillNo.Trim() : (!string.IsNullOrWhiteSpace(memCode) ? memCode : "");
                    string userRefNo = (model.RefNo ?? "").Trim();
                    string bankNameVal = (model.BankName ?? "").Trim();
                    string vDateStr = model.ReceiptDate.ToString("yyyy-MM-dd");
                    object chqDateVal = model.ChqDate.HasValue ? (object)model.ChqDate.Value.ToString("yyyy-MM-dd") : DBNull.Value;
                    string combinedNarr = formattedNarration.Equals(cleanP1, StringComparison.OrdinalIgnoreCase)
                        ? $"{formattedParticular1} | {formattedParticular2}".Trim(' ', '|')
                        : $"{formattedParticular1} | {formattedNarration} | {formattedParticular2}".Trim(' ', '|');

                    if (existingVoucherId > 0)
                    {
                        voucherId = existingVoucherId;
                        using var uCmd = conn.CreateCommand();
                        uCmd.Transaction = tx;
                        uCmd.CommandText = @"
                            UPDATE SocVoucherHeader
                            SET VoucherDate = @vdate, EntryDate = @vdate, TotalAmount = @amt,
                                ReferenceNo = @refNo, UserRefNo = @uRefNo, BankName = @bankName,
                                Narration = @narr, UpdatedAtUtc = datetime('now')
                            WHERE VoucherId = @vid;";
                        uCmd.Parameters.AddWithValue("@vid", voucherId);
                        uCmd.Parameters.AddWithValue("@vdate", vDateStr);
                        uCmd.Parameters.AddWithValue("@amt", (double)model.Amount);
                        uCmd.Parameters.AddWithValue("@refNo", string.IsNullOrEmpty(refNo) ? (object)DBNull.Value : refNo);
                        uCmd.Parameters.AddWithValue("@uRefNo", string.IsNullOrEmpty(userRefNo) ? (object)DBNull.Value : userRefNo);
                        uCmd.Parameters.AddWithValue("@bankName", string.IsNullOrEmpty(bankNameVal) ? (object)DBNull.Value : bankNameVal);
                        uCmd.Parameters.AddWithValue("@narr", combinedNarr);
                        uCmd.ExecuteNonQuery();
                    }
                    else
                    {
                        CleanupDeletedVoucherByNo(conn, tx, receiptNo);

                        using var vCmd = conn.CreateCommand();
                        vCmd.Transaction = tx;
                        vCmd.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (VoucherUid, VoucherType, VoucherNo, VoucherDate, EntryDate, ReferenceNo, UserRefNo, BankName, Narration, TotalAmount, Status, CreatedBy, CreatedAtUtc, UpdatedAtUtc)
                            VALUES
                                (@vuid, 'MemberReceipt', @vno, @vdate, @vdate, @refNo, @uRefNo, @bankName, @narr, @amt, 'Posted', @user, datetime('now'), datetime('now'));
                            SELECT last_insert_rowid();";
                        vCmd.Parameters.AddWithValue("@vuid", Guid.NewGuid().ToString("N"));
                        vCmd.Parameters.AddWithValue("@vno", receiptNo);
                        vCmd.Parameters.AddWithValue("@vdate", vDateStr);
                        vCmd.Parameters.AddWithValue("@refNo", string.IsNullOrEmpty(refNo) ? (object)DBNull.Value : refNo);
                        vCmd.Parameters.AddWithValue("@uRefNo", string.IsNullOrEmpty(userRefNo) ? (object)DBNull.Value : userRefNo);
                        vCmd.Parameters.AddWithValue("@bankName", string.IsNullOrEmpty(bankNameVal) ? (object)DBNull.Value : bankNameVal);
                        vCmd.Parameters.AddWithValue("@narr", combinedNarr);
                        vCmd.Parameters.AddWithValue("@amt", (double)model.Amount);
                        vCmd.Parameters.AddWithValue("@user", User.Identity?.Name ?? "ADMIN");
                        voucherId = Convert.ToInt32(vCmd.ExecuteScalar());
                    }

                    using (var delDtl = conn.CreateCommand())
                    {
                        delDtl.Transaction = tx;
                        delDtl.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                        delDtl.Parameters.AddWithValue("@vid", voucherId);
                        delDtl.ExecuteNonQuery();
                    }

                    int cbAccId = 0;
                    string cbCode = model.CashBankCode ?? "";
                    string cbName = model.CashBankName ?? "Cash In Hand";
                    using (var findCb = conn.CreateCommand())
                    {
                        findCb.Transaction = tx;
                        findCb.CommandText = "SELECT AccountId, AccountCode, AccountName FROM SocAccount WHERE ((@code <> '' AND LOWER(AccountCode) = LOWER(@code)) OR LOWER(AccountName) = LOWER(@name)) AND COALESCE(IsDeleted, 0) = 0 LIMIT 1;";
                        findCb.Parameters.AddWithValue("@code", cbCode.Trim());
                        findCb.Parameters.AddWithValue("@name", cbName.Trim());
                        using var rCb = findCb.ExecuteReader();
                        if (rCb.Read())
                        {
                            cbAccId = rCb.GetInt32(0);
                            cbCode = rCb.IsDBNull(1) ? cbCode : rCb.GetString(1);
                            cbName = rCb.IsDBNull(2) ? cbName : rCb.GetString(2);
                        }
                    }

                    int duesAccId = 0;
                    string duesCode = "ASS-1025";
                    string duesName = "Dues From Members";
                    using (var accCmd = conn.CreateCommand())
                    {
                        accCmd.Transaction = tx;
                        accCmd.CommandText = "SELECT AccountId, AccountCode, AccountName FROM SocAccount WHERE (AccountCode = 'ASS-1025' OR LOWER(AccountName) LIKE 'dues from members%') AND COALESCE(IsDeleted, 0) = 0 LIMIT 1;";
                        using var rA = accCmd.ExecuteReader();
                        if (rA.Read())
                        {
                            duesAccId = rA.GetInt32(0);
                            duesCode = rA.IsDBNull(1) ? "ASS-1025" : rA.GetString(1);
                            duesName = rA.IsDBNull(2) ? "Dues From Members" : rA.GetString(2);
                        }
                    }

                    if (cbAccId <= 0)
                    {
                        using var fbCb = conn.CreateCommand();
                        fbCb.Transaction = tx;
                        fbCb.CommandText = "SELECT AccountId FROM SocAccount WHERE COALESCE(IsDeleted, 0) = 0 ORDER BY IsBankOrCash DESC, AccountId ASC LIMIT 1;";
                        var fbVal = fbCb.ExecuteScalar();
                        if (fbVal != null && fbVal != DBNull.Value) cbAccId = Convert.ToInt32(fbVal);
                    }
                    if (cbAccId <= 0)
                    {
                        return BadRequest(new { success = false, message = "No Cash/Bank account found in Chart of Accounts for this society/FY." });
                    }
                    if (duesAccId <= 0) duesAccId = cbAccId;

                    using (var dCmd1 = conn.CreateCommand())
                    {
                        dCmd1.Transaction = tx;
                        dCmd1.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, InstrumentNo, InstrumentDate, Narration) VALUES (@vid, 1, @aid, @muid, @amt, 0, @instNo, @instDate, @narr);";
                        dCmd1.Parameters.AddWithValue("@vid", voucherId);
                        dCmd1.Parameters.AddWithValue("@aid", cbAccId);
                        dCmd1.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                        dCmd1.Parameters.AddWithValue("@amt", (double)model.Amount);
                        dCmd1.Parameters.AddWithValue("@instNo", (object?)model.ChqNo ?? DBNull.Value);
                        dCmd1.Parameters.AddWithValue("@instDate", chqDateVal);
                        dCmd1.Parameters.AddWithValue("@narr", formattedNarration);
                        dCmd1.ExecuteNonQuery();
                    }

                    if (intAmt > 0)
                    {
                        using (var dCmd2 = conn.CreateCommand())
                        {
                            dCmd2.Transaction = tx;
                            dCmd2.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, Narration) VALUES (@vid, 2, @aid, @muid, 0, @amt, @narr);";
                            dCmd2.Parameters.AddWithValue("@vid", voucherId);
                            dCmd2.Parameters.AddWithValue("@aid", duesAccId);
                            dCmd2.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                            dCmd2.Parameters.AddWithValue("@amt", (double)prinAmt);
                            dCmd2.Parameters.AddWithValue("@narr", $"{personLabel} - {bType} Principal Receipt {receiptNo}");
                            dCmd2.ExecuteNonQuery();
                        }
                        using (var dCmd3 = conn.CreateCommand())
                        {
                            dCmd3.Transaction = tx;
                            dCmd3.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, Narration) VALUES (@vid, 3, @aid, @muid, 0, @amt, @narr);";
                            dCmd3.Parameters.AddWithValue("@vid", voucherId);
                            dCmd3.Parameters.AddWithValue("@aid", duesAccId);
                            dCmd3.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                            dCmd3.Parameters.AddWithValue("@amt", (double)intAmt);
                            dCmd3.Parameters.AddWithValue("@narr", $"{personLabel} - {bType} Interest Collection {receiptNo}");
                            dCmd3.ExecuteNonQuery();
                        }
                    }
                    else
                    {
                        using (var dCmd2 = conn.CreateCommand())
                        {
                            dCmd2.Transaction = tx;
                            dCmd2.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, Narration) VALUES (@vid, 2, @aid, @muid, 0, @amt, @narr);";
                            dCmd2.Parameters.AddWithValue("@vid", voucherId);
                            dCmd2.Parameters.AddWithValue("@aid", duesAccId);
                            dCmd2.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                            dCmd2.Parameters.AddWithValue("@amt", (double)model.Amount);
                            dCmd2.Parameters.AddWithValue("@narr", $"{personLabel} - {bType} Receipt {receiptNo}");
                            dCmd2.ExecuteNonQuery();
                        }
                    }

                    using (var mrSync = conn.CreateCommand())
                    {
                        mrSync.Transaction = tx;
                        mrSync.CommandText = @"
                            DELETE FROM SocReceiptAllocation WHERE ReceiptId IN (SELECT ReceiptId FROM SocMemberReceipt WHERE VoucherId = @vid OR ReceiptNo = @rno);
                            DELETE FROM SocMemberReceipt WHERE VoucherId = @vid OR ReceiptNo = @rno;
                            INSERT INTO SocMemberReceipt
                                (ReceiptUid, ReceiptNo, MemberUid, ReceiptDate, PaymentMode, CashBankAccountId, InstrumentNo, InstrumentDate, ReferenceNo, ReceivedAmount, AllocatedAmount, AdvanceAmount, Status, VoucherId, CreatedBy, CreatedAtUtc)
                            VALUES
                                (@ruid, @rno, @muid, @rdate, @pmode, @cbAid, @instNo, @instDate, @refNo, @amt, @amt, 0, 'Posted', @vid, @user, datetime('now'));";
                        mrSync.Parameters.AddWithValue("@vid", voucherId);
                        mrSync.Parameters.AddWithValue("@ruid", Guid.NewGuid().ToString("N"));
                        mrSync.Parameters.AddWithValue("@rno", receiptNo);
                        mrSync.Parameters.AddWithValue("@muid", memUid);
                        mrSync.Parameters.AddWithValue("@rdate", vDateStr);
                        mrSync.Parameters.AddWithValue("@pmode", string.IsNullOrWhiteSpace(model.ChqNo) ? "Cash" : "Cheque");
                        mrSync.Parameters.AddWithValue("@cbAid", cbAccId);
                        mrSync.Parameters.AddWithValue("@instNo", (object?)model.ChqNo ?? DBNull.Value);
                        mrSync.Parameters.AddWithValue("@instDate", chqDateVal);
                        mrSync.Parameters.AddWithValue("@refNo", string.IsNullOrEmpty(refNo) ? (object)DBNull.Value : refNo);
                        mrSync.Parameters.AddWithValue("@amt", (double)model.Amount);
                        mrSync.Parameters.AddWithValue("@user", User.Identity?.Name ?? "ADMIN");
                        mrSync.ExecuteNonQuery();
                    }

                    if (model.BillId.HasValue && model.BillId.Value > 0)
                    {
                        using var bCmd = conn.CreateCommand();
                        bCmd.Transaction = tx;
                        bCmd.CommandText = @"
                            UPDATE SocMemberBill
                            SET PaidAmount = PaidAmount + @amt,
                                BalanceAmount = MAX(0, TotalAmount - (PaidAmount + @amt)),
                                Status = CASE WHEN TotalAmount - (PaidAmount + @amt) <= 0 THEN 'Paid' ELSE 'PartPaid' END
                            WHERE BillId = @bid AND SocietyId = @sid AND COALESCE(IsDeleted, 0) = 0;";
                        bCmd.Parameters.AddWithValue("@amt", (double)model.Amount);
                        bCmd.Parameters.AddWithValue("@bid", model.BillId.Value);
                        bCmd.Parameters.AddWithValue("@sid", sid);
                        bCmd.ExecuteNonQuery();
                    }
                    else if (!string.IsNullOrWhiteSpace(model.BillNo) && model.BillNo != "—")
                    {
                        using var bCmd = conn.CreateCommand();
                        bCmd.Transaction = tx;
                        bCmd.CommandText = @"
                            UPDATE SocMemberBill
                            SET PaidAmount = PaidAmount + @amt,
                                BalanceAmount = MAX(0, TotalAmount - (PaidAmount + @amt)),
                                Status = CASE WHEN TotalAmount - (PaidAmount + @amt) <= 0 THEN 'Paid' ELSE 'PartPaid' END
                            WHERE BillNo = @bno AND SocietyId = @sid AND MemberId = @mid AND COALESCE(IsDeleted, 0) = 0;";
                        bCmd.Parameters.AddWithValue("@amt", (double)model.Amount);
                        bCmd.Parameters.AddWithValue("@bno", model.BillNo.Trim());
                        bCmd.Parameters.AddWithValue("@sid", sid);
                        bCmd.Parameters.AddWithValue("@mid", memberId);
                        bCmd.ExecuteNonQuery();
                    }

                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", voucherId.ToString(), existingVoucherId > 0 ? "UPDATE" : "CREATE");
                return Ok(new
                {
                    success = true,
                    message = "Member receipt recorded successfully.",
                    receiptNo,
                    voucherId,
                    billType = bType,
                    principalAmount = prinAmt,
                    interestAmount = intAmt
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── DELETE /api/member-receipts/{*id} ───────────────────────────
        [HttpDelete("{*id}")]
        public IActionResult DeleteReceipt(string id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows = 0;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MR_DELETE"))
                using (var tx = conn.BeginTransaction())
                {
                    bool isNum = int.TryParse(id, out int numId);
                    var matched = new List<(int VoucherId, string VoucherNo, decimal Amount)>();
                    using (var fCmd = conn.CreateCommand())
                    {
                        fCmd.Transaction = tx;
                        fCmd.CommandText = isNum
                            ? "SELECT VoucherId, COALESCE(VoucherNo, ''), COALESCE(TotalAmount, 0) FROM SocVoucherHeader WHERE (VoucherId = @numId OR VoucherNo = @id) AND UPPER(COALESCE(Status, '')) != 'DELETED';"
                            : "SELECT VoucherId, COALESCE(VoucherNo, ''), COALESCE(TotalAmount, 0) FROM SocVoucherHeader WHERE VoucherNo = @id AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                        fCmd.Parameters.AddWithValue("@id", id);
                        if (isNum) fCmd.Parameters.AddWithValue("@numId", numId);
                        using var r = fCmd.ExecuteReader();
                        while (r.Read()) matched.Add((r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2))));
                    }

                    foreach (var (vid, vno, amt) in matched)
                    {
                        // Also remove any linked receipt reversal entries for this receipt
                        if (!string.IsNullOrWhiteSpace(vno))
                        {
                            string revEquiv = vno.Replace("MRV/", "MRV-R/").Replace("REC/", "REC-R/");
                            var linkedRevIds = new List<int>();
                            using (var rFind = conn.CreateCommand())
                            {
                                rFind.Transaction = tx;
                                rFind.CommandText = @"
                                    SELECT VoucherId FROM SocVoucherHeader
                                    WHERE UPPER(VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV')
                                      AND UPPER(COALESCE(Status, '')) != 'DELETED'
                                      AND (ReferenceNo = @vno OR VoucherNo = @revEquiv);";
                                rFind.Parameters.AddWithValue("@vno", vno);
                                rFind.Parameters.AddWithValue("@revEquiv", revEquiv);
                                using var rr = rFind.ExecuteReader();
                                while (rr.Read()) linkedRevIds.Add(rr.GetInt32(0));
                            }
                            foreach (var rvid in linkedRevIds)
                            {
                                using var drd = conn.CreateCommand();
                                drd.Transaction = tx;
                                drd.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                                drd.Parameters.AddWithValue("@vid", rvid);
                                drd.ExecuteNonQuery();

                                using var drh = conn.CreateCommand();
                                drh.Transaction = tx;
                                drh.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId = @vid;";
                                drh.Parameters.AddWithValue("@vid", rvid);
                                drh.ExecuteNonQuery();
                            }
                        }

                        using (var dCmd = conn.CreateCommand())
                        {
                            dCmd.Transaction = tx;
                            dCmd.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                            dCmd.Parameters.AddWithValue("@vid", vid);
                            dCmd.ExecuteNonQuery();
                        }
                        using (var hCmd = conn.CreateCommand())
                        {
                            hCmd.Transaction = tx;
                            hCmd.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId = @vid;";
                            hCmd.Parameters.AddWithValue("@vid", vid);
                            rows += hCmd.ExecuteNonQuery();
                        }
                        using (var mrDel = conn.CreateCommand())
                        {
                            mrDel.Transaction = tx;
                            mrDel.CommandText = "UPDATE SocMemberReceipt SET Status = 'DELETED' WHERE VoucherId = @vid;";
                            mrDel.Parameters.AddWithValue("@vid", vid);
                            mrDel.ExecuteNonQuery();
                        }
                    }
                    tx.Commit();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Member receipt not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", id, "DELETE");
                return Ok(new { success = true, message = "Member receipt deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        public static void EnsureReceiptLedgerEntries(Npgsql.NpgsqlConnection conn, int societyId, Npgsql.NpgsqlTransaction? tx = null)
        {
            if (societyId <= 0) return;

            try
            {
                var missingReceipts = new List<(int VoucherId, string VoucherNo, string? CbCode, string? CbName, decimal Amount, string? PersonName, string? Narration, string? Part1)>();

                using (var findCmd = conn.CreateCommand())
                {
                    if (tx != null) findCmd.Transaction = tx;
                    findCmd.CommandText = @"
                        SELECT vh.VoucherId, vh.VoucherNo, vh.CashBankCode, vh.CashBankName, vh.Amount, vh.PersonName, vh.Narration, vh.Particular1
                        FROM jeevika_erp.SocVoucherHeader vh
                        WHERE vh.SocietyId = @sid
                          AND vh.VoucherType = 'MemberReceipt'
                          AND vh.IsDeleted = FALSE
                          AND NOT EXISTS (
                              SELECT 1 FROM jeevika_erp.SocVoucherDetail vd WHERE vd.VoucherId = vh.VoucherId
                          )";
                    findCmd.Parameters.AddWithValue("@sid", societyId);
                    using var r = findCmd.ExecuteReader();
                    while (r.Read())
                    {
                        missingReceipts.Add((
                            Convert.ToInt32(r["VoucherId"]),
                            r["VoucherNo"]?.ToString() ?? "",
                            r["CashBankCode"]?.ToString(),
                            r["CashBankName"]?.ToString(),
                            Convert.ToDecimal(r["Amount"]),
                            r["PersonName"]?.ToString(),
                            r["Narration"]?.ToString(),
                            r["Particular1"]?.ToString()
                        ));
                    }
                }

                if (missingReceipts.Count == 0) return;

                // Resolve Dues Account
                int duesAccId = 0;
                string duesCode = "ASS-1025";
                string duesName = "Dues From Members";
                using (var accCmd = conn.CreateCommand())
                {
                    if (tx != null) accCmd.Transaction = tx;
                    accCmd.CommandText = "SELECT AccountId, AccCode, AccName FROM jeevika_erp.SocAccount WHERE SocietyId = @sid AND (AccCode = 'ASS-1025' OR AccName ILIKE 'Dues From Members%') AND IsDeleted = FALSE LIMIT 1";
                    accCmd.Parameters.AddWithValue("@sid", societyId);
                    using var rA = accCmd.ExecuteReader();
                    if (rA.Read())
                    {
                        duesAccId = Convert.ToInt32(rA["AccountId"]);
                        duesCode  = rA["AccCode"]?.ToString() ?? "ASS-1025";
                        duesName  = rA["AccName"]?.ToString() ?? "Dues From Members";
                    }
                }

                foreach (var rc in missingReceipts)
                {
                    int cbAccId = 0;
                    string cbCode = rc.CbCode ?? "";
                    string cbName = rc.CbName ?? "Cash in Hand";

                    using (var findCb = conn.CreateCommand())
                    {
                        if (tx != null) findCb.Transaction = tx;
                        findCb.CommandText = "SELECT AccountId, AccCode, AccName FROM jeevika_erp.SocAccount WHERE SocietyId = @sid AND ((@code <> '' AND AccCode = @code) OR AccName ILIKE @name) AND IsDeleted = FALSE LIMIT 1";
                        findCb.Parameters.AddWithValue("@sid", societyId);
                        findCb.Parameters.AddWithValue("@code", cbCode.Trim());
                        findCb.Parameters.AddWithValue("@name", cbName.Trim());
                        using var rCb = findCb.ExecuteReader();
                        if (rCb.Read())
                        {
                            cbAccId = Convert.ToInt32(rCb["AccountId"]);
                            cbCode  = rCb["AccCode"]?.ToString() ?? cbCode;
                            cbName  = rCb["AccName"]?.ToString() ?? cbName;
                        }
                    }
                    if (cbAccId <= 0)
                    {
                        using var fbCb = conn.CreateCommand();
                        if (tx != null) fbCb.Transaction = tx;
                        fbCb.CommandText = "SELECT AccountId, AccCode, AccName FROM jeevika_erp.SocAccount WHERE SocietyId = @sid AND (AccCode = 'ASS-1001' OR AccName ILIKE '%Cash in Hand%') AND IsDeleted = FALSE LIMIT 1";
                        fbCb.Parameters.AddWithValue("@sid", societyId);
                        using var rFb = fbCb.ExecuteReader();
                        if (rFb.Read())
                        {
                            cbAccId = Convert.ToInt32(rFb["AccountId"]);
                            cbCode  = rFb["AccCode"]?.ToString() ?? "ASS-1001";
                            cbName  = rFb["AccName"]?.ToString() ?? "Cash in Hand";
                        }
                    }

                    string narr1 = !string.IsNullOrWhiteSpace(rc.Narration) ? rc.Narration : (!string.IsNullOrWhiteSpace(rc.Part1) ? rc.Part1 : "Member Receipt");
                    string narr2 = $"{rc.PersonName ?? "Member"} - Receipt {rc.VoucherNo}";

                    // Insert Line 1: Debit Cash/Bank
                    using (var dCmd1 = conn.CreateCommand())
                    {
                        if (tx != null) dCmd1.Transaction = tx;
                        dCmd1.CommandText = @"
                            INSERT INTO jeevika_erp.SocVoucherDetail
                                (VoucherId, SrNo, AccountId, AccountCode, AccountName, Debit, Credit, Narration)
                            VALUES
                                (@vid, 1, @aid, @code, @name, @amt, 0, @narr)";
                        dCmd1.Parameters.AddWithValue("@vid",  rc.VoucherId);
                        dCmd1.Parameters.AddWithValue("@aid",  cbAccId > 0 ? cbAccId : (object)DBNull.Value);
                        dCmd1.Parameters.AddWithValue("@code", cbCode);
                        dCmd1.Parameters.AddWithValue("@name", cbName);
                        dCmd1.Parameters.AddWithValue("@amt",  rc.Amount);
                        dCmd1.Parameters.AddWithValue("@narr", narr1);
                        dCmd1.ExecuteNonQuery();
                    }

                    // Insert Line 2: Credit Member Dues
                    using (var dCmd2 = conn.CreateCommand())
                    {
                        if (tx != null) dCmd2.Transaction = tx;
                        dCmd2.CommandText = @"
                            INSERT INTO jeevika_erp.SocVoucherDetail
                                (VoucherId, SrNo, AccountId, AccountCode, AccountName, Debit, Credit, Narration)
                            VALUES
                                (@vid, 2, @aid, @code, @name, 0, @amt, @narr)";
                        dCmd2.Parameters.AddWithValue("@vid",  rc.VoucherId);
                        dCmd2.Parameters.AddWithValue("@aid",  duesAccId > 0 ? duesAccId : (object)DBNull.Value);
                        dCmd2.Parameters.AddWithValue("@code", duesCode);
                        dCmd2.Parameters.AddWithValue("@name", duesName);
                        dCmd2.Parameters.AddWithValue("@amt",  rc.Amount);
                        dCmd2.Parameters.AddWithValue("@narr", narr2);
                        dCmd2.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EnsureReceiptLedgerEntries] Warning: {ex.Message}");
            }
        }

        // ── GET /api/member-receipts/template-meta?societyId=X ───────
        [HttpGet("template-meta")]
        public IActionResult GetTemplateMeta([FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MR_TMPL_META_SOC");
                using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MR_TMPL_META_FY");

                // 1. Bill Types + InterestPriority (FY DB)
                var billTypes = new List<object>();
                using (var cmd = fConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT bt.BillTypeId, bt.BillTypeName, COALESCE(n.Note4, '') AS Note4
                        FROM SocBillType bt
                        LEFT JOIN SocBillTypeNote n ON n.BillTypeId = bt.BillTypeId
                        WHERE COALESCE(bt.IsActive, 1) = 1
                        ORDER BY bt.BillTypeId ASC;";
                    using var r = cmd.ExecuteReader();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while (r.Read())
                    {
                        var name = r["BillTypeName"]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(name) && seen.Add(name))
                        {
                            string priority = "Interest First";
                            var note4 = r["Note4"]?.ToString()?.Trim() ?? "";
                            if (!string.IsNullOrEmpty(note4) && note4.StartsWith("{"))
                            {
                                try
                                {
                                    using var jdoc = JsonDocument.Parse(note4);
                                    if (jdoc.RootElement.TryGetProperty("InterestPriority", out var ip) ||
                                        jdoc.RootElement.TryGetProperty("interestPriority", out ip))
                                    {
                                        var pVal = ip.GetString()?.Trim();
                                        if (!string.IsNullOrEmpty(pVal)) priority = pVal;
                                    }
                                }
                                catch { }
                            }
                            billTypes.Add(new { billTypeId = Convert.ToInt32(r["BillTypeId"]), billTypeName = name, interestPriority = priority });
                        }
                    }
                }
                if (billTypes.Count == 0)
                {
                    billTypes.Add(new { billTypeId = 1, billTypeName = "Maintenance", interestPriority = "Interest First" });
                    billTypes.Add(new { billTypeId = 2, billTypeName = "Major Repair", interestPriority = "Interest First" });
                }

                // 2. Members with current dues (Society DB + FY DB)
                var rawMembers = new List<(int MemberId, string Code, string Name, string Wing, string Flat, string FlatStr, string Label)>();
                using (var cmd = sConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT m.MemberId, m.MemberCode, m.MemberName,
                               COALESCE(u.Wing, '') AS Wing, COALESCE(u.UnitNo, '') AS FlatNo
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE COALESCE(m.IsDeleted, 0) = 0 AND COALESCE(m.IsActive, 1) = 1
                        ORDER BY m.MemberCode ASC, m.MemberName ASC;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var mid = Convert.ToInt32(r["MemberId"]);
                        var code = r["MemberCode"]?.ToString()?.Trim() ?? mid.ToString();
                        var name = r["MemberName"]?.ToString()?.Trim() ?? "";
                        var wing = r["Wing"]?.ToString()?.Trim() ?? "";
                        var flat = r["FlatNo"]?.ToString()?.Trim() ?? "";
                        var flatStr = !string.IsNullOrEmpty(wing) && !flat.StartsWith(wing, StringComparison.OrdinalIgnoreCase)
                            ? $"{wing}-{flat}"
                            : flat;
                        var label = !string.IsNullOrEmpty(flatStr) ? $"[{code}] {name} ({flatStr})" : $"[{code}] {name}";
                        rawMembers.Add((mid, code, name, wing, flat, flatStr, label));
                    }
                }

                var members = new List<object>();
                foreach (var rm in rawMembers)
                {
                    decimal prinDue = 0;
                    decimal intDue = 0;
                    decimal netDue = 0;
                    try
                    {
                        var d = CalculateMemberDueSqlite(sConn, fConn, societyId, rm.MemberId, "Maintenance");
                        prinDue = d.PrincipalDue;
                        intDue = d.InterestDue;
                        netDue = d.NetDue;
                    }
                    catch { }

                    members.Add(new
                    {
                        memberId = rm.MemberId,
                        memCode = rm.Code,
                        memName = rm.Name,
                        wing = rm.Wing,
                        flatNo = !string.IsNullOrEmpty(rm.FlatStr) ? rm.FlatStr : rm.Flat,
                        label = rm.Label,
                        principalDue = prinDue,
                        interestDue = intDue,
                        netDue = netDue
                    });
                }

                // 3. Accounts strictly under Asset -> Cash & Bank Balance (FY DB)
                var cashAccounts = new List<object>();
                var bankAccounts = new List<object>();
                var allDepositAccounts = new List<object>();
                var seenAcc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                using (var cmd = fConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT a.AccountId, a.AccountCode, a.AccountName, a.AccountType,
                               COALESCE(g.GroupName, '') AS GroupName,
                               COALESCE(g.MainGroup, '') AS MainGroup
                        FROM SocAccount a
                        LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                        WHERE COALESCE(a.IsDeleted, 0) = 0 AND COALESCE(a.IsActive, 1) = 1
                        ORDER BY a.AccountCode ASC, a.AccountName ASC;";

                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var aid = Convert.ToInt32(r["AccountId"]);
                        var code = r["AccountCode"]?.ToString()?.Trim() ?? "";
                        var name = r["AccountName"]?.ToString()?.Trim() ?? "";
                        var gmName = r["GroupName"]?.ToString()?.Trim()?.ToLowerInvariant() ?? "";
                        var mainGrp = r["MainGroup"]?.ToString()?.Trim() ?? "";
                        var accType = r["AccountType"]?.ToString()?.Trim()?.ToUpperInvariant() ?? "";

                        bool isAsset = mainGrp == "1" || accType == "ASSET";
                        bool isCashBankGrp = gmName.Contains("cash & bank") || gmName.Contains("cash and bank") ||
                                             gmName.Contains("bank accounts") || gmName.Contains("cash in hand") || gmName.Contains("cash-in-hand");

                        if (!isAsset || !isCashBankGrp)
                        {
                            if (!string.Equals(code, "ASS-1001", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(code, "ASS-1002", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(code, "ASS-1003", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                        }

                        var key = (!string.IsNullOrEmpty(code) ? code : name).ToLowerInvariant();
                        if (seenAcc.Contains(key)) continue;
                        seenAcc.Add(key);

                        var label = !string.IsNullOrEmpty(code) ? $"[{code}] {name}" : name;
                        var accObj = new { accountId = aid, accCode = code, accName = name, label };
                        allDepositAccounts.Add(accObj);

                        bool isCashAcc = (string.Equals(code, "ASS-1001", StringComparison.OrdinalIgnoreCase) ||
                                          name.ToLowerInvariant().Contains("cash in hand") ||
                                          (name.ToLowerInvariant().Contains("cash") && !name.ToLowerInvariant().Contains("bank")));
                        if (isCashAcc)
                            cashAccounts.Add(accObj);
                        else
                            bankAccounts.Add(accObj);
                    }
                }

                if (cashAccounts.Count == 0)
                {
                    var fallbackCash = new { accountId = 0, accCode = "ASS-1001", accName = "Cash in Hand", label = "[ASS-1001] Cash in Hand" };
                    cashAccounts.Add(fallbackCash);
                    allDepositAccounts.Insert(0, fallbackCash);
                }

                var transactionTypes = new[] { "Cheque", "NEFT", "UPI", "IMPS", "IB [Internal Bank Transfer]", "RTGS", "Cash" };
                var allocationModes = new[] { "AUTO", "MANUAL" };

                return Ok(new
                {
                    success = true,
                    billTypes,
                    members,
                    cashAccounts,
                    bankAccounts,
                    allDepositAccounts,
                    transactionTypes,
                    allocationModes
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/member-receipts/export-data?societyId=X&fyCode=Y ──
        [HttpGet("export-data")]
        public IActionResult GetExportData([FromQuery] int societyId = 0, [FromQuery] int fyId = 0, [FromQuery] string? billType = null, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MR_EXPORT_SOC");
                using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MR_EXPORT_FY");
                EnsureReceiptColumns(fConn);

                var membersByUid = new Dictionary<string, (int Id, string Code, string Name, string Flat)>(StringComparer.OrdinalIgnoreCase);
                var membersByCode = new Dictionary<string, (int Id, string Code, string Name, string Flat)>(StringComparer.OrdinalIgnoreCase);
                using (var mCmd = sConn.CreateCommand())
                {
                    mCmd.CommandText = @"
                        SELECT m.MemberId, COALESCE(m.MemberUid, ''), COALESCE(m.MemberCode, ''), COALESCE(m.MemberName, ''),
                               COALESCE(u.Wing, ''), COALESCE(u.UnitNo, '')
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE COALESCE(m.IsDeleted, 0) = 0;";
                    using var mr = mCmd.ExecuteReader();
                    while (mr.Read())
                    {
                        var mid = mr.GetInt32(0);
                        var uid = mr.GetString(1).Trim();
                        var code = mr.GetString(2).Trim();
                        var name = mr.GetString(3).Trim();
                        var w = mr.GetString(4).Trim();
                        var u = mr.GetString(5).Trim();
                        var flat = !string.IsNullOrEmpty(w) && !u.StartsWith(w, StringComparison.OrdinalIgnoreCase) ? $"{w}-{u}" : u;
                        if (!string.IsNullOrEmpty(uid)) membersByUid[uid] = (mid, code, name, flat);
                        if (!string.IsNullOrEmpty(code)) membersByCode[code] = (mid, code, name, flat);
                    }
                }

                var list = new List<object>();
                using var cmd = fConn.CreateCommand();
                cmd.CommandText = @"
                    SELECT vh.VoucherId,
                           COALESCE(vh.VoucherNo, ''),
                           COALESCE(vh.VoucherDate, ''),
                           COALESCE(a.AccountCode, ''),
                           COALESCE(a.AccountName, 'Cash in Hand'),
                           COALESCE(vh.TotalAmount, 0),
                           COALESCE(d.InstrumentNo, ''),
                           COALESCE(d.InstrumentDate, ''),
                           COALESCE(vh.ReferenceNo, ''),
                           COALESCE(vh.Narration, ''),
                           COALESCE(vh.Status, 'Posted'),
                           COALESCE(d.MemberUid, ''),
                           COALESCE(vh.UserRefNo, ''),
                           COALESCE(vh.BankName, '')
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                    LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                    WHERE vh.VoucherType IN ('MemberReceipt', 'Receipt')
                      AND UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                    ORDER BY vh.VoucherDate DESC, vh.VoucherId DESC;";

                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var vDateRaw = r.GetString(2);
                    var vDateFormatted = DateTime.TryParse(vDateRaw, out var dtV) ? dtV.ToString("dd-MM-yyyy") : vDateRaw;
                    var cbCode = r.GetString(3).Trim();
                    var cbName = r.GetString(4).Trim();
                    var amt = Convert.ToDecimal(r.GetValue(5));
                    var chq = r.GetString(6).Trim();
                    var chqDateRaw = r.GetString(7).Trim();
                    var chqDateFormatted = DateTime.TryParse(chqDateRaw, out var dtC) ? dtC.ToString("dd-MM-yyyy") : chqDateRaw;
                    var refNo = r.GetString(8).Trim();
                    var narrStr = r.GetString(9);
                    var status = r.GetString(10);
                    var memUid = r.GetString(11).Trim();
                    var userRefNo = r.GetString(12).Trim();
                    var drawnBank = r.GetString(13).Trim();

                    string parsedBillType = "Maintenance";
                    var btMatch = System.Text.RegularExpressions.Regex.Match(narrStr, @"\[BillType:\s*([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (btMatch.Success) parsedBillType = btMatch.Groups[1].Value.Trim();
                    else if (narrStr.IndexOf("major repair", StringComparison.OrdinalIgnoreCase) >= 0) parsedBillType = "Major Repair";
                    else if (narrStr.IndexOf("sinking", StringComparison.OrdinalIgnoreCase) >= 0) parsedBillType = "Sinking Fund";
                    else
                    {
                        var rMatch = System.Text.RegularExpressions.Regex.Match(narrStr, @"^([A-Za-z\s]+?)\s+Receipt", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (rMatch.Success && !string.IsNullOrWhiteSpace(rMatch.Groups[1].Value))
                            parsedBillType = rMatch.Groups[1].Value.Trim();
                    }

                    if (!string.IsNullOrWhiteSpace(billType) && !billType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!parsedBillType.Equals(billType.Trim(), StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    string memCode = refNo;
                    string parsedMemberName = "";
                    string parsedFlat = "";
                    if (!string.IsNullOrEmpty(memUid) && membersByUid.TryGetValue(memUid, out var mByU))
                    {
                        memCode = mByU.Code;
                        parsedMemberName = mByU.Name;
                        parsedFlat = mByU.Flat;
                    }
                    else if (!string.IsNullOrEmpty(refNo) && membersByCode.TryGetValue(refNo, out var mByC))
                    {
                        memCode = mByC.Code;
                        parsedMemberName = mByC.Name;
                        parsedFlat = mByC.Flat;
                    }

                    decimal parsedPrinAmt = amt;
                    decimal parsedIntAmt = 0.00m;
                    var mBif = System.Text.RegularExpressions.Regex.Match(narrStr, @"\[Bifurcation:\s*Principal=([\d\.]+),\s*Interest=([\d\.]+)\]");
                    if (mBif.Success)
                    {
                        if (decimal.TryParse(mBif.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal pVal))
                            parsedPrinAmt = pVal;
                        if (decimal.TryParse(mBif.Groups[2].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal iVal))
                            parsedIntAmt = iVal;
                    }

                    bool isCash = string.Equals(cbCode, "ASS-1001", StringComparison.OrdinalIgnoreCase) ||
                                  cbName.ToLowerInvariant().Contains("cash in hand") ||
                                  (cbName.ToLowerInvariant().Contains("cash") && !cbName.ToLowerInvariant().Contains("bank"));
                    var debitType = isCash ? "Cash" : "Bank";
                    var depositAcc = !string.IsNullOrEmpty(cbCode) ? $"[{cbCode}] {cbName}" : cbName;
                    string transType = isCash ? "Cash" : (!string.IsNullOrWhiteSpace(chq) ? "Cheque" : "NEFT");
                    var cleanPart1 = CleanReceiptText(narrStr);
                    string againstBill = (!string.IsNullOrEmpty(refNo) && !refNo.Equals(memCode, StringComparison.OrdinalIgnoreCase)) ? refNo : "";

                    list.Add(new
                    {
                        receiptNo = r.GetString(1),
                        receiptDate = vDateFormatted,
                        billType = parsedBillType,
                        memberCode = memCode,
                        memberName = parsedMemberName,
                        wingFlat = parsedFlat,
                        debitAccountType = debitType,
                        depositToAccount = depositAcc,
                        transactionType = transType,
                        chqNo = chq,
                        chqDate = chqDateFormatted,
                        refNo = userRefNo,
                        drawnOnBank = drawnBank,
                        amount = amt,
                        allocationMode = (parsedIntAmt > 0) ? "MANUAL" : "AUTO",
                        principalAmount = parsedPrinAmt,
                        interestAmount = parsedIntAmt,
                        againstBillNo = againstBill,
                        particular1 = cleanPart1,
                        particular2 = "",
                        status
                    });
                }

                return Ok(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-receipts/validate-bulk ───────────────────
        [HttpPost("validate-bulk")]
        public IActionResult ValidateBulk([FromBody] BulkReceiptValidateRequest req, [FromQuery] string? fyCode = null)
        {
            if (req == null || req.Rows == null || req.Rows.Count == 0)
                return BadRequest(new { success = false, message = "No receipt rows provided." });

            if (req.SocietyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            int sid = req.SocietyId;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode ?? req.FyCode);
                using var sConn = SqliteScopeHelper.OpenSociety(mgr, sid, "MR_VAL_BULK_SOC");
                using var fConn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "MR_VAL_BULK_FY");

                // 1. Preload master entities from Society DB & FY DB
                var members = new List<(int Id, string Code, string Name, string Wing, string Flat)>();
                using (var cmd = sConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT m.MemberId, COALESCE(m.MemberCode, ''), COALESCE(m.MemberName, ''),
                               COALESCE(u.Wing, ''), COALESCE(u.UnitNo, '')
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE COALESCE(m.IsDeleted, 0) = 0 AND COALESCE(m.IsActive, 1) = 1;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        members.Add((
                            r.GetInt32(0),
                            r.GetString(1).Trim(),
                            r.GetString(2).Trim(),
                            r.GetString(3).Trim(),
                            r.GetString(4).Trim()
                        ));
                    }
                }

                var billTypes = new Dictionary<string, (int Id, string Name, string Priority)>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = fConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT bt.BillTypeId, bt.BillTypeName, COALESCE(n.Note4, '') AS Note4
                        FROM SocBillType bt
                        LEFT JOIN SocBillTypeNote n ON n.BillTypeId = bt.BillTypeId
                        WHERE COALESCE(bt.IsActive, 1) = 1;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var n = r.IsDBNull(1) ? "" : r.GetString(1).Trim();
                        if (!string.IsNullOrEmpty(n) && !billTypes.ContainsKey(n))
                        {
                            string prio = "Interest First";
                            var note4 = r.IsDBNull(2) ? "" : r.GetString(2).Trim();
                            if (!string.IsNullOrEmpty(note4) && note4.StartsWith("{"))
                            {
                                try
                                {
                                    using var jdoc = JsonDocument.Parse(note4);
                                    if (jdoc.RootElement.TryGetProperty("InterestPriority", out var ip) ||
                                        jdoc.RootElement.TryGetProperty("interestPriority", out ip))
                                    {
                                        var pVal = ip.GetString()?.Trim();
                                        if (!string.IsNullOrEmpty(pVal)) prio = pVal;
                                    }
                                }
                                catch { }
                            }
                            billTypes[n] = (r.GetInt32(0), n, prio);
                        }
                    }
                }
                if (!billTypes.ContainsKey("Maintenance")) billTypes["Maintenance"] = (1, "Maintenance", "Interest First");
                if (!billTypes.ContainsKey("Major Repair")) billTypes["Major Repair"] = (2, "Major Repair", "Interest First");

                var accounts = new List<(int Id, string Code, string Name, bool IsCash)>();
                using (var cmd = fConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT a.AccountId, COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, ''), COALESCE(g.GroupName, '')
                        FROM SocAccount a
                        LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                        WHERE COALESCE(a.IsDeleted, 0) = 0 AND COALESCE(a.IsActive, 1) = 1;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var c = r.GetString(1).Trim();
                        var n = r.GetString(2).Trim();
                        var g = r.GetString(3).Trim().ToLowerInvariant();
                        bool isCash = string.Equals(c, "ASS-1001", StringComparison.OrdinalIgnoreCase) ||
                                      n.ToLowerInvariant().Contains("cash") || g.Contains("cash");
                        accounts.Add((r.GetInt32(0), c, n, isCash));
                    }
                }

                var existingVouchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = fConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT VoucherNo FROM SocVoucherHeader WHERE UPPER(COALESCE(Status, '')) != 'DELETED';";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var v = r.IsDBNull(0) ? "" : r.GetString(0).Trim();
                        if (!string.IsNullOrEmpty(v)) existingVouchers.Add(v);
                    }
                }

                int validCount = 0;
                int errorCount = 0;

                foreach (var row in req.Rows)
                {
                    row.Errors.Clear();
                    row.IsValid = true;

                    // 1. Validate Date (Optional - defaults to today)
                    if (string.IsNullOrWhiteSpace(row.ReceiptDate))
                    {
                        row.ReceiptDate = DateTime.Today.ToString("dd-MM-yyyy");
                    }
                    else if (!TryParseReceiptDate(row.ReceiptDate, out _))
                    {
                        row.Errors.Add($"Invalid Date format '{row.ReceiptDate}'. Expected DD-MM-YYYY or YYYY-MM-DD.");
                    }

                    // 3. Resolve Member & Strictly Detect Conflicts (Rule 11)
                    (int Id, string Code, string Name, string Wing, string Flat)? memByCode = null;
                    (int Id, string Code, string Name, string Wing, string Flat)? memByName = null;
                    (int Id, string Code, string Name, string Wing, string Flat)? memByFlat = null;
                    var mCode = row.MemberCode?.Trim() ?? "";
                    var mName = row.MemberName?.Trim() ?? "";
                    var mFlat = row.WingFlat?.Trim() ?? "";

                    if (!string.IsNullOrEmpty(mCode))
                    {
                        var cleanCode = mCode.Trim();
                        var f = members.FirstOrDefault(m =>
                            m.Code.Equals(cleanCode, StringComparison.OrdinalIgnoreCase) ||
                            m.Code.Replace("/", "-").Equals(cleanCode.Replace("/", "-"), StringComparison.OrdinalIgnoreCase) ||
                            m.Id.ToString() == cleanCode ||
                            (!string.IsNullOrEmpty(m.Wing) && $"{m.Wing}-{m.Flat}".Equals(cleanCode.Replace("/", "-"), StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(m.Wing) && $"{m.Wing}/{m.Flat}".Equals(cleanCode.Replace("-", "/"), StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(m.Wing) && $"{m.Wing}{m.Flat}".Equals(cleanCode.Replace("-", "").Replace("/", ""), StringComparison.OrdinalIgnoreCase)) ||
                            m.Flat.Equals(cleanCode, StringComparison.OrdinalIgnoreCase)
                        );
                        if (f.Id > 0) memByCode = f;
                    }

                    if (!string.IsNullOrEmpty(mName))
                    {
                        var mMatch = System.Text.RegularExpressions.Regex.Match(mName, @"\[(.*?)\]");
                        if (mMatch.Success)
                        {
                            var bracketCode = mMatch.Groups[1].Value.Trim();
                            var f = members.FirstOrDefault(m => m.Code.Equals(bracketCode, StringComparison.OrdinalIgnoreCase) || m.Id.ToString() == bracketCode);
                            if (f.Id > 0) memByName = f;
                        }
                    }

                    if (memByName == null && !string.IsNullOrEmpty(mName))
                    {
                        var cleanName = System.Text.RegularExpressions.Regex.Replace(mName, @"\[.*?\]|\(.*?\)", "").Trim().ToLower();
                        var f = members.FirstOrDefault(m => m.Name.Equals(cleanName, StringComparison.OrdinalIgnoreCase));
                        if (f.Id > 0) memByName = f;
                        else
                        {
                            var f2 = members.FirstOrDefault(m => m.Name.ToLower().Contains(cleanName) || cleanName.Contains(m.Name.ToLower()));
                            if (f2.Id > 0) memByName = f2;
                        }
                    }

                    if (!string.IsNullOrEmpty(mFlat))
                    {
                        var cleanFlat = mFlat.Trim().ToLower();
                        var f = members.FirstOrDefault(m =>
                            (!string.IsNullOrEmpty(m.Wing) && $"{m.Wing}-{m.Flat}".Equals(cleanFlat.Replace("/", "-"), StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(m.Wing) && $"{m.Wing}/{m.Flat}".Equals(cleanFlat.Replace("-", "/"), StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(m.Wing) && $"{m.Wing}{m.Flat}".Equals(cleanFlat.Replace("-", "").Replace("/", ""), StringComparison.OrdinalIgnoreCase)) ||
                            m.Flat.Equals(cleanFlat, StringComparison.OrdinalIgnoreCase) ||
                            m.Code.Equals(cleanFlat, StringComparison.OrdinalIgnoreCase) ||
                            m.Code.Replace("/", "-").Equals(cleanFlat.Replace("/", "-"), StringComparison.OrdinalIgnoreCase)
                        );
                        if (f.Id > 0) memByFlat = f;
                    }

                    if (memByCode != null && memByName != null)
                    {
                        if (memByCode.Value.Id != memByName.Value.Id)
                        {
                            row.Errors.Add($"Member conflict: Member Code '{mCode}' belongs to '{memByCode.Value.Name}', but Member Name '{mName}' was provided. They do not belong to the same Member.");
                        }
                        else
                        {
                            row.ResolvedMemberId = memByCode.Value.Id;
                            row.ResolvedMemberName = memByCode.Value.Name;
                            row.ResolvedFlatNo = !string.IsNullOrEmpty(memByCode.Value.Wing) ? $"{memByCode.Value.Wing}-{memByCode.Value.Flat}" : memByCode.Value.Flat;
                        }
                    }
                    else if (memByCode != null)
                    {
                        row.ResolvedMemberId = memByCode.Value.Id;
                        row.ResolvedMemberName = memByCode.Value.Name;
                        row.ResolvedFlatNo = !string.IsNullOrEmpty(memByCode.Value.Wing) ? $"{memByCode.Value.Wing}-{memByCode.Value.Flat}" : memByCode.Value.Flat;
                    }
                    else if (memByName != null)
                    {
                        row.ResolvedMemberId = memByName.Value.Id;
                        row.ResolvedMemberName = memByName.Value.Name;
                        row.ResolvedFlatNo = !string.IsNullOrEmpty(memByName.Value.Wing) ? $"{memByName.Value.Wing}-{memByName.Value.Flat}" : memByName.Value.Flat;
                    }
                    else if (memByFlat != null)
                    {
                        row.ResolvedMemberId = memByFlat.Value.Id;
                        row.ResolvedMemberName = memByFlat.Value.Name;
                        row.ResolvedFlatNo = !string.IsNullOrEmpty(memByFlat.Value.Wing) ? $"{memByFlat.Value.Wing}-{memByFlat.Value.Flat}" : memByFlat.Value.Flat;
                    }
                    else
                    {
                        row.Errors.Add($"Member '{(!string.IsNullOrEmpty(mCode) ? mCode : (!string.IsNullOrEmpty(mName) ? mName : mFlat))}' could not be resolved from Member Master.");
                    }

                    // 4. Resolve Bill Type
                    var bTypeStr = !string.IsNullOrWhiteSpace(row.BillType) ? row.BillType.Trim() : "Maintenance";
                    if (billTypes.TryGetValue(bTypeStr, out var bt))
                    {
                        row.ResolvedBillTypeId = bt.Id;
                        row.ResolvedBillTypeName = bt.Name;
                    }
                    else
                    {
                        var fb = billTypes.Values.FirstOrDefault(v => v.Name.IndexOf(bTypeStr, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (fb.Id > 0)
                        {
                            row.ResolvedBillTypeId = fb.Id;
                            row.ResolvedBillTypeName = fb.Name;
                        }
                        else
                        {
                            row.Errors.Add($"Bill Type '{bTypeStr}' not found in Bill Type Master.");
                        }
                    }

                    // 5. Resolve Deposit Account
                    var depStr = row.DepositToAccount?.Trim() ?? "";
                    var debType = row.DebitAccountType?.Trim() ?? "";
                    (int Id, string Code, string Name, bool IsCash)? matchedAcc = null;

                    if (!string.IsNullOrEmpty(depStr))
                    {
                        var accCodeMatch = System.Text.RegularExpressions.Regex.Match(depStr, @"\[(.*?)\]");
                        if (accCodeMatch.Success)
                        {
                            var c = accCodeMatch.Groups[1].Value.Trim();
                            var f = accounts.FirstOrDefault(a => a.Code.Equals(c, StringComparison.OrdinalIgnoreCase));
                            if (f.Id > 0) matchedAcc = f;
                        }
                        if (matchedAcc == null)
                        {
                            var f = accounts.FirstOrDefault(a => a.Code.Equals(depStr, StringComparison.OrdinalIgnoreCase) || a.Name.Equals(depStr, StringComparison.OrdinalIgnoreCase));
                            if (f.Id > 0) matchedAcc = f;
                        }
                    }

                    if (matchedAcc == null)
                    {
                        if (debType.Equals("Cash", StringComparison.OrdinalIgnoreCase))
                        {
                            var c = accounts.FirstOrDefault(a => a.IsCash);
                            if (c.Id > 0) matchedAcc = c;
                        }
                        else
                        {
                            var b = accounts.FirstOrDefault(a => !a.IsCash);
                            if (b.Id > 0) matchedAcc = b;
                        }
                    }

                    if (matchedAcc != null && matchedAcc.Value.Id > 0)
                    {
                        row.ResolvedAccountId = matchedAcc.Value.Id;
                        row.ResolvedAccountCode = matchedAcc.Value.Code;
                        row.ResolvedAccountName = matchedAcc.Value.Name;
                    }
                    else
                    {
                        row.ResolvedAccountCode = "ASS-1001";
                        row.ResolvedAccountName = "Cash in Hand";
                    }

                    // 6. Check Duplicate Receipt No
                    if (!string.IsNullOrWhiteSpace(row.ReceiptNo) && existingVouchers.Contains(row.ReceiptNo.Trim()))
                    {
                        row.Errors.Add($"Receipt No '{row.ReceiptNo}' already exists in society.");
                    }

                    // 7. Calculate Bifurcation & Ledger Outstanding
                    if (row.ResolvedMemberId.HasValue && !string.IsNullOrEmpty(row.ResolvedBillTypeName))
                    {
                        var due = CalculateMemberDueSqlite(sConn, fConn, sid, row.ResolvedMemberId.Value, row.ResolvedBillTypeName);
                        row.OutstandingPrincipal = due.PrincipalDue;
                        row.OutstandingInterest  = due.InterestDue;

                        // Auto-populate amount from member due if empty/zero
                        if (row.Amount <= 0 && due.NetDue > 0)
                        {
                            row.Amount = due.NetDue;
                        }

                        // Validate Amount
                        if (row.Amount <= 0)
                        {
                            row.Errors.Add("Received Amount must be greater than 0.");
                        }

                        var mode = row.AllocationMode?.Trim().ToUpper() ?? "AUTO";
                        if (mode == "MANUAL" && (row.PrincipalAmount.HasValue || row.InterestAmount.HasValue))
                        {
                            decimal p = row.PrincipalAmount ?? 0;
                            decimal i = row.InterestAmount ?? 0;
                            if (Math.Round(p + i, 2) != Math.Round(row.Amount, 2))
                            {
                                row.Errors.Add($"In MANUAL mode, Principal (₹{p:F2}) + Interest (₹{i:F2}) must equal Received Amount (₹{row.Amount:F2}).");
                            }
                            else
                            {
                                row.AllocatedPrincipal = p;
                                row.AllocatedInterest = i;
                            }
                        }
                        else
                        {
                            bool isPrincipalFirst = billTypes.TryGetValue(row.ResolvedBillTypeName, out var btMeta) &&
                                                    btMeta.Priority.Equals("Principal First", StringComparison.OrdinalIgnoreCase);

                            if (isPrincipalFirst)
                            {
                                if (due.PrincipalDue > 0)
                                {
                                    row.AllocatedPrincipal = Math.Min(row.Amount, due.PrincipalDue);
                                    row.AllocatedInterest = Math.Max(0, row.Amount - row.AllocatedPrincipal);
                                }
                                else
                                {
                                    row.AllocatedPrincipal = row.Amount;
                                    row.AllocatedInterest = 0;
                                }
                            }
                            else
                            {
                                // AUTO waterfall: Interest First
                                if (due.InterestDue > 0)
                                {
                                    row.AllocatedInterest = Math.Min(row.Amount, due.InterestDue);
                                    row.AllocatedPrincipal = Math.Max(0, row.Amount - row.AllocatedInterest);
                                }
                                else
                                {
                                    row.AllocatedInterest = 0;
                                    row.AllocatedPrincipal = row.Amount;
                                }
                            }
                        }

                        row.RemainingPrincipal = Math.Max(0, row.OutstandingPrincipal - row.AllocatedPrincipal);
                        row.RemainingInterest = Math.Max(0, row.OutstandingInterest - row.AllocatedInterest);
                    }
                    else
                    {
                        if (row.Amount <= 0)
                        {
                            row.Errors.Add("Received Amount must be greater than 0.");
                        }
                    }

                    row.IsValid = (row.Errors.Count == 0);
                    if (row.IsValid) validCount++;
                    else errorCount++;
                }

                return Ok(new
                {
                    success = true,
                    totalRows = req.Rows.Count,
                    validRows = validCount,
                    errorRows = errorCount,
                    rows = req.Rows
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-receipts/bulk-import ─────────────────────
        [HttpPost("bulk-import")]
        public IActionResult BulkImport([FromBody] BulkReceiptImportRequest req, [FromQuery] string? fyCode = null)
        {
            if (req == null || req.Rows == null || req.Rows.Count == 0)
                return BadRequest(new { success = false, message = "No receipt rows to import." });

            if (req.SocietyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            int sid = req.SocietyId;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode ?? req.FyCode);

                var memUidById = new Dictionary<int, string>();
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, sid, "MR_BULK_IMP_SOC"))
                using (var mCmd = sConn.CreateCommand())
                {
                    mCmd.CommandText = "SELECT MemberId, COALESCE(MemberUid, '') FROM SocMember WHERE COALESCE(IsDeleted, 0) = 0;";
                    using var mr = mCmd.ExecuteReader();
                    while (mr.Read())
                    {
                        var uid = mr.GetString(1).Trim();
                        if (!string.IsNullOrEmpty(uid)) memUidById[mr.GetInt32(0)] = uid;
                    }
                }

                using var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "MR_BULK_IMP_FY");
                EnsureReceiptColumns(conn);
                using var tx = conn.BeginTransaction();

                // 1. Determine display FY label for voucher numbering (e.g., "2026-2027") & fetch Max Voucher Sequence
                string voucherFy = (!string.IsNullOrWhiteSpace(fyCode ?? req.FyCode) ? (fyCode ?? req.FyCode)!.Trim() : resolvedFy);
                var fyMatch = System.Text.RegularExpressions.Regex.Match(voucherFy, @"^FY_(\d{4})_(\d{2,4})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (fyMatch.Success && int.TryParse(fyMatch.Groups[1].Value, out int fyStartYear))
                {
                    voucherFy = $"{fyStartYear}-{fyStartYear + 1}";
                }

                int maxSeq = 0;
                using (var countCmd = conn.CreateCommand())
                {
                    countCmd.Transaction = tx;
                    countCmd.CommandText = "SELECT VoucherNo FROM SocVoucherHeader WHERE VoucherType IN ('MemberReceipt', 'Receipt') AND UPPER(COALESCE(Status, '')) != 'DELETED' AND (VoucherNo LIKE 'MRV/%' OR VoucherNo LIKE 'REC/%');";
                    using var r = countCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var v = r.IsDBNull(0) ? "" : r.GetString(0);
                        var match = System.Text.RegularExpressions.Regex.Match(v, @"(\d+)$");
                        if (match.Success && int.TryParse(match.Groups[1].Value, out int s) && s > maxSeq) maxSeq = s;
                    }
                }

                // 2. Resolve Dues Account
                int duesAccId = 0;
                using (var accCmd = conn.CreateCommand())
                {
                    accCmd.Transaction = tx;
                    accCmd.CommandText = "SELECT AccountId FROM SocAccount WHERE (AccountCode = 'ASS-1025' OR LOWER(AccountName) LIKE 'dues from members%') AND COALESCE(IsDeleted, 0) = 0 LIMIT 1;";
                    var val = accCmd.ExecuteScalar();
                    if (val != null && val != DBNull.Value) duesAccId = Convert.ToInt32(val);
                }

                var importedReceipts = new List<object>();

                foreach (var row in req.Rows)
                {
                    if (!row.IsValid) continue;

                    string rNo = row.ReceiptNo?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(rNo))
                    {
                        maxSeq++;
                        rNo = $"MRV/{voucherFy}/{maxSeq:D2}";
                    }

                    DateTime rDate = DateTime.Today;
                    if (!string.IsNullOrWhiteSpace(row.ReceiptDate) && TryParseReceiptDate(row.ReceiptDate, out DateTime pDate))
                    {
                        rDate = pDate;
                    }

                    string bType = !string.IsNullOrWhiteSpace(row.ResolvedBillTypeName) ? row.ResolvedBillTypeName : (!string.IsNullOrWhiteSpace(row.BillType) ? row.BillType.Trim() : "Maintenance");
                    string part1 = !string.IsNullOrWhiteSpace(row.Particular1) ? row.Particular1.Trim() : $"{bType} Receipt";
                    if (!part1.Contains("[BillType:", StringComparison.OrdinalIgnoreCase))
                        part1 = $"[BillType: {bType}] " + part1;

                    decimal prinAmt = row.AllocatedPrincipal > 0 ? row.AllocatedPrincipal : Math.Max(0, row.Amount - row.AllocatedInterest);
                    decimal intAmt = row.AllocatedInterest;
                    if (prinAmt + intAmt != row.Amount && intAmt > 0)
                        prinAmt = Math.Max(0, row.Amount - intAmt);

                    string bifTag = $"[Bifurcation: Principal={prinAmt:F2}, Interest={intAmt:F2}]";
                    string part2 = (row.Particular2 ?? "").Trim();
                    part2 = part2.Contains("[Bifurcation:")
                        ? System.Text.RegularExpressions.Regex.Replace(part2, @"\[Bifurcation:[^\]]+\]", bifTag).Trim()
                        : (part2 + " " + bifTag).Trim();

                    string combinedNarr = string.IsNullOrWhiteSpace(part2) ? part1 : $"{part1} | {part2}";

                    string memCode = row.MemberCode?.Trim() ?? "";
                    string memName = row.ResolvedMemberName ?? row.MemberName ?? "Member";
                    string flatStr = row.ResolvedFlatNo ?? "";
                    string personName = !string.IsNullOrEmpty(flatStr) ? $"{memName} ({flatStr})" : memName;
                    string memUid = (row.ResolvedMemberId.HasValue && memUidById.TryGetValue(row.ResolvedMemberId.Value, out var u)) ? u : "";

                    int cbAccId = row.ResolvedAccountId ?? 0;
                    if (cbAccId > 0)
                    {
                        using var chkCb = conn.CreateCommand();
                        chkCb.Transaction = tx;
                        chkCb.CommandText = "SELECT AccountId FROM SocAccount WHERE AccountId = @aid AND COALESCE(IsDeleted, 0) = 0 LIMIT 1;";
                        chkCb.Parameters.AddWithValue("@aid", cbAccId);
                        var chkVal = chkCb.ExecuteScalar();
                        if (chkVal == null || chkVal == DBNull.Value) cbAccId = 0;
                    }
                    if (cbAccId <= 0)
                    {
                        using var fbCb = conn.CreateCommand();
                        fbCb.Transaction = tx;
                        fbCb.CommandText = "SELECT AccountId FROM SocAccount WHERE COALESCE(IsDeleted, 0) = 0 ORDER BY IsBankOrCash DESC, AccountId ASC LIMIT 1;";
                        var fbVal = fbCb.ExecuteScalar();
                        if (fbVal != null && fbVal != DBNull.Value) cbAccId = Convert.ToInt32(fbVal);
                    }
                    int effectiveDuesId = duesAccId > 0 ? duesAccId : cbAccId;
                    if (cbAccId <= 0 || effectiveDuesId <= 0)
                    {
                        return BadRequest(new { success = false, message = $"Import failed for row {row.RowIndex}: No valid Cash/Bank or Dues account found in Chart of Accounts." });
                    }

                    object chqDateVal = DBNull.Value;
                    if (!string.IsNullOrWhiteSpace(row.ChqDate) && TryParseReceiptDate(row.ChqDate, out DateTime pCDate))
                    {
                        chqDateVal = pCDate.ToString("yyyy-MM-dd");
                    }

                    CleanupDeletedVoucherByNo(conn, tx, rNo);

                    string refNo = !string.IsNullOrWhiteSpace(row.AgainstBillNo)
                        ? row.AgainstBillNo.Trim()
                        : (!string.IsNullOrWhiteSpace(memCode) ? memCode : (row.ResolvedMemberId?.ToString() ?? ""));
                    string userRefNo = (row.RefNo ?? "").Trim();
                    string bankNameVal = (row.DrawnOnBank ?? "").Trim();
                    string vDateStr = rDate.ToString("yyyy-MM-dd");

                    int voucherId = 0;
                    using (var vCmd = conn.CreateCommand())
                    {
                        vCmd.Transaction = tx;
                        vCmd.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (VoucherUid, VoucherType, VoucherNo, VoucherDate, EntryDate, ReferenceNo, UserRefNo, BankName, Narration, TotalAmount, Status, CreatedBy, CreatedAtUtc, UpdatedAtUtc)
                            VALUES
                                (@vuid, 'MemberReceipt', @vno, @vdate, @vdate, @refNo, @uRefNo, @bankName, @narr, @amt, 'Posted', @user, datetime('now'), datetime('now'));
                            SELECT last_insert_rowid();";
                        vCmd.Parameters.AddWithValue("@vuid", Guid.NewGuid().ToString("N"));
                        vCmd.Parameters.AddWithValue("@vno", rNo);
                        vCmd.Parameters.AddWithValue("@vdate", vDateStr);
                        vCmd.Parameters.AddWithValue("@refNo", string.IsNullOrEmpty(refNo) ? (object)DBNull.Value : refNo);
                        vCmd.Parameters.AddWithValue("@uRefNo", string.IsNullOrEmpty(userRefNo) ? (object)DBNull.Value : userRefNo);
                        vCmd.Parameters.AddWithValue("@bankName", string.IsNullOrEmpty(bankNameVal) ? (object)DBNull.Value : bankNameVal);
                        vCmd.Parameters.AddWithValue("@narr", combinedNarr);
                        vCmd.Parameters.AddWithValue("@amt", (double)row.Amount);
                        vCmd.Parameters.AddWithValue("@user", User.Identity?.Name ?? "ADMIN");
                        voucherId = Convert.ToInt32(vCmd.ExecuteScalar());
                    }

                    // Line 1: Debit Cash/Bank
                    using (var dCmd1 = conn.CreateCommand())
                    {
                        dCmd1.Transaction = tx;
                        dCmd1.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, InstrumentNo, InstrumentDate, Narration) VALUES (@vid, 1, @aid, @muid, @amt, 0, @instNo, @instDate, @narr);";
                        dCmd1.Parameters.AddWithValue("@vid", voucherId);
                        dCmd1.Parameters.AddWithValue("@aid", cbAccId);
                        dCmd1.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                        dCmd1.Parameters.AddWithValue("@amt", (double)row.Amount);
                        dCmd1.Parameters.AddWithValue("@instNo", string.IsNullOrWhiteSpace(row.ChqNo) ? (object)DBNull.Value : row.ChqNo.Trim());
                        dCmd1.Parameters.AddWithValue("@instDate", chqDateVal);
                        dCmd1.Parameters.AddWithValue("@narr", part1);
                        dCmd1.ExecuteNonQuery();
                    }

                    // Line 2 & 3: Credit Member Dues
                    if (intAmt > 0)
                    {
                        int nextLine = 2;
                        if (prinAmt > 0)
                        {
                            using var dCmd2 = conn.CreateCommand();
                            dCmd2.Transaction = tx;
                            dCmd2.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, Narration) VALUES (@vid, @lno, @aid, @muid, 0, @amt, @narr);";
                            dCmd2.Parameters.AddWithValue("@vid", voucherId);
                            dCmd2.Parameters.AddWithValue("@lno", nextLine++);
                            dCmd2.Parameters.AddWithValue("@aid", effectiveDuesId);
                            dCmd2.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                            dCmd2.Parameters.AddWithValue("@amt", (double)prinAmt);
                            dCmd2.Parameters.AddWithValue("@narr", $"{personName} - {bType} Principal Receipt {rNo}");
                            dCmd2.ExecuteNonQuery();
                        }
                        using (var dCmd3 = conn.CreateCommand())
                        {
                            dCmd3.Transaction = tx;
                            dCmd3.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, Narration) VALUES (@vid, @lno, @aid, @muid, 0, @amt, @narr);";
                            dCmd3.Parameters.AddWithValue("@vid", voucherId);
                            dCmd3.Parameters.AddWithValue("@lno", nextLine);
                            dCmd3.Parameters.AddWithValue("@aid", effectiveDuesId);
                            dCmd3.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                            dCmd3.Parameters.AddWithValue("@amt", (double)intAmt);
                            dCmd3.Parameters.AddWithValue("@narr", $"{personName} - {bType} Interest Collection {rNo}");
                            dCmd3.ExecuteNonQuery();
                        }
                    }
                    else
                    {
                        using (var dCmd2 = conn.CreateCommand())
                        {
                            dCmd2.Transaction = tx;
                            dCmd2.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, Narration) VALUES (@vid, 2, @aid, @muid, 0, @amt, @narr);";
                            dCmd2.Parameters.AddWithValue("@vid", voucherId);
                            dCmd2.Parameters.AddWithValue("@aid", effectiveDuesId);
                            dCmd2.Parameters.AddWithValue("@muid", string.IsNullOrEmpty(memUid) ? (object)DBNull.Value : memUid);
                            dCmd2.Parameters.AddWithValue("@amt", (double)row.Amount);
                            dCmd2.Parameters.AddWithValue("@narr", $"{personName} - {bType} Receipt {rNo}");
                            dCmd2.ExecuteNonQuery();
                        }
                    }

                    // Update SocMemberBill if bill matched
                    if (!string.IsNullOrWhiteSpace(row.AgainstBillNo) && !string.IsNullOrEmpty(memUid))
                    {
                        using var bCmd = conn.CreateCommand();
                        bCmd.Transaction = tx;
                        bCmd.CommandText = @"
                            UPDATE SocMemberBill
                            SET PaidAmount = COALESCE(PaidAmount, 0) + @amt,
                                Status = CASE WHEN COALESCE(TotalAmount, 0) - (COALESCE(PaidAmount, 0) + @amt) <= 0 THEN 'PAID' ELSE 'PARTPAID' END
                            WHERE BillNo = @bno AND MemberUid = @muid;";
                        bCmd.Parameters.AddWithValue("@amt", (double)row.Amount);
                        bCmd.Parameters.AddWithValue("@bno", row.AgainstBillNo.Trim());
                        bCmd.Parameters.AddWithValue("@muid", memUid);
                        bCmd.ExecuteNonQuery();
                    }

                    importedReceipts.Add(new { voucherId, voucherNo = rNo, amount = row.Amount });
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", importedReceipts.Count.ToString(), "CREATE");

                return Ok(new
                {
                    success = true,
                    message = $"Successfully imported {importedReceipts.Count} member receipt(s).",
                    count = importedReceipts.Count,
                    importedCount = importedReceipts.Count,
                    receipts = importedReceipts
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = "Import failed: " + ex.Message });
            }
        }

        private static bool TryParseReceiptDate(string? raw, out DateTime parsed)
        {
            parsed = DateTime.Today;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim();
            var formats = new[]
            {
                "yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy", "d/M/yyyy", "d-M-yyyy", "yyyy/MM/dd",
                "yyyy-MM-dd HH:mm:ss", "dd-MM-yyyy HH:mm:ss", "dd/MM/yyyy HH:mm:ss"
            };
            return DateTime.TryParseExact(s, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out parsed) ||
                   DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out parsed);
        }

        private static void CleanupDeletedVoucherByNo(SqliteConnection conn, SqliteTransaction tx, string voucherNo)
        {
            const string deletedVoucherSubquery = "SELECT VoucherId FROM SocVoucherHeader WHERE VoucherNo = @vno AND UPPER(COALESCE(Status, '')) = 'DELETED'";
            var statements = new[]
            {
                $"DELETE FROM SocReceiptReversal WHERE ReversalVoucherId IN ({deletedVoucherSubquery}) OR OriginalReceiptId IN (SELECT ReceiptId FROM SocMemberReceipt WHERE VoucherId IN ({deletedVoucherSubquery}));",
                $"DELETE FROM SocReceiptAllocation WHERE ReceiptId IN (SELECT ReceiptId FROM SocMemberReceipt WHERE VoucherId IN ({deletedVoucherSubquery}));",
                $"DELETE FROM SocMemberReceipt WHERE VoucherId IN ({deletedVoucherSubquery});",
                $"DELETE FROM SocVoucherDetail WHERE VoucherId IN ({deletedVoucherSubquery});",
                "DELETE FROM SocVoucherHeader WHERE VoucherNo = @vno AND UPPER(COALESCE(Status, '')) = 'DELETED';"
            };
            foreach (var sql in statements)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@vno", voucherNo);
                cmd.ExecuteNonQuery();
            }
        }

        private static void EnsureReceiptColumns(SqliteConnection conn)
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var p = conn.CreateCommand())
            {
                p.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var r = p.ExecuteReader();
                while (r.Read()) existing.Add(r.GetString(1));
            }
            foreach (var col in new[] { "UserRefNo TEXT", "BankName TEXT" })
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

        private static string CleanReceiptText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var noTags = System.Text.RegularExpressions.Regex.Replace(raw, @"\[(BillType|Bifurcation):[^\]]*\]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = new List<string>();
            foreach (var seg in noTags.Split('|'))
            {
                var t = seg.Trim();
                if (!string.IsNullOrEmpty(t) && seen.Add(t))
                    parts.Add(t);
            }
            return string.Join(" | ", parts);
        }
    }

    public class MemberReceiptModel
    {
        public long?     VoucherId        { get; set; }
        public long?     ReceiptId        { get; set; }
        public int?      SocietyId        { get; set; }
        public int?      FYId             { get; set; }
        public int?      MemberId         { get; set; }
        public int?      BillId           { get; set; }
        public string?   BillNo           { get; set; }
        public string?   ReceiptNo        { get; set; }
        public string?   BillType         { get; set; }
        public string?   PreviousBillType { get; set; }
        public DateTime  ReceiptDate      { get; set; } = DateTime.Today;
        public decimal   Amount           { get; set; } = 0;
        public decimal?  PrincipalAmount  { get; set; }
        public decimal?  InterestAmount   { get; set; }
        public string?   CashBankCode     { get; set; }
        public string?   CashBankName     { get; set; }
        public string?   ChqNo            { get; set; }
        public DateTime? ChqDate          { get; set; }
        public string?   RefNo            { get; set; }
        public string?   BankName         { get; set; }
        public string?   Narration        { get; set; }
        public string?   Particular1      { get; set; }
        public string?   Particular2      { get; set; }
        public string?   FyCode           { get; set; }
    }

    public class MemberDueResult
    {
        public string BillType { get; set; } = "Maintenance";
        public decimal OpPrincipal { get; set; }
        public decimal OpInterest { get; set; }
        public decimal CurrentBillPrincipal { get; set; }
        public decimal CurrentBillInterest { get; set; }
        public decimal SettledAmount { get; set; }
        public decimal PrincipalDue { get; set; }
        public decimal InterestDue { get; set; }
        public decimal NetDue { get; set; }
        public List<object> UnpaidBills { get; set; } = new();
        public List<object> RecentTransactions { get; set; } = new();
    }

    public class BulkReceiptValidateRequest
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public string? FyCode { get; set; }
        public List<ReceiptImportRowDto> Rows { get; set; } = new();
    }

    public class BulkReceiptImportRequest
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public string? FyCode { get; set; }
        public List<ReceiptImportRowDto> Rows { get; set; } = new();
    }

    public class ReceiptImportRowDto
    {
        public int RowIndex { get; set; }
        public string? ReceiptNo { get; set; }
        public string? ReceiptDate { get; set; }
        public string? BillType { get; set; }
        public string? MemberCode { get; set; }
        public string? MemberName { get; set; }
        public string? WingFlat { get; set; }
        public string? DebitAccountType { get; set; }
        public string? DepositToAccount { get; set; }
        public string? TransactionType { get; set; }
        public string? ChqNo { get; set; }
        public string? ChqDate { get; set; }
        public string? RefNo { get; set; }
        public string? DrawnOnBank { get; set; }
        public decimal Amount { get; set; }
        public string? AllocationMode { get; set; } = "AUTO";
        public decimal? PrincipalAmount { get; set; }
        public decimal? InterestAmount { get; set; }
        public string? AgainstBillNo { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }

        public bool IsValid { get; set; } = true;
        public List<string> Errors { get; set; } = new();
        public int? ResolvedMemberId { get; set; }
        public string? ResolvedMemberName { get; set; }
        public string? ResolvedFlatNo { get; set; }
        public int? ResolvedBillTypeId { get; set; }
        public string? ResolvedBillTypeName { get; set; }
        public int? ResolvedAccountId { get; set; }
        public string? ResolvedAccountCode { get; set; }
        public string? ResolvedAccountName { get; set; }
        public decimal OutstandingPrincipal { get; set; }
        public decimal OutstandingInterest { get; set; }
        public decimal AllocatedPrincipal { get; set; }
        public decimal AllocatedInterest { get; set; }
        public decimal RemainingPrincipal { get; set; }
        public decimal RemainingInterest { get; set; }
    }
}
