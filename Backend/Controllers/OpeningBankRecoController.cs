// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — OpeningBankRecoController (SQLite Financial Year)
// RESTful API for Opening Bank Reconciliation (SocOpeningBankReco)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/opening-bank-reco")]
    [AllowAnonymous]
    public class OpeningBankRecoController : ControllerBase
    {
        [HttpGet("banks")]
        public IActionResult GetBankAccounts([FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OBR_BANKS");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT a.AccountId, a.AccountCode, a.AccountName
                    FROM SocAccount a
                    LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                    WHERE a.IsDeleted = 0 AND a.IsActive = 1
                      AND (a.IsBankOrCash = 1
                           OR LOWER(COALESCE(g.GroupName, '')) LIKE '%bank%'
                           OR LOWER(COALESCE(g.GroupName, '')) LIKE '%cash%'
                           OR LOWER(COALESCE(a.AccountName, '')) LIKE '%bank%'
                           OR LOWER(COALESCE(a.AccountName, '')) LIKE '%cash%')
                    ORDER BY a.AccountName ASC;";

                var list = new List<object>();
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        list.Add(new
                        {
                            accountId = r.GetInt32(0),
                            accCode = r.IsDBNull(1) ? "" : r.GetString(1),
                            accName = r.IsDBNull(2) ? "" : r.GetString(2)
                        });
                    }
                }

                if (list.Count == 0)
                {
                    using var allCmd = conn.CreateCommand();
                    allCmd.CommandText = "SELECT AccountId, AccountCode, AccountName FROM SocAccount WHERE IsDeleted = 0 ORDER BY AccountName ASC;";
                    using var rAll = allCmd.ExecuteReader();
                    while (rAll.Read())
                    {
                        list.Add(new
                        {
                            accountId = rAll.GetInt32(0),
                            accCode = rAll.IsDBNull(1) ? "" : rAll.GetString(1),
                            accName = rAll.IsDBNull(2) ? "" : rAll.GetString(2)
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

        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OBR_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT r.RecoId, r.AccountId, a.AccountName, r.ChequeNo, r.InstrumentNo,
                           r.ChequeDate, r.TransactionDate, r.Amount, r.DrCr, r.IsCleared, r.SourceFYCode
                    FROM SocOpeningBankReco r
                    LEFT JOIN SocAccount a ON r.AccountId = a.AccountId
                    ORDER BY r.RecoId DESC;";

                var list = new List<object>();
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    var idVal = rd.GetInt32(0);
                    var chq = rd.IsDBNull(3) ? "" : rd.GetString(3);
                    var inst = rd.IsDBNull(4) ? "" : rd.GetString(4);
                    list.Add(new
                    {
                        id = idVal,
                        vchNo = string.IsNullOrWhiteSpace(inst) ? $"OBR/{idVal}" : inst,
                        vchDate = rd.IsDBNull(6) ? "" : rd.GetString(6),
                        accountId = rd.IsDBNull(1) ? (int?)null : rd.GetInt32(1),
                        bank = rd.IsDBNull(2) ? "" : rd.GetString(2),
                        amount = rd.IsDBNull(7) ? 0m : Convert.ToDecimal(rd.GetValue(7)),
                        chqNo = chq,
                        chqDate = rd.IsDBNull(5) ? "" : rd.GetString(5),
                        drCr = rd.IsDBNull(8) ? "DR" : rd.GetString(8),
                        billNo = "",
                        paidTo = "",
                        narration = "",
                        part1 = "",
                        part2 = "",
                        isCleared = !rd.IsDBNull(9) && rd.GetInt32(9) != 0,
                        sourceFyCode = rd.IsDBNull(10) ? "" : rd.GetString(10)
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
        public IActionResult Create([FromBody] OpeningBankRecoModel model, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            if (!model.AccountId.HasValue || model.AccountId.Value <= 0)
                return BadRequest(new { success = false, message = "AccountId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode ?? model.FyCode);
                int newId;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OBR_CREATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocOpeningBankReco
                            (AccountId, ChequeNo, ChequeDate, Amount, DrCr, IsCleared, InstrumentNo, TransactionDate, SourceFYCode)
                        VALUES
                            (@accId, @chqNo, @chqDate, @amt, @drcr, @cleared, @inst, @tdate, @sfy);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@accId", model.AccountId.Value);
                    cmd.Parameters.AddWithValue("@chqNo", (object?)model.ChqNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@chqDate", (object?)model.ChqDate ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@amt", model.Amount);
                    cmd.Parameters.AddWithValue("@drcr", string.IsNullOrWhiteSpace(model.DrCr) ? "DR" : model.DrCr.Trim().ToUpperInvariant());
                    cmd.Parameters.AddWithValue("@cleared", model.IsCleared ? 1 : 0);
                    cmd.Parameters.AddWithValue("@inst", (object?)model.VchNo?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@tdate", (object?)model.VchDate ?? DateTime.Now.ToString("yyyy-MM-dd"));
                    cmd.Parameters.AddWithValue("@sfy", resolvedFy);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocOpeningBankReco", newId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Voucher saved successfully!", id = newId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] OpeningBankRecoModel model, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode ?? model.FyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OBR_UPDATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocOpeningBankReco SET
                            AccountId       = COALESCE(@accId, AccountId),
                            ChequeNo        = @chqNo,
                            ChequeDate      = @chqDate,
                            Amount          = @amt,
                            DrCr            = @drcr,
                            IsCleared       = @cleared,
                            InstrumentNo    = @inst,
                            TransactionDate = @tdate
                        WHERE RecoId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@accId", model.AccountId.HasValue ? (object)model.AccountId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@chqNo", (object?)model.ChqNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@chqDate", (object?)model.ChqDate ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@amt", model.Amount);
                    cmd.Parameters.AddWithValue("@drcr", string.IsNullOrWhiteSpace(model.DrCr) ? "DR" : model.DrCr.Trim().ToUpperInvariant());
                    cmd.Parameters.AddWithValue("@cleared", model.IsCleared ? 1 : 0);
                    cmd.Parameters.AddWithValue("@inst", (object?)model.VchNo?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@tdate", (object?)model.VchDate ?? DateTime.Now.ToString("yyyy-MM-dd"));
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Voucher not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocOpeningBankReco", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Voucher updated successfully!" });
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
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "OBR_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM SocOpeningBankReco WHERE RecoId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Voucher not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocOpeningBankReco", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Voucher deleted successfully!" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class OpeningBankRecoModel
    {
        public string? FyCode { get; set; }
        public int? AccountId { get; set; }
        public string VchNo { get; set; } = "";
        public string? VchDate { get; set; }
        public string? Bank { get; set; }
        public decimal Amount { get; set; }
        public string? DrCr { get; set; } = "DR";
        public string? ChqNo { get; set; }
        public string? ChqDate { get; set; }
        public string? BillNo { get; set; }
        public string? PaidTo { get; set; }
        public string? Narration { get; set; }
        public string? Part1 { get; set; }
        public string? Part2 { get; set; }
        public bool IsCleared { get; set; }
    }
}
