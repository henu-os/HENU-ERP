// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — GstMasterController (SQLite Society Core)
// Settings for GST Master Configuration (reads/writes SocietyCore SocConfig + SocietyInfo)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/gst-master")]
    [AllowAnonymous]
    public class GstMasterController : ControllerBase
    {
        private static string GetCfg(SqliteConnection conn, string key, string def = "")
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ConfigValue FROM SocConfig WHERE ConfigKey = @k LIMIT 1;";
            cmd.Parameters.AddWithValue("@k", key);
            var val = cmd.ExecuteScalar();
            return val == null || val == DBNull.Value ? def : val.ToString() ?? def;
        }

        private static void SetCfg(SqliteConnection conn, SqliteTransaction tx, string key, string value)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocConfig (ConfigKey, ConfigValue, UpdatedAtUtc)
                VALUES (@k, @v, datetime('now'))
                ON CONFLICT(ConfigKey) DO UPDATE SET
                    ConfigValue = excluded.ConfigValue,
                    UpdatedAtUtc = datetime('now');";
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@v", value ?? "");
            cmd.ExecuteNonQuery();
        }

        [HttpGet("settings")]
        public IActionResult GetSettings([FromQuery] int societyId = 1)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                using var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "GST_MASTER_GET");

                string societyName = "";
                string gstNo = "";
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SocietyName, COALESCE(GstNo, '') FROM SocietyInfo LIMIT 1;";
                    using var r = cmd.ExecuteReader();
                    if (!r.Read())
                        return NotFound(new { success = false, message = "Society not found." });
                    societyName = r.IsDBNull(0) ? "" : r.GetString(0);
                    gstNo = r.IsDBNull(1) ? "" : r.GetString(1);
                }

                var gstAppStr = GetCfg(conn, "GST.Applicable", !string.IsNullOrWhiteSpace(gstNo) ? "true" : "false");
                bool gstApp = gstAppStr.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                              gstAppStr.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                              gstAppStr.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                              gstAppStr.Equals("y", StringComparison.OrdinalIgnoreCase);

                var cfgGstNo = GetCfg(conn, "GST.Number", gstNo);
                decimal cgstPct = decimal.TryParse(GetCfg(conn, "GST.CGSTPct", "9"), out var c) ? c : 9m;
                decimal sgstPct = decimal.TryParse(GetCfg(conn, "GST.SGSTPct", "9"), out var s) ? s : 9m;
                decimal exemptLimit = decimal.TryParse(GetCfg(conn, "GST.ExemptLimit", "7500"), out var e) ? e : 7500m;

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        societyId,
                        societyName,
                        gstApplicable = gstApp,
                        gstNumber = string.IsNullOrWhiteSpace(cfgGstNo) ? gstNo : cfgGstNo,
                        hsnCode = GetCfg(conn, "GST.HSNCode", ""),
                        cgstCode = GetCfg(conn, "GST.CGSTCode", "LIA-1032"),
                        sgstCode = GetCfg(conn, "GST.SGSTCode", "LIA-1033"),
                        cgstPct,
                        sgstPct,
                        intDuesGST = GetCfg(conn, "GST.IntDuesGST", "No"),
                        exemptLimit,
                        exemptAmount = exemptLimit
                    }
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("settings")]
        public IActionResult SaveSettings([FromBody] GstMasterSettingsModel model)
        {
            if (model == null)
                return BadRequest(new { success = false, message = "Invalid payload." });
            int sid = model.SocietyId > 0 ? model.SocietyId : 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                using (var conn = SqliteScopeHelper.OpenSociety(mgr, sid, "GST_MASTER_SAVE"))
                using (var tx = conn.BeginTransaction())
                {
                    SetCfg(conn, tx, "GST.Applicable", model.GSTApplicable ? "true" : "false");
                    SetCfg(conn, tx, "GST.Number", model.GSTNumber ?? "");
                    SetCfg(conn, tx, "GST.CGSTCode", model.CGSTCode ?? "LIA-1032");
                    SetCfg(conn, tx, "GST.SGSTCode", model.SGSTCode ?? "LIA-1033");
                    SetCfg(conn, tx, "GST.CGSTPct", model.CGSTPct.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    SetCfg(conn, tx, "GST.SGSTPct", model.SGSTPct.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    SetCfg(conn, tx, "GST.IntDuesGST", model.IntDuesGST ?? "No");
                    SetCfg(conn, tx, "GST.ExemptLimit", model.ExemptLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));

                    using (var upd = conn.CreateCommand())
                    {
                        upd.Transaction = tx;
                        upd.CommandText = "UPDATE SocietyInfo SET GstNo = @gstNo, UpdatedAtUtc = datetime('now');";
                        upd.Parameters.AddWithValue("@gstNo", (object?)model.GSTNumber ?? DBNull.Value);
                        upd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, sid, null, "SOCIETY_CORE", "SocConfig", "GST", "UPDATE");
                return Ok(new { success = true, message = "GST Master settings saved to database successfully.", isGstEnabled = model.GSTApplicable });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }
}
