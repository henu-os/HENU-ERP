// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — OtherReceiptController (SQLite Financial Year)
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
    [Route("api/other-receipts")]
    [AllowAnonymous]
    public class OtherReceiptController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetReceipts([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OTHER_RCP_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT VoucherId, VoucherNo, VoucherDate, TotalAmount, Narration, ReferenceNo, Status
                    FROM SocVoucherHeader
                    WHERE UPPER(VoucherType) IN ('OTHERRECEIPT', 'OR', 'RECEIPT') AND UPPER(Status) != 'DELETED'
                    ORDER BY VoucherDate DESC, VoucherId DESC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        voucherId = r.GetInt32(0),
                        voucherNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        receiptDate = r.IsDBNull(2) ? "" : r.GetString(2),
                        amount = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3)),
                        narration = r.IsDBNull(4) ? "" : r.GetString(4),
                        referenceNo = r.IsDBNull(5) ? "" : r.GetString(5),
                        status = r.IsDBNull(6) ? "POSTED" : r.GetString(6)
                    });
                }

                return Ok(new { success = true, data = list, count = list.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult CreateReceipt([FromBody] OtherReceiptModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int voucherId;
                string vchNo;

                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "OTHER_RCP_CREATE"))
                using (var tx = conn.BeginTransaction())
                {
                    var total = model.Amount > 0 ? model.Amount : (model.Items?.Sum(i => i.Credit > 0 ? i.Credit : i.Amount) ?? 0m);
                    if (total <= 0) return BadRequest(new { success = false, message = "Amount must be greater than zero." });

                    int cashBankId = FindAccountId(conn, tx, model.CashBankCode ?? model.CashBankName ?? "Cash");
                    if (cashBankId <= 0)
                        return BadRequest(new { success = false, message = "Valid Cash/Bank account not found." });

                    vchNo = string.IsNullOrWhiteSpace(model.VoucherNo)
                        ? $"OR/{DateTime.UtcNow:yyyyMMddHHmmss}"
                        : model.VoucherNo.Trim();

                    using (var insH = conn.CreateCommand())
                    {
                        insH.Transaction = tx;
                        insH.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (VoucherUid, VoucherType, VoucherNo, VoucherDate, Narration, ReferenceNo, TotalAmount, Status, CreatedBy)
                            VALUES
                                (@uid, 'OtherReceipt', @vno, @vdt, @narr, @ref, @amt, 'POSTED', 'ADMIN');
                            SELECT last_insert_rowid();";
                        insH.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                        insH.Parameters.AddWithValue("@vno", vchNo);
                        insH.Parameters.AddWithValue("@vdt", model.ReceiptDate.ToString("yyyy-MM-dd"));
                        insH.Parameters.AddWithValue("@narr", (object?)model.Narration ?? DBNull.Value);
                        insH.Parameters.AddWithValue("@ref", (object?)(model.ReferenceNo ?? model.ChqNo) ?? DBNull.Value);
                        insH.Parameters.AddWithValue("@amt", total);
                        voucherId = Convert.ToInt32(insH.ExecuteScalar());
                    }

                    // Dr Cash/Bank
                    using (var dr = conn.CreateCommand())
                    {
                        dr.Transaction = tx;
                        dr.CommandText = @"
                            INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount, LineNo, InstrumentNo, InstrumentDate, Narration)
                            VALUES (@vid, @aid, @amt, 0, 1, @ino, @idt, @narr);";
                        dr.Parameters.AddWithValue("@vid", voucherId);
                        dr.Parameters.AddWithValue("@aid", cashBankId);
                        dr.Parameters.AddWithValue("@amt", total);
                        dr.Parameters.AddWithValue("@ino", (object?)model.ChqNo ?? DBNull.Value);
                        dr.Parameters.AddWithValue("@idt", model.ChqDate.HasValue ? model.ChqDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                        dr.Parameters.AddWithValue("@narr", (object?)(model.Particular1 ?? model.Narration) ?? DBNull.Value);
                        dr.ExecuteNonQuery();
                    }

                    // Cr income/party line items
                    int ln = 2;
                    if (model.Items != null && model.Items.Count > 0)
                    {
                        foreach (var item in model.Items)
                        {
                            var amt = item.Credit > 0 ? item.Credit : item.Amount;
                            if (amt <= 0) continue;
                            var aid = item.AccountId ?? FindAccountId(conn, tx, item.AccountCode ?? item.AccountName);
                            if (aid <= 0) return BadRequest(new { success = false, message = $"Account not found for line item '{item.AccountName ?? item.AccountCode}'." });
                            using var cr = conn.CreateCommand();
                            cr.Transaction = tx;
                            cr.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount, LineNo, Narration) VALUES (@vid, @aid, 0, @amt, @ln, @narr);";
                            cr.Parameters.AddWithValue("@vid", voucherId);
                            cr.Parameters.AddWithValue("@aid", aid);
                            cr.Parameters.AddWithValue("@amt", amt);
                            cr.Parameters.AddWithValue("@ln", ln++);
                            cr.Parameters.AddWithValue("@narr", (object?)(item.Narration ?? model.Narration) ?? DBNull.Value);
                            cr.ExecuteNonQuery();
                        }
                    }

                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", voucherId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Other Receipt recorded successfully.", voucherNo = vchNo, voucherId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult DeleteReceipt(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OTHER_RCP_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId = @id AND UPPER(VoucherType) IN ('OTHERRECEIPT', 'OR', 'RECEIPT');";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Other Receipt deleted successfully.", rowsAffected = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static int FindAccountId(SqliteConnection conn, SqliteTransaction tx, string? q)
        {
            if (string.IsNullOrWhiteSpace(q)) return 0;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT AccountId FROM SocAccount WHERE IsDeleted = 0 AND (LOWER(AccountCode) = LOWER(@q) OR LOWER(AccountName) = LOWER(@q) OR LOWER(AccountName) LIKE '%' || LOWER(@q) || '%') LIMIT 1;";
            cmd.Parameters.AddWithValue("@q", q.Trim());
            var obj = cmd.ExecuteScalar();
            return obj == null ? 0 : Convert.ToInt32(obj);
        }
    }

    public class OtherReceiptModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; }
        public string? VoucherNo { get; set; }
        public DateTime ReceiptDate { get; set; } = DateTime.Today;
        public decimal Amount { get; set; } = 0;
        public string? PersonType { get; set; }
        public string? PersonName { get; set; }
        public string? PaidTo { get; set; }
        public string? AccountType { get; set; }
        public string? CashBankCode { get; set; }
        public string? CashBankName { get; set; }
        public string? TransType { get; set; }
        public string? ChqNo { get; set; }
        public DateTime? ChqDate { get; set; }
        public string? ReferenceNo { get; set; }
        public string? BillNo { get; set; }
        public string? DrawnOn { get; set; }
        public string? BankName { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
        public string? Narration { get; set; }
        public List<OtherReceiptDetailModel>? Items { get; set; }
    }

    public class OtherReceiptDetailModel
    {
        public int? AccountId { get; set; }
        public string? AccountCode { get; set; }
        public string? AccountName { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
        public decimal Amount { get; set; }
        public string? Narration { get; set; }
    }
}
