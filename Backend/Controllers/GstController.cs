// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — GstController (SQLite Financial Year)
// CRUD for GST rates table (SocGSTRate — added in fy/V8)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.ExportImport;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/gst-rates")]
    [AllowAnonymous]
    public class GstController : ControllerBase
    {
        private static string ResolveFyCode(DatabaseManager mgr, int societyId, string? fyCode)
        {
            if (!string.IsNullOrWhiteSpace(fyCode))
                return DatabasePathResolver.NormalizeFyCode(fyCode);

            using var sConn = mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                OperationType = "FY_RESOLVE"
            });
            using var cmd = sConn.CreateCommand();
            cmd.CommandText = "SELECT FYCode FROM FinancialYearIndex ORDER BY IsActive DESC, FYStart DESC LIMIT 1;";
            var val = cmd.ExecuteScalar()?.ToString();
            if (string.IsNullOrWhiteSpace(val))
                throw new InvalidOperationException($"No financial year found for society {societyId}.");
            return val;
        }

        private static SqliteConnection OpenFy(DatabaseManager mgr, int societyId, string fyCode, string op) =>
            mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                OperationType = op
            });

        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, societyId, fyCode);
                using var conn = OpenFy(mgr, societyId, resolvedFy, "GST_RATE_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT GSTRateId, SocietyId, GSTCode, GSTName, CGSTRate, SGSTRate, IGSTRate, IsDeleted
                    FROM SocGSTRate
                    WHERE SocietyId = @sid AND IsDeleted = 0
                    ORDER BY GSTName;";
                cmd.Parameters.AddWithValue("@sid", societyId);

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        gstRateId = Convert.ToInt32(r["GSTRateId"]),
                        societyId = Convert.ToInt32(r["SocietyId"]),
                        gstCode = r["GSTCode"] == DBNull.Value ? "" : r["GSTCode"].ToString() ?? "",
                        gstName = r["GSTName"].ToString() ?? "",
                        cgstRate = Convert.ToDecimal(r["CGSTRate"]),
                        sgstRate = Convert.ToDecimal(r["SGSTRate"]),
                        igstRate = Convert.ToDecimal(r["IGSTRate"])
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
        public IActionResult Create([FromBody] GstModel model)
        {
            if (model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.GSTName))
                return BadRequest(new { success = false, message = "SocietyId and GSTName are required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, model.SocietyId, model.FYCode);
                int newId;
                using (var conn = OpenFy(mgr, model.SocietyId, resolvedFy, "GST_RATE_CREATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocGSTRate
                            (SocietyId, GSTCode, GSTName, CGSTRate, SGSTRate, IGSTRate, IsDeleted)
                        VALUES
                            (@sid, @code, @name, @cgst, @sgst, @igst, 0);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@sid", model.SocietyId);
                    cmd.Parameters.AddWithValue("@code", (object?)model.GSTCode ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@name", model.GSTName.Trim());
                    cmd.Parameters.AddWithValue("@cgst", model.CGSTRate);
                    cmd.Parameters.AddWithValue("@sgst", model.SGSTRate);
                    cmd.Parameters.AddWithValue("@igst", model.IGSTRate);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, resolvedFy, "MASTERS", "SocGSTRate", newId.ToString(), "CREATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, resolvedFy); } catch { }
                return Ok(new { success = true, message = "GST Rate created.", gstRateId = newId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] GstModel model)
        {
            if (model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, model.SocietyId, model.FYCode);
                int rows;
                using (var conn = OpenFy(mgr, model.SocietyId, resolvedFy, "GST_RATE_UPDATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocGSTRate SET
                            GSTCode  = @code,
                            GSTName  = @name,
                            CGSTRate = @cgst,
                            SGSTRate = @sgst,
                            IGSTRate = @igst
                        WHERE GSTRateId = @id AND IsDeleted = 0;";
                    cmd.Parameters.AddWithValue("@code", (object?)model.GSTCode ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@name", model.GSTName.Trim());
                    cmd.Parameters.AddWithValue("@cgst", model.CGSTRate);
                    cmd.Parameters.AddWithValue("@sgst", model.SGSTRate);
                    cmd.Parameters.AddWithValue("@igst", model.IGSTRate);
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "GST rate not found." });

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, resolvedFy, "MASTERS", "SocGSTRate", id.ToString(), "UPDATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, resolvedFy); } catch { }
                return Ok(new { success = true, message = "GST Rate updated." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, societyId, fyCode);
                int rows;
                using (var conn = OpenFy(mgr, societyId, resolvedFy, "GST_RATE_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocGSTRate SET IsDeleted = 1 WHERE GSTRateId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "GST rate not found." });

                LiveDataChangePublisher.PublishCommitted(societyId, resolvedFy, "MASTERS", "SocGSTRate", id.ToString(), "DELETE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(societyId, resolvedFy); } catch { }
                return Ok(new { success = true, message = "GST Rate deleted." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class GstModel
    {
        public int SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string? GSTCode { get; set; }
        public string GSTName { get; set; } = "";
        public decimal CGSTRate { get; set; } = 0;
        public decimal SGSTRate { get; set; } = 0;
        public decimal IGSTRate { get; set; } = 0;
    }

    public class GstMasterSettingsModel
    {
        public int SocietyId { get; set; } = 1;
        public bool GSTApplicable { get; set; } = false;
        public string? GSTNumber { get; set; }
        public string? CGSTCode { get; set; } = "LIA-1032";
        public string? SGSTCode { get; set; } = "LIA-1033";
        public decimal CGSTPct { get; set; } = 9;
        public decimal SGSTPct { get; set; } = 9;
        public string? IntDuesGST { get; set; } = "No";
        public decimal ExemptLimit { get; set; } = 7500;
    }
}
