// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — BankRecoController & FixedDepositController (SQLite FY)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/bank-reco")]
    [AllowAnonymous]
    public class BankRecoController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetBankRecoList([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] int? bankAccountId = null, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BANK_RECO_LIST");
                using var cmd = conn.CreateCommand();
                var bankFilter = bankAccountId.HasValue && bankAccountId.Value > 0 ? "AND vd.AccountId = @bid" : "";
                cmd.CommandText = $@"
                    SELECT vh.VoucherId, vh.VoucherNo, vh.VoucherType, vh.VoucherDate, vh.Narration,
                           vd.DetailId, vd.AccountId, a.AccountName, vd.DrAmount, vd.CrAmount,
                           vd.InstrumentNo, vd.InstrumentDate, vd.ClearedDate
                    FROM SocVoucherDetail vd
                    JOIN SocVoucherHeader vh ON vd.VoucherId = vh.VoucherId
                    JOIN SocAccount a ON vd.AccountId = a.AccountId
                    WHERE UPPER(vh.Status) != 'DELETED'
                      AND (a.IsBankOrCash = 1 OR LOWER(a.AccountName) LIKE '%bank%')
                      {bankFilter}
                    ORDER BY vh.VoucherDate DESC, vh.VoucherId DESC;";
                if (bankAccountId.HasValue && bankAccountId.Value > 0)
                    cmd.Parameters.AddWithValue("@bid", bankAccountId.Value);

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var dr = r.IsDBNull(8) ? 0m : Convert.ToDecimal(r.GetValue(8));
                    var cr = r.IsDBNull(9) ? 0m : Convert.ToDecimal(r.GetValue(9));
                    list.Add(new
                    {
                        voucherId = r.GetInt32(0),
                        voucherNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        voucherType = r.IsDBNull(2) ? "" : r.GetString(2),
                        voucherDate = r.IsDBNull(3) ? "" : r.GetString(3),
                        narration = r.IsDBNull(4) ? "" : r.GetString(4),
                        detailId = r.GetInt32(5),
                        accountId = r.GetInt32(6),
                        bankName = r.IsDBNull(7) ? "" : r.GetString(7),
                        debit = dr,
                        credit = cr,
                        amount = dr > 0 ? dr : cr,
                        drCr = dr > 0 ? "DR" : "CR",
                        chqNo = r.IsDBNull(10) ? "" : r.GetString(10),
                        chqDate = r.IsDBNull(11) ? "" : r.GetString(11),
                        clearingDate = r.IsDBNull(12) ? null : r.GetString(12),
                        isCleared = !r.IsDBNull(12) && !string.IsNullOrWhiteSpace(r.GetString(12))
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
        public IActionResult SaveReconciliation([FromBody] BankRecoSaveModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.VoucherNo))
                return BadRequest(new { success = false, message = "VoucherNo is required." });
            int sid = model.SocietyId > 0 ? model.SocietyId : 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode ?? model.FyCode);
                int affected;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "BANK_RECO_SAVE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocVoucherDetail
                        SET ClearedDate = @cdate
                        WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE VoucherNo = @vno);";
                    cmd.Parameters.AddWithValue("@vno", model.VoucherNo.Trim());
                    cmd.Parameters.AddWithValue("@cdate", string.IsNullOrWhiteSpace(model.ClearingDate) ? (object)DBNull.Value : model.ClearingDate.Trim());
                    affected = cmd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "TRANSACTIONS", "SocVoucherDetail", model.VoucherNo.Trim(), "UPDATE");
                return Ok(new { success = true, count = affected, message = "Clearing details updated." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("multi-clear")]
        public IActionResult MultiClear([FromBody] BankRecoMultiClearModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.FromVoucherNo) || string.IsNullOrWhiteSpace(model.ToVoucherNo) || string.IsNullOrWhiteSpace(model.ClearingDate))
                return BadRequest(new { success = false, message = "FromVoucherNo, ToVoucherNo, and ClearingDate are required." });
            int sid = model.SocietyId > 0 ? model.SocietyId : 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode ?? model.FyCode);
                int affected;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "BANK_RECO_MULTI"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocVoucherDetail
                        SET ClearedDate = @cdate
                        WHERE VoucherId IN (
                            SELECT VoucherId FROM SocVoucherHeader
                            WHERE VoucherNo >= @fromV AND VoucherNo <= @toV AND UPPER(Status) != 'DELETED'
                        );";
                    cmd.Parameters.AddWithValue("@fromV", model.FromVoucherNo.Trim());
                    cmd.Parameters.AddWithValue("@toV", model.ToVoucherNo.Trim());
                    cmd.Parameters.AddWithValue("@cdate", model.ClearingDate.Trim());
                    affected = cmd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "TRANSACTIONS", "SocVoucherDetail", "MULTI_CLEAR", "UPDATE");
                return Ok(new { success = true, count = affected, message = $"{affected} voucher detail(s) cleared." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("unclear")]
        public IActionResult Unclear([FromBody] BankRecoUnclearModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || (string.IsNullOrWhiteSpace(model.VoucherNo) && (model.VoucherIds == null || model.VoucherIds.Count == 0)))
                return BadRequest(new { success = false, message = "VoucherNo or VoucherIds required." });
            int sid = model.SocietyId > 0 ? model.SocietyId : 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode ?? model.FyCode);
                int affected = 0;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "BANK_RECO_UNCLEAR"))
                using (var tx = conn.BeginTransaction())
                {
                    if (model.VoucherIds != null && model.VoucherIds.Count > 0)
                    {
                        foreach (var vid in model.VoucherIds)
                        {
                            using var cmd = conn.CreateCommand();
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE SocVoucherDetail SET ClearedDate = NULL WHERE VoucherId = @vid;";
                            cmd.Parameters.AddWithValue("@vid", vid);
                            affected += cmd.ExecuteNonQuery();
                        }
                    }
                    else
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE SocVoucherDetail SET ClearedDate = NULL WHERE VoucherId IN (SELECT VoucherId FROM SocVoucherHeader WHERE VoucherNo = @vno);";
                        cmd.Parameters.AddWithValue("@vno", model.VoucherNo!.Trim());
                        affected = cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "TRANSACTIONS", "SocVoucherDetail", "UNCLEAR", "UPDATE");
                return Ok(new { success = true, count = affected, message = "Vouchers set to uncleared." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class BankRecoSaveModel
    {
        public int SocietyId { get; set; } = 0;
        public string? FyCode { get; set; }
        public string VoucherNo { get; set; } = "";
        public string? ClearingDate { get; set; }
        public string? Remark { get; set; }
    }

    public class BankRecoMultiClearModel
    {
        public int SocietyId { get; set; } = 0;
        public string? FyCode { get; set; }
        public string FromVoucherNo { get; set; } = "";
        public string ToVoucherNo { get; set; } = "";
        public string ClearingDate { get; set; } = "";
        public string? Remark { get; set; }
    }

    public class BankRecoUnclearModel
    {
        public int SocietyId { get; set; } = 0;
        public string? FyCode { get; set; }
        public string? VoucherNo { get; set; }
        public List<int>? VoucherIds { get; set; }
    }

    [ApiController]
    [Route("api/fixed-deposits")]
    [AllowAnonymous]
    public class FixedDepositController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FD_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT FdId, FdNumber, BankName, LinkedAccountId, PrincipalAmount, InterestRate, StartDate, MaturityDate, Status
                    FROM SocFixedDeposit
                    WHERE UPPER(Status) != 'DELETED'
                    ORDER BY StartDate DESC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        fDId = r.GetInt32(0),
                        societyId,
                        fyId,
                        fDNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        bankName = r.IsDBNull(2) ? "" : r.GetString(2),
                        accountId = r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                        principal = r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4)),
                        interestRate = r.IsDBNull(5) ? 0m : Convert.ToDecimal(r.GetValue(5)),
                        startDate = r.IsDBNull(6) ? null : r.GetString(6),
                        maturityDate = r.IsDBNull(7) ? null : r.GetString(7),
                        maturityAmount = 0m,
                        status = r.IsDBNull(8) ? "Active" : r.GetString(8)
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
        public IActionResult Create([FromBody] FixedDepositModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.FDNo) || model.Principal <= 0)
                return BadRequest(new { success = false, message = "SocietyId, FDNo and Principal are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int newId;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "FD_CREATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocFixedDeposit
                            (FdUid, BankName, FdNumber, PrincipalAmount, InterestRate, StartDate, MaturityDate, Status, LinkedAccountId)
                        VALUES
                            (@uid, @bank, @no, @prin, @rate, @sdate, @mdate, 'Active', @accId);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                    cmd.Parameters.AddWithValue("@bank", (object?)model.BankName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@no", model.FDNo.Trim());
                    cmd.Parameters.AddWithValue("@prin", model.Principal);
                    cmd.Parameters.AddWithValue("@rate", model.InterestRate);
                    cmd.Parameters.AddWithValue("@sdate", model.StartDate.HasValue ? model.StartDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@mdate", model.MaturityDate.HasValue ? model.MaturityDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@accId", model.AccountId.HasValue ? (object)model.AccountId.Value : DBNull.Value);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocFixedDeposit", newId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Fixed deposit recorded.", fDId = newId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] FixedDepositModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.FDNo) || model.Principal <= 0)
                return BadRequest(new { success = false, message = "SocietyId, FDNo and Principal are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "FD_UPDATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocFixedDeposit SET
                            BankName        = @bank,
                            FdNumber        = @no,
                            PrincipalAmount = @prin,
                            InterestRate    = @rate,
                            StartDate       = @sdate,
                            MaturityDate    = @mdate,
                            LinkedAccountId = @accId
                        WHERE FdId = @id AND UPPER(Status) != 'DELETED';";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@bank", (object?)model.BankName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@no", model.FDNo.Trim());
                    cmd.Parameters.AddWithValue("@prin", model.Principal);
                    cmd.Parameters.AddWithValue("@rate", model.InterestRate);
                    cmd.Parameters.AddWithValue("@sdate", model.StartDate.HasValue ? model.StartDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@mdate", model.MaturityDate.HasValue ? model.MaturityDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@accId", model.AccountId.HasValue ? (object)model.AccountId.Value : DBNull.Value);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Fixed deposit not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocFixedDeposit", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Fixed deposit updated.", fDId = id });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FD_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocFixedDeposit SET Status = 'DELETED' WHERE FdId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Fixed deposit not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocFixedDeposit", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Fixed deposit deleted." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class FixedDepositModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; }
        public string FDNo { get; set; } = "";
        public string? BankName { get; set; }
        public int? AccountId { get; set; }
        public decimal Principal { get; set; } = 0;
        public decimal InterestRate { get; set; } = 0;
        public DateTime? StartDate { get; set; }
        public DateTime? MaturityDate { get; set; }
        public decimal MaturityAmount { get; set; } = 0;
    }
}
