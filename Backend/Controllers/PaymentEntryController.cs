// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — PaymentEntryController (SQLite Financial Year)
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
    [Route("api/payment-entries")]
    [AllowAnonymous]
    public class PaymentEntryController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetPayments([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "PAY_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT VoucherId, VoucherNo, VoucherDate, TotalAmount, Narration, ReferenceNo, Status
                    FROM SocVoucherHeader
                    WHERE UPPER(VoucherType) IN ('PAYMENT', 'PV', 'PAY') AND UPPER(Status) != 'DELETED'
                    ORDER BY VoucherDate DESC, VoucherId DESC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        voucherId = r.GetInt32(0),
                        voucherNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        paymentDate = r.IsDBNull(2) ? "" : r.GetString(2),
                        voucherDate = r.IsDBNull(2) ? "" : r.GetString(2),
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
        public IActionResult CreatePayment([FromBody] PaymentEntryModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                var lines = model.Details ?? model.Items ?? new List<PaymentVoucherLineDto>();
                var total = model.Amount > 0 ? model.Amount : lines.Sum(l => l.Debit > 0 ? l.Debit : l.Amount);
                if (total <= 0) return BadRequest(new { success = false, message = "Amount must be greater than zero." });

                int voucherId;
                string vchNo;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "PAY_CREATE"))
                using (var tx = conn.BeginTransaction())
                {
                    int bankId = model.CashBankAccountId ?? FindAccountId(conn, tx, model.CashBankCode ?? model.CashBankName ?? model.CashBank ?? "Cash");
                    if (bankId <= 0) return BadRequest(new { success = false, message = "Valid Cash/Bank account not found." });

                    vchNo = string.IsNullOrWhiteSpace(model.VoucherNo) ? $"PAY/{DateTime.UtcNow:yyyyMMddHHmmss}" : model.VoucherNo.Trim();
                    var pDate = (model.PaymentDate != default ? model.PaymentDate : model.VoucherDate).ToString("yyyy-MM-dd");

                    using (var insH = conn.CreateCommand())
                    {
                        insH.Transaction = tx;
                        insH.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (VoucherUid, VoucherType, VoucherNo, VoucherDate, Narration, ReferenceNo, TotalAmount, Status, CreatedBy)
                            VALUES
                                (@uid, 'PAYMENT', @vno, @vdt, @narr, @ref, @amt, 'POSTED', 'ADMIN');
                            SELECT last_insert_rowid();";
                        insH.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                        insH.Parameters.AddWithValue("@vno", vchNo);
                        insH.Parameters.AddWithValue("@vdt", pDate);
                        insH.Parameters.AddWithValue("@narr", (object?)(model.Narration ?? model.Particulars) ?? DBNull.Value);
                        insH.Parameters.AddWithValue("@ref", (object?)(model.ReferenceNo ?? model.RefNo ?? model.ChqNo) ?? DBNull.Value);
                        insH.Parameters.AddWithValue("@amt", total);
                        voucherId = Convert.ToInt32(insH.ExecuteScalar());
                    }

                    // Dr Expense / Party lines
                    int ln = 1;
                    foreach (var l in lines)
                    {
                        var amt = l.Debit > 0 ? l.Debit : l.Amount;
                        if (amt <= 0) continue;
                        var aid = l.AccountId ?? FindAccountId(conn, tx, l.AccountCode ?? l.AccountName);
                        if (aid <= 0) return BadRequest(new { success = false, message = $"Account not found for '{l.AccountName ?? l.AccountCode}'." });
                        using var dr = conn.CreateCommand();
                        dr.Transaction = tx;
                        dr.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount, LineNo, Narration) VALUES (@vid, @aid, @amt, 0, @ln, @narr);";
                        dr.Parameters.AddWithValue("@vid", voucherId);
                        dr.Parameters.AddWithValue("@aid", aid);
                        dr.Parameters.AddWithValue("@amt", amt);
                        dr.Parameters.AddWithValue("@ln", ln++);
                        dr.Parameters.AddWithValue("@narr", (object?)(l.Narration ?? model.Narration) ?? DBNull.Value);
                        dr.ExecuteNonQuery();
                    }

                    // Cr Cash/Bank
                    using (var cr = conn.CreateCommand())
                    {
                        cr.Transaction = tx;
                        cr.CommandText = @"
                            INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount, LineNo, InstrumentNo, InstrumentDate, Narration)
                            VALUES (@vid, @aid, 0, @amt, @ln, @ino, @idt, @narr);";
                        cr.Parameters.AddWithValue("@vid", voucherId);
                        cr.Parameters.AddWithValue("@aid", bankId);
                        cr.Parameters.AddWithValue("@amt", total);
                        cr.Parameters.AddWithValue("@ln", ln);
                        cr.Parameters.AddWithValue("@ino", (object?)model.ChqNo ?? DBNull.Value);
                        cr.Parameters.AddWithValue("@idt", model.ChqDate.HasValue ? model.ChqDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                        cr.Parameters.AddWithValue("@narr", (object?)(model.Particular1 ?? model.Narration) ?? DBNull.Value);
                        cr.ExecuteNonQuery();
                    }

                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", voucherId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Payment recorded successfully.", voucherNo = vchNo, voucherId });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Duplicate payment voucher number." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult DeletePayment(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "PAY_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId = @id AND UPPER(VoucherType) IN ('PAYMENT', 'PV', 'PAY');";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Payment deleted successfully.", rowsAffected = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("batch-delete")]
        public IActionResult BatchDelete([FromBody] List<int> ids, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (ids == null || ids.Count == 0)
                return BadRequest(new { success = false, message = "No IDs provided." });
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows = 0;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "PAY_BATCH_DELETE"))
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var id in ids)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId = @id AND UPPER(Status) != 'DELETED';";
                        cmd.Parameters.AddWithValue("@id", id);
                        rows += cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", "BATCH_DELETE", "DELETE");
                return Ok(new { success = true, message = $"{rows} payment(s) deleted successfully.", deletedCount = rows });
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

    public class PaymentVoucherLineDto
    {
        public int? AccountId { get; set; }
        public string? AccountCode { get; set; }
        public string? AccountName { get; set; }
        public decimal Debit { get; set; } = 0;
        public decimal Credit { get; set; } = 0;
        public decimal Amount { get; set; } = 0;
        public string? Narration { get; set; }
    }

    public class PaymentEntryModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; }
        public int VoucherId { get; set; } = 0;
        public string? VoucherNo { get; set; }
        public DateTime PaymentDate { get; set; } = DateTime.Today;
        public DateTime VoucherDate { get; set; } = DateTime.Today;
        public decimal Amount { get; set; } = 0;
        public string? VoucherType { get; set; }
        public string? PersonType { get; set; }
        public string? PersonName { get; set; }
        public string? PaidTo { get; set; }
        public int? CashBankAccountId { get; set; }
        public string? CashBankCode { get; set; }
        public string? CashBankName { get; set; }
        public string? CashBank { get; set; }
        public string? AccountName { get; set; }
        public string? TransType { get; set; }
        public string? ReferenceNo { get; set; }
        public string? RefNo { get; set; }
        public string? ChqNo { get; set; }
        public DateTime? ChqDate { get; set; }
        public string? BankName { get; set; }
        public string? BillNo { get; set; }
        public string? Particulars { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
        public string? Narration { get; set; }
        public List<PaymentVoucherLineDto>? Details { get; set; }
        public List<PaymentVoucherLineDto>? Items { get; set; }
    }
}
