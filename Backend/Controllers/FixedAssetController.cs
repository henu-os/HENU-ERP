// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — FixedAssetController (SQLite Financial Year)
// Complete CRUD, SLM/WDV Depreciation Engine & Reports
// Uses SocAsset + SocAssetDepreciationLog (added in fy/V8)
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
    [Route("api/fixed-assets")]
    [AllowAnonymous]
    public class FixedAssetController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ASSET_LIST");
                var (assets, summary) = ComputeAssets(conn, societyId, null, resolvedFy);
                return Ok(new { success = true, data = assets, summary, count = assets.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ASSET_GET");
                var (assets, _) = ComputeAssets(conn, societyId, null, resolvedFy);
                var item = assets.FirstOrDefault(a => a.AssetId == id);
                if (item == null) return NotFound(new { success = false, message = "Asset not found." });
                item.LedgerTransactions = LoadAssetLedgerTransactions(conn, societyId, item);
                return Ok(new { success = true, data = item, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] AssetCreateModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.AssetName))
                return BadRequest(new { success = false, message = "SocietyId and AssetName are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int newId;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "ASSET_CREATE"))
                using (var tx = conn.BeginTransaction())
                {
                    var code = string.IsNullOrWhiteSpace(model.AssetCode)
                        ? $"FA-{DateTime.UtcNow:yyyyMMddHHmmss}"
                        : model.AssetCode.Trim();
                    EnsureThreeTierAccounts(conn, tx, model, code);
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT INTO SocAsset
                            (SocietyId, AssetCode, AssetName, AssetCategory, PurchaseDate, DepreciationMethod,
                             DepreciationRate, HalfYearRate, UsefulLifeYears, OpeningCost, OpeningDepreciation,
                             MainAccountId, AdditionsSubAccountId, DepreciationSubAccountId, Status, Remarks, IsDeleted, CreatedAt, UpdatedAt)
                        VALUES
                            (@sid, @code, @name, @cat, @pdate, @method,
                             @rate, @hrate, @life, @opCost, @opDep,
                             @mainAcc, @addAcc, @depAcc, 'ACTIVE', @rem, 0, datetime('now'), datetime('now'));
                        SELECT last_insert_rowid();";
                    AddAssetParams(cmd, model, code);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocAsset", newId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Fixed asset created successfully.", assetId = newId });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Asset code already exists in this financial year." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] AssetCreateModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "ASSET_UPDATE"))
                using (var tx = conn.BeginTransaction())
                {
                    // Preserve existing linked accounts or create if missing
                    using (var chk = conn.CreateCommand())
                    {
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT AssetCode, MainAccountId, AdditionsSubAccountId, DepreciationSubAccountId FROM SocAsset WHERE AssetId = @id AND SocietyId = @sid AND IsDeleted = 0;";
                        chk.Parameters.AddWithValue("@id", id);
                        chk.Parameters.AddWithValue("@sid", model.SocietyId);
                        using var cr = chk.ExecuteReader();
                        if (cr.Read())
                        {
                            var existingCode = cr.IsDBNull(0) ? "" : cr.GetString(0);
                            if (!model.MainAccountId.HasValue && !cr.IsDBNull(1)) model.MainAccountId = cr.GetInt32(1);
                            if (!model.AdditionsSubAccountId.HasValue && !cr.IsDBNull(2)) model.AdditionsSubAccountId = cr.GetInt32(2);
                            if (!model.DepreciationSubAccountId.HasValue && !cr.IsDBNull(3)) model.DepreciationSubAccountId = cr.GetInt32(3);
                            if (string.IsNullOrWhiteSpace(model.AssetCode) && !string.IsNullOrWhiteSpace(existingCode))
                                model.AssetCode = existingCode;
                        }
                    }
                    EnsureThreeTierAccounts(conn, tx, model, string.IsNullOrWhiteSpace(model.AssetCode) ? $"FA-{id}" : model.AssetCode.Trim());

                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        UPDATE SocAsset SET
                            AssetCode                = COALESCE(@code, AssetCode),
                            AssetName                = @name,
                            AssetCategory            = @cat,
                            PurchaseDate             = @pdate,
                            DepreciationMethod       = @method,
                            DepreciationRate         = @rate,
                            HalfYearRate             = @hrate,
                            UsefulLifeYears          = @life,
                            OpeningCost              = @opCost,
                            OpeningDepreciation      = @opDep,
                            MainAccountId            = @mainAcc,
                            AdditionsSubAccountId    = @addAcc,
                            DepreciationSubAccountId = @depAcc,
                            Remarks                  = @rem,
                            UpdatedAt                = datetime('now')
                        WHERE AssetId = @id AND SocietyId = @sid AND IsDeleted = 0;";
                    AddAssetParams(cmd, model, string.IsNullOrWhiteSpace(model.AssetCode) ? null : model.AssetCode.Trim());
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                    tx.Commit();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Asset not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocAsset", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Fixed asset updated successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ASSET_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocAsset SET IsDeleted = 1, UpdatedAt = datetime('now') WHERE AssetId = @id AND SocietyId = @sid;";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@sid", societyId);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Asset not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocAsset", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Fixed asset deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("calculate-depreciation")]
        public IActionResult CalculateDepreciation([FromBody] DepreciationCalculationRequest req, [FromQuery] string? fyCode = null)
        {
            if (req == null || req.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, req.SocietyId, fyCode ?? req.FyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, req.SocietyId, resolvedFy, "ASSET_CALC_DEP");
                var (assets, summary) = ComputeAssets(conn, req.SocietyId, null, resolvedFy);
                return Ok(new { success = true, data = assets, summary, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("post-depreciation")]
        public IActionResult PostDepreciation([FromBody] DepreciationPostRequest req, [FromQuery] string? fyCode = null)
        {
            if (req == null || req.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, req.SocietyId, fyCode ?? req.FyCode);
                decimal totalPosted = 0m;
                int countPosted = 0;
                string voucherNo = $"JV-DEP-{resolvedFy}";
                var (_, fyEnd) = ParseFyDates(resolvedFy);
                var voucherDate = (req.VoucherDate ?? fyEnd).ToString("yyyy-MM-dd");

                using (var conn = SqliteScopeHelper.OpenFy(mgr, req.SocietyId, resolvedFy, "ASSET_POST_DEP"))
                using (var tx = conn.BeginTransaction())
                {
                    EnsureDepLogVoucherColumn(conn, tx);
                    int fyIdVal = req.FYId <= 0 ? 1 : req.FYId;

                    using (var dupCmd = conn.CreateCommand())
                    {
                        dupCmd.Transaction = tx;
                        dupCmd.CommandText = "SELECT COUNT(1) FROM SocAssetDepreciationLog WHERE SocietyId = @sid AND FYId = @fy;";
                        dupCmd.Parameters.AddWithValue("@sid", req.SocietyId);
                        dupCmd.Parameters.AddWithValue("@fy", fyIdVal);
                        var existingCount = Convert.ToInt32(dupCmd.ExecuteScalar());
                        if (existingCount > 0 && !req.Overwrite)
                        {
                            return Ok(new { success = false, isDuplicate = true, message = "Depreciation for this Financial Year has already been posted. Check 'Overwrite' to repost." });
                        }
                    }

                    var (assets, _) = ComputeAssets(conn, req.SocietyId, null, resolvedFy, tx);
                    var postedAssets = assets.Where(a => a.DepreciationAmount > 0).ToList();
                    if (postedAssets.Count == 0)
                    {
                        return Ok(new { success = false, message = "No depreciable assets with positive depreciation amount found." });
                    }

                    // Remove previous JV-DEP voucher if overwriting
                    if (req.Overwrite)
                    {
                        using var findV = conn.CreateCommand();
                        findV.Transaction = tx;
                        findV.CommandText = "SELECT VoucherId FROM SocVoucherHeader WHERE SocietyId = @sid AND VoucherNo = @vno AND COALESCE(IsDeleted, 0) = 0;";
                        findV.Parameters.AddWithValue("@sid", req.SocietyId);
                        findV.Parameters.AddWithValue("@vno", voucherNo);
                        var existingVidObj = findV.ExecuteScalar();
                        if (existingVidObj != null && existingVidObj != DBNull.Value)
                        {
                            int oldVid = Convert.ToInt32(existingVidObj);
                            using var delD = conn.CreateCommand();
                            delD.Transaction = tx;
                            delD.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                            delD.Parameters.AddWithValue("@vid", oldVid);
                            delD.ExecuteNonQuery();

                            using var delH = conn.CreateCommand();
                            delH.Transaction = tx;
                            delH.CommandText = "DELETE FROM SocVoucherHeader WHERE VoucherId = @vid;";
                            delH.Parameters.AddWithValue("@vid", oldVid);
                            delH.ExecuteNonQuery();
                        }
                    }

                    totalPosted = postedAssets.Sum(a => a.DepreciationAmount);

                    // Create Journal Voucher Header
                    int voucherId;
                    using (var cmdH = conn.CreateCommand())
                    {
                        cmdH.Transaction = tx;
                        cmdH.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (SocietyId, FYId, VoucherNo, VoucherType, VoucherDate, Amount, Narration, Status, IsDeleted, CreatedBy, CreatedAt, UpdatedAt)
                            VALUES
                                (@sid, @fy, @vno, 'Journal', @vdate, @amt, @narr, 'Posted', 0, 'ADMIN', datetime('now'), datetime('now'));
                            SELECT last_insert_rowid();";
                        cmdH.Parameters.AddWithValue("@sid", req.SocietyId);
                        cmdH.Parameters.AddWithValue("@fy", fyIdVal);
                        cmdH.Parameters.AddWithValue("@vno", voucherNo);
                        cmdH.Parameters.AddWithValue("@vdate", voucherDate);
                        cmdH.Parameters.AddWithValue("@amt", (double)totalPosted);
                        cmdH.Parameters.AddWithValue("@narr", $"Annual Depreciation Journal Voucher for FY {resolvedFy}");
                        voucherId = Convert.ToInt32(cmdH.ExecuteScalar());
                    }

                    // Debit EXP-1028 Depreciation Expense
                    int? expAccId = null;
                    using (var findExp = conn.CreateCommand())
                    {
                        findExp.Transaction = tx;
                        findExp.CommandText = "SELECT AccountId FROM SocAccount WHERE AccountCode = 'EXP-1028' AND COALESCE(IsDeleted, 0) = 0 LIMIT 1;";
                        var found = findExp.ExecuteScalar();
                        if (found != null && found != DBNull.Value) expAccId = Convert.ToInt32(found);
                    }

                    int sr = 1;
                    using (var cmdDr = conn.CreateCommand())
                    {
                        cmdDr.Transaction = tx;
                        cmdDr.CommandText = @"
                            INSERT INTO SocVoucherDetail (VoucherId, SrNo, AccountId, AccountCode, AccountName, Debit, Credit, Narration)
                            VALUES (@vid, @sr, @aid, 'EXP-1028', 'Depreciation', @dr, 0, @narr);";
                        cmdDr.Parameters.AddWithValue("@vid", voucherId);
                        cmdDr.Parameters.AddWithValue("@sr", sr++);
                        cmdDr.Parameters.AddWithValue("@aid", (object?)expAccId ?? DBNull.Value);
                        cmdDr.Parameters.AddWithValue("@dr", (double)totalPosted);
                        cmdDr.Parameters.AddWithValue("@narr", $"Depreciation Expense for FY {resolvedFy}");
                        cmdDr.ExecuteNonQuery();
                    }

                    foreach (var a in postedAssets)
                    {
                        int? crAccId = a.DepreciationSubAccountId > 0 ? a.DepreciationSubAccountId : (a.MainAccountId > 0 ? a.MainAccountId : (int?)null);
                        string crCode = !string.IsNullOrEmpty(a.DepAccCode) ? a.DepAccCode : a.MainAccCode;
                        string crName = !string.IsNullOrEmpty(a.DepAccName) ? a.DepAccName : $"{a.AssetName} - Depreciation During Year";

                        using (var cmdCr = conn.CreateCommand())
                        {
                            cmdCr.Transaction = tx;
                            cmdCr.CommandText = @"
                                INSERT INTO SocVoucherDetail (VoucherId, SrNo, AccountId, AccountCode, AccountName, Debit, Credit, Narration)
                                VALUES (@vid, @sr, @aid, @acode, @aname, 0, @cr, @narr);";
                            cmdCr.Parameters.AddWithValue("@vid", voucherId);
                            cmdCr.Parameters.AddWithValue("@sr", sr++);
                            cmdCr.Parameters.AddWithValue("@aid", (object?)crAccId ?? DBNull.Value);
                            cmdCr.Parameters.AddWithValue("@acode", crCode ?? "");
                            cmdCr.Parameters.AddWithValue("@aname", crName);
                            cmdCr.Parameters.AddWithValue("@cr", (double)a.DepreciationAmount);
                            cmdCr.Parameters.AddWithValue("@narr", $"{a.DepreciationMethod} {a.DepreciationRate}% on {a.AssetName}");
                            cmdCr.ExecuteNonQuery();
                        }

                        if (req.Overwrite)
                        {
                            using var del = conn.CreateCommand();
                            del.Transaction = tx;
                            del.CommandText = "DELETE FROM SocAssetDepreciationLog WHERE AssetId = @aid AND SocietyId = @sid AND FYId = @fy;";
                            del.Parameters.AddWithValue("@aid", a.AssetId);
                            del.Parameters.AddWithValue("@sid", req.SocietyId);
                            del.Parameters.AddWithValue("@fy", fyIdVal);
                            del.ExecuteNonQuery();
                        }

                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SocAssetDepreciationLog
                                (SocietyId, FYId, AssetId, GrossCost, OpeningWDV, AdditionsDuringYear,
                                 DepreciationRate, DepreciationMethod, DepreciationAmount, NetBookValue, VoucherNo, CalculatedAt, CalculatedBy)
                            VALUES
                                (@sid, @fy, @aid, @gross, @owdv, @add, @rate, @method, @dep, @nbv, @vno, datetime('now'), 'ADMIN');";
                        ins.Parameters.AddWithValue("@sid", req.SocietyId);
                        ins.Parameters.AddWithValue("@fy", fyIdVal);
                        ins.Parameters.AddWithValue("@aid", a.AssetId);
                        ins.Parameters.AddWithValue("@gross", a.TotalGrossCost);
                        ins.Parameters.AddWithValue("@owdv", a.OpeningWDV);
                        ins.Parameters.AddWithValue("@add", a.AdditionsDuringYear);
                        ins.Parameters.AddWithValue("@rate", a.DepreciationRate);
                        ins.Parameters.AddWithValue("@method", a.DepreciationMethod);
                        ins.Parameters.AddWithValue("@dep", a.DepreciationAmount);
                        ins.Parameters.AddWithValue("@nbv", a.NetBookValue);
                        ins.Parameters.AddWithValue("@vno", voucherNo);
                        ins.ExecuteNonQuery();

                        countPosted++;
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, req.SocietyId, resolvedFy, "MASTERS", "SocAssetDepreciationLog", resolvedFy, "CREATE");
                SqliteScopeHelper.NotifyCommitted(mgr, req.SocietyId, resolvedFy, "TRANSACTIONS", "SocVoucherHeader", voucherNo, "CREATE");
                return Ok(new { success = true, message = $"Posted JV {voucherNo} & logged depreciation for {countPosted} assets.", voucherNo, totalDepreciation = totalPosted, count = countPosted });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("calculate-net-balance")]
        public IActionResult CalculateNetBalance([FromBody] NetBalanceRequest req, [FromQuery] string? fyCode = null)
        {
            if (req == null || req.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, req.SocietyId, fyCode ?? req.FyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, req.SocietyId, resolvedFy, "ASSET_NET_BAL");
                var (assets, summary) = ComputeAssets(conn, req.SocietyId, null, resolvedFy);
                return Ok(new { success = true, data = assets, summary, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("report")]
        public IActionResult GetAssetReport([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? category = null, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ASSET_REPORT");
                var (assets, summary) = ComputeAssets(conn, societyId, category, resolvedFy);
                return Ok(new { success = true, data = assets, summary, count = assets.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("logs")]
        public IActionResult GetDepreciationLogs([FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ASSET_LOGS");
                EnsureDepLogVoucherColumn(conn, null);

                var list = new List<object>();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT l.LogId, l.AssetId, COALESCE(a.AssetName, ''), COALESCE(a.AssetCode, ''),
                           l.GrossCost, l.AdditionsDuringYear, l.DepreciationRate, l.DepreciationMethod,
                           l.DepreciationAmount, l.NetBookValue, COALESCE(l.VoucherNo, ''), l.CalculatedAt
                    FROM SocAssetDepreciationLog l
                    LEFT JOIN SocAsset a ON l.AssetId = a.AssetId
                    WHERE l.SocietyId = @sid
                    ORDER BY l.LogId DESC;";
                cmd.Parameters.AddWithValue("@sid", societyId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        logId = r.GetInt32(0),
                        assetId = r.GetInt32(1),
                        assetName = r.GetString(2),
                        assetCode = r.GetString(3),
                        period = resolvedFy,
                        grossCost = r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4)),
                        additionsDuringYear = r.IsDBNull(5) ? 0m : Convert.ToDecimal(r.GetValue(5)),
                        depreciationRate = r.IsDBNull(6) ? 0m : Convert.ToDecimal(r.GetValue(6)),
                        depreciationMethod = r.IsDBNull(7) ? "SLM" : r.GetString(7),
                        depreciationAmount = r.IsDBNull(8) ? 0m : Convert.ToDecimal(r.GetValue(8)),
                        netBookValue = r.IsDBNull(9) ? 0m : Convert.ToDecimal(r.GetValue(9)),
                        voucherNo = r.IsDBNull(10) ? "" : r.GetString(10),
                        calculatedAt = r.IsDBNull(11) ? "" : r.GetString(11)
                    });
                }
                return Ok(new { success = true, data = list, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static (DateTime FyStart, DateTime FyEnd) ParseFyDates(string fyCode)
        {
            var m = System.Text.RegularExpressions.Regex.Match(fyCode ?? "", @"(\d{4})");
            int startYear = m.Success ? int.Parse(m.Groups[1].Value) : DateTime.Today.Year;
            return (new DateTime(startYear, 4, 1), new DateTime(startYear + 1, 3, 31));
        }

        private static void EnsureDepLogVoucherColumn(SqliteConnection conn, SqliteTransaction? tx)
        {
            using var chk = conn.CreateCommand();
            if (tx != null) chk.Transaction = tx;
            chk.CommandText = "PRAGMA table_info(SocAssetDepreciationLog);";
            bool hasVno = false;
            using (var r = chk.ExecuteReader())
            {
                while (r.Read())
                {
                    if (string.Equals(r.GetString(1), "VoucherNo", StringComparison.OrdinalIgnoreCase))
                        hasVno = true;
                }
            }
            if (!hasVno)
            {
                using var alt = conn.CreateCommand();
                if (tx != null) alt.Transaction = tx;
                alt.CommandText = "ALTER TABLE SocAssetDepreciationLog ADD COLUMN VoucherNo TEXT;";
                alt.ExecuteNonQuery();
            }
        }

        private static void EnsureThreeTierAccounts(SqliteConnection conn, SqliteTransaction tx, AssetCreateModel m, string assetCode)
        {
            int groupId = 0;
            using (var gCmd = conn.CreateCommand())
            {
                gCmd.Transaction = tx;
                gCmd.CommandText = "SELECT GroupId FROM SocGroup WHERE GroupCode = 'AS-06' OR LOWER(GroupName) LIKE '%fixed asset%' ORDER BY GroupId LIMIT 1;";
                var res = gCmd.ExecuteScalar();
                if (res != null && res != DBNull.Value) groupId = Convert.ToInt32(res);
                else
                {
                    using var gFallback = conn.CreateCommand();
                    gFallback.Transaction = tx;
                    gFallback.CommandText = "SELECT GroupId FROM SocGroup ORDER BY GroupId LIMIT 1;";
                    var fRes = gFallback.ExecuteScalar();
                    if (fRes != null && fRes != DBNull.Value) groupId = Convert.ToInt32(fRes);
                }
            }
            if (groupId <= 0) return;

            int FindOrCreateAcc(string code, string name, string drCr, decimal opBal)
            {
                using (var f = conn.CreateCommand())
                {
                    f.Transaction = tx;
                    f.CommandText = "SELECT AccountId FROM SocAccount WHERE LOWER(AccountCode) = LOWER(@code) AND COALESCE(IsDeleted, 0) = 0 LIMIT 1;";
                    f.Parameters.AddWithValue("@code", code);
                    var existing = f.ExecuteScalar();
                    if (existing != null && existing != DBNull.Value) return Convert.ToInt32(existing);
                }
                using (var ins = conn.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = @"
                        INSERT INTO SocAccount
                            (AccountUid, GroupId, AccountCode, AccountName, AccountType, IsBankOrCash, IsActive, IsDeleted,
                             BalanceSheetName, OpeningBalance, DrCrNature, PrevYearBalance, PrevYearDrCr,
                             DepAnnualRate, DepHalfYearRate, IsDefaultAccount, UpdatedAtUtc)
                        VALUES
                            (@uid, @gid, @code, @name, 'Asset', 0, 1, 0,
                             @name, @op, @drcr, 0, @drcr,
                             @rate, @hrate, 0, datetime('now'));
                        SELECT last_insert_rowid();";
                    ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                    ins.Parameters.AddWithValue("@gid", groupId);
                    ins.Parameters.AddWithValue("@code", code);
                    ins.Parameters.AddWithValue("@name", name);
                    ins.Parameters.AddWithValue("@op", (double)opBal);
                    ins.Parameters.AddWithValue("@drcr", drCr);
                    ins.Parameters.AddWithValue("@rate", (double)m.DepreciationRate);
                    ins.Parameters.AddWithValue("@hrate", (double)m.HalfYearRate);
                    return Convert.ToInt32(ins.ExecuteScalar());
                }
            }

            var cleanCode = assetCode.Trim().ToUpperInvariant();
            var cleanName = m.AssetName.Trim();
            if (!m.MainAccountId.HasValue || m.MainAccountId.Value <= 0)
                m.MainAccountId = FindOrCreateAcc($"AST-{cleanCode}-M", cleanName, "Dr", m.OpeningCost);
            if (!m.AdditionsSubAccountId.HasValue || m.AdditionsSubAccountId.Value <= 0)
                m.AdditionsSubAccountId = FindOrCreateAcc($"AST-{cleanCode}-A", $"{cleanName} - Additions During Year", "Dr", 0m);
            if (!m.DepreciationSubAccountId.HasValue || m.DepreciationSubAccountId.Value <= 0)
                m.DepreciationSubAccountId = FindOrCreateAcc($"AST-{cleanCode}-D", $"{cleanName} - Depreciation During Year", "Cr", m.OpeningDepreciation);
        }

        private static List<object> LoadAssetLedgerTransactions(SqliteConnection conn, int societyId, AssetDepreciationItem item)
        {
            var txns = new List<object>();
            var accIds = new List<int>();
            if (item.MainAccountId > 0) accIds.Add(item.MainAccountId);
            if (item.AdditionsSubAccountId > 0) accIds.Add(item.AdditionsSubAccountId);
            if (item.DepreciationSubAccountId > 0) accIds.Add(item.DepreciationSubAccountId);
            if (accIds.Count == 0) return txns;

            using var cmd = conn.CreateCommand();
            var inClause = string.Join(",", accIds);
            cmd.CommandText = $@"
                SELECT d.AccountId, h.VoucherDate, h.VoucherNo, COALESCE(NULLIF(d.Narration, ''), h.Narration, h.VoucherType), d.Debit, d.Credit
                FROM SocVoucherDetail d
                JOIN SocVoucherHeader h ON d.VoucherId = h.VoucherId
                WHERE h.SocietyId = @sid AND COALESCE(h.IsDeleted, 0) = 0 AND d.AccountId IN ({inClause})
                ORDER BY h.VoucherDate, h.VoucherId, d.SrNo;";
            cmd.Parameters.AddWithValue("@sid", societyId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                txns.Add(new
                {
                    accountId = r.IsDBNull(0) ? 0 : r.GetInt32(0),
                    voucherDate = r.IsDBNull(1) ? "" : r.GetString(1),
                    voucherNo = r.IsDBNull(2) ? "" : r.GetString(2),
                    narration = r.IsDBNull(3) ? "" : r.GetString(3),
                    debit = r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4)),
                    credit = r.IsDBNull(5) ? 0m : Convert.ToDecimal(r.GetValue(5))
                });
            }
            return txns;
        }

        private static (List<AssetDepreciationItem> Assets, AssetSummary Summary) ComputeAssets(SqliteConnection conn, int societyId, string? categoryFilter, string resolvedFy, SqliteTransaction? tx = null)
        {
            var (_, fyEnd) = ParseFyDates(resolvedFy);
            var halfYearCutoff = fyEnd.AddDays(-180);

            var postedAssetIds = new HashSet<int>();
            using (var pCmd = conn.CreateCommand())
            {
                if (tx != null) pCmd.Transaction = tx;
                pCmd.CommandText = "SELECT DISTINCT AssetId FROM SocAssetDepreciationLog WHERE SocietyId = @sid;";
                pCmd.Parameters.AddWithValue("@sid", societyId);
                using var pr = pCmd.ExecuteReader();
                while (pr.Read()) postedAssetIds.Add(pr.GetInt32(0));
            }

            var additionsByAccId = new Dictionary<int, decimal>();
            using (var aCmd = conn.CreateCommand())
            {
                if (tx != null) aCmd.Transaction = tx;
                aCmd.CommandText = @"
                    SELECT d.AccountId, SUM(COALESCE(d.Debit, 0) - COALESCE(d.Credit, 0))
                    FROM SocVoucherDetail d
                    JOIN SocVoucherHeader h ON d.VoucherId = h.VoucherId
                    WHERE h.SocietyId = @sid AND COALESCE(h.IsDeleted, 0) = 0 AND d.AccountId IS NOT NULL
                    GROUP BY d.AccountId;";
                aCmd.Parameters.AddWithValue("@sid", societyId);
                using var ar = aCmd.ExecuteReader();
                while (ar.Read())
                {
                    additionsByAccId[ar.GetInt32(0)] = Math.Max(0m, ar.IsDBNull(1) ? 0m : Convert.ToDecimal(ar.GetValue(1)));
                }
            }

            var items = new List<AssetDepreciationItem>();
            using var cmd = conn.CreateCommand();
            if (tx != null) cmd.Transaction = tx;
            var catClause = string.IsNullOrWhiteSpace(categoryFilter) ? "" : "AND LOWER(a.AssetCategory) = LOWER(@cat)";
            cmd.CommandText = $@"
                SELECT a.AssetId, a.SocietyId, a.AssetCode, a.AssetName, a.AssetCategory, a.PurchaseDate,
                       a.DepreciationMethod, a.DepreciationRate, a.HalfYearRate, a.UsefulLifeYears,
                       a.OpeningCost, a.OpeningDepreciation,
                       COALESCE(a.MainAccountId, 0), COALESCE(a.AdditionsSubAccountId, 0), COALESCE(a.DepreciationSubAccountId, 0),
                       COALESCE(ma.AccountCode, ''), COALESCE(ma.AccountName, ''),
                       COALESCE(aa.AccountCode, ''), COALESCE(aa.AccountName, ''),
                       COALESCE(da.AccountCode, ''), COALESCE(da.AccountName, ''),
                       COALESCE(a.Remarks, '')
                FROM SocAsset a
                LEFT JOIN SocAccount ma ON a.MainAccountId = ma.AccountId
                LEFT JOIN SocAccount aa ON a.AdditionsSubAccountId = aa.AccountId
                LEFT JOIN SocAccount da ON a.DepreciationSubAccountId = da.AccountId
                WHERE a.SocietyId = @sid AND a.IsDeleted = 0 {catClause}
                ORDER BY a.AssetCategory, a.AssetName;";
            cmd.Parameters.AddWithValue("@sid", societyId);
            if (!string.IsNullOrWhiteSpace(categoryFilter)) cmd.Parameters.AddWithValue("@cat", categoryFilter.Trim());

            decimal gOpCost = 0m, gOpDep = 0m, gAdd = 0m, gDep = 0m, gNet = 0m;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var assetId = r.GetInt32(0);
                var opCost = r.IsDBNull(10) ? 0m : Convert.ToDecimal(r.GetValue(10));
                var opDep = r.IsDBNull(11) ? 0m : Convert.ToDecimal(r.GetValue(11));
                var rate = r.IsDBNull(7) ? 0m : Convert.ToDecimal(r.GetValue(7));
                var hRate = r.IsDBNull(8) ? 0m : Convert.ToDecimal(r.GetValue(8));
                var method = r.IsDBNull(6) ? "SLM" : r.GetString(6);
                var addAccId = r.GetInt32(13);

                DateTime? pd = null;
                if (!r.IsDBNull(5) && DateTime.TryParse(r.GetString(5), out var dt)) pd = dt;

                decimal additions = addAccId > 0 && additionsByAccId.TryGetValue(addAccId, out var addSum) ? addSum : 0m;
                decimal totalGross = opCost + additions;
                decimal opWdv = Math.Max(0m, opCost - opDep);

                // 180-day pro-rata rule: if purchased < 180 days before FY end, apply HalfYearRate (or rate/2)
                decimal effectiveRate = rate;
                if (pd.HasValue && pd.Value > halfYearCutoff && pd.Value <= fyEnd)
                    effectiveRate = hRate > 0 ? hRate : (rate / 2m);

                var depBase = string.Equals(method, "WDV", StringComparison.OrdinalIgnoreCase)
                    ? (opWdv + additions)
                    : totalGross;
                var depAmt = Math.Round(depBase * effectiveRate / 100m, 2);
                var maxDep = Math.Max(0m, totalGross - opDep);
                depAmt = Math.Min(depAmt, maxDep);
                var nbv = Math.Max(0m, totalGross - (opDep + depAmt));

                items.Add(new AssetDepreciationItem
                {
                    AssetId = assetId,
                    SocietyId = r.GetInt32(1),
                    AssetCode = r.IsDBNull(2) ? "" : r.GetString(2),
                    AssetName = r.IsDBNull(3) ? "" : r.GetString(3),
                    AssetCategory = r.IsDBNull(4) ? "" : r.GetString(4),
                    PurchaseDate = pd,
                    DepreciationMethod = method,
                    DepreciationRate = rate,
                    HalfYearRate = hRate,
                    UsefulLifeYears = r.IsDBNull(9) ? 0 : r.GetInt32(9),
                    OpeningCost = opCost,
                    OpeningDepreciation = opDep,
                    OpeningWDV = opWdv,
                    AdditionsDuringYear = additions,
                    DepreciationAmount = depAmt,
                    DepreciationDuringYear = depAmt,
                    TotalGrossCost = totalGross,
                    TotalAccumulatedDep = opDep + depAmt,
                    NetBookValue = nbv,
                    IsDepreciationPosted = postedAssetIds.Contains(assetId),
                    Remarks = r.IsDBNull(21) ? "" : r.GetString(21),
                    MainAccountId = r.GetInt32(12),
                    AdditionsSubAccountId = addAccId,
                    DepreciationSubAccountId = r.GetInt32(14),
                    MainAccCode = r.GetString(15),
                    MainAccName = r.GetString(16),
                    AddAccCode = r.GetString(17),
                    AddAccName = r.GetString(18),
                    DepAccCode = r.GetString(19),
                    DepAccName = r.GetString(20)
                });

                gOpCost += opCost;
                gOpDep += opDep;
                gAdd += additions;
                gDep += depAmt;
                gNet += nbv;
            }

            return (items, new AssetSummary
            {
                TotalAssets = items.Count,
                TotalOpeningCost = gOpCost,
                TotalOpeningDep = gOpDep,
                TotalOpeningWDV = gOpCost - gOpDep,
                TotalAdditions = gAdd,
                TotalDepreciation = gDep,
                TotalNetBookValue = gNet
            });
        }

        private static void AddAssetParams(SqliteCommand cmd, AssetCreateModel m, string? code)
        {
            cmd.Parameters.AddWithValue("@sid", m.SocietyId);
            cmd.Parameters.AddWithValue("@code", (object?)code ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@name", m.AssetName.Trim());
            cmd.Parameters.AddWithValue("@cat", string.IsNullOrWhiteSpace(m.AssetCategory) ? "Computer & Equipment" : m.AssetCategory.Trim());
            cmd.Parameters.AddWithValue("@pdate", m.PurchaseDate.HasValue ? m.PurchaseDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@method", string.IsNullOrWhiteSpace(m.DepreciationMethod) ? "SLM" : m.DepreciationMethod.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("@rate", m.DepreciationRate);
            cmd.Parameters.AddWithValue("@hrate", m.HalfYearRate);
            cmd.Parameters.AddWithValue("@life", m.UsefulLifeYears);
            cmd.Parameters.AddWithValue("@opCost", m.OpeningCost);
            cmd.Parameters.AddWithValue("@opDep", m.OpeningDepreciation);
            cmd.Parameters.AddWithValue("@mainAcc", m.MainAccountId.HasValue ? (object)m.MainAccountId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@addAcc", m.AdditionsSubAccountId.HasValue ? (object)m.AdditionsSubAccountId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@depAcc", m.DepreciationSubAccountId.HasValue ? (object)m.DepreciationSubAccountId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@rem", (object?)m.Remarks ?? DBNull.Value);
        }
    }

    public class AssetCreateModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public string? AssetCode { get; set; }
        public string AssetName { get; set; } = "";
        public string AssetCategory { get; set; } = "Computer & Equipment";
        public DateTime? PurchaseDate { get; set; }
        public string DepreciationMethod { get; set; } = "SLM";
        public decimal DepreciationRate { get; set; } = 0m;
        public decimal HalfYearRate { get; set; } = 0m;
        public int UsefulLifeYears { get; set; } = 0;
        public decimal OpeningCost { get; set; } = 0m;
        public decimal OpeningDepreciation { get; set; } = 0m;
        public int? MainAccountId { get; set; }
        public int? AdditionsSubAccountId { get; set; }
        public int? DepreciationSubAccountId { get; set; }
        public string? Remarks { get; set; }
    }

    public class DepreciationCalculationRequest
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; } = 0;
        public DateTime? PeriodTo { get; set; }
    }

    public class DepreciationPostRequest
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; } = 0;
        public DateTime? VoucherDate { get; set; }
        public bool Overwrite { get; set; } = false;
    }

    public class NetBalanceRequest
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; } = 0;
        public DateTime? AsOnDate { get; set; }
    }

    public class AssetDepreciationItem
    {
        public int AssetId { get; set; }
        public int SocietyId { get; set; }
        public string AssetCode { get; set; } = "";
        public string AssetName { get; set; } = "";
        public string AssetCategory { get; set; } = "";
        public DateTime? PurchaseDate { get; set; }
        public string DepreciationMethod { get; set; } = "SLM";
        public decimal DepreciationRate { get; set; } = 0m;
        public decimal HalfYearRate { get; set; } = 0m;
        public int UsefulLifeYears { get; set; } = 0;
        public decimal OpeningCost { get; set; } = 0m;
        public decimal OpeningDepreciation { get; set; } = 0m;
        public decimal OpeningWDV { get; set; } = 0m;
        public decimal AdditionsDuringYear { get; set; } = 0m;
        public decimal DepreciationAmount { get; set; } = 0m;
        public decimal DepreciationDuringYear { get; set; } = 0m;
        public decimal TotalGrossCost { get; set; } = 0m;
        public decimal TotalAccumulatedDep { get; set; } = 0m;
        public decimal NetBookValue { get; set; } = 0m;
        public bool IsDepreciationPosted { get; set; }
        public string Remarks { get; set; } = "";
        public List<object> LedgerTransactions { get; set; } = new();
        public int MainAccountId { get; set; }
        public string MainAccCode { get; set; } = "";
        public string MainAccName { get; set; } = "";
        public int AdditionsSubAccountId { get; set; }
        public string AddAccCode { get; set; } = "";
        public string AddAccName { get; set; } = "";
        public int DepreciationSubAccountId { get; set; }
        public string DepAccCode { get; set; } = "";
        public string DepAccName { get; set; } = "";
    }

    public class AssetSummary
    {
        public int TotalAssets { get; set; }
        public decimal TotalOpeningCost { get; set; }
        public decimal TotalOpeningDep { get; set; }
        public decimal TotalOpeningWDV { get; set; }
        public decimal TotalAdditions { get; set; }
        public decimal TotalDepreciation { get; set; }
        public decimal TotalNetBookValue { get; set; }
    }
}
