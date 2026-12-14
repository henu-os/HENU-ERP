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
                var (assets, summary) = ComputeAssets(conn, societyId, null);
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
                var (assets, _) = ComputeAssets(conn, societyId, null);
                var item = assets.FirstOrDefault(a => a.AssetId == id);
                if (item == null) return NotFound(new { success = false, message = "Asset not found." });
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
                using (var cmd = conn.CreateCommand())
                {
                    var code = string.IsNullOrWhiteSpace(model.AssetCode)
                        ? $"FA-{DateTime.UtcNow:yyyyMMddHHmmss}"
                        : model.AssetCode.Trim();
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
                using (var cmd = conn.CreateCommand())
                {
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
                var (assets, summary) = ComputeAssets(conn, req.SocietyId, null);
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

                using (var conn = SqliteScopeHelper.OpenFy(mgr, req.SocietyId, resolvedFy, "ASSET_POST_DEP"))
                using (var tx = conn.BeginTransaction())
                {
                    var (assets, _) = ComputeAssets(conn, req.SocietyId, null, tx);
                    foreach (var a in assets)
                    {
                        if (a.DepreciationAmount <= 0) continue;
                        if (req.Overwrite)
                        {
                            using var del = conn.CreateCommand();
                            del.Transaction = tx;
                            del.CommandText = "DELETE FROM SocAssetDepreciationLog WHERE AssetId = @aid AND SocietyId = @sid AND FYId = @fy;";
                            del.Parameters.AddWithValue("@aid", a.AssetId);
                            del.Parameters.AddWithValue("@sid", req.SocietyId);
                            del.Parameters.AddWithValue("@fy", req.FYId <= 0 ? 1 : req.FYId);
                            del.ExecuteNonQuery();
                        }

                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SocAssetDepreciationLog
                                (SocietyId, FYId, AssetId, GrossCost, OpeningWDV, AdditionsDuringYear,
                                 DepreciationRate, DepreciationMethod, DepreciationAmount, NetBookValue, CalculatedAt, CalculatedBy)
                            VALUES
                                (@sid, @fy, @aid, @gross, @owdv, @add, @rate, @method, @dep, @nbv, datetime('now'), 'ADMIN');";
                        ins.Parameters.AddWithValue("@sid", req.SocietyId);
                        ins.Parameters.AddWithValue("@fy", req.FYId <= 0 ? 1 : req.FYId);
                        ins.Parameters.AddWithValue("@aid", a.AssetId);
                        ins.Parameters.AddWithValue("@gross", a.TotalGrossCost);
                        ins.Parameters.AddWithValue("@owdv", a.OpeningWDV);
                        ins.Parameters.AddWithValue("@add", a.AdditionsDuringYear);
                        ins.Parameters.AddWithValue("@rate", a.DepreciationRate);
                        ins.Parameters.AddWithValue("@method", a.DepreciationMethod);
                        ins.Parameters.AddWithValue("@dep", a.DepreciationAmount);
                        ins.Parameters.AddWithValue("@nbv", a.NetBookValue);
                        ins.ExecuteNonQuery();

                        totalPosted += a.DepreciationAmount;
                        countPosted++;
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, req.SocietyId, resolvedFy, "MASTERS", "SocAssetDepreciationLog", resolvedFy, "CREATE");
                return Ok(new { success = true, message = $"Logged depreciation for {countPosted} assets.", totalDepreciation = totalPosted, count = countPosted });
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
                var (assets, summary) = ComputeAssets(conn, req.SocietyId, null);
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
                var (assets, summary) = ComputeAssets(conn, societyId, category);
                return Ok(new { success = true, data = assets, summary, count = assets.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static (List<AssetDepreciationItem> Assets, AssetSummary Summary) ComputeAssets(SqliteConnection conn, int societyId, string? categoryFilter, SqliteTransaction? tx = null)
        {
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
                       COALESCE(da.AccountCode, ''), COALESCE(da.AccountName, '')
                FROM SocAsset a
                LEFT JOIN SocAccount ma ON a.MainAccountId = ma.AccountId
                LEFT JOIN SocAccount aa ON a.AdditionsSubAccountId = aa.AccountId
                LEFT JOIN SocAccount da ON a.DepreciationSubAccountId = da.AccountId
                WHERE a.SocietyId = @sid AND a.IsDeleted = 0 {catClause}
                ORDER BY a.AssetCategory, a.AssetName;";
            cmd.Parameters.AddWithValue("@sid", societyId);
            if (!string.IsNullOrWhiteSpace(categoryFilter)) cmd.Parameters.AddWithValue("@cat", categoryFilter.Trim());

            decimal gOpCost = 0m, gOpDep = 0m, gDep = 0m, gNet = 0m;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var opCost = r.IsDBNull(10) ? 0m : Convert.ToDecimal(r.GetValue(10));
                var opDep = r.IsDBNull(11) ? 0m : Convert.ToDecimal(r.GetValue(11));
                var rate = r.IsDBNull(7) ? 0m : Convert.ToDecimal(r.GetValue(7));
                var method = r.IsDBNull(6) ? "SLM" : r.GetString(6);
                var opWdv = Math.Max(0m, opCost - opDep);
                var depBase = string.Equals(method, "WDV", StringComparison.OrdinalIgnoreCase) ? opWdv : opCost;
                var depAmt = Math.Round(depBase * rate / 100m, 2);
                depAmt = Math.Min(depAmt, opWdv);
                var nbv = opWdv - depAmt;

                DateTime? pd = null;
                if (!r.IsDBNull(5) && DateTime.TryParse(r.GetString(5), out var dt)) pd = dt;

                items.Add(new AssetDepreciationItem
                {
                    AssetId = r.GetInt32(0),
                    SocietyId = r.GetInt32(1),
                    AssetCode = r.IsDBNull(2) ? "" : r.GetString(2),
                    AssetName = r.IsDBNull(3) ? "" : r.GetString(3),
                    AssetCategory = r.IsDBNull(4) ? "" : r.GetString(4),
                    PurchaseDate = pd,
                    DepreciationMethod = method,
                    DepreciationRate = rate,
                    HalfYearRate = r.IsDBNull(8) ? 0m : Convert.ToDecimal(r.GetValue(8)),
                    UsefulLifeYears = r.IsDBNull(9) ? 0 : r.GetInt32(9),
                    OpeningCost = opCost,
                    OpeningDepreciation = opDep,
                    OpeningWDV = opWdv,
                    AdditionsDuringYear = 0m,
                    DepreciationAmount = depAmt,
                    TotalGrossCost = opCost,
                    TotalAccumulatedDep = opDep + depAmt,
                    NetBookValue = nbv,
                    MainAccountId = r.GetInt32(12),
                    AdditionsSubAccountId = r.GetInt32(13),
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
                gDep += depAmt;
                gNet += nbv;
            }

            return (items, new AssetSummary
            {
                TotalAssets = items.Count,
                TotalOpeningCost = gOpCost,
                TotalOpeningDep = gOpDep,
                TotalOpeningWDV = gOpCost - gOpDep,
                TotalAdditions = 0m,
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
        public decimal TotalGrossCost { get; set; } = 0m;
        public decimal TotalAccumulatedDep { get; set; } = 0m;
        public decimal NetBookValue { get; set; } = 0m;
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
