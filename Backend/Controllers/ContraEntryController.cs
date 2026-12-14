// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — ContraEntryController (SQLite Financial Year)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/contra-entries")]
    [AllowAnonymous]
    public class ContraEntryController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetContras([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "CONTRA_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT VoucherId, VoucherNo, VoucherDate, TotalAmount, Narration, ReferenceNo, Status
                    FROM SocVoucherHeader
                    WHERE UPPER(VoucherType) IN ('CONTRA', 'CNT') AND UPPER(Status) != 'DELETED'
                    ORDER BY VoucherDate DESC, VoucherId DESC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        voucherId = r.GetInt32(0),
                        voucherNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        contraDate = r.IsDBNull(2) ? "" : r.GetString(2),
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
        public IActionResult CreateContra([FromBody] ContraEntryModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || model.Amount <= 0)
                return BadRequest(new { success = false, message = "SocietyId and positive Amount are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int voucherId;
                string vchNo;

                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "CONTRA_CREATE"))
                using (var tx = conn.BeginTransaction())
                {
                    int fromId = model.FromAccountId ?? FindAccountId(conn, tx, model.FromAccount ?? model.WithdrawFrom);
                    int toId = model.ToAccountId ?? FindAccountId(conn, tx, model.ToAccount ?? model.DepositTo);
                    if (fromId <= 0 || toId <= 0)
                        return BadRequest(new { success = false, message = "Valid FromAccount and ToAccount are required." });
                    if (fromId == toId)
                        return BadRequest(new { success = false, message = "From and To accounts cannot be the same." });

                    vchNo = string.IsNullOrWhiteSpace(model.VoucherNo)
                        ? NextNumber(conn, tx, "CONTRA", "CNT/")
                        : model.VoucherNo.Trim();

                    using (var insH = conn.CreateCommand())
                    {
                        insH.Transaction = tx;
                        insH.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (VoucherUid, VoucherType, VoucherNo, VoucherDate, Narration, ReferenceNo, TotalAmount, Status, CreatedBy)
                            VALUES
                                (@uid, 'CONTRA', @vno, @vdt, @narr, @ref, @amt, 'POSTED', 'ADMIN');
                            SELECT last_insert_rowid();";
                        insH.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                        insH.Parameters.AddWithValue("@vno", vchNo);
                        insH.Parameters.AddWithValue("@vdt", model.ContraDate.ToString("yyyy-MM-dd"));
                        insH.Parameters.AddWithValue("@narr", (object?)(model.Narration ?? model.Particulars) ?? DBNull.Value);
                        insH.Parameters.AddWithValue("@ref", (object?)(model.ReferenceNo ?? model.ChqNo) ?? DBNull.Value);
                        insH.Parameters.AddWithValue("@amt", model.Amount);
                        voucherId = Convert.ToInt32(insH.ExecuteScalar());
                    }

                    // Dr ToAccount, Cr FromAccount (balanced double-entry)
                    InsertDetail(conn, tx, voucherId, toId, model.Amount, 0m, 1, model.ChqNo, model.ChqDate, model.Particular1 ?? model.Narration);
                    InsertDetail(conn, tx, voucherId, fromId, 0m, model.Amount, 2, model.ChqNo, model.ChqDate, model.Particular2 ?? model.Narration);

                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", voucherId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Contra entry recorded successfully.", voucherNo = vchNo, voucherId });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Duplicate contra voucher number." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult DeleteContra(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "CONTRA_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', UpdatedAtUtc = datetime('now') WHERE VoucherId = @id AND UPPER(VoucherType) IN ('CONTRA', 'CNT');";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Contra Voucher deleted successfully.", rowsAffected = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static int FindAccountId(SqliteConnection conn, SqliteTransaction tx, string? nameOrCode)
        {
            if (string.IsNullOrWhiteSpace(nameOrCode)) return 0;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT AccountId FROM SocAccount WHERE IsDeleted = 0 AND (LOWER(AccountCode) = LOWER(@q) OR LOWER(AccountName) = LOWER(@q)) LIMIT 1;";
            cmd.Parameters.AddWithValue("@q", nameOrCode.Trim());
            var obj = cmd.ExecuteScalar();
            return obj == null ? 0 : Convert.ToInt32(obj);
        }

        private static string NextNumber(SqliteConnection conn, SqliteTransaction tx, string vtype, string defaultPrefix)
        {
            string prefix = defaultPrefix;
            int next = 1, pad = 4;
            using (var c = conn.CreateCommand())
            {
                c.Transaction = tx;
                c.CommandText = "SELECT Prefix, NextNumber, Padding FROM TxNumberConfig WHERE VoucherType = @vt LIMIT 1;";
                c.Parameters.AddWithValue("@vt", vtype);
                using var r = c.ExecuteReader();
                if (r.Read())
                {
                    prefix = r.IsDBNull(0) ? defaultPrefix : r.GetString(0);
                    next = r.IsDBNull(1) ? 1 : r.GetInt32(1);
                    pad = r.IsDBNull(2) ? 4 : r.GetInt32(2);
                }
            }
            using (var u = conn.CreateCommand())
            {
                u.Transaction = tx;
                u.CommandText = "INSERT INTO TxNumberConfig (VoucherType, Prefix, NextNumber, Padding) VALUES (@vt, @p, @n, @pad) ON CONFLICT(VoucherType) DO UPDATE SET NextNumber = @n;";
                u.Parameters.AddWithValue("@vt", vtype);
                u.Parameters.AddWithValue("@p", prefix);
                u.Parameters.AddWithValue("@n", next + 1);
                u.Parameters.AddWithValue("@pad", pad);
                u.ExecuteNonQuery();
            }
            return $"{prefix}{next.ToString().PadLeft(pad, '0')}";
        }

        private static void InsertDetail(SqliteConnection conn, SqliteTransaction tx, int voucherId, int accountId, decimal dr, decimal cr, int lineNo, string? instNo, DateTime? instDate, string? narr)
        {
            using var d = conn.CreateCommand();
            d.Transaction = tx;
            d.CommandText = @"
                INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount, LineNo, InstrumentNo, InstrumentDate, Narration)
                VALUES (@vid, @aid, @dr, @cr, @ln, @ino, @idt, @narr);";
            d.Parameters.AddWithValue("@vid", voucherId);
            d.Parameters.AddWithValue("@aid", accountId);
            d.Parameters.AddWithValue("@dr", dr);
            d.Parameters.AddWithValue("@cr", cr);
            d.Parameters.AddWithValue("@ln", lineNo);
            d.Parameters.AddWithValue("@ino", (object?)instNo ?? DBNull.Value);
            d.Parameters.AddWithValue("@idt", instDate.HasValue ? instDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
            d.Parameters.AddWithValue("@narr", (object?)narr ?? DBNull.Value);
            d.ExecuteNonQuery();
        }
    }

    public class ContraEntryModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; }
        public string? VoucherNo { get; set; }
        public DateTime ContraDate { get; set; } = DateTime.Today;
        public decimal Amount { get; set; } = 0;
        public string? VoucherType { get; set; }
        public int? FromAccountId { get; set; }
        public string? FromAccount { get; set; }
        public string? WithdrawFrom { get; set; }
        public int? ToAccountId { get; set; }
        public string? ToAccount { get; set; }
        public string? DepositTo { get; set; }
        public string? PersonName { get; set; }
        public string? TransType { get; set; }
        public string? ReferenceNo { get; set; }
        public string? ChqNo { get; set; }
        public DateTime? ChqDate { get; set; }
        public string? Particulars { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
        public string? Narration { get; set; }
    }
}
