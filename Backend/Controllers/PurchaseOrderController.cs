// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — PurchaseOrderController (SQLite Financial Year)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/purchase-orders")]
    [AllowAnonymous]
    public class PurchaseOrderController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetPurchaseOrders([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "PO_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT p.POId, p.PONo, p.PODate, p.TotalAmount, p.Status, p.Terms, COALESCE(v.VendorName, '') AS VendorName
                    FROM SocPurchaseOrder p
                    LEFT JOIN SocVendor v ON p.VendorId = v.VendorId
                    WHERE UPPER(p.Status) != 'DELETED'
                    ORDER BY p.PODate DESC, p.POId DESC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        poId = r.GetInt32(0),
                        poNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        poDate = r.IsDBNull(2) ? "" : r.GetString(2),
                        amount = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3)),
                        status = r.IsDBNull(4) ? "OPEN" : r.GetString(4),
                        narration = r.IsDBNull(5) ? "" : r.GetString(5),
                        vendorName = r.IsDBNull(6) ? "" : r.GetString(6)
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
        public IActionResult CreatePurchaseOrder([FromBody] PurchaseOrderModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || model.Amount <= 0)
                return BadRequest(new { success = false, message = "SocietyId and positive Amount are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int poId;
                string poNo = string.IsNullOrWhiteSpace(model.VoucherNo) ? $"PO/{DateTime.UtcNow:yyyyMMddHHmmss}" : model.VoucherNo.Trim();

                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "PO_CREATE"))
                using (var tx = conn.BeginTransaction())
                {
                    int? vendorId = null;
                    if (!string.IsNullOrWhiteSpace(model.VendorName))
                    {
                        using var vCmd = conn.CreateCommand();
                        vCmd.Transaction = tx;
                        vCmd.CommandText = "SELECT VendorId FROM SocVendor WHERE LOWER(VendorName) = LOWER(@n) AND IsDeleted = 0 LIMIT 1;";
                        vCmd.Parameters.AddWithValue("@n", model.VendorName.Trim());
                        var obj = vCmd.ExecuteScalar();
                        if (obj != null && obj != DBNull.Value) vendorId = Convert.ToInt32(obj);
                    }

                    using (var ins = conn.CreateCommand())
                    {
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SocPurchaseOrder (POUid, PONo, PODate, VendorId, TotalAmount, Status, Terms)
                            VALUES (@uid, @pno, @pdt, @vid, @amt, 'OPEN', @terms);
                            SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                        ins.Parameters.AddWithValue("@pno", poNo);
                        ins.Parameters.AddWithValue("@pdt", model.PoDate.ToString("yyyy-MM-dd"));
                        ins.Parameters.AddWithValue("@vid", vendorId.HasValue ? (object)vendorId.Value : DBNull.Value);
                        ins.Parameters.AddWithValue("@amt", model.Amount);
                        ins.Parameters.AddWithValue("@terms", (object?)model.Narration ?? DBNull.Value);
                        poId = Convert.ToInt32(ins.ExecuteScalar());
                    }

                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocPurchaseOrder", poId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Purchase Order recorded successfully.", poNo, poId });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Duplicate PO number." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult DeletePurchaseOrder(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "PO_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocPurchaseOrder SET Status = 'DELETED' WHERE POId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocPurchaseOrder", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Purchase Order deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class PurchaseOrderModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; }
        public string? VoucherNo { get; set; }
        public DateTime PoDate { get; set; } = DateTime.Today;
        public decimal Amount { get; set; } = 0;
        public string? VendorName { get; set; }
        public string? PersonName { get; set; }
        public int? AccountId { get; set; }
        public string? AccountName { get; set; }
        public string? InvNo { get; set; }
        public string? Narration { get; set; }
        public List<VoucherItemModel>? Items { get; set; }
        public List<VoucherItemModel>? Details { get; set; }
    }
}
