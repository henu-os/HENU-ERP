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
                EnsureStaffColumns(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT StaffId, StaffUid, StaffCode, StaffName, Role, Designation,
                           Phone, Email, Salary, StartDate, RelievingDate, Address, IsActive, CreatedAtUtc,
                           COALESCE(PanNo, '') AS PanNo, COALESCE(TdsSection, 'None') AS TdsSection,
                           COALESCE(TdsRate, 0) AS TdsRate, COALESCE(Phone2, '') AS Phone2,
                           COALESCE(BankHolder, '') AS BankHolder, COALESCE(BankAccount, '') AS BankAccount,
                           COALESCE(BankName, '') AS BankName, COALESCE(BankIfsc, '') AS BankIfsc,
                           COALESCE(BankBranch, '') AS BankBranch, COALESCE(PfNo, '') AS PfNo,
                           COALESCE(EsicNo, '') AS EsicNo, COALESCE(IsAuthorized, 0) AS IsAuthorized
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
                {
                    EnsureStaffColumns(conn);
                    using (var clean = conn.CreateCommand())
                    {
                        clean.CommandText = "DELETE FROM SocStaff WHERE LOWER(StaffCode) = LOWER(@code) AND COALESCE(IsActive, 1) = 0;";
                        clean.Parameters.AddWithValue("@code", model.StaffCode.Trim());
                        clean.ExecuteNonQuery();
                    }
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        INSERT INTO SocStaff
                            (StaffUid, StaffCode, StaffName, Role, Designation, Phone, Email, Salary, StartDate, RelievingDate, Address, IsActive,
                             PanNo, TdsSection, TdsRate, Phone2, BankHolder, BankAccount, BankName, BankIfsc, BankBranch, PfNo, EsicNo, IsAuthorized)
                        VALUES
                            (@uid, @code, @name, @role, @desig, @phone, @email, @salary, @sdate, @rdate, @addr, @active,
                             @pan, @tdsSec, @tdsRate, @phone2, @bHolder, @bAcc, @bName, @bIfsc, @bBranch, @pf, @esic, @isAuth);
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
                    cmd.Parameters.AddWithValue("@pan", (object?)model.PANNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@tdsSec", (object?)model.TdsSection ?? "None");
                    cmd.Parameters.AddWithValue("@tdsRate", model.TDSRate);
                    cmd.Parameters.AddWithValue("@phone2", (object?)model.Phone2 ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bHolder", (object?)model.BankHolder ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bAcc", (object?)model.BankAccount ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bName", (object?)model.BankName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bIfsc", (object?)model.BankIfsc ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bBranch", (object?)model.BankBranch ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@pf", (object?)model.PfNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@esic", (object?)model.EsicNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@isAuth", model.IsAuthorized ? 1 : 0);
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
                {
                    EnsureStaffColumns(conn);
                    using var cmd = conn.CreateCommand();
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
                            PanNo         = @pan,
                            TdsSection    = @tdsSec,
                            TdsRate       = @tdsRate,
                            Phone2        = @phone2,
                            BankHolder    = @bHolder,
                            BankAccount   = @bAcc,
                            BankName      = @bName,
                            BankIfsc      = @bIfsc,
                            BankBranch    = @bBranch,
                            PfNo          = @pf,
                            EsicNo        = @esic,
                            IsAuthorized  = @isAuth,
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
                    cmd.Parameters.AddWithValue("@pan", (object?)model.PANNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@tdsSec", (object?)model.TdsSection ?? "None");
                    cmd.Parameters.AddWithValue("@tdsRate", model.TDSRate);
                    cmd.Parameters.AddWithValue("@phone2", (object?)model.Phone2 ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bHolder", (object?)model.BankHolder ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bAcc", (object?)model.BankAccount ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bName", (object?)model.BankName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bIfsc", (object?)model.BankIfsc ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@bBranch", (object?)model.BankBranch ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@pf", (object?)model.PfNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@esic", (object?)model.EsicNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@isAuth", model.IsAuthorized ? 1 : 0);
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
                panNo = S("PanNo"),
                tdsRate = D("TdsRate"),
                contactNo = S("Phone"),
                phone2 = S("Phone2"),
                email = S("Email"),
                joiningDate = string.IsNullOrWhiteSpace(S("StartDate")) ? null : S("StartDate"),
                endDate = string.IsNullOrWhiteSpace(S("RelievingDate")) ? null : S("RelievingDate"),
                monthlyCost = D("Salary"),
                status = active ? "Active" : "Inactive",
                bankHolder = S("BankHolder"),
                bankAccount = S("BankAccount"),
                bankName = S("BankName"),
                bankIfsc = S("BankIfsc"),
                bankBranch = S("BankBranch"),
                tdsSection = string.IsNullOrWhiteSpace(S("TdsSection")) ? "None" : S("TdsSection"),
                pfNo = S("PfNo"),
                esicNo = S("EsicNo"),
                isAuthorized = B("IsAuthorized"),
                notes = S("Address"),
                isDeleted = !active,
                createdAt = S("CreatedAtUtc")
            };
        }

        private static void EnsureStaffColumns(SqliteConnection conn)
        {
            try
            {
                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pragma = conn.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA table_info(SocStaff);";
                    using var r = pragma.ExecuteReader();
                    while (r.Read()) if (!r.IsDBNull(1)) existing.Add(r.GetString(1));
                }
                foreach (var (col, def) in new[]
                {
                    ("PanNo", "TEXT"), ("TdsSection", "TEXT"), ("TdsRate", "NUMERIC(10,2) DEFAULT 0"),
                    ("Phone2", "TEXT"), ("BankHolder", "TEXT"), ("BankAccount", "TEXT"),
                    ("BankName", "TEXT"), ("BankIfsc", "TEXT"), ("BankBranch", "TEXT"),
                    ("PfNo", "TEXT"), ("EsicNo", "TEXT"), ("IsAuthorized", "INTEGER DEFAULT 0")
                })
                {
                    if (!existing.Contains(col))
                    {
                        using var alt = conn.CreateCommand();
                        alt.CommandText = $"ALTER TABLE SocStaff ADD COLUMN {col} {def};";
                        alt.ExecuteNonQuery();
                    }
                }
            }
            catch { }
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
