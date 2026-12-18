// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — VendorController (SQLite Financial Year)
// GET    /api/vendors?societyId=X&fyCode=FY_YYYY_YY
// GET    /api/vendors/{id}?societyId=X&fyCode=FY_YYYY_YY
// POST   /api/vendors
// PUT    /api/vendors/{id}
// DELETE /api/vendors/{id}?societyId=X&fyCode=FY_YYYY_YY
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
    [Route("api/vendors")]
    [AllowAnonymous]
    public class VendorController : ControllerBase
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
        [AllowAnonymous]
        public IActionResult GetAll([FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return Ok(new { success = true, data = new List<object>(), count = 0 });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, societyId, fyCode);
                using var conn = OpenFy(mgr, societyId, resolvedFy, "VENDOR_LIST");
                EnsureVendorColumns(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT VendorId, VendorUid, VendorCode, VendorName, PanNo, GstNo,
                           TdsSection, TdsRate, Phone, Email, Address, Category, ContractDetails, IsDeleted,
                           ContractFrom, ContractTo, COALESCE(ContractValue, 0) AS ContractValue,
                           COALESCE(Phone2, '') AS Phone2, COALESCE(Status, 'Active') AS Status,
                           COALESCE(BankHolder, '') AS BankHolder, COALESCE(BankAccount, '') AS BankAccount,
                           COALESCE(BankName, '') AS BankName, COALESCE(BankIfsc, '') AS BankIfsc,
                           COALESCE(BankBranch, '') AS BankBranch, COALESCE(IsAuthorized, 0) AS IsAuthorized,
                           COALESCE(Notes, '') AS Notes
                    FROM SocVendor
                    WHERE IsDeleted = 0
                    ORDER BY VendorName;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(MapVendor(r, societyId));

                return Ok(new { success = true, data = list, count = list.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, societyId, fyCode);
                using var conn = OpenFy(mgr, societyId, resolvedFy, "VENDOR_GET");
                EnsureVendorColumns(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT VendorId, VendorUid, VendorCode, VendorName, PanNo, GstNo,
                           TdsSection, TdsRate, Phone, Email, Address, Category, ContractDetails, IsDeleted,
                           ContractFrom, ContractTo, COALESCE(ContractValue, 0) AS ContractValue,
                           COALESCE(Phone2, '') AS Phone2, COALESCE(Status, 'Active') AS Status,
                           COALESCE(BankHolder, '') AS BankHolder, COALESCE(BankAccount, '') AS BankAccount,
                           COALESCE(BankName, '') AS BankName, COALESCE(BankIfsc, '') AS BankIfsc,
                           COALESCE(BankBranch, '') AS BankBranch, COALESCE(IsAuthorized, 0) AS IsAuthorized,
                           COALESCE(Notes, '') AS Notes
                    FROM SocVendor
                    WHERE VendorId = @id AND IsDeleted = 0 LIMIT 1;";
                cmd.Parameters.AddWithValue("@id", id);

                using var r = cmd.ExecuteReader();
                if (!r.Read()) return NotFound(new { success = false, message = "Vendor not found." });

                return Ok(new { success = true, data = MapVendor(r, societyId) });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] VendorModel model)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            if (string.IsNullOrWhiteSpace(model.VendorCode)) model.VendorCode = model.StaffCode ?? model.Code ?? "";
            if (string.IsNullOrWhiteSpace(model.VendorName)) model.VendorName = model.StaffName ?? model.Name ?? "";
            if (string.IsNullOrWhiteSpace(model.ContactNo)) model.ContactNo = model.Phone ?? "";
            if (string.IsNullOrWhiteSpace(model.Address)) model.Address = model.Notes ?? model.Category ?? "";
            if (string.IsNullOrWhiteSpace(model.ContractNo)) model.ContractNo = model.Category ?? model.Designation ?? "";
            if (model.ContractValue == 0 && model.MonthlyCost > 0) model.ContractValue = model.MonthlyCost;

            if (string.IsNullOrWhiteSpace(model.VendorName) || string.IsNullOrWhiteSpace(model.VendorCode))
                return BadRequest(new { success = false, message = "VendorCode and VendorName are required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, model.SocietyId, model.FYCode);
                int newId;
                using (var conn = OpenFy(mgr, model.SocietyId, resolvedFy, "VENDOR_UPSERT"))
                {
                    EnsureVendorColumns(conn);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        INSERT INTO SocVendor
                            (VendorUid, VendorCode, VendorName, PanNo, GstNo, TdsSection, TdsRate,
                             Phone, Email, Address, Category, ContractDetails, IsActive, IsDeleted,
                             ContractFrom, ContractTo, ContractValue, Phone2, Status, BankHolder, BankAccount, BankName, BankIfsc, BankBranch, IsAuthorized, Notes)
                        VALUES
                            (@uid, @code, @name, @pan, @gst, @tdsSec, @tdsRate,
                             @contact, @email, @addr, @cNo, @cDetails, 1, 0,
                             @cFrom, @cTo, @cVal, @phone2, @status, @bHolder, @bAcc, @bName, @bIfsc, @bBranch, @isAuth, @notes)
                        ON CONFLICT(VendorCode) DO UPDATE SET
                            VendorName      = excluded.VendorName,
                            PanNo           = excluded.PanNo,
                            GstNo           = excluded.GstNo,
                            TdsSection      = excluded.TdsSection,
                            TdsRate         = excluded.TdsRate,
                            Phone           = excluded.Phone,
                            Email           = excluded.Email,
                            Address         = excluded.Address,
                            Category        = excluded.Category,
                            ContractDetails = excluded.ContractDetails,
                            ContractFrom    = excluded.ContractFrom,
                            ContractTo      = excluded.ContractTo,
                            ContractValue   = excluded.ContractValue,
                            Phone2          = excluded.Phone2,
                            Status          = excluded.Status,
                            BankHolder      = excluded.BankHolder,
                            BankAccount     = excluded.BankAccount,
                            BankName        = excluded.BankName,
                            BankIfsc        = excluded.BankIfsc,
                            BankBranch      = excluded.BankBranch,
                            IsAuthorized    = excluded.IsAuthorized,
                            Notes           = excluded.Notes,
                            IsActive        = 1,
                            IsDeleted       = 0;
                        SELECT VendorId FROM SocVendor WHERE VendorCode = @code LIMIT 1;";
                    AddVendorParams(cmd, model);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, resolvedFy, "MASTERS", "SocVendor", newId.ToString(), "CREATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, resolvedFy); } catch { }
                return Ok(new { success = true, message = "Vendor saved successfully.", vendorId = newId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] VendorModel model)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            if (string.IsNullOrWhiteSpace(model.VendorCode)) model.VendorCode = model.StaffCode ?? model.Code ?? "";
            if (string.IsNullOrWhiteSpace(model.VendorName)) model.VendorName = model.StaffName ?? model.Name ?? "";
            if (string.IsNullOrWhiteSpace(model.ContactNo)) model.ContactNo = model.Phone ?? "";
            if (string.IsNullOrWhiteSpace(model.Address)) model.Address = model.Notes ?? model.Category ?? "";
            if (string.IsNullOrWhiteSpace(model.ContractNo)) model.ContractNo = model.Category ?? model.Designation ?? "";
            if (model.ContractValue == 0 && model.MonthlyCost > 0) model.ContractValue = model.MonthlyCost;

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, model.SocietyId, model.FYCode);
                int rows;
                using (var conn = OpenFy(mgr, model.SocietyId, resolvedFy, "VENDOR_UPDATE"))
                {
                    EnsureVendorColumns(conn);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        UPDATE SocVendor SET
                            VendorCode      = @code,
                            VendorName      = @name,
                            PanNo           = @pan,
                            GstNo           = @gst,
                            TdsSection      = @tdsSec,
                            TdsRate         = @tdsRate,
                            Phone           = @contact,
                            Email           = @email,
                            Address         = @addr,
                            Category        = @cNo,
                            ContractDetails = @cDetails,
                            ContractFrom    = @cFrom,
                            ContractTo      = @cTo,
                            ContractValue   = @cVal,
                            Phone2          = @phone2,
                            Status          = @status,
                            BankHolder      = @bHolder,
                            BankAccount     = @bAcc,
                            BankName        = @bName,
                            BankIfsc        = @bIfsc,
                            BankBranch      = @bBranch,
                            IsAuthorized    = @isAuth,
                            Notes           = @notes,
                            IsActive        = 1,
                            IsDeleted       = 0
                        WHERE VendorId = @id;";
                    AddVendorParams(cmd, model);
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Vendor not found." });

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, resolvedFy, "MASTERS", "SocVendor", id.ToString(), "UPDATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, resolvedFy); } catch { }
                return Ok(new { success = true, message = "Vendor updated successfully.", vendorId = id });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var resolvedFy = ResolveFyCode(mgr, societyId, fyCode);
                using (var conn = OpenFy(mgr, societyId, resolvedFy, "VENDOR_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocVendor SET IsDeleted = 1, IsActive = 0 WHERE VendorId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.ExecuteNonQuery();
                }

                LiveDataChangePublisher.PublishCommitted(societyId, resolvedFy, "MASTERS", "SocVendor", id.ToString(), "DELETE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(societyId, resolvedFy); } catch { }
                return Ok(new { success = true, message = "Vendor deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static object MapVendor(SqliteDataReader r, int societyId)
        {
            string S(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? ""; }
            int I(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i)); }
            decimal D(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetValue(i)); }
            bool B(string col) { var i = r.GetOrdinal(col); return !r.IsDBNull(i) && Convert.ToInt32(r.GetValue(i)) != 0; }

            var val = D("ContractValue");
            return new
            {
                vendorId = I("VendorId"),
                societyId,
                vendorCode = S("VendorCode"),
                vendorName = S("VendorName"),
                panNo = S("PanNo"),
                gstin = S("GstNo"),
                tdsSection = S("TdsSection"),
                tdsRate = D("TdsRate"),
                contactNo = S("Phone"),
                phone2 = S("Phone2"),
                email = S("Email"),
                address = S("Address"),
                contractNo = S("Category"),
                category = S("Category"),
                contractFrom = string.IsNullOrWhiteSpace(S("ContractFrom")) ? null : S("ContractFrom"),
                contractTo = string.IsNullOrWhiteSpace(S("ContractTo")) ? null : S("ContractTo"),
                contractValue = val,
                monthlyCost = val,
                status = string.IsNullOrWhiteSpace(S("Status")) ? "Active" : S("Status"),
                bankHolder = S("BankHolder"),
                bankAccount = S("BankAccount"),
                bankName = S("BankName"),
                bankIfsc = S("BankIfsc"),
                bankBranch = S("BankBranch"),
                isAuthorized = B("IsAuthorized"),
                notes = S("Notes"),
                contractDetails = S("ContractDetails"),
                isDeleted = B("IsDeleted")
            };
        }

        private static void EnsureVendorColumns(SqliteConnection conn)
        {
            try
            {
                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pragma = conn.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA table_info(SocVendor);";
                    using var r = pragma.ExecuteReader();
                    while (r.Read()) if (!r.IsDBNull(1)) existing.Add(r.GetString(1));
                }
                foreach (var (col, def) in new[]
                {
                    ("ContractFrom", "TEXT"), ("ContractTo", "TEXT"), ("ContractValue", "NUMERIC(14,2) DEFAULT 0"),
                    ("Phone2", "TEXT"), ("Status", "TEXT DEFAULT 'Active'"),
                    ("BankHolder", "TEXT"), ("BankAccount", "TEXT"), ("BankName", "TEXT"),
                    ("BankIfsc", "TEXT"), ("BankBranch", "TEXT"), ("IsAuthorized", "INTEGER DEFAULT 0"), ("Notes", "TEXT")
                })
                {
                    if (!existing.Contains(col))
                    {
                        using var alt = conn.CreateCommand();
                        alt.CommandText = $"ALTER TABLE SocVendor ADD COLUMN {col} {def};";
                        alt.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }

        private static void AddVendorParams(SqliteCommand cmd, VendorModel m)
        {
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@code", (m.VendorCode ?? "").Trim());
            cmd.Parameters.AddWithValue("@name", (m.VendorName ?? "").Trim());
            cmd.Parameters.AddWithValue("@pan", (object?)m.PANNo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@gst", (object?)m.GSTIN ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tdsSec", (object?)m.TDSSection ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tdsRate", m.TDSRate);
            cmd.Parameters.AddWithValue("@contact", (object?)m.ContactNo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@email", (object?)m.Email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@addr", (object?)m.Address ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@cNo", (object?)m.ContractNo ?? DBNull.Value);
            var details = m.ContractValue > 0 ? $"Value={m.ContractValue:0.00}" : (m.ContractNo ?? "");
            cmd.Parameters.AddWithValue("@cDetails", (object?)details ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@cFrom", m.ContractFrom.HasValue ? m.ContractFrom.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@cTo", m.ContractTo.HasValue ? m.ContractTo.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@cVal", m.ContractValue);
            cmd.Parameters.AddWithValue("@phone2", (object?)m.Phone2 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@status", string.IsNullOrWhiteSpace(m.Status) ? "Active" : m.Status.Trim());
            cmd.Parameters.AddWithValue("@bHolder", (object?)m.BankHolder ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@bAcc", (object?)m.BankAccount ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@bName", (object?)m.BankName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@bIfsc", (object?)m.BankIfsc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@bBranch", (object?)m.BankBranch ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@isAuth", m.IsAuthorized ? 1 : 0);
            cmd.Parameters.AddWithValue("@notes", (object?)m.Notes ?? DBNull.Value);
        }
    }

    public class VendorModel
    {
        public int SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string? VendorCode { get; set; }
        public string? StaffCode { get; set; }
        public string? Code { get; set; }
        public string? VendorName { get; set; }
        public string? StaffName { get; set; }
        public string? Name { get; set; }
        public string? PANNo { get; set; }
        public string? GSTIN { get; set; }
        public string? TDSSection { get; set; }
        public decimal TDSRate { get; set; } = 0;
        public string? ContactNo { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? Address { get; set; }
        public string? ContractNo { get; set; }
        public string? Category { get; set; }
        public string? Designation { get; set; }
        public string? Notes { get; set; }
        public DateTime? ContractFrom { get; set; }
        public DateTime? ContractTo { get; set; }
        public decimal ContractValue { get; set; } = 0;
        public decimal MonthlyCost { get; set; } = 0;
        public string? Phone2 { get; set; }
        public string? Status { get; set; }
        public string? BankHolder { get; set; }
        public string? BankAccount { get; set; }
        public string? BankName { get; set; }
        public string? BankIfsc { get; set; }
        public string? BankBranch { get; set; }
        public bool IsAuthorized { get; set; } = false;
    }
}
