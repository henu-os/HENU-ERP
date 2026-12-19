// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — FinancialYearController (3-Tier SQLite)
// GET    /api/financial-years?societyId=X   → list FYs for society
// GET    /api/financial-years/{id}          → get single FY
// POST   /api/financial-years               → create FY
// PUT    /api/financial-years/{id}          → update FY
// DELETE /api/financial-years/{id}          → delete FY (if no txns)
// POST   /api/financial-years/{id}/close    → close FY
// ═══════════════════════════════════════════════════════════

using System.Data.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/financial-years")]
    [AllowAnonymous]
    public class FinancialYearController : ControllerBase
    {
        // ── GET /api/financial-years?societyId=X ─────────
        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll([FromQuery] int societyId)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedSocId = SqliteScopeHelper.ResolveSocietyId(mgr, societyId);
                if (mgr.Registry.GetSociety(resolvedSocId) == null)
                    return Ok(new { success = true, data = new List<object>(), count = 0 });

                using var sConn = SqliteScopeHelper.OpenSociety(mgr, resolvedSocId, "FY_LIST");
                using var cmd = sConn.CreateCommand();
                cmd.CommandText = @"
                    SELECT FYId, @sid AS SocietyId, FYCode, FYLabel, FYStart, FYEnd, IsActive, IsClosed
                    FROM FinancialYearIndex
                    ORDER BY FYStart DESC;";
                cmd.Parameters.AddWithValue("@sid", resolvedSocId);

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(MapFY(r));

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/financial-years/{id} ────────────────
        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId = 0)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var targetSocId = ResolveSocietyForFyId(mgr, societyId, id);
                if (targetSocId <= 0)
                    return NotFound(new { success = false, message = "Financial year not found." });

                using var sConn = SqliteScopeHelper.OpenSociety(mgr, targetSocId, "FY_GET");
                using var cmd = sConn.CreateCommand();
                cmd.CommandText = @"
                    SELECT FYId, @sid AS SocietyId, FYCode, FYLabel, FYStart, FYEnd, IsActive, IsClosed
                    FROM FinancialYearIndex
                    WHERE FYId = @id
                    LIMIT 1;";
                cmd.Parameters.AddWithValue("@sid", targetSocId);
                cmd.Parameters.AddWithValue("@id", id);

                using var r = cmd.ExecuteReader();
                if (!r.Read())
                    return NotFound(new { success = false, message = "Financial year not found." });

                return Ok(new { success = true, data = MapFY(r) });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/financial-years ─────────────────────
        [HttpPost]
        [AllowAnonymous]
        public IActionResult Create([FromBody] FYModel model)
        {
            if (model == null)
                return BadRequest(new { success = false, message = "Invalid request payload." });

            if (model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.FYLabel))
                return BadRequest(new { success = false, message = "SocietyId and FYLabel are required." });

            DateTime startDt = ParseDate(model.FYStart, new DateTime(2026, 4, 1));
            DateTime endDt = ParseDate(model.FYEnd, new DateTime(2027, 3, 31));

            if (startDt >= endDt)
                return BadRequest(new { success = false, message = "FY End date must be after FY Start date." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedSocId = SqliteScopeHelper.ResolveSocietyId(mgr, model.SocietyId);
                if (mgr.Registry.GetSociety(resolvedSocId) == null)
                    return BadRequest(new { success = false, message = $"Selected society (ID: {model.SocietyId}) does not exist." });

                var labelTrim = model.FYLabel.Trim();
                var fyCode = DatabasePathResolver.NormalizeFyCode($"{startDt:yyyy}_{endDt:yy}");

                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, resolvedSocId, "FY_CREATE_CHECK"))
                using (var checkDup = sConn.CreateCommand())
                {
                    checkDup.CommandText = @"
                        SELECT COUNT(*) FROM FinancialYearIndex
                        WHERE UPPER(FYLabel) = @label
                           OR UPPER(FYCode) = @code
                           OR (FYStart = @start AND FYEnd = @end);";
                    checkDup.Parameters.AddWithValue("@label", labelTrim.ToUpperInvariant());
                    checkDup.Parameters.AddWithValue("@code", fyCode.ToUpperInvariant());
                    checkDup.Parameters.AddWithValue("@start", startDt.ToString("yyyy-MM-dd"));
                    checkDup.Parameters.AddWithValue("@end", endDt.ToString("yyyy-MM-dd"));

                    var dupCount = Convert.ToInt64(checkDup.ExecuteScalar() ?? 0L);
                    if (dupCount > 0)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = "This financial year already exists for the selected society."
                        });
                    }
                }

                var created = mgr.CreateFinancialYearDatabase(
                    resolvedSocId, fyCode, labelTrim,
                    startDt.ToString("yyyy-MM-dd"), endDt.ToString("yyyy-MM-dd"),
                    setActive: model.IsActive);

                try
                {
                    using var fyConn = SqliteScopeHelper.OpenFy(mgr, resolvedSocId, created.NormalizedFyCode, "FY_SEED_DEFAULTS");
                    GroupController.EnsureDefaultGroups(fyConn);
                    AccountController.EnsureDefaultAccounts(fyConn);
                    BillTypeController.EnsureDefaultBillTypes(fyConn);
                }
                catch (Exception seedEx)
                {
                    Console.WriteLine($"[FinancialYearController] Default seed warning for '{created.NormalizedFyCode}': {seedEx.Message}");
                }

                int newId = 0;
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, resolvedSocId, "FY_CREATE_READ"))
                using (var idCmd = sConn.CreateCommand())
                {
                    idCmd.CommandText = "SELECT FYId FROM FinancialYearIndex WHERE FYCode = @code LIMIT 1;";
                    idCmd.Parameters.AddWithValue("@code", created.NormalizedFyCode);
                    var res = idCmd.ExecuteScalar();
                    if (res != null && res != DBNull.Value) newId = Convert.ToInt32(res);
                }

                SqliteScopeHelper.NotifyCommitted(mgr, resolvedSocId, created.NormalizedFyCode, "SOCIETY_CORE", "FinancialYearIndex", newId.ToString(), "CREATE");

                return Ok(new
                {
                    success = true,
                    message = "Financial year created and local storage initialized successfully.",
                    fYId = newId,
                    storageInitialized = true,
                    data = new
                    {
                        fYId = newId,
                        societyId = resolvedSocId,
                        fYLabel = labelTrim,
                        fYCode = created.NormalizedFyCode,
                        fYStart = startDt.ToString("yyyy-MM-dd"),
                        fYEnd = endDt.ToString("yyyy-MM-dd"),
                        storagePath = created.RelativeDbPath,
                        isActive = model.IsActive,
                        isClosed = false
                    }
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── PUT /api/financial-years/{id} ────────────────
        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] FYModel model, [FromQuery] int societyId = 0)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var targetSocId = ResolveSocietyForFyId(mgr, societyId > 0 ? societyId : model.SocietyId, id);
                if (targetSocId <= 0)
                    return NotFound(new { success = false, message = "Financial year not found or is closed." });

                DateTime startDt = ParseDate(model.FYStart, new DateTime(2026, 4, 1));
                DateTime endDt = ParseDate(model.FYEnd, new DateTime(2027, 3, 31));

                using var sConn = SqliteScopeHelper.OpenSociety(mgr, targetSocId, "FY_UPDATE");
                using var cmd = sConn.CreateCommand();
                cmd.CommandText = @"
                    UPDATE FinancialYearIndex
                    SET FYLabel  = @label,
                        FYStart  = @start,
                        FYEnd    = @end,
                        IsActive = @active
                    WHERE FYId = @id AND COALESCE(IsClosed, 0) = 0;";
                cmd.Parameters.AddWithValue("@label", model.FYLabel?.Trim() ?? "");
                cmd.Parameters.AddWithValue("@start", startDt.ToString("yyyy-MM-dd"));
                cmd.Parameters.AddWithValue("@end", endDt.ToString("yyyy-MM-dd"));
                cmd.Parameters.AddWithValue("@active", model.IsActive ? 1 : 0);
                cmd.Parameters.AddWithValue("@id", id);

                var rows = cmd.ExecuteNonQuery();
                if (rows == 0)
                    return NotFound(new { success = false, message = "Financial year not found or is closed." });

                SqliteScopeHelper.NotifyCommitted(mgr, targetSocId, null, "SOCIETY_CORE", "FinancialYearIndex", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Financial year updated." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── DELETE /api/financial-years/{id} ─────────────
        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 0)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var targetSocId = ResolveSocietyForFyId(mgr, societyId, id);
                if (targetSocId <= 0)
                    return NotFound(new { success = false, message = "Financial year not found or is closed." });

                string? fyCode = null;
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, targetSocId, "FY_DELETE_CHECK"))
                using (var fCmd = sConn.CreateCommand())
                {
                    fCmd.CommandText = "SELECT FYCode FROM FinancialYearIndex WHERE FYId = @id AND COALESCE(IsClosed, 0) = 0 LIMIT 1;";
                    fCmd.Parameters.AddWithValue("@id", id);
                    fyCode = fCmd.ExecuteScalar()?.ToString();
                }

                if (string.IsNullOrWhiteSpace(fyCode))
                    return NotFound(new { success = false, message = "Financial year not found or is closed." });

                try
                {
                    using var fyConn = SqliteScopeHelper.OpenFy(mgr, targetSocId, fyCode, "FY_DELETE_TX_CHECK");
                    using var checkCmd = fyConn.CreateCommand();
                    checkCmd.CommandText = "SELECT COUNT(*) FROM SocVoucherHeader WHERE UPPER(COALESCE(Status, '')) != 'DELETED';";
                    var count = Convert.ToInt64(checkCmd.ExecuteScalar() ?? 0L);
                    if (count > 0)
                        return Conflict(new
                        {
                            success = false,
                            message = $"Cannot delete: {count} transactions exist for this financial year."
                        });
                }
                catch { }

                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, targetSocId, "FY_DELETE"))
                using (var delCmd = sConn.CreateCommand())
                {
                    delCmd.CommandText = "DELETE FROM FinancialYearIndex WHERE FYId = @id AND COALESCE(IsClosed, 0) = 0;";
                    delCmd.Parameters.AddWithValue("@id", id);
                    var rows = delCmd.ExecuteNonQuery();
                    if (rows == 0)
                        return NotFound(new { success = false, message = "Financial year not found or is closed." });
                }

                return Ok(new { success = true, message = "Financial year deleted." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/financial-years/{id}/close ─────────
        [HttpPost("{id:int}/close")]
        public IActionResult Close(int id, [FromQuery] int societyId = 0)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var targetSocId = ResolveSocietyForFyId(mgr, societyId, id);
                if (targetSocId <= 0)
                    return NotFound(new { success = false, message = "Financial year not found." });

                using var sConn = SqliteScopeHelper.OpenSociety(mgr, targetSocId, "FY_CLOSE");
                using var cmd = sConn.CreateCommand();
                cmd.CommandText = @"
                    UPDATE FinancialYearIndex
                    SET IsClosed = 1, IsActive = 0
                    WHERE FYId = @id;";
                cmd.Parameters.AddWithValue("@id", id);

                var rows = cmd.ExecuteNonQuery();
                if (rows == 0)
                    return NotFound(new { success = false, message = "Financial year not found." });

                SqliteScopeHelper.NotifyCommitted(mgr, targetSocId, null, "SOCIETY_CORE", "FinancialYearIndex", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Financial year closed successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static int ResolveSocietyForFyId(DatabaseManager mgr, int societyId, int fyId)
        {
            if (societyId > 0)
                return SqliteScopeHelper.ResolveSocietyId(mgr, societyId);

            foreach (var soc in mgr.Registry.ListSocieties())
            {
                try
                {
                    using var sConn = SqliteScopeHelper.OpenSociety(mgr, soc.SocietyId, "FY_RESOLVE_SOC");
                    using var cmd = sConn.CreateCommand();
                    cmd.CommandText = "SELECT 1 FROM FinancialYearIndex WHERE FYId = @id LIMIT 1;";
                    cmd.Parameters.AddWithValue("@id", fyId);
                    if (cmd.ExecuteScalar() != null)
                        return soc.SocietyId;
                }
                catch { }
            }
            return 0;
        }

        private static DateTime ParseDate(object? raw, DateTime fallback)
        {
            if (raw is DateTime dt) return dt;
            if (raw != null && DateTime.TryParse(raw.ToString(), out var parsed)) return parsed;
            return fallback;
        }

        private static object MapFY(DbDataReader r)
        {
            var rawStart = r["FYStart"];
            var rawEnd = r["FYEnd"];
            string? fYStart = rawStart != DBNull.Value && rawStart != null
                ? (rawStart is DateTime dtS ? dtS.ToString("yyyy-MM-dd") : rawStart.ToString())
                : null;
            string? fYEnd = rawEnd != DBNull.Value && rawEnd != null
                ? (rawEnd is DateTime dtE ? dtE.ToString("yyyy-MM-dd") : rawEnd.ToString())
                : null;

            var rawActive = r["IsActive"];
            bool isActive = rawActive is bool bActive ? bActive : (rawActive != null && rawActive != DBNull.Value && Convert.ToInt32(rawActive) == 1);

            var rawClosed = r["IsClosed"];
            bool isClosed = rawClosed is bool bClosed ? bClosed : (rawClosed != null && rawClosed != DBNull.Value && Convert.ToInt32(rawClosed) == 1);

            string? fyCode = null;
            try { fyCode = r["FYCode"]?.ToString(); } catch { }

            return new
            {
                fYId = Convert.ToInt32(r["FYId"]),
                societyId = Convert.ToInt32(r["SocietyId"]),
                fYCode = fyCode,
                fYLabel = r["FYLabel"]?.ToString() ?? "",
                fYStart,
                fYEnd,
                isActive,
                isClosed
            };
        }
    }

    // ── FY Model ──────────────────────────────────────────
    public class FYModel
    {
        public int SocietyId { get; set; }
        public string FYLabel { get; set; } = "";
        public object? FYStart { get; set; }
        public object? FYEnd { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
