// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — StaffController (SQLite Society Core)
// CRUD endpoints for Staff Master table (SocStaff)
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
    [Route("api/staff")]
    [AllowAnonymous]
    public class StaffController : ControllerBase
    {
        private static SqliteConnection OpenSociety(DatabaseManager mgr, int societyId, string op) =>
            mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                OperationType = op
            });

        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll([FromQuery] int societyId = 0)
        {
            if (societyId <= 0)
                return Ok(new { success = true, data = new List<object>(), count = 0 });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenSociety(mgr, societyId, "STAFF_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT StaffId, StaffUid, StaffCode, StaffName, Role, Designation,
                           Phone, Email, Salary, StartDate, RelievingDate, Address, IsActive, CreatedAtUtc
                    FROM SocStaff
                    WHERE IsActive = 1
                    ORDER BY StaffName;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(MapStaff(r, societyId));

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] StaffModel model)
        {
            if (model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.StaffName) || string.IsNullOrWhiteSpace(model.StaffCode))
                return BadRequest(new { success = false, message = "SocietyId, StaffCode and StaffName are required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                int newId;
                using (var conn = OpenSociety(mgr, model.SocietyId, "STAFF_CREATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocStaff
                            (StaffUid, StaffCode, StaffName, Role, Designation, Phone, Email, Salary, StartDate, RelievingDate, Address, IsActive)
                        VALUES
                            (@uid, @code, @name, @role, @desig, @phone, @email, @salary, @sdate, @rdate, @addr, @active);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                    cmd.Parameters.AddWithValue("@code", model.StaffCode.Trim());
                    cmd.Parameters.AddWithValue("@name", model.StaffName.Trim());
                    cmd.Parameters.AddWithValue("@role", (object?)model.Designation ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@desig", (object?)model.Designation ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@phone", (object?)model.ContactNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@email", (object?)model.Email ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@salary", model.MonthlyCost);
                    cmd.Parameters.AddWithValue("@sdate", model.JoiningDate.HasValue ? model.JoiningDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@rdate", model.EndDate.HasValue ? model.EndDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@addr", (object?)model.Notes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@active", string.Equals(model.Status, "Inactive", StringComparison.OrdinalIgnoreCase) ? 0 : 1);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, null, "SOCIETY_CORE", "SocStaff", newId.ToString(), "CREATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, null); } catch { }
                return Ok(new { success = true, message = "Staff created successfully.", staffId = newId });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Staff code already exists in this society." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] StaffModel model)
        {
            if (model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                int rows;
                using (var conn = OpenSociety(mgr, model.SocietyId, "STAFF_UPDATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocStaff SET
                            StaffCode     = @code,
                            StaffName     = @name,
                            Role          = @role,
                            Designation   = @desig,
                            Phone         = @phone,
                            Email         = @email,
                            Salary        = @salary,
                            StartDate     = @sdate,
                            RelievingDate = @rdate,
                            Address       = @addr,
                            IsActive      = @active,
                            UpdatedAtUtc  = datetime('now')
                        WHERE StaffId = @id;";
                    cmd.Parameters.AddWithValue("@code", model.StaffCode.Trim());
                    cmd.Parameters.AddWithValue("@name", model.StaffName.Trim());
                    cmd.Parameters.AddWithValue("@role", (object?)model.Designation ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@desig", (object?)model.Designation ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@phone", (object?)model.ContactNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@email", (object?)model.Email ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@salary", model.MonthlyCost);
                    cmd.Parameters.AddWithValue("@sdate", model.JoiningDate.HasValue ? model.JoiningDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@rdate", model.EndDate.HasValue ? model.EndDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@addr", (object?)model.Notes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@active", string.Equals(model.Status, "Inactive", StringComparison.OrdinalIgnoreCase) ? 0 : 1);
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Staff member not found." });

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, null, "SOCIETY_CORE", "SocStaff", id.ToString(), "UPDATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, null); } catch { }
                return Ok(new { success = true, message = "Staff updated successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 0)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                int rows;
                using (var conn = OpenSociety(mgr, societyId, "STAFF_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocStaff SET IsActive = 0, UpdatedAtUtc = datetime('now') WHERE StaffId = @id AND IsActive = 1;";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Staff member not found." });

                LiveDataChangePublisher.PublishCommitted(societyId, null, "SOCIETY_CORE", "SocStaff", id.ToString(), "DELETE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(societyId, null); } catch { }
                return Ok(new { success = true, message = "Staff deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static object MapStaff(SqliteDataReader r, int societyId)
        {
            string S(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? ""; }
            int I(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i)); }
            decimal D(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetValue(i)); }
            bool B(string col) { var i = r.GetOrdinal(col); return !r.IsDBNull(i) && Convert.ToInt32(r.GetValue(i)) != 0; }

            var active = B("IsActive");
            return new
            {
                staffId = I("StaffId"),
                societyId,
                staffCode = S("StaffCode"),
                staffName = S("StaffName"),
                designation = string.IsNullOrWhiteSpace(S("Designation")) ? S("Role") : S("Designation"),
                panNo = "",
                tdsRate = 0m,
                contactNo = S("Phone"),
                phone2 = "",
                email = S("Email"),
                joiningDate = string.IsNullOrWhiteSpace(S("StartDate")) ? null : S("StartDate"),
                endDate = string.IsNullOrWhiteSpace(S("RelievingDate")) ? null : S("RelievingDate"),
                monthlyCost = D("Salary"),
                status = active ? "Active" : "Inactive",
                bankHolder = "",
                bankAccount = "",
                bankName = "",
                bankIfsc = "",
                bankBranch = "",
                tdsSection = "None",
                pfNo = "",
                esicNo = "",
                isAuthorized = false,
                notes = S("Address"),
                isDeleted = !active,
                createdAt = S("CreatedAtUtc")
            };
        }
    }

    public class StaffModel
    {
        public int SocietyId { get; set; }
        public string StaffCode { get; set; } = "";
        public string StaffName { get; set; } = "";
        public string? Designation { get; set; }
        public string? PANNo { get; set; }
        public decimal TDSRate { get; set; } = 0;
        public string? ContactNo { get; set; }
        public string? Phone2 { get; set; }
        public string? Email { get; set; }
        public decimal MonthlyCost { get; set; } = 0;
        public DateTime? JoiningDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string? Status { get; set; } = "Active";
        public string? BankHolder { get; set; }
        public string? BankAccount { get; set; }
        public string? BankName { get; set; }
        public string? BankIfsc { get; set; }
        public string? BankBranch { get; set; }
        public string? TdsSection { get; set; } = "None";
        public string? PfNo { get; set; }
        public string? EsicNo { get; set; }
        public bool IsAuthorized { get; set; } = false;
        public string? Notes { get; set; }
    }
}
