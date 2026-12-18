// ═══════════════════════════════════════════════════════════
// HENU ERP v2 — CommitteeController (SQLite Society Core)
// CRUD endpoints for Committee Master (SocCommittee)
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
    [Route("api/committee")]
    [AllowAnonymous]
    public class CommitteeController : ControllerBase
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
        public IActionResult GetAll([FromQuery] int societyId, [FromQuery] bool includeInactive = false)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenSociety(mgr, societyId, "COMMITTEE_LIST");
                EnsureCommitteeColumns(conn);
                using var cmd = conn.CreateCommand();
                var activeClause = includeInactive ? "" : "WHERE IsActive = 1";
                cmd.CommandText = $@"
                    SELECT CommitteeId, MemberId,
                           COALESCE(MemberName, '') AS MemberName,
                           COALESCE(Designation, 'Committee Member') AS Designation,
                           COALESCE(ContactNo, '') AS ContactNo,
                           COALESCE(Email, '') AS Email,
                           FromDate, ToDate,
                           COALESCE(IsSignatory, 0) AS IsSignatory,
                           COALESCE(IsActive, 1) AS IsActive,
                           COALESCE(FlatNo, '') AS FlatNo,
                           COALESCE(WorkingPeriod, '') AS WorkingPeriod,
                           COALESCE(Address, '') AS Address,
                           COALESCE(Remark, '') AS Remark
                    FROM SocCommittee
                    {activeClause}
                    ORDER BY CommitteeId ASC;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(MapCommittee(r, societyId));

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] CommitteeModel model)
        {
            if (model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.MemberName))
                return BadRequest(new { success = false, message = "SocietyId and MemberName are required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                int newId;
                var flatVal = !string.IsNullOrWhiteSpace(model.FlatNo) ? model.FlatNo.Trim() : (model.UnitNo?.Trim() ?? "");
                using (var conn = OpenSociety(mgr, model.SocietyId, "COMMITTEE_CREATE"))
                {
                    EnsureCommitteeColumns(conn);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        INSERT INTO SocCommittee
                            (MemberName, Designation, ContactNo, Email, FromDate, ToDate, IsSignatory, IsActive, FlatNo, WorkingPeriod, Address, Remark)
                        VALUES
                            (@name, @desig, @contact, @email, @from, @to, @sign, @active, @flat, @wp, @addr, @rem);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@name", model.MemberName.Trim());
                    cmd.Parameters.AddWithValue("@desig", string.IsNullOrWhiteSpace(model.Designation) ? "Committee Member" : model.Designation.Trim());
                    cmd.Parameters.AddWithValue("@contact", (object?)model.ContactNo?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@email", (object?)model.Email?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@from", model.FromDate.HasValue ? model.FromDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@to", model.ToDate.HasValue ? model.ToDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@sign", model.IsSignatory ? 1 : 0);
                    cmd.Parameters.AddWithValue("@active", model.IsActive ? 1 : 0);
                    cmd.Parameters.AddWithValue("@flat", string.IsNullOrEmpty(flatVal) ? (object)DBNull.Value : flatVal);
                    cmd.Parameters.AddWithValue("@wp", (object?)model.WorkingPeriod?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@addr", (object?)model.Address?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@rem", (object?)model.Remark?.Trim() ?? DBNull.Value);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, null, "SOCIETY_CORE", "SocCommittee", newId.ToString(), "CREATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, null); } catch { }

                return Ok(new
                {
                    success = true,
                    message = "Committee member added successfully.",
                    committeeId = newId,
                    data = new
                    {
                        committeeId = newId,
                        societyId = model.SocietyId,
                        memberName = model.MemberName.Trim(),
                        designation = model.Designation?.Trim() ?? "Committee Member",
                        flatNo = flatVal,
                        unitNo = flatVal,
                        contactNo = model.ContactNo?.Trim() ?? "",
                        email = model.Email?.Trim() ?? "",
                        workingPeriod = model.WorkingPeriod?.Trim() ?? "",
                        address = model.Address?.Trim() ?? "",
                        remark = model.Remark?.Trim() ?? "",
                        isSignatory = model.IsSignatory,
                        isActive = model.IsActive
                    }
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] CommitteeModel model)
        {
            if (model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                int rows;
                var flatVal = !string.IsNullOrWhiteSpace(model.FlatNo) ? model.FlatNo.Trim() : (model.UnitNo?.Trim() ?? "");
                using (var conn = OpenSociety(mgr, model.SocietyId, "COMMITTEE_UPDATE"))
                {
                    EnsureCommitteeColumns(conn);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        UPDATE SocCommittee SET
                            MemberName    = @name,
                            Designation   = @desig,
                            ContactNo     = @contact,
                            Email         = @email,
                            FromDate      = @from,
                            ToDate        = @to,
                            IsSignatory   = @sign,
                            IsActive      = @active,
                            FlatNo        = @flat,
                            WorkingPeriod = @wp,
                            Address       = @addr,
                            Remark        = @rem
                        WHERE CommitteeId = @id;";
                    cmd.Parameters.AddWithValue("@name", model.MemberName.Trim());
                    cmd.Parameters.AddWithValue("@desig", string.IsNullOrWhiteSpace(model.Designation) ? "Committee Member" : model.Designation.Trim());
                    cmd.Parameters.AddWithValue("@contact", (object?)model.ContactNo?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@email", (object?)model.Email?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@from", model.FromDate.HasValue ? model.FromDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@to", model.ToDate.HasValue ? model.ToDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@sign", model.IsSignatory ? 1 : 0);
                    cmd.Parameters.AddWithValue("@active", model.IsActive ? 1 : 0);
                    cmd.Parameters.AddWithValue("@flat", string.IsNullOrEmpty(flatVal) ? (object)DBNull.Value : flatVal);
                    cmd.Parameters.AddWithValue("@wp", (object?)model.WorkingPeriod?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@addr", (object?)model.Address?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@rem", (object?)model.Remark?.Trim() ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Committee member not found." });

                LiveDataChangePublisher.PublishCommitted(model.SocietyId, null, "SOCIETY_CORE", "SocCommittee", id.ToString(), "UPDATE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(model.SocietyId, null); } catch { }
                return Ok(new { success = true, message = "Committee member updated successfully." });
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
                using (var conn = OpenSociety(mgr, societyId, "COMMITTEE_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM SocCommittee WHERE CommitteeId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Committee member not found." });

                LiveDataChangePublisher.PublishCommitted(societyId, null, "SOCIETY_CORE", "SocCommittee", id.ToString(), "DELETE");
                try { new ModuleSnapshotExporter(mgr).ExportAll(societyId, null); } catch { }
                return Ok(new { success = true, message = "Committee member deleted." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static object MapCommittee(SqliteDataReader r, int societyId)
        {
            string S(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? ""; }
            int I(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i)); }
            bool B(string col) { var i = r.GetOrdinal(col); return !r.IsDBNull(i) && Convert.ToInt32(r.GetValue(i)) != 0; }

            var id = I("CommitteeId");
            var flat = S("FlatNo");
            return new
            {
                committeeId = id,
                commMemberId = id,
                societyId,
                fyId = (int?)null,
                memberName = S("MemberName"),
                name = S("MemberName"),
                designation = S("Designation"),
                flatNo = flat,
                unitNo = flat,
                contactNo = S("ContactNo"),
                phone = S("ContactNo"),
                email = S("Email"),
                email_Id = S("Email"),
                workingPeriod = S("WorkingPeriod"),
                address = S("Address"),
                remark = S("Remark"),
                fromDate = string.IsNullOrWhiteSpace(S("FromDate")) ? null : S("FromDate"),
                toDate = string.IsNullOrWhiteSpace(S("ToDate")) ? null : S("ToDate"),
                isSignatory = B("IsSignatory"),
                isActive = B("IsActive")
            };
        }

        private static void EnsureCommitteeColumns(SqliteConnection conn)
        {
            try
            {
                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pragma = conn.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA table_info(SocCommittee);";
                    using var r = pragma.ExecuteReader();
                    while (r.Read())
                    {
                        if (!r.IsDBNull(1)) existing.Add(r.GetString(1));
                    }
                }
                foreach (var col in new[] { "FlatNo", "WorkingPeriod", "Address", "Remark" })
                {
                    if (!existing.Contains(col))
                    {
                        using var alt = conn.CreateCommand();
                        alt.CommandText = $"ALTER TABLE SocCommittee ADD COLUMN {col} TEXT;";
                        alt.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }
    }

    public class CommitteeModel
    {
        public int SocietyId { get; set; }
        public int? FYId { get; set; }
        public string MemberName { get; set; } = "";
        public string? Designation { get; set; }
        public string? FlatNo { get; set; }
        public string? UnitNo { get; set; }
        public string? ContactNo { get; set; }
        public string? Email { get; set; }
        public string? WorkingPeriod { get; set; }
        public string? Address { get; set; }
        public string? Remark { get; set; }
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public bool IsSignatory { get; set; } = false;
        public bool IsActive { get; set; } = true;
    }
}
