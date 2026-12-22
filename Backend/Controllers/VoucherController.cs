// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — VoucherController (3-Tier SQLite)
// Handles ALL General Vouchers: Payment, Receipt, Journal, Contra, OtherReceipt
// Tables: SocVoucherHeader & SocVoucherDetail (FY DB)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/vouchers")]
    [AllowAnonymous]
    public class VoucherController : ControllerBase
    {
        private int ResolveSocietyId(DatabaseManager mgr, int societyId)
        {
            if (societyId <= 0 && Request?.Headers != null &&
                Request.Headers.TryGetValue("X-Society-Id", out var hdr) &&
                int.TryParse(hdr.FirstOrDefault(), out var hdrSid) && hdrSid > 0)
            {
                societyId = hdrSid;
            }
            if (societyId > 0) return societyId;
            using var gConn = SqliteScopeHelper.OpenGlobal(mgr, "VOUCHER_SOC_RESOLVE");
            using var cmd = gConn.CreateCommand();
            cmd.CommandText = "SELECT SocietyId FROM SocietyRegistry WHERE COALESCE(Status,'Active') = 'Active' ORDER BY SocietyId ASC LIMIT 1;";
            var val = cmd.ExecuteScalar();
            if (val != null && val != DBNull.Value) return Convert.ToInt32(val);
            throw new InvalidOperationException("No active society found. Pass societyId explicitly.");
        }

        private static string FormatDate(object? raw)
        {
            if (raw == null || raw == DBNull.Value) return "";
            var s = raw.ToString();
            if (string.IsNullOrWhiteSpace(s)) return "";
            return DateTime.TryParse(s, out var dt) ? dt.ToString("yyyy-MM-dd") : s;
        }

        private static decimal ToDec(object? raw) =>
            raw == null || raw == DBNull.Value ? 0m : Convert.ToDecimal(raw);

        private static int ToInt(object? raw) =>
            raw == null || raw == DBNull.Value ? 0 : Convert.ToInt32(raw);

        // ── GET /api/vouchers?societyId=X&fyId=Y&type=Payment ────
        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null, [FromQuery] string? type = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "VOUCHERS_READ");
                EnsureVoucherColumns(conn);
                using var cmd = conn.CreateCommand();

                var sql = @"
                    SELECT VoucherId, VoucherNo, VoucherType, VoucherDate,
                           TotalAmount, ReferenceNo, Narration, Status, CreatedBy,
                           CashBankCode, CashBankName, ChqNo, ChqDate, BankName,
                           PersonName, PersonType, Particular1, Particular2,
                           InvNo, InvDate, InvDueDate, Period
                    FROM SocVoucherHeader
                    WHERE UPPER(COALESCE(Status, '')) != 'DELETED'";

                if (!string.IsNullOrWhiteSpace(type))
                {
                    sql += " AND VoucherType = @type";
                    cmd.Parameters.AddWithValue("@type", type.Trim());
                }

                sql += " ORDER BY VoucherDate DESC, VoucherId DESC;";
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@sid", societyId);
                cmd.Parameters.AddWithValue("@fyid", fyId);

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(MapVoucherHeader(r));

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/vouchers/register?societyId=X&fyId=Y&type=Payment ────
        [HttpGet("register")]
        public IActionResult GetRegister(
            [FromQuery] int societyId,
            [FromQuery] int fyId = 0,
            [FromQuery] string? fyCode = null,
            [FromQuery] string? type = null,
            [FromQuery] string? fromDate = null,
            [FromQuery] string? toDate = null,
            [FromQuery] string? cashBankCode = null,
            [FromQuery] string? voucherNo = null,
            [FromQuery] string? search = null,
            [FromQuery] string? accountCode = null)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var sid = ResolveSocietyId(mgr, societyId);
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "VOUCHERS_REGISTER_READ");
                using var cmd = conn.CreateCommand();

                var sql = @"
                    SELECT VoucherId, VoucherNo, VoucherType, VoucherDate,
                           TotalAmount, ReferenceNo, Narration, Status, CreatedBy
                    FROM SocVoucherHeader
                    WHERE UPPER(COALESCE(Status, '')) != 'DELETED'";

                if (!string.IsNullOrWhiteSpace(type))
                {
                    if (type.Equals("Payment", StringComparison.OrdinalIgnoreCase) || type.Equals("PV", StringComparison.OrdinalIgnoreCase))
                        sql += " AND VoucherType IN ('Payment', 'PV', 'CashPayment', 'BankPayment')";
                    else if (type.Equals("OtherReceipt", StringComparison.OrdinalIgnoreCase) || type.Equals("Receipt", StringComparison.OrdinalIgnoreCase) || type.Equals("ORV", StringComparison.OrdinalIgnoreCase) || type.Equals("RV", StringComparison.OrdinalIgnoreCase) || type.Equals("MemberReceipt", StringComparison.OrdinalIgnoreCase))
                        sql += " AND VoucherType IN ('OtherReceipt', 'Receipt', 'ORV', 'RV', 'MemberReceipt')";
                    else if (type.Equals("Contra", StringComparison.OrdinalIgnoreCase) || type.Equals("CV", StringComparison.OrdinalIgnoreCase))
                        sql += " AND VoucherType IN ('Contra', 'CV')";
                    else if (type.Equals("Journal", StringComparison.OrdinalIgnoreCase) || type.Equals("JV", StringComparison.OrdinalIgnoreCase) || type.Equals("MemberJV", StringComparison.OrdinalIgnoreCase))
                        sql += " AND VoucherType IN ('Journal', 'JV', 'MemberJV')";
                    else if (type.Equals("Adjustment", StringComparison.OrdinalIgnoreCase) || type.Equals("MemberAdjustment", StringComparison.OrdinalIgnoreCase) || type.Equals("ADJ", StringComparison.OrdinalIgnoreCase))
                        sql += " AND VoucherType IN ('Adjustment', 'MemberAdjustment', 'ADJ', 'MemberReceiptReversal')";
                    else
                    {
                        sql += " AND VoucherType = @type";
                        cmd.Parameters.AddWithValue("@type", type.Trim());
                    }
                }

                if (!string.IsNullOrWhiteSpace(fromDate) && DateTime.TryParse(fromDate, out var dtFrom))
                {
                    sql += " AND VoucherDate >= @fromDate";
                    cmd.Parameters.AddWithValue("@fromDate", dtFrom.ToString("yyyy-MM-dd"));
                }

                if (!string.IsNullOrWhiteSpace(toDate) && DateTime.TryParse(toDate, out var dtTo))
                {
                    sql += " AND VoucherDate <= @toDate";
                    cmd.Parameters.AddWithValue("@toDate", dtTo.ToString("yyyy-MM-dd"));
                }

                if (!string.IsNullOrWhiteSpace(voucherNo))
                {
                    sql += " AND (LOWER(COALESCE(VoucherNo,'')) LIKE @vno OR LOWER(COALESCE(ReferenceNo,'')) LIKE @vno)";
                    cmd.Parameters.AddWithValue("@vno", "%" + voucherNo.Trim().ToLowerInvariant() + "%");
                }

                if (!string.IsNullOrWhiteSpace(accountCode) && !accountCode.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    sql += @" AND EXISTS (
                        SELECT 1 FROM SocVoucherDetail d
                        LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                        WHERE d.VoucherId = SocVoucherHeader.VoucherId
                          AND (a.AccountCode = @accCode OR LOWER(COALESCE(a.AccountName,'')) LIKE @accCodeLike)
                    )";
                    cmd.Parameters.AddWithValue("@accCode", accountCode.Trim());
                    cmd.Parameters.AddWithValue("@accCodeLike", "%" + accountCode.Trim().ToLowerInvariant() + "%");
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    sql += @" AND (
                        LOWER(COALESCE(VoucherNo,'')) LIKE @srch
                        OR LOWER(COALESCE(ReferenceNo,'')) LIKE @srch
                        OR LOWER(COALESCE(Narration,'')) LIKE @srch
                        OR EXISTS (
                            SELECT 1 FROM SocVoucherDetail d
                            LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                            WHERE d.VoucherId = SocVoucherHeader.VoucherId
                              AND (LOWER(COALESCE(a.AccountCode,'')) LIKE @srch OR LOWER(COALESCE(a.AccountName,'')) LIKE @srch OR LOWER(COALESCE(d.Narration,'')) LIKE @srch OR LOWER(COALESCE(d.InstrumentNo,'')) LIKE @srch)
                        )
                    )";
                    cmd.Parameters.AddWithValue("@srch", "%" + search.Trim().ToLowerInvariant() + "%");
                }

                if (!string.IsNullOrWhiteSpace(cashBankCode) && !cashBankCode.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    sql += @" AND EXISTS (
                        SELECT 1 FROM SocVoucherDetail d
                        LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                        WHERE d.VoucherId = SocVoucherHeader.VoucherId
                          AND (a.AccountCode = @cbCode OR LOWER(COALESCE(a.AccountName,'')) LIKE @cbCodeLike)
                    )";
                    cmd.Parameters.AddWithValue("@cbCode", cashBankCode.Trim());
                    cmd.Parameters.AddWithValue("@cbCodeLike", "%" + cashBankCode.Trim().ToLowerInvariant() + "%");
                }

                sql += " ORDER BY VoucherDate ASC, VoucherId ASC;";
                cmd.CommandText = sql;

                var headers = new List<Dictionary<string, object?>>();
                var voucherIds = new List<int>();

                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        int vid = ToInt(r["VoucherId"]);
                        voucherIds.Add(vid);

                        var narrStr = r["Narration"]?.ToString() ?? "";
                        headers.Add(new Dictionary<string, object?>
                        {
                            ["voucherId"] = vid,
                            ["societyId"] = sid,
                            ["fyId"] = fyId,
                            ["voucherNo"] = r["VoucherNo"]?.ToString() ?? "",
                            ["voucherType"] = r["VoucherType"]?.ToString() ?? "",
                            ["voucherDate"] = FormatDate(r["VoucherDate"]),
                            ["cashBankCode"] = "",
                            ["cashBankName"] = "",
                            ["amount"] = ToDec(r["TotalAmount"]),
                            ["chqNo"] = "",
                            ["chqDate"] = null,
                            ["bankName"] = "",
                            ["personName"] = "",
                            ["personType"] = "",
                            ["refNo"] = r["ReferenceNo"]?.ToString() ?? "",
                            ["narration"] = narrStr,
                            ["particular1"] = narrStr,
                            ["particular2"] = "",
                            ["isAudited"] = false,
                            ["status"] = r["Status"]?.ToString() ?? "Posted"
                        });
                    }
                }

                var detailsMap = new Dictionary<int, List<object>>();
                if (voucherIds.Count > 0)
                {
                    using var cmdD = conn.CreateCommand();
                    var placeholders = string.Join(",", voucherIds.Select((_, i) => $"@v{i}"));
                    cmdD.CommandText = $@"
                        SELECT d.DetailId, d.VoucherId, d.LineNo, d.AccountId,
                               COALESCE(a.AccountCode, '') AS AccountCode,
                               COALESCE(a.AccountName, '') AS AccountName,
                               d.DrAmount, d.CrAmount, d.Narration,
                               COALESCE(d.InstrumentNo, '') AS InstrumentNo,
                               d.InstrumentDate
                        FROM SocVoucherDetail d
                        LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                        WHERE d.VoucherId IN ({placeholders})
                        ORDER BY d.VoucherId ASC, d.LineNo ASC;";
                    for (int i = 0; i < voucherIds.Count; i++)
                        cmdD.Parameters.AddWithValue($"@v{i}", voucherIds[i]);

                    using var rD = cmdD.ExecuteReader();
                    while (rD.Read())
                    {
                        int vid = ToInt(rD["VoucherId"]);
                        if (!detailsMap.ContainsKey(vid)) detailsMap[vid] = new List<object>();

                        detailsMap[vid].Add(new
                        {
                            detailId = ToInt(rD["DetailId"]),
                            voucherId = vid,
                            srNo = ToInt(rD["LineNo"]),
                            accountId = rD["AccountId"] == DBNull.Value ? (int?)null : ToInt(rD["AccountId"]),
                            accountCode = rD["AccountCode"]?.ToString() ?? "",
                            accountName = rD["AccountName"]?.ToString() ?? "",
                            debit = ToDec(rD["DrAmount"]),
                            credit = ToDec(rD["CrAmount"]),
                            narration = rD["Narration"]?.ToString() ?? ""
                        });
                    }
                }

                var list = new List<object>();
                decimal totalAmount = 0, bankAmount = 0, cashAmount = 0;

                foreach (var h in headers)
                {
                    int vid = (int)h["voucherId"]!;
                    var items = detailsMap.ContainsKey(vid) ? detailsMap[vid] : new List<object>();
                    decimal amt = (decimal)h["amount"]!;
                    totalAmount += amt;

                    string cbName = (h["cashBankName"]?.ToString() ?? "").ToLowerInvariant();
                    if (cbName.Contains("cash")) cashAmount += amt;
                    else bankAmount += amt;

                    h["items"] = items;
                    list.Add(h);
                }

                return Ok(new
                {
                    success = true,
                    data = list,
                    count = list.Count,
                    summary = new { totalVouchers = list.Count, totalAmount, bankAmount, cashAmount }
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/vouchers/{id} (Header + Line Items) ───────
        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var sid = ResolveSocietyId(mgr, societyId);
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "VOUCHER_GET_BY_ID");
                EnsureVoucherColumns(conn);

                using var cmdH = conn.CreateCommand();
                cmdH.CommandText = "SELECT * FROM SocVoucherHeader WHERE VoucherId = @id AND UPPER(COALESCE(Status, '')) != 'DELETED' LIMIT 1;";
                cmdH.Parameters.AddWithValue("@id", id);

                object header;
                using (var rH = cmdH.ExecuteReader())
                {
                    if (!rH.Read())
                        return NotFound(new { success = false, message = "Voucher not found." });
                    header = MapVoucherHeader(rH);
                }

                var items = LoadVoucherItems(conn, id);
                return Ok(new { success = true, data = header, items });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/vouchers/find?societyId=X&voucherNo=Y ──────
        [HttpGet("find")]
        public IActionResult FindByVoucherNo([FromQuery] int societyId, [FromQuery] string voucherNo, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0 || string.IsNullOrWhiteSpace(voucherNo))
                return BadRequest(new { success = false, message = "societyId and voucherNo are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "VOUCHER_FIND");
                EnsureVoucherColumns(conn);

                using var cmdH = conn.CreateCommand();
                cmdH.CommandText = @"
                    SELECT * FROM SocVoucherHeader
                    WHERE (LOWER(COALESCE(VoucherNo,'')) = @vno OR LOWER(COALESCE(ReferenceNo,'')) = @vno)
                      AND UPPER(COALESCE(Status, '')) != 'DELETED'
                    ORDER BY VoucherId DESC LIMIT 1;";
                cmdH.Parameters.AddWithValue("@vno", voucherNo.Trim().ToLowerInvariant());

                object header;
                int vid;
                using (var rH = cmdH.ExecuteReader())
                {
                    if (!rH.Read())
                        return NotFound(new { success = false, message = $"Voucher '{voucherNo}' not found." });
                    vid = ToInt(rH["VoucherId"]);
                    header = MapVoucherHeader(rH);
                }

                var items = LoadVoucherItems(conn, vid);
                return Ok(new { success = true, data = header, items });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/vouchers/next-no ────
        [HttpGet("next-no")]
        public IActionResult GetNextVoucherNo(
            [FromQuery] int societyId,
            [FromQuery] int fyId = 0,
            [FromQuery] string? fyCode = null,
            [FromQuery] string type = "Payment",
            [FromQuery] string? prefix = null,
            [FromQuery] string? fyLabel = null)
        {
            if (societyId <= 0 || string.IsNullOrWhiteSpace(type))
                return BadRequest(new { success = false, message = "societyId and type are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "VOUCHER_NEXT_NO");
                using var cmd = conn.CreateCommand();

                var typeClean = type.Trim();
                var voucherTypes = new List<string> { typeClean };
                if (typeClean.Equals("MemberReceipt", StringComparison.OrdinalIgnoreCase) || typeClean.Equals("Receipt", StringComparison.OrdinalIgnoreCase))
                { voucherTypes.Add("MemberReceipt"); voucherTypes.Add("Receipt"); }
                else if (typeClean.Equals("MemberDebitNote", StringComparison.OrdinalIgnoreCase) || typeClean.Equals("DebitNote", StringComparison.OrdinalIgnoreCase) || typeClean.Equals("Debit", StringComparison.OrdinalIgnoreCase))
                { voucherTypes.Add("MemberDebitNote"); voucherTypes.Add("DebitNote"); }
                else if (typeClean.Equals("MemberCreditNote", StringComparison.OrdinalIgnoreCase) || typeClean.Equals("CreditNote", StringComparison.OrdinalIgnoreCase) || typeClean.Equals("Credit", StringComparison.OrdinalIgnoreCase))
                { voucherTypes.Add("MemberCreditNote"); voucherTypes.Add("CreditNote"); }
                else if (typeClean.Equals("ReceiptReversal", StringComparison.OrdinalIgnoreCase) || typeClean.Equals("MemberReceiptReversal", StringComparison.OrdinalIgnoreCase) || typeClean.Equals("Reversal", StringComparison.OrdinalIgnoreCase))
                { voucherTypes.Add("ReceiptReversal"); voucherTypes.Add("MemberReceiptReversal"); }

                voucherTypes = voucherTypes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var inClause = string.Join(",", voucherTypes.Select((_, i) => $"@vt{i}"));

                var prefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "Payment", "PYMT" }, { "Receipt", "MRV" }, { "MemberReceipt", "MRV" },
                    { "Journal", "JV" }, { "Contra", "CV" }, { "OtherReceipt", "ORV" },
                    { "PurchaseOrder", "PO" }, { "MemberDebitNote", "MDN" }, { "MemberCreditNote", "MCN" },
                    { "MemberBill", "MBIL" }, { "BillTypeTransfer", "MTT-B" }, { "ReceiptReversal", "MRV-R" }
                };

                string actualPrefix = !string.IsNullOrWhiteSpace(prefix)
                    ? prefix.Trim().ToUpperInvariant()
                    : (prefixes.TryGetValue(type, out var p) ? p : type.ToUpperInvariant());

                string actualFy = !string.IsNullOrWhiteSpace(fyLabel) ? fyLabel.Trim() : resolvedFy;
                string pfxLike = $"{actualPrefix}/{actualFy}/%";
                string altPfxLike = (actualPrefix == "MRV") ? $"REC/{actualFy}/%" : pfxLike;

                cmd.CommandText = $@"
                    SELECT VoucherNo FROM SocVoucherHeader
                    WHERE VoucherType IN ({inClause}) AND UPPER(COALESCE(Status, '')) != 'DELETED'
                      AND (VoucherNo LIKE @pfxLike OR VoucherNo LIKE @altPfxLike);";
                cmd.Parameters.AddWithValue("@pfxLike", pfxLike);
                cmd.Parameters.AddWithValue("@altPfxLike", altPfxLike);
                for (int i = 0; i < voucherTypes.Count; i++)
                    cmd.Parameters.AddWithValue($"@vt{i}", voucherTypes[i]);

                int maxSeq = 0;
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        var vNo = r["VoucherNo"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(vNo)) continue;
                        var match = Regex.Match(vNo, @"(\d+)$");
                        if (match.Success && int.TryParse(match.Groups[1].Value, out int seq) && seq > maxSeq)
                            maxSeq = seq;
                    }
                }

                if (typeClean.Contains("DebitNote", StringComparison.OrdinalIgnoreCase) || typeClean.Contains("CreditNote", StringComparison.OrdinalIgnoreCase))
                {
                    using var nCmd = conn.CreateCommand();
                    var ntPrefix = typeClean.Contains("Credit", StringComparison.OrdinalIgnoreCase) ? "CREDIT" : "DEBIT";
                    nCmd.CommandText = @"
                        SELECT NoteNo FROM SocMemberNote
                        WHERE UPPER(NoteType) LIKE @nt || '%' AND UPPER(COALESCE(Status, '')) != 'DELETED'
                          AND (NoteNo LIKE @pfxLike OR NoteNo LIKE @altPfxLike);";
                    nCmd.Parameters.AddWithValue("@nt", ntPrefix);
                    nCmd.Parameters.AddWithValue("@pfxLike", pfxLike);
                    nCmd.Parameters.AddWithValue("@altPfxLike", altPfxLike);
                    using var nr = nCmd.ExecuteReader();
                    while (nr.Read())
                    {
                        var nNo = nr.IsDBNull(0) ? "" : nr.GetString(0);
                        var match = Regex.Match(nNo, @"(\d+)$");
                        if (match.Success && int.TryParse(match.Groups[1].Value, out int seq) && seq > maxSeq)
                            maxSeq = seq;
                    }
                }
                else if (typeClean.Equals("MemberBill", StringComparison.OrdinalIgnoreCase))
                {
                    using var bCmd = conn.CreateCommand();
                    bCmd.CommandText = @"
                        SELECT BillNo FROM SocMemberBill
                        WHERE COALESCE(IsDeleted, 0) = 0 AND (BillNo LIKE @pfxLike OR BillNo LIKE @altPfxLike);";
                    bCmd.Parameters.AddWithValue("@pfxLike", pfxLike);
                    bCmd.Parameters.AddWithValue("@altPfxLike", altPfxLike);
                    using var br = bCmd.ExecuteReader();
                    while (br.Read())
                    {
                        var bNo = br.IsDBNull(0) ? "" : br.GetString(0);
                        var match = Regex.Match(bNo, @"(\d+)$");
                        if (match.Success && int.TryParse(match.Groups[1].Value, out int seq) && seq > maxSeq)
                            maxSeq = seq;
                    }
                }

                int nextSeq = maxSeq + 1;
                string nextVoucherNo = $"{actualPrefix}/{actualFy}/{nextSeq:D2}";
                return Ok(new { success = true, nextVoucherNo, nextSeq, prefix = actualPrefix, fyLabel = actualFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── PUT /api/vouchers/{id} ─────
        [HttpPut("{id:int}")]
        public IActionResult UpdateVoucher(int id, [FromBody] VoucherFullModel model, [FromQuery] string? fyCode = null)
        {
            model.VoucherId = id;
            return SaveVoucher(model, fyCode);
        }

        // ── POST /api/vouchers ─────
        [HttpPost]
        public IActionResult SaveVoucher([FromBody] VoucherFullModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            if (string.IsNullOrWhiteSpace(model.VoucherType)) model.VoucherType = "PurchaseOrder";

            if (model.Items == null || model.Items.Count == 0)
                return BadRequest(new { success = false, message = "Voucher must have at least one valid line item." });

            // Strict double-entry validation
            decimal totalDebit = Math.Round(model.Items.Sum(i => i.Debit), 2);
            decimal totalCredit = Math.Round(model.Items.Sum(i => i.Credit), 2);
            if (Math.Abs(totalDebit - totalCredit) > 0.01m)
            {
                return BadRequest(new
                {
                    success = false,
                    message = $"Double-entry validation failed: Total Debit (₹{totalDebit:N2}) does not match Total Credit (₹{totalCredit:N2}). Difference: ₹{Math.Abs(totalDebit - totalCredit):N2}."
                });
            }

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode);

                if (model.FYId <= 0)
                {
                    using var sConn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "VOUCHER_FY_LOOKUP");
                    using var cmdFy = sConn.CreateCommand();
                    cmdFy.CommandText = "SELECT FYId FROM FinancialYearIndex WHERE FYCode = @fyc LIMIT 1;";
                    cmdFy.Parameters.AddWithValue("@fyc", resolvedFy);
                    var resolvedFyId = cmdFy.ExecuteScalar();
                    if (resolvedFyId != null && resolvedFyId != DBNull.Value)
                        model.FYId = Convert.ToInt32(resolvedFyId);
                    else
                        model.FYId = 1;
                }

                using var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "VOUCHER_SAVE");
                EnsureVoucherColumns(conn);
                using var tx = conn.BeginTransaction();

                int existingId = model.VoucherId;
                if (existingId <= 0 && !string.IsNullOrWhiteSpace(model.VoucherNo))
                {
                    using var checkCmd = conn.CreateCommand();
                    checkCmd.Transaction = tx;
                    checkCmd.CommandText = @"
                        SELECT VoucherId FROM SocVoucherHeader
                        WHERE VoucherNo = @vno AND UPPER(COALESCE(Status, '')) != 'DELETED'
                        LIMIT 1;";
                    checkCmd.Parameters.AddWithValue("@vno", model.VoucherNo.Trim());
                    var foundObj = checkCmd.ExecuteScalar();
                    if (foundObj != null && foundObj != DBNull.Value)
                        existingId = Convert.ToInt32(foundObj);
                }

                if (existingId > 0)
                {
                    using var origCmd = conn.CreateCommand();
                    origCmd.Transaction = tx;
                    origCmd.CommandText = "SELECT VoucherNo FROM SocVoucherHeader WHERE VoucherId = @vid;";
                    origCmd.Parameters.AddWithValue("@vid", existingId);
                    var vObj = origCmd.ExecuteScalar();
                    if (vObj != null && vObj != DBNull.Value && !string.IsNullOrWhiteSpace(vObj.ToString()))
                        model.VoucherNo = vObj.ToString()!.Trim();
                }

                if (string.IsNullOrWhiteSpace(model.VoucherNo))
                {
                    using var seqCmd = conn.CreateCommand();
                    seqCmd.Transaction = tx;
                    seqCmd.CommandText = @"
                        SELECT VoucherNo FROM SocVoucherHeader
                        WHERE VoucherType = @type AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                    seqCmd.Parameters.AddWithValue("@type", model.VoucherType.Trim());

                    int maxSeq = 0;
                    using (var reader = seqCmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var v = reader.IsDBNull(0) ? "" : reader.GetString(0);
                            if (string.IsNullOrWhiteSpace(v)) continue;
                            var match = Regex.Match(v, @"(\d+)$");
                            if (match.Success && int.TryParse(match.Groups[1].Value, out int s) && s > maxSeq)
                                maxSeq = s;
                        }
                    }

                    var prefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "Payment", "PYMT" }, { "Receipt", "MRV" }, { "MemberReceipt", "MRV" },
                        { "Journal", "JV" }, { "Contra", "CV" }, { "OtherReceipt", "ORV" },
                        { "PurchaseOrder", "PO" }, { "MemberBill", "MBIL" }
                    };
                    var pfx = prefixes.TryGetValue(model.VoucherType, out var px) ? px : "V";
                    model.VoucherNo = $"{pfx}/{resolvedFy}/{(maxSeq + 1):D2}";
                }

                decimal totalAmount = totalDebit;
                int targetVoucherId = existingId;
                var vDateStr = model.VoucherDate.ToString("yyyy-MM-dd");
                object chqDateVal = model.ChqDate.HasValue ? model.ChqDate.Value.ToString("yyyy-MM-dd") : DBNull.Value;

                if (existingId > 0)
                {
                    using var cmdU = conn.CreateCommand();
                    cmdU.Transaction = tx;
                    cmdU.CommandText = @"
                        UPDATE SocVoucherHeader
                        SET VoucherNo = @vno, VoucherType = @type, VoucherDate = @vdate, EntryDate = @vdate,
                            TotalAmount = @amt, ReferenceNo = @refNo, Narration = @narr,
                            CashBankCode = @cbCode, CashBankName = @cbName,
                            ChqNo = @chqNo, ChqDate = @chqDate, BankName = @bankName,
                            PersonName = @pName, PersonType = @pType,
                            Particular1 = @p1, Particular2 = @p2,
                            InvNo = @invNo, InvDate = @invDate, InvDueDate = @invDue, Period = @period,
                            UpdatedAtUtc = datetime('now')
                        WHERE VoucherId = @vid;";
                    cmdU.Parameters.AddWithValue("@vid", existingId);
                    cmdU.Parameters.AddWithValue("@vno", model.VoucherNo.Trim());
                    cmdU.Parameters.AddWithValue("@type", model.VoucherType.Trim());
                    cmdU.Parameters.AddWithValue("@vdate", vDateStr);
                    cmdU.Parameters.AddWithValue("@amt", (double)totalAmount);
                    cmdU.Parameters.AddWithValue("@refNo", (object?)(model.RefNo ?? model.InvNo) ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@narr", (object?)(model.Narration ?? model.Particular1) ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@cbCode", (object?)model.CashBankCode ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@cbName", (object?)model.CashBankName ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@chqNo", (object?)model.ChqNo ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@chqDate", chqDateVal);
                    cmdU.Parameters.AddWithValue("@bankName", (object?)model.BankName ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@pName", (object?)model.PersonName ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@pType", (object?)model.PersonType ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@p1", (object?)(model.Particular1 ?? model.Narration) ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@p2", (object?)model.Particular2 ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@invNo", (object?)(model.InvNo ?? model.RefNo) ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@invDate", (object?)model.InvDate ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@invDue", (object?)model.InvDueDate ?? DBNull.Value);
                    cmdU.Parameters.AddWithValue("@period", (object?)model.Period ?? DBNull.Value);
                    cmdU.ExecuteNonQuery();

                    using var cmdDelD = conn.CreateCommand();
                    cmdDelD.Transaction = tx;
                    cmdDelD.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                    cmdDelD.Parameters.AddWithValue("@vid", existingId);
                    cmdDelD.ExecuteNonQuery();
                }
                else
                {
                    using (var cleanD = conn.CreateCommand())
                    {
                        cleanD.Transaction = tx;
                        cleanD.CommandText = @"
                            DELETE FROM SocVoucherDetail
                            WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE VoucherType = @type AND VoucherNo = @vno AND UPPER(COALESCE(Status, '')) = 'DELETED');";
                        cleanD.Parameters.AddWithValue("@type", model.VoucherType.Trim());
                        cleanD.Parameters.AddWithValue("@vno", model.VoucherNo.Trim());
                        cleanD.ExecuteNonQuery();
                    }
                    using (var cleanH = conn.CreateCommand())
                    {
                        cleanH.Transaction = tx;
                        cleanH.CommandText = "DELETE FROM SocVoucherHeader WHERE VoucherType = @type AND VoucherNo = @vno AND UPPER(COALESCE(Status, '')) = 'DELETED';";
                        cleanH.Parameters.AddWithValue("@type", model.VoucherType.Trim());
                        cleanH.Parameters.AddWithValue("@vno", model.VoucherNo.Trim());
                        cleanH.ExecuteNonQuery();
                    }

                    using var cmdH = conn.CreateCommand();
                    cmdH.Transaction = tx;
                    cmdH.CommandText = @"
                        INSERT INTO SocVoucherHeader
                            (VoucherUid, VoucherType, VoucherNo, VoucherDate, EntryDate, ReferenceNo, Narration, TotalAmount,
                             CashBankCode, CashBankName, ChqNo, ChqDate, BankName, PersonName, PersonType, Particular1, Particular2,
                             InvNo, InvDate, InvDueDate, Period, Status, CreatedBy, CreatedAtUtc, UpdatedAtUtc)
                        VALUES
                            (@vuid, @type, @vno, @vdate, @vdate, @refNo, @narr, @amt,
                             @cbCode, @cbName, @chqNo, @chqDate, @bankName, @pName, @pType, @p1, @p2,
                             @invNo, @invDate, @invDue, @period, 'Posted', @user, datetime('now'), datetime('now'));
                        SELECT last_insert_rowid();";
                    cmdH.Parameters.AddWithValue("@vuid", Guid.NewGuid().ToString("N"));
                    cmdH.Parameters.AddWithValue("@vno", model.VoucherNo.Trim());
                    cmdH.Parameters.AddWithValue("@type", model.VoucherType.Trim());
                    cmdH.Parameters.AddWithValue("@vdate", vDateStr);
                    cmdH.Parameters.AddWithValue("@amt", (double)totalAmount);
                    cmdH.Parameters.AddWithValue("@refNo", (object?)(model.RefNo ?? model.InvNo) ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@narr", (object?)(model.Narration ?? model.Particular1) ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@cbCode", (object?)model.CashBankCode ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@cbName", (object?)model.CashBankName ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@chqNo", (object?)model.ChqNo ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@chqDate", chqDateVal);
                    cmdH.Parameters.AddWithValue("@bankName", (object?)model.BankName ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@pName", (object?)model.PersonName ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@pType", (object?)model.PersonType ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@p1", (object?)(model.Particular1 ?? model.Narration) ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@p2", (object?)model.Particular2 ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@invNo", (object?)(model.InvNo ?? model.RefNo) ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@invDate", (object?)model.InvDate ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@invDue", (object?)model.InvDueDate ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@period", (object?)model.Period ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@user", User.Identity?.Name ?? "ADMIN");
                    targetVoucherId = Convert.ToInt32(cmdH.ExecuteScalar());
                }

                int srNo = 1;
                foreach (var item in model.Items)
                {
                    int? resolvedAccId = null;
                    if (item.AccountId.HasValue && item.AccountId.Value > 0)
                    {
                        using var chkAcc = conn.CreateCommand();
                        chkAcc.Transaction = tx;
                        chkAcc.CommandText = "SELECT AccountId FROM SocAccount WHERE AccountId = @aid LIMIT 1;";
                        chkAcc.Parameters.AddWithValue("@aid", item.AccountId.Value);
                        var found = chkAcc.ExecuteScalar();
                        if (found != null && found != DBNull.Value)
                            resolvedAccId = Convert.ToInt32(found);
                    }

                    if (!resolvedAccId.HasValue && (!string.IsNullOrWhiteSpace(item.AccountCode) || !string.IsNullOrWhiteSpace(item.AccountName)))
                    {
                        using var findAcc = conn.CreateCommand();
                        findAcc.Transaction = tx;
                        findAcc.CommandText = @"
                            SELECT AccountId FROM SocAccount
                            WHERE (LENGTH(@code) > 0 AND LOWER(AccountCode) = LOWER(@code))
                               OR (LENGTH(@name) > 0 AND LOWER(AccountName) = LOWER(@name))
                            LIMIT 1;";
                        findAcc.Parameters.AddWithValue("@code", item.AccountCode ?? "");
                        findAcc.Parameters.AddWithValue("@name", item.AccountName ?? "");
                        var found = findAcc.ExecuteScalar();
                        if (found != null && found != DBNull.Value)
                            resolvedAccId = Convert.ToInt32(found);
                    }

                    if (!resolvedAccId.HasValue)
                    {
                        using var fbAcc = conn.CreateCommand();
                        fbAcc.Transaction = tx;
                        fbAcc.CommandText = "SELECT AccountId FROM SocAccount WHERE COALESCE(IsDeleted, 0) = 0 ORDER BY AccountId LIMIT 1;";
                        var found = fbAcc.ExecuteScalar();
                        if (found != null && found != DBNull.Value)
                            resolvedAccId = Convert.ToInt32(found);
                    }

                    using var cmdD = conn.CreateCommand();
                    cmdD.Transaction = tx;
                    cmdD.CommandText = @"
                        INSERT INTO SocVoucherDetail
                            (VoucherId, LineNo, AccountId, DrAmount, CrAmount, InstrumentNo, InstrumentDate, Narration)
                        VALUES
                            (@vid, @sr, @accId, @dr, @cr, @instNo, @instDate, @narr);";
                    cmdD.Parameters.AddWithValue("@vid", targetVoucherId);
                    cmdD.Parameters.AddWithValue("@sr", srNo++);
                    cmdD.Parameters.AddWithValue("@accId", resolvedAccId ?? 1);
                    cmdD.Parameters.AddWithValue("@dr", (double)item.Debit);
                    cmdD.Parameters.AddWithValue("@cr", (double)item.Credit);
                    cmdD.Parameters.AddWithValue("@instNo", (object?)model.ChqNo ?? DBNull.Value);
                    cmdD.Parameters.AddWithValue("@instDate", chqDateVal);
                    cmdD.Parameters.AddWithValue("@narr", (object?)item.Narration ?? DBNull.Value);
                    cmdD.ExecuteNonQuery();
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", targetVoucherId.ToString(), existingId > 0 ? "UPDATE" : "CREATE");

                return Ok(new
                {
                    success = true,
                    message = "Voucher saved successfully.",
                    voucherId = targetVoucherId,
                    voucherNo = model.VoucherNo
                });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = $"Voucher number '{model.VoucherNo}' already exists." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/vouchers/multi-change ─────
        [HttpPost("multi-change")]
        public IActionResult MultiChange([FromBody] MultiChangeModel model, [FromQuery] string? fyCode = null)
        {
            if ((model.VoucherIds == null || model.VoucherIds.Count == 0) &&
                (string.IsNullOrWhiteSpace(model.FromVoucherNo) || string.IsNullOrWhiteSpace(model.ToVoucherNo)))
                return BadRequest(new { success = false, message = "Selected voucher IDs or Voucher Range required." });

            if (string.IsNullOrWhiteSpace(model.Field))
                return BadRequest(new { success = false, message = "Field to change is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var sid = ResolveSocietyId(mgr, model.SocietyId);
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "VOUCHER_MULTI_CHANGE");
                EnsureVoucherColumns(conn);
                using var cmd = conn.CreateCommand();

                string setClause;
                var f = model.Field.ToLowerInvariant();
                if (f == "transtype" || f == "vouchertype") setClause = "VoucherType = @val";
                else if (f == "cashbank" || f == "cashbankname") setClause = "CashBankName = @val";
                else if (f == "voucherdate" || f == "date")
                {
                    if (DateTime.TryParse(model.NewValue, out var parsedDate))
                    {
                        setClause = "VoucherDate = @dateVal";
                        cmd.Parameters.AddWithValue("@dateVal", parsedDate.ToString("yyyy-MM-dd"));
                    }
                    else setClause = "VoucherDate = @val";
                }
                else if (f == "particular1" || f == "narration") setClause = "Particular1 = @val, Narration = @val";
                else if (f == "particular2") setClause = "Particular2 = @val";
                else if (f == "status") setClause = "Status = @val";
                else if (f == "personname" || f == "vendorname") setClause = "PersonName = @val";
                else setClause = "Particular1 = @val";

                cmd.Parameters.AddWithValue("@val", (object?)model.NewValue ?? "");
                cmd.Parameters.AddWithValue("@sid", sid);
                cmd.Parameters.AddWithValue("@fyid", model.FYId);

                string whereClause = "UPPER(COALESCE(Status, '')) != 'DELETED'";
                if (model.VoucherIds != null && model.VoucherIds.Count > 0)
                {
                    var placeholders = string.Join(",", model.VoucherIds.Select((_, i) => $"@id{i}"));
                    whereClause += $" AND VoucherId IN ({placeholders})";
                    for (int i = 0; i < model.VoucherIds.Count; i++)
                        cmd.Parameters.AddWithValue($"@id{i}", model.VoucherIds[i]);
                }
                else
                {
                    whereClause += " AND VoucherNo >= @fromNo AND VoucherNo <= @toNo";
                    cmd.Parameters.AddWithValue("@fromNo", model.FromVoucherNo?.Trim() ?? "");
                    cmd.Parameters.AddWithValue("@toNo", model.ToVoucherNo?.Trim() ?? "");
                }

                cmd.CommandText = $"UPDATE SocVoucherHeader SET {setClause}, UpdatedAtUtc = datetime('now') WHERE {whereClause};";
                int rows = cmd.ExecuteNonQuery();

                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", "MULTI", "UPDATE");
                return Ok(new { success = true, updatedCount = rows, message = $"{rows} voucher(s) updated successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── DELETE /api/vouchers/{*id} ───────────────────────────
        [HttpDelete("{*id}")]
        public IActionResult Delete(string id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var sid = ResolveSocietyId(mgr, societyId);
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "VOUCHER_DELETE");
                using var tx = conn.BeginTransaction();

                bool isNum = int.TryParse(id, out int numId);

                // Find matching active vouchers first
                var matches = new List<(int VoucherId, decimal Amount)>();
                using (var findCmd = conn.CreateCommand())
                {
                    findCmd.Transaction = tx;
                    findCmd.CommandText = isNum
                        ? "SELECT VoucherId, TotalAmount FROM SocVoucherHeader WHERE (VoucherId = @numId OR VoucherNo = @id) AND UPPER(COALESCE(Status, '')) != 'DELETED';"
                        : "SELECT VoucherId, TotalAmount FROM SocVoucherHeader WHERE VoucherNo = @id AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                    findCmd.Parameters.AddWithValue("@id", id);
                    if (isNum) findCmd.Parameters.AddWithValue("@numId", numId);
                    using var r = findCmd.ExecuteReader();
                    while (r.Read())
                        matches.Add((ToInt(r["VoucherId"]), ToDec(r["TotalAmount"])));
                }

                var billCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pBill = conn.CreateCommand())
                {
                    pBill.Transaction = tx;
                    pBill.CommandText = "PRAGMA table_info(SocMemberBill);";
                    using var rBill = pBill.ExecuteReader();
                    while (rBill.Read()) billCols.Add(rBill.GetString(1));
                }

                foreach (var (vid, amt) in matches)
                {
                    if (billCols.Contains("VoucherId") && billCols.Contains("PaidAmount"))
                    {
                        using var billCmd = conn.CreateCommand();
                        billCmd.Transaction = tx;
                        var setBal = billCols.Contains("BalanceAmount")
                            ? "BalanceAmount = MIN(TotalAmount, TotalAmount - MAX(0, PaidAmount - @amt)),"
                            : "";
                        var whereSoc = billCols.Contains("SocietyId") ? " AND SocietyId = @sid" : "";
                        billCmd.CommandText = $@"
                            UPDATE SocMemberBill
                            SET PaidAmount = MAX(0, PaidAmount - @amt),
                                {setBal}
                                Status = CASE WHEN TotalAmount - MAX(0, PaidAmount - @amt) >= TotalAmount THEN 'Generated' ELSE 'PartPaid' END,
                                VoucherId = NULL
                            WHERE VoucherId = @vid{whereSoc};";
                        billCmd.Parameters.AddWithValue("@amt", (double)amt);
                        billCmd.Parameters.AddWithValue("@vid", vid);
                        if (billCols.Contains("SocietyId")) billCmd.Parameters.AddWithValue("@sid", sid);
                        billCmd.ExecuteNonQuery();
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
                        hCmd.ExecuteNonQuery();
                    }
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", id, "DELETE");
                return Ok(new { success = true, message = "Voucher and details deleted successfully.", affected = matches.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static List<object> LoadVoucherItems(SqliteConnection conn, int voucherId)
        {
            using var cmdD = conn.CreateCommand();
            cmdD.CommandText = @"
                SELECT d.DetailId, d.VoucherId, d.LineNo, d.AccountId,
                       COALESCE(a.AccountCode, '') AS AccountCode,
                       COALESCE(a.AccountName, '') AS AccountName,
                       d.DrAmount, d.CrAmount, d.Narration
                FROM SocVoucherDetail d
                LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                WHERE d.VoucherId = @id
                ORDER BY d.LineNo;";
            cmdD.Parameters.AddWithValue("@id", voucherId);

            var items = new List<object>();
            using var rD = cmdD.ExecuteReader();
            while (rD.Read())
            {
                items.Add(new
                {
                    detailId = ToInt(rD["DetailId"]),
                    voucherId = ToInt(rD["VoucherId"]),
                    srNo = ToInt(rD["LineNo"]),
                    accountId = rD["AccountId"] == DBNull.Value ? (int?)null : ToInt(rD["AccountId"]),
                    accountCode = rD["AccountCode"]?.ToString() ?? "",
                    accountName = rD["AccountName"]?.ToString() ?? "",
                    debit = ToDec(rD["DrAmount"]),
                    credit = ToDec(rD["CrAmount"]),
                    narration = rD["Narration"]?.ToString() ?? ""
                });
            }
            return items;
        }

        private static object MapVoucherHeader(SqliteDataReader r)
        {
            string S(string col)
            {
                try { var v = r[col]; return v == DBNull.Value ? "" : (v?.ToString() ?? ""); }
                catch { return ""; }
            }
            int I(string col)
            {
                try { return ToInt(r[col]); } catch { return 0; }
            }
            decimal D(string col)
            {
                try { return ToDec(r[col]); } catch { return 0m; }
            }
            bool B(string col)
            {
                try { var v = r[col]; return v != DBNull.Value && Convert.ToInt32(v) != 0; } catch { return false; }
            }
            string? ChqDate()
            {
                try { var v = r["ChqDate"]; return v == DBNull.Value ? null : FormatDate(v); } catch { return null; }
            }

            var totalAmt = D("TotalAmount");
            var amountVal = totalAmt > 0 ? totalAmt : D("Amount");
            var refStr = !string.IsNullOrEmpty(S("ReferenceNo")) ? S("ReferenceNo") : S("RefNo");
            var narrStr = S("Narration");
            var p1Str = !string.IsNullOrEmpty(S("Particular1")) ? S("Particular1") : narrStr;

            return new
            {
                voucherId = I("VoucherId"),
                societyId = I("SocietyId"),
                fyId = I("FYId"),
                voucherNo = S("VoucherNo"),
                voucherType = S("VoucherType"),
                voucherDate = FormatDate(r["VoucherDate"]),
                cashBankCode = S("CashBankCode"),
                cashBankName = S("CashBankName"),
                amount = amountVal,
                chqNo = S("ChqNo"),
                chqDate = ChqDate(),
                bankName = S("BankName"),
                personName = S("PersonName"),
                personType = S("PersonType"),
                refNo = refStr,
                invNo = !string.IsNullOrEmpty(S("InvNo")) ? S("InvNo") : refStr,
                invDate = S("InvDate"),
                invDueDate = S("InvDueDate"),
                period = S("Period"),
                narration = narrStr,
                particular1 = p1Str,
                particular2 = S("Particular2"),
                isAudited = B("IsAudited"),
                status = S("Status"),
                createdBy = S("CreatedBy"),
                createdAt = S("CreatedAt")
            };
        }

        private static void EnsureVoucherColumns(SqliteConnection conn)
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var p = conn.CreateCommand())
            {
                p.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var r = p.ExecuteReader();
                while (r.Read()) existing.Add(r.GetString(1));
            }
            var cols = new[]
            {
                "CashBankCode TEXT", "CashBankName TEXT",
                "ChqNo TEXT", "ChqDate TEXT", "BankName TEXT",
                "PersonName TEXT", "PersonType TEXT",
                "Particular1 TEXT", "Particular2 TEXT",
                "InvNo TEXT", "InvDate TEXT", "InvDueDate TEXT", "Period TEXT"
            };
            foreach (var col in cols)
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

    public class VoucherItemModel
    {
        public int? AccountId { get; set; }
        public string? AccountCode { get; set; }
        public string? AccountName { get; set; }
        public decimal Debit { get; set; } = 0;
        public decimal Credit { get; set; } = 0;
        public decimal Amount { get; set; } = 0;
        public string? Narration { get; set; }
    }

    public class VoucherFullModel
    {
        public int VoucherId { get; set; } = 0;
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public string? VoucherNo { get; set; }
        public string VoucherType { get; set; } = "Journal";
        public DateTime VoucherDate { get; set; } = DateTime.Today;
        public string? CashBankCode { get; set; }
        public string? CashBankName { get; set; }
        public string? ChqNo { get; set; }
        public DateTime? ChqDate { get; set; }
        public string? BankName { get; set; }
        public string? PersonName { get; set; }
        public string? PersonType { get; set; }
        public decimal Amount { get; set; } = 0;
        public string? RefNo { get; set; }
        public string? Narration { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
        public string? InvNo { get; set; }
        public string? InvDate { get; set; }
        public string? InvDueDate { get; set; }
        public string? Period { get; set; }
        public List<VoucherItemModel> Items { get; set; } = new();
    }

    public class MultiChangeModel
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public List<int>? VoucherIds { get; set; }
        public string? FromVoucherNo { get; set; }
        public string? ToVoucherNo { get; set; }
        public string Field { get; set; } = "";
        public string? NewValue { get; set; }
    }
}
