// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — MemberController (SQLite Society Core + FY)
// Complete CRUD, Transfers, Statement, Bill Breakup & Bulk Import
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/members")]
    [AllowAnonymous]
    public class MemberController : ControllerBase
    {
        [HttpGet("debug-find-amounts")]
        public IActionResult DebugFindAmounts([FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return Ok(new { success = true, tables = new List<object>() });
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                var results = new List<object>();
                using var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEM_DEBUG");
                using (var c = fyConn.CreateCommand())
                {
                    c.CommandText = "SELECT COUNT(*) FROM LegacyBillingMatrix;";
                    results.Add(new { table = "LegacyBillingMatrix", count = Convert.ToInt64(c.ExecuteScalar() ?? 0) });
                }
                using (var c = fyConn.CreateCommand())
                {
                    c.CommandText = "SELECT COUNT(*) FROM SocMemberOpBalance;";
                    results.Add(new { table = "SocMemberOpBalance", count = Convert.ToInt64(c.ExecuteScalar() ?? 0) });
                }
                return Ok(new { success = true, fyCode = resolvedFy, tables = results });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll([FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return Ok(new { success = true, data = new List<object>(), count = 0 });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var opBalByUid = LoadOpBalancesByMemberUid(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_LIST");
                EnsurePropertyUnitColumns(conn);
                var socArea = ReadSocietyAreaConfig(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT m.MemberId, m.MemberUid, m.UnitId, m.MemberCode, m.MemberName, m.Email, m.Mobile,
                           m.OccupancyType, m.MembershipDate, m.IsActive, m.IsDeleted, m.CreatedAtUtc,
                           m.PreviousName, m.MemberType, m.MembershipStatus, m.PanNo, m.Address, m.Shareholding, m.UpdatedAtUtc,
                           COALESCE(u.Wing, '') AS UnitWing, COALESCE(u.Building, '') AS UnitBuilding,
                           COALESCE(u.Floor, '') AS UnitFloor, COALESCE(u.UnitNo, '') AS UnitNo,
                           COALESCE(u.UnitType, '') AS UnitType, COALESCE(u.FlatType, '') AS UnitFlatType,
                           COALESCE(u.AreaSqFt, 0) AS UnitAreaSqFt,
                           COALESCE(u.AreaType, '') AS UnitAreaType,
                           COALESCE(u.AreaCategory, '') AS UnitAreaCategory,
                           COALESCE(u.AreaUnit, '') AS UnitAreaUnit
                    FROM SocMember m
                    LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                    WHERE m.IsDeleted = 0
                      AND m.IsActive = 1
                      AND m.MemberCode NOT LIKE '%\_del\_%' ESCAPE '\'
                    ORDER BY m.MemberCode, m.MemberName;";

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var uid = r.IsDBNull(1) ? "" : r.GetString(1);
                    opBalByUid.TryGetValue(uid, out var opMap);
                    list.Add(MapMember(r, societyId, opMap, socArea));
                }

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var opBalByUid = LoadOpBalancesByMemberUid(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_GET");
                EnsurePropertyUnitColumns(conn);
                var socArea = ReadSocietyAreaConfig(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT m.MemberId, m.MemberUid, m.UnitId, m.MemberCode, m.MemberName, m.Email, m.Mobile,
                           m.OccupancyType, m.MembershipDate, m.IsActive, m.IsDeleted, m.CreatedAtUtc,
                           m.PreviousName, m.MemberType, m.MembershipStatus, m.PanNo, m.Address, m.Shareholding, m.UpdatedAtUtc,
                           COALESCE(u.Wing, '') AS UnitWing, COALESCE(u.Building, '') AS UnitBuilding,
                           COALESCE(u.Floor, '') AS UnitFloor, COALESCE(u.UnitNo, '') AS UnitNo,
                           COALESCE(u.UnitType, '') AS UnitType, COALESCE(u.FlatType, '') AS UnitFlatType,
                           COALESCE(u.AreaSqFt, 0) AS UnitAreaSqFt,
                           COALESCE(u.AreaType, '') AS UnitAreaType,
                           COALESCE(u.AreaCategory, '') AS UnitAreaCategory,
                           COALESCE(u.AreaUnit, '') AS UnitAreaUnit
                    FROM SocMember m
                    LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                    WHERE m.MemberId = @id
                      AND m.IsDeleted = 0
                      AND m.IsActive = 1
                      AND m.MemberCode NOT LIKE '%\_del\_%' ESCAPE '\'
                    LIMIT 1;";
                cmd.Parameters.AddWithValue("@id", id);

                using var r = cmd.ExecuteReader();
                if (!r.Read()) return NotFound(new { success = false, message = "Member not found." });

                var uid = r.IsDBNull(1) ? "" : r.GetString(1);
                opBalByUid.TryGetValue(uid, out var opMap);
                return Ok(new { success = true, data = MapMember(r, societyId, opMap, socArea) });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] MemberModel model)
        {
            if (model == null || model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.MemName))
                return BadRequest(new { success = false, message = "SocietyId and MemName are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var code = string.IsNullOrWhiteSpace(model.MemCode)
                    ? (!string.IsNullOrWhiteSpace(model.FlatNo) ? model.FlatNo.Trim() : $"MEM-{DateTime.UtcNow:yyyyMMddHHmmss}")
                    : model.MemCode.Trim();
                int newId;
                string newUid = Guid.NewGuid().ToString("D");

                using (var conn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "MEMBER_CREATE"))
                {
                    EnsurePropertyUnitColumns(conn);
                    var socArea = ReadSocietyAreaConfig(conn);
                    if (string.IsNullOrWhiteSpace(model.AreaType)) model.AreaType = socArea.AreaType;
                    if (string.IsNullOrWhiteSpace(model.AreaCategory)) model.AreaCategory = socArea.AreaCategory;
                    if (string.IsNullOrWhiteSpace(model.AreaUnit)) model.AreaUnit = socArea.AreaUnit;
                    int? unitId = UpsertPropertyUnit(conn, null, model, code);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        INSERT INTO SocMember
                            (MemberUid, UnitId, MemberCode, MemberName, Email, Mobile, OccupancyType, MembershipDate,
                             IsActive, IsDeleted, MemberType, MembershipStatus, PanNo, Address, Shareholding, UpdatedAtUtc)
                        VALUES
                            (@uid, @unitId, @code, @name, @email, @mobile, @occ, @mdate,
                             1, 0, @mtype, 'ACTIVE', @pan, @addr, @shares, datetime('now'));
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@uid", newUid);
                    cmd.Parameters.AddWithValue("@unitId", unitId.HasValue ? (object)unitId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@code", code);
                    cmd.Parameters.AddWithValue("@name", model.MemName.Trim());
                    cmd.Parameters.AddWithValue("@email", (object?)model.Email ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@mobile", (object?)model.ContactNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@occ", (object?)model.NonOccApplicable ?? "No");
                    cmd.Parameters.AddWithValue("@mdate", model.EntryDate.HasValue ? model.EntryDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@mtype", string.IsNullOrWhiteSpace(model.MemberType) ? "Owner" : model.MemberType.Trim());
                    cmd.Parameters.AddWithValue("@pan", (object?)model.PANNo ?? DBNull.Value);
                    var addr = string.Join(" ", new[] { model.Building, model.Wing, model.FlatNo }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    cmd.Parameters.AddWithValue("@addr", string.IsNullOrWhiteSpace(addr) ? (object)DBNull.Value : addr);
                    cmd.Parameters.AddWithValue("@shares", model.Shares);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                SaveMemberOpBalances(mgr, model.SocietyId, model.FyCode, newUid, model);
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, null, "SOCIETY_CORE", "SocMember", newId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Member created successfully.", memberId = newId, memberUid = newUid });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Member code already exists in this society." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] MemberModel model)
        {
            if (model == null || model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                int rows;
                string existingUid = "";
                using (var conn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "MEMBER_UPDATE"))
                {
                    EnsurePropertyUnitColumns(conn);
                    var socArea = ReadSocietyAreaConfig(conn);
                    if (string.IsNullOrWhiteSpace(model.AreaType)) model.AreaType = socArea.AreaType;
                    if (string.IsNullOrWhiteSpace(model.AreaCategory)) model.AreaCategory = socArea.AreaCategory;
                    if (string.IsNullOrWhiteSpace(model.AreaUnit)) model.AreaUnit = socArea.AreaUnit;
                    int? existingUnitId = null;
                    string existingCode = "";
                    using (var getU = conn.CreateCommand())
                    {
                        getU.CommandText = "SELECT UnitId, MemberCode, MemberUid FROM SocMember WHERE MemberId = @id AND IsDeleted = 0 LIMIT 1;";
                        getU.Parameters.AddWithValue("@id", id);
                        using var ur = getU.ExecuteReader();
                        if (!ur.Read()) return NotFound(new { success = false, message = "Member not found." });
                        if (!ur.IsDBNull(0)) existingUnitId = Convert.ToInt32(ur.GetValue(0));
                        existingCode = ur.IsDBNull(1) ? "" : ur.GetString(1);
                        existingUid = ur.IsDBNull(2) ? "" : ur.GetString(2);
                    }

                    var unitId = UpsertPropertyUnit(conn, existingUnitId, model, string.IsNullOrWhiteSpace(model.MemCode) ? existingCode : model.MemCode.Trim());

                    using var cmd = conn.CreateCommand();
                    var addr = string.Join(" ", new[] { model.Building, model.Wing, model.FlatNo }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    cmd.CommandText = @"
                        UPDATE SocMember SET
                            UnitId        = COALESCE(@unitId, UnitId),
                            MemberCode    = COALESCE(@code, MemberCode),
                            MemberName    = @name,
                            Email         = @email,
                            Mobile        = @mobile,
                            OccupancyType = @occ,
                            MembershipDate= @mdate,
                            MemberType    = @mtype,
                            PanNo         = @pan,
                            Address       = COALESCE(@addr, Address),
                            Shareholding  = @shares,
                            UpdatedAtUtc  = datetime('now')
                        WHERE MemberId = @id AND IsDeleted = 0;";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@unitId", unitId.HasValue ? (object)unitId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@code", string.IsNullOrWhiteSpace(model.MemCode) ? (object)DBNull.Value : model.MemCode.Trim());
                    cmd.Parameters.AddWithValue("@name", model.MemName.Trim());
                    cmd.Parameters.AddWithValue("@email", (object?)model.Email ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@mobile", (object?)model.ContactNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@occ", (object?)model.NonOccApplicable ?? "No");
                    cmd.Parameters.AddWithValue("@mdate", model.EntryDate.HasValue ? model.EntryDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@mtype", string.IsNullOrWhiteSpace(model.MemberType) ? "Owner" : model.MemberType.Trim());
                    cmd.Parameters.AddWithValue("@pan", (object?)model.PANNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@addr", string.IsNullOrWhiteSpace(addr) ? (object)DBNull.Value : addr);
                    cmd.Parameters.AddWithValue("@shares", model.Shares);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Member not found." });
                if (!string.IsNullOrWhiteSpace(existingUid))
                    SaveMemberOpBalances(mgr, model.SocietyId, model.FyCode, existingUid, model);
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, null, "SOCIETY_CORE", "SocMember", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Member updated successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                string memUid = "", memCode = "", memName = "";
                using (var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_DELETE_CHK"))
                using (var getCmd = conn.CreateCommand())
                {
                    getCmd.CommandText = "SELECT MemberUid, MemberCode, MemberName FROM SocMember WHERE MemberId = @id AND IsDeleted = 0 AND IsActive = 1 LIMIT 1;";
                    getCmd.Parameters.AddWithValue("@id", id);
                    using var r = getCmd.ExecuteReader();
                    if (!r.Read())
                        return NotFound(new { success = false, message = "Member not found." });
                    memUid = r.IsDBNull(0) ? "" : r.GetString(0);
                    memCode = r.IsDBNull(1) ? "" : r.GetString(1);
                    memName = r.IsDBNull(2) ? "" : r.GetString(2);
                }

                // Check FY financial dependencies (bills or opening balance) before allowing delete
                try
                {
                    var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                    using var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_DELETE_FY_CHK");
                    decimal opBalSum = 0m;
                    long billCount = 0;
                    using (var obCmd = fyConn.CreateCommand())
                    {
                        obCmd.CommandText = "SELECT COALESCE(SUM(ABS(OpPrincipal) + ABS(OpInterest)), 0) FROM SocMemberOpBalance WHERE MemberUid = @uid;";
                        obCmd.Parameters.AddWithValue("@uid", memUid);
                        opBalSum = Convert.ToDecimal(obCmd.ExecuteScalar() ?? 0m);
                    }
                    using (var bCmd = fyConn.CreateCommand())
                    {
                        bCmd.CommandText = "SELECT COUNT(*) FROM SocMemberBill WHERE (MemberUid = @uid OR MemberId = @mid) AND COALESCE(IsDeleted, 0) = 0 AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                        bCmd.Parameters.AddWithValue("@uid", memUid);
                        bCmd.Parameters.AddWithValue("@mid", id);
                        billCount = Convert.ToInt64(bCmd.ExecuteScalar() ?? 0L);
                    }

                    if (billCount > 0 || opBalSum > 0m)
                    {
                        var reason = billCount > 0
                            ? $"{billCount} generated bill(s)"
                            : $"non-zero opening balance (₹ {opBalSum:N2})";
                        return Conflict(new
                        {
                            success = false,
                            message = $"Cannot delete member '{memName}' ({memCode}): member has {reason} in {resolvedFy}."
                        });
                    }
                }
                catch { /* If no FY exists yet, allow delete */ }

                var delCode = memCode.Contains("_del_", StringComparison.OrdinalIgnoreCase) ? memCode : $"{memCode}_del_{id}";
                int rows;
                using (var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_DELETE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocMember
                        SET MemberCode = @delCode,
                            IsDeleted = 1,
                            IsActive = 0,
                            DeletedAtUtc = datetime('now'),
                            UpdatedAtUtc = datetime('now')
                        WHERE MemberId = @id AND IsDeleted = 0;";
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@delCode", delCode);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Member not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, null, "SOCIETY_CORE", "SocMember", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Member deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}/statement")]
        public IActionResult GetStatement(int id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                string memUid = "", memName = "", memCode = "";
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_STMT_MEM"))
                using (var cmd = socConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT MemberUid, MemberCode, MemberName FROM SocMember WHERE MemberId = @id LIMIT 1;";
                    cmd.Parameters.AddWithValue("@id", id);
                    using var r = cmd.ExecuteReader();
                    if (!r.Read()) return NotFound(new { success = false, message = "Member not found." });
                    memUid = r.GetString(0);
                    memCode = r.IsDBNull(1) ? "" : r.GetString(1);
                    memName = r.IsDBNull(2) ? "" : r.GetString(2);
                }

                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                var bills = new List<object>();
                decimal opPrin = 0m, opInt = 0m;
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_STMT_FY"))
                {
                    using (var obCmd = fyConn.CreateCommand())
                    {
                        obCmd.CommandText = "SELECT COALESCE(SUM(OpPrincipal), 0), COALESCE(SUM(OpInterest), 0) FROM SocMemberOpBalance WHERE MemberUid = @uid;";
                        obCmd.Parameters.AddWithValue("@uid", memUid);
                        using var r = obCmd.ExecuteReader();
                        if (r.Read())
                        {
                            opPrin = Convert.ToDecimal(r.GetValue(0));
                            opInt = Convert.ToDecimal(r.GetValue(1));
                        }
                    }

                    using (var bCmd = fyConn.CreateCommand())
                    {
                        bCmd.CommandText = "SELECT BillId, BillNo, BillDate, TotalAmount, PaidAmount, Status FROM SocMemberBill WHERE MemberUid = @uid ORDER BY BillDate, BillId;";
                        bCmd.Parameters.AddWithValue("@uid", memUid);
                        using var r = bCmd.ExecuteReader();
                        while (r.Read())
                        {
                            bills.Add(new
                            {
                                billId = r.GetInt32(0),
                                billNo = r.IsDBNull(1) ? "" : r.GetString(1),
                                billDate = r.IsDBNull(2) ? "" : r.GetString(2),
                                totalAmount = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3)),
                                paidAmount = r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4)),
                                status = r.IsDBNull(5) ? "" : r.GetString(5)
                            });
                        }
                    }
                }

                return Ok(new
                {
                    success = true,
                    member = new { memberId = id, memberUid = memUid, memCode, memName, opPrincipal = opPrin, opInterest = opInt },
                    fyCode = resolvedFy,
                    bills
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("{id:int}/transfer")]
        public IActionResult ExecuteTransfer(int id, [FromBody] TransferModel model, [FromQuery] int societyId = 1)
        {
            if (societyId <= 0) societyId = 1;
            if (model == null || string.IsNullOrWhiteSpace(model.TransfereeName))
                return BadRequest(new { success = false, message = "TransfereeName is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                using (var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_TRANSFER"))
                using (var tx = conn.BeginTransaction())
                {
                    string oldName;
                    using (var getCmd = conn.CreateCommand())
                    {
                        getCmd.Transaction = tx;
                        getCmd.CommandText = "SELECT MemberName FROM SocMember WHERE MemberId = @id AND IsDeleted = 0;";
                        getCmd.Parameters.AddWithValue("@id", id);
                        var obj = getCmd.ExecuteScalar();
                        if (obj == null) return NotFound(new { success = false, message = "Member not found." });
                        oldName = obj.ToString() ?? "";
                    }

                    using (var insTr = conn.CreateCommand())
                    {
                        insTr.Transaction = tx;
                        insTr.CommandText = @"
                            INSERT INTO SocMemberTransfer (MemberId, FromName, ToName, TransferDate, ResolutionNo, Remarks)
                            VALUES (@mid, @from, @to, @tdate, @res, @rem);";
                        insTr.Parameters.AddWithValue("@mid", id);
                        insTr.Parameters.AddWithValue("@from", oldName);
                        insTr.Parameters.AddWithValue("@to", model.TransfereeName.Trim());
                        insTr.Parameters.AddWithValue("@tdate", (model.TransferDate ?? DateTime.UtcNow).ToString("yyyy-MM-dd"));
                        insTr.Parameters.AddWithValue("@res", (object?)model.ResolutionNo ?? DBNull.Value);
                        insTr.Parameters.AddWithValue("@rem", (object?)model.Remarks ?? DBNull.Value);
                        insTr.ExecuteNonQuery();
                    }

                    using (var upd = conn.CreateCommand())
                    {
                        upd.Transaction = tx;
                        upd.CommandText = @"
                            UPDATE SocMember SET
                                PreviousName = @oldName,
                                MemberName   = @newName,
                                Mobile       = COALESCE(@mob, Mobile),
                                Email        = COALESCE(@email, Email),
                                UpdatedAtUtc = datetime('now')
                            WHERE MemberId = @id;";
                        upd.Parameters.AddWithValue("@oldName", oldName);
                        upd.Parameters.AddWithValue("@newName", model.TransfereeName.Trim());
                        upd.Parameters.AddWithValue("@mob", string.IsNullOrWhiteSpace(model.NewMobilePhone) ? (object)DBNull.Value : model.NewMobilePhone.Trim());
                        upd.Parameters.AddWithValue("@email", string.IsNullOrWhiteSpace(model.NewEmailID) ? (object)DBNull.Value : model.NewEmailID.Trim());
                        upd.Parameters.AddWithValue("@id", id);
                        upd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, null, "SOCIETY_CORE", "SocMemberTransfer", id.ToString(), "CREATE");
                return Ok(new { success = true, message = "Membership transfer completed successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}/transfers")]
        public IActionResult GetTransfers(int id, [FromQuery] int societyId = 1)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                using var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_TRANSFERS_LIST");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT TransferId, MemberId, FromName, ToName, TransferDate, ResolutionNo, Remarks
                    FROM SocMemberTransfer
                    WHERE MemberId = @id
                    ORDER BY TransferId DESC;";
                cmd.Parameters.AddWithValue("@id", id);

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        transferId = r.GetInt32(0),
                        memberId = r.GetInt32(1),
                        fromName = r.IsDBNull(2) ? "" : r.GetString(2),
                        toName = r.IsDBNull(3) ? "" : r.GetString(3),
                        transferDate = r.IsDBNull(4) ? "" : r.GetString(4),
                        resolutionNo = r.IsDBNull(5) ? "" : r.GetString(5),
                        remarks = r.IsDBNull(6) ? "" : r.GetString(6)
                    });
                }

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("bulk-reassign")]
        public IActionResult BulkReassign([FromBody] BulkReassignModel model, [FromQuery] int societyId = 1)
        {
            if (societyId <= 0) societyId = 1;
            if (model == null || model.MemberIds == null || model.MemberIds.Count == 0)
                return BadRequest(new { success = false, message = "MemberIds are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var addr = string.Join(" ", new[] { model.Building, model.Wing }.Where(s => !string.IsNullOrWhiteSpace(s)));
                using (var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEMBER_BULK_REASSIGN"))
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var mid in model.MemberIds)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE SocMember SET Address = @addr, UpdatedAtUtc = datetime('now') WHERE MemberId = @id;";
                        cmd.Parameters.AddWithValue("@addr", addr);
                        cmd.Parameters.AddWithValue("@id", mid);
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, null, "SOCIETY_CORE", "SocMember", "BULK", "UPDATE");
                return Ok(new { success = true, message = $"Updated {model.MemberIds.Count} members." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}/bill-breakup")]
        public IActionResult GetMemberBillBreakup(int id, [FromQuery] int societyId = 0, [FromQuery] int billTypeId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                string memUid;
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "MEM_BREAKUP_UID"))
                using (var cmd = socConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT MemberUid FROM SocMember WHERE MemberId = @id LIMIT 1;";
                    cmd.Parameters.AddWithValue("@id", id);
                    var obj = cmd.ExecuteScalar();
                    if (obj == null) return NotFound(new { success = false, message = "Member not found." });
                    memUid = obj.ToString() ?? "";
                }

                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                var heads = new List<object>();
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEM_BREAKUP_GET"))
                using (var cmd = fyConn.CreateCommand())
                {
                    var btFilter = billTypeId > 0 ? "AND BillTypeId = @btId" : "";
                    cmd.CommandText = $"SELECT BillTypeId, AccountCode, Amount FROM LegacyBillingMatrix WHERE MemberUid = @uid {btFilter} ORDER BY AccountCode;";
                    cmd.Parameters.AddWithValue("@uid", memUid);
                    if (billTypeId > 0) cmd.Parameters.AddWithValue("@btId", billTypeId);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        heads.Add(new
                        {
                            billTypeId = r.IsDBNull(0) ? 0 : r.GetInt32(0),
                            accCode = r.IsDBNull(1) ? "" : r.GetString(1),
                            amount = r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2))
                        });
                    }
                }

                return Ok(new { success = true, memberId = id, billTypeId, fyCode = resolvedFy, heads });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("{id:int}/bill-breakup")]
        public IActionResult SaveMemberBillBreakup(int id, [FromBody] MemberBillBreakupSaveModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                string memUid;
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "MEM_BREAKUP_UID"))
                using (var cmd = socConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT MemberUid FROM SocMember WHERE MemberId = @id LIMIT 1;";
                    cmd.Parameters.AddWithValue("@id", id);
                    var obj = cmd.ExecuteScalar();
                    if (obj == null) return NotFound(new { success = false, message = "Member not found." });
                    memUid = obj.ToString() ?? "";
                }

                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode);
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "MEM_BREAKUP_SAVE"))
                using (var tx = fyConn.BeginTransaction())
                {
                    foreach (var h in model.Heads)
                    {
                        using var del = fyConn.CreateCommand();
                        del.Transaction = tx;
                        del.CommandText = "DELETE FROM LegacyBillingMatrix WHERE MemberUid = @uid AND BillTypeId = @btId AND AccountCode = @code;";
                        del.Parameters.AddWithValue("@uid", memUid);
                        del.Parameters.AddWithValue("@btId", model.BillTypeId);
                        del.Parameters.AddWithValue("@code", h.AccCode);
                        del.ExecuteNonQuery();

                        using var ins = fyConn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO LegacyBillingMatrix (BillTypeId, MemberUid, AccountCode, Amount, UpdatedAtUtc) VALUES (@btId, @uid, @code, @amt, datetime('now'));";
                        ins.Parameters.AddWithValue("@btId", model.BillTypeId);
                        ins.Parameters.AddWithValue("@uid", memUid);
                        ins.Parameters.AddWithValue("@code", h.AccCode);
                        ins.Parameters.AddWithValue("@amt", h.Amount);
                        ins.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "LegacyBillingMatrix", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Member bill breakup saved." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("bulk-import")]
        public IActionResult BulkImport([FromBody] BulkImportRequestDto req, [FromQuery] string? fyCode = null)
        {
            if (req == null || req.SocietyId <= 0 || req.Members == null)
                return BadRequest(new { success = false, message = "SocietyId and Members list are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                int inserted = 0;
                var skipped = new List<object>();
                var details = new List<object>();
                var opBalQueue = new List<(string MemberUid, MemberModel Model)>();

                using (var conn = SqliteScopeHelper.OpenSociety(mgr, req.SocietyId, "MEMBER_BULK_IMPORT"))
                {
                    EnsurePropertyUnitColumns(conn);
                    var socArea = ReadSocietyAreaConfig(conn);
                    var existingCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var ec = conn.CreateCommand())
                    {
                        ec.CommandText = "SELECT MemberCode FROM SocMember WHERE IsDeleted = 0;";
                        using var r = ec.ExecuteReader();
                        while (r.Read()) if (!r.IsDBNull(0)) existingCodes.Add(r.GetString(0).Trim());
                    }

                    int rowNum = 0;
                    foreach (var m in req.Members)
                    {
                        rowNum++;
                        var code = (m.MemCode ?? m.FlatNo ?? "").Trim();
                        var name = (m.Person1 ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
                        {
                            skipped.Add(new { row = rowNum, reason = "Missing MemberCode or Name" });
                            continue;
                        }
                        if (existingCodes.Contains(code))
                        {
                            skipped.Add(new { row = rowNum, memberCode = code, reason = "Duplicate code" });
                            continue;
                        }

                        var opDict = new Dictionary<string, MemberOpBalItemDto>(StringComparer.OrdinalIgnoreCase);
                        if (m.OpeningBalances != null && m.OpeningBalances.Count > 0)
                        {
                            foreach (var ob in m.OpeningBalances)
                            {
                                var bt = string.IsNullOrWhiteSpace(ob.BillTypeName) ? "Maintenance" : ob.BillTypeName.Trim();
                                if (ob.Principal != 0m || ob.Interest != 0m)
                                    opDict[bt] = new MemberOpBalItemDto { Principal = ob.Principal, Interest = ob.Interest };
                            }
                        }
                        else if ((m.OpPrincipal ?? 0m) != 0m || (m.OpInterest ?? 0m) != 0m)
                        {
                            var bt = string.IsNullOrWhiteSpace(m.BillType) ? "Maintenance" : m.BillType.Trim();
                            opDict[bt] = new MemberOpBalItemDto { Principal = m.OpPrincipal ?? 0m, Interest = m.OpInterest ?? 0m };
                        }

                        var memModel = new MemberModel
                        {
                            SocietyId = req.SocietyId,
                            FyCode = fyCode ?? req.FyCode,
                            MemCode = code,
                            MemName = name,
                            FlatNo = m.FlatNo,
                            Wing = m.Wing,
                            Floor = m.Floor,
                            UnitType = !string.IsNullOrWhiteSpace(m.UnitType) ? m.UnitType : m.Type,
                            FlatType = m.FlatType,
                            Building = m.Building,
                            AreaSqft = m.AreaValue ?? 0m,
                            AreaType = !string.IsNullOrWhiteSpace(m.AreaType) ? m.AreaType.Trim() : socArea.AreaType,
                            AreaCategory = !string.IsNullOrWhiteSpace(m.AreaCategory) ? m.AreaCategory.Trim() : socArea.AreaCategory,
                            AreaUnit = !string.IsNullOrWhiteSpace(m.AreaUnit) ? m.AreaUnit.Trim() : socArea.AreaUnit,
                            OpPrincipal = m.OpPrincipal ?? 0m,
                            OpInterest = m.OpInterest ?? 0m,
                            OpBalances = opDict
                        };

                        int? unitId = UpsertPropertyUnit(conn, null, memModel, code);
                        var newUid = Guid.NewGuid().ToString("D");

                        using var ins = conn.CreateCommand();
                        ins.CommandText = @"
                            INSERT INTO SocMember
                                (MemberUid, UnitId, MemberCode, MemberName, Email, Mobile, MemberType, MembershipStatus, PanNo, Address, IsActive, IsDeleted, UpdatedAtUtc)
                            VALUES
                                (@uid, @unitId, @code, @name, @email, @mob, @mtype, 'ACTIVE', @pan, @addr, 1, 0, datetime('now'));
                            SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("@uid", newUid);
                        ins.Parameters.AddWithValue("@unitId", unitId.HasValue ? (object)unitId.Value : DBNull.Value);
                        ins.Parameters.AddWithValue("@code", code);
                        ins.Parameters.AddWithValue("@name", name);
                        ins.Parameters.AddWithValue("@email", (object?)m.Email ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@mob", (object?)m.ContactNo ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@mtype", string.IsNullOrWhiteSpace(m.Type) ? "Owner" : m.Type.Trim());
                        ins.Parameters.AddWithValue("@pan", (object?)m.PANNo ?? DBNull.Value);
                        var addr = string.Join(" ", new[] { m.Building, m.Wing, m.FlatNo }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        ins.Parameters.AddWithValue("@addr", string.IsNullOrWhiteSpace(addr) ? (object)DBNull.Value : addr);
                        var newId = Convert.ToInt32(ins.ExecuteScalar());

                        if (opDict.Count > 0)
                            opBalQueue.Add((newUid, memModel));

                        existingCodes.Add(code);
                        inserted++;
                        details.Add(new { row = rowNum, action = "INSERTED", memberCode = code, memberName = name, memberId = newId });
                    }
                }

                foreach (var (uid, memModel) in opBalQueue)
                    SaveMemberOpBalances(mgr, req.SocietyId, fyCode ?? req.FyCode, uid, memModel);

                SqliteScopeHelper.NotifyCommitted(mgr, req.SocietyId, null, "SOCIETY_CORE", "SocMember", "BULK_IMPORT", "IMPORT");
                return Ok(new
                {
                    success = true,
                    message = $"Bulk import completed! Total: {req.Members.Count}, Inserted: {inserted}, Skipped: {skipped.Count}",
                    summary = new { total = req.Members.Count, inserted, skipped = skipped.Count, updated = 0, unchanged = 0, errors = 0 },
                    skippedMembers = skipped,
                    details
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static (string AreaType, string AreaCategory, string AreaUnit) ReadSocietyAreaConfig(SqliteConnection conn)
        {
            string areaType = "", areaCategory = "", areaUnit = "Sq.Ft";
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT DocumentRefsJson
                    FROM SocietyInfo
                    WHERE COALESCE(IsDeleted, 0) = 0 AND COALESCE(IsActive, 1) = 1
                    ORDER BY SocietyId ASC
                    LIMIT 1;";
                var raw = cmd.ExecuteScalar()?.ToString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    using var doc = JsonDocument.Parse(raw);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("AreaType", out var at) || root.TryGetProperty("areaType", out at))
                        areaType = at.GetString()?.Trim() ?? "";
                    if (root.TryGetProperty("AreaCategory", out var ac) || root.TryGetProperty("areaCategory", out ac))
                        areaCategory = ac.GetString()?.Trim() ?? "";
                    if (root.TryGetProperty("AreaUnit", out var au) || root.TryGetProperty("areaUnit", out au))
                    {
                        var u = au.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(u)) areaUnit = u;
                    }
                }
            }
            catch { }
            return (areaType, areaCategory, areaUnit);
        }

        private static object MapMember(SqliteDataReader r, int societyId, Dictionary<string, MemberOpBalItemDto>? opBalances = null, (string AreaType, string AreaCategory, string AreaUnit)? socArea = null)
        {
            string S(string col)
            {
                try { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? ""; }
                catch { return ""; }
            }
            int I(string col)
            {
                try { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i)); }
                catch { return 0; }
            }
            decimal D(string col)
            {
                try { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetValue(i)); }
                catch { return 0m; }
            }
            bool B(string col)
            {
                try { var i = r.GetOrdinal(col); return !r.IsDBNull(i) && Convert.ToInt32(r.GetValue(i)) != 0; }
                catch { return false; }
            }

            var id = I("MemberId");
            var code = S("MemberCode");
            var unitNo = S("UnitNo");
            decimal mainPrin = 0m, mainInt = 0m;
            if (opBalances != null && opBalances.Count > 0)
            {
                if (opBalances.TryGetValue("Maintenance", out var mBal))
                {
                    mainPrin = mBal.Principal;
                    mainInt = mBal.Interest;
                }
                else
                {
                    foreach (var kv in opBalances.Values)
                    {
                        mainPrin += kv.Principal;
                        mainInt += kv.Interest;
                    }
                }
            }
            var unitAreaType = S("UnitAreaType");
            var unitAreaCat = S("UnitAreaCategory");
            var unitAreaUnit = S("UnitAreaUnit");
            var resolvedAreaType = !string.IsNullOrWhiteSpace(unitAreaType) ? unitAreaType : (socArea?.AreaType ?? "");
            var resolvedAreaCat = !string.IsNullOrWhiteSpace(unitAreaCat) ? unitAreaCat : (socArea?.AreaCategory ?? "");
            var resolvedAreaUnit = !string.IsNullOrWhiteSpace(unitAreaUnit) ? unitAreaUnit : (!string.IsNullOrWhiteSpace(socArea?.AreaUnit) ? socArea!.Value.AreaUnit : "Sq.Ft");

            return new
            {
                memberId = id,
                memberUid = S("MemberUid"),
                societyId,
                memCode = code,
                flatNo = string.IsNullOrWhiteSpace(unitNo) ? code : unitNo,
                memName = S("MemberName"),
                memMarName = "",
                building = S("UnitBuilding"),
                wing = S("UnitWing"),
                floor = S("UnitFloor"),
                unitType = S("UnitType"),
                flatType = S("UnitFlatType"),
                areaSqft = D("UnitAreaSqFt"),
                sqft = D("UnitAreaSqFt"),
                areaType = resolvedAreaType,
                areaCategory = resolvedAreaCat,
                areaUnit = resolvedAreaUnit,
                opPrincipal = mainPrin,
                opInterest = mainInt,
                opBalances = opBalances ?? new Dictionary<string, MemberOpBalItemDto>(StringComparer.OrdinalIgnoreCase),
                address = S("Address"),
                contactNo = S("Mobile"),
                email = S("Email"),
                panNo = S("PanNo"),
                memberType = string.IsNullOrWhiteSpace(S("MemberType")) ? "Owner" : S("MemberType"),
                membershipStatus = string.IsNullOrWhiteSpace(S("MembershipStatus")) ? "ACTIVE" : S("MembershipStatus"),
                entryDate = string.IsNullOrWhiteSpace(S("MembershipDate")) ? null : S("MembershipDate"),
                shares = I("Shareholding"),
                previousName = S("PreviousName"),
                occupancyType = S("OccupancyType"),
                isActive = B("IsActive"),
                isDeleted = B("IsDeleted"),
                createdAt = S("CreatedAtUtc")
            };
        }

        private static void EnsurePropertyUnitColumns(SqliteConnection conn)
        {
            try
            {
                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pragma = conn.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA table_info(SocPropertyUnit);";
                    using var r = pragma.ExecuteReader();
                    while (r.Read())
                    {
                        var col = r.IsDBNull(1) ? "" : r.GetString(1);
                        if (!string.IsNullOrWhiteSpace(col)) existing.Add(col);
                    }
                }
                foreach (var col in new[] { "FlatType", "AreaType", "AreaCategory", "AreaUnit" })
                {
                    if (!existing.Contains(col))
                    {
                        using var alt = conn.CreateCommand();
                        alt.CommandText = $"ALTER TABLE SocPropertyUnit ADD COLUMN {col} TEXT;";
                        alt.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }

        private static int? UpsertPropertyUnit(SqliteConnection conn, int? existingUnitId, MemberModel model, string fallbackCode)
        {
            var unitNo = !string.IsNullOrWhiteSpace(model.FlatNo)
                ? model.FlatNo.Trim()
                : (!string.IsNullOrWhiteSpace(model.UnitNo) ? model.UnitNo.Trim() : fallbackCode);
            if (string.IsNullOrWhiteSpace(unitNo)) return existingUnitId;

            var wing = (model.Wing ?? "").Trim();
            var building = (model.Building ?? "").Trim();
            var floor = (model.Floor ?? "").Trim();
            var unitType = string.IsNullOrWhiteSpace(model.UnitType) ? "Residential" : model.UnitType.Trim();
            var flatType = (model.FlatType ?? "").Trim();
            var area = model.AreaSqft;
            var areaType = (model.AreaType ?? "").Trim();
            var areaCat = (model.AreaCategory ?? "").Trim();
            var areaUnit = (model.AreaUnit ?? "").Trim();

            if (existingUnitId.HasValue && existingUnitId.Value > 0)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = @"
                    UPDATE SocPropertyUnit
                    SET Wing = @wing,
                        Building = @bldg,
                        Floor = @floor,
                        UnitNo = @unitNo,
                        UnitType = @utype,
                        FlatType = @ftype,
                        AreaSqFt = @area,
                        AreaType = COALESCE(NULLIF(@atype, ''), AreaType),
                        AreaCategory = COALESCE(NULLIF(@acat, ''), AreaCategory),
                        AreaUnit = COALESCE(NULLIF(@aunit, ''), AreaUnit),
                        ShareCount = @shares,
                        UpdatedAtUtc = datetime('now')
                    WHERE UnitId = @uid;";
                upd.Parameters.AddWithValue("@wing", string.IsNullOrEmpty(wing) ? (object)DBNull.Value : wing);
                upd.Parameters.AddWithValue("@bldg", string.IsNullOrEmpty(building) ? (object)DBNull.Value : building);
                upd.Parameters.AddWithValue("@floor", string.IsNullOrEmpty(floor) ? (object)DBNull.Value : floor);
                upd.Parameters.AddWithValue("@unitNo", unitNo);
                upd.Parameters.AddWithValue("@utype", unitType);
                upd.Parameters.AddWithValue("@ftype", string.IsNullOrEmpty(flatType) ? (object)DBNull.Value : flatType);
                upd.Parameters.AddWithValue("@area", area);
                upd.Parameters.AddWithValue("@atype", areaType);
                upd.Parameters.AddWithValue("@acat", areaCat);
                upd.Parameters.AddWithValue("@aunit", areaUnit);
                upd.Parameters.AddWithValue("@shares", model.Shares);
                upd.Parameters.AddWithValue("@uid", existingUnitId.Value);
                upd.ExecuteNonQuery();
                return existingUnitId.Value;
            }

            using (var chk = conn.CreateCommand())
            {
                chk.CommandText = "SELECT UnitId FROM SocPropertyUnit WHERE COALESCE(Wing, '') = @wing AND UnitNo = @unitNo LIMIT 1;";
                chk.Parameters.AddWithValue("@wing", wing);
                chk.Parameters.AddWithValue("@unitNo", unitNo);
                var found = chk.ExecuteScalar();
                if (found != null && found != DBNull.Value)
                {
                    var foundId = Convert.ToInt32(found);
                    return UpsertPropertyUnit(conn, foundId, model, fallbackCode);
                }
            }

            using (var ins = conn.CreateCommand())
            {
                ins.CommandText = @"
                    INSERT INTO SocPropertyUnit
                        (UnitUid, Wing, Building, Floor, UnitNo, UnitType, FlatType, AreaSqFt, AreaType, AreaCategory, AreaUnit, ShareCount, IsActive, UpdatedAtUtc)
                    VALUES
                        (@uuid, @wing, @bldg, @floor, @unitNo, @utype, @ftype, @area, @atype, @acat, @aunit, @shares, 1, datetime('now'));
                    SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("@uuid", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@wing", string.IsNullOrEmpty(wing) ? (object)DBNull.Value : wing);
                ins.Parameters.AddWithValue("@bldg", string.IsNullOrEmpty(building) ? (object)DBNull.Value : building);
                ins.Parameters.AddWithValue("@floor", string.IsNullOrEmpty(floor) ? (object)DBNull.Value : floor);
                ins.Parameters.AddWithValue("@unitNo", unitNo);
                ins.Parameters.AddWithValue("@utype", unitType);
                ins.Parameters.AddWithValue("@ftype", string.IsNullOrEmpty(flatType) ? (object)DBNull.Value : flatType);
                ins.Parameters.AddWithValue("@area", area);
                ins.Parameters.AddWithValue("@atype", string.IsNullOrEmpty(areaType) ? (object)DBNull.Value : areaType);
                ins.Parameters.AddWithValue("@acat", string.IsNullOrEmpty(areaCat) ? (object)DBNull.Value : areaCat);
                ins.Parameters.AddWithValue("@aunit", string.IsNullOrEmpty(areaUnit) ? (object)DBNull.Value : areaUnit);
                ins.Parameters.AddWithValue("@shares", model.Shares);
                return Convert.ToInt32(ins.ExecuteScalar());
            }
        }

        private static Dictionary<string, Dictionary<string, MemberOpBalItemDto>> LoadOpBalancesByMemberUid(
            JeevikaERP.Database.Foundation.DatabaseManager mgr, int societyId, string? fyCode)
        {
            var map = new Dictionary<string, Dictionary<string, MemberOpBalItemDto>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_OPBAL_LIST");
                using var cmd = fyConn.CreateCommand();
                cmd.CommandText = "SELECT MemberUid, COALESCE(NULLIF(TRIM(BillType), ''), 'Maintenance') AS BT, OpPrincipal, OpInterest FROM SocMemberOpBalance WHERE MemberUid IS NOT NULL;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var uid = r.GetString(0);
                    var bt = r.GetString(1);
                    var prin = r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2));
                    var intr = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3));
                    if (!map.TryGetValue(uid, out var inner))
                    {
                        inner = new Dictionary<string, MemberOpBalItemDto>(StringComparer.OrdinalIgnoreCase);
                        map[uid] = inner;
                    }
                    inner[bt] = new MemberOpBalItemDto { Principal = prin, Interest = intr };
                }
            }
            catch { }
            return map;
        }

        private static void SaveMemberOpBalances(
            JeevikaERP.Database.Foundation.DatabaseManager mgr, int societyId, string? fyCode, string memberUid, MemberModel model)
        {
            if (string.IsNullOrWhiteSpace(memberUid)) return;
            var entries = new Dictionary<string, MemberOpBalItemDto>(StringComparer.OrdinalIgnoreCase);
            if (model.OpBalances != null && model.OpBalances.Count > 0)
            {
                foreach (var kv in model.OpBalances)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                        entries[kv.Key.Trim()] = kv.Value;
                }
            }
            else if (model.OpPrincipal != 0m || model.OpInterest != 0m)
            {
                entries["Maintenance"] = new MemberOpBalItemDto { Principal = model.OpPrincipal, Interest = model.OpInterest };
            }
            if (entries.Count == 0) return;

            try
            {
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "MEMBER_OPBAL_SAVE");

                var btMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var btCmd = fyConn.CreateCommand();
                    btCmd.CommandText = "SELECT BillTypeId, BillTypeName FROM SocBillType WHERE IsDeleted = 0;";
                    using var br = btCmd.ExecuteReader();
                    while (br.Read())
                    {
                        var bname = br.IsDBNull(1) ? "" : br.GetString(1).Trim();
                        if (!string.IsNullOrEmpty(bname)) btMap[bname] = br.GetInt32(0);
                    }
                }
                catch { }

                using var tx = fyConn.BeginTransaction();
                foreach (var kv in entries)
                {
                    var btName = kv.Key;
                    var btId = btMap.TryGetValue(btName, out var foundBtId) ? foundBtId : 0;
                    using var up = fyConn.CreateCommand();
                    up.Transaction = tx;
                    up.CommandText = @"
                        INSERT INTO SocMemberOpBalance
                            (SourceSocietyId, MemberUid, BillTypeId, BillType, OpPrincipal, OpInterest)
                        VALUES
                            (@sid, @uid, @btid, @bt, @prin, @intr)
                        ON CONFLICT(MemberUid, BillTypeId) DO UPDATE SET
                            BillType = excluded.BillType,
                            OpPrincipal = excluded.OpPrincipal,
                            OpInterest = excluded.OpInterest;";
                    up.Parameters.AddWithValue("@sid", societyId);
                    up.Parameters.AddWithValue("@uid", memberUid);
                    up.Parameters.AddWithValue("@btid", btId);
                    up.Parameters.AddWithValue("@bt", btName);
                    up.Parameters.AddWithValue("@prin", kv.Value.Principal);
                    up.Parameters.AddWithValue("@intr", kv.Value.Interest);
                    up.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch { }
        }
    }

    public class MemberBillBreakupSaveModel
    {
        public int SocietyId { get; set; }
        public int BillTypeId { get; set; }
        public List<MemberBillBreakupHeadItem> Heads { get; set; } = new();
    }

    public class MemberBillBreakupHeadItem
    {
        public string AccCode { get; set; } = "";
        public decimal Amount { get; set; } = 0;
    }

    public class TransferModel
    {
        public DateTime? TransferDate { get; set; }
        public string? TransferType { get; set; }
        public string? MeetingType { get; set; }
        public DateTime? MeetingDate { get; set; }
        public string? ResolutionNo { get; set; }
        public string? TransferNo { get; set; }
        public string? RegNoTransferor { get; set; }
        public string? RegNoTransferee { get; set; }
        public string? AgreementAssign { get; set; }
        public string? TransfereeName { get; set; }
        public string? NewPerson2 { get; set; }
        public string? NewPerson3 { get; set; }
        public string? NewPerson4 { get; set; }
        public string? NewPerson5 { get; set; }
        public string? NewPerson6 { get; set; }
        public string? NewMobilePhone { get; set; }
        public string? NewEmailID { get; set; }
        public string? Remarks { get; set; }
        public DateTime? AgreementDate { get; set; }
        public DateTime? RegistrationDate { get; set; }
        public DateTime? StampDate { get; set; }
        public string? AgreementRegNo { get; set; }
        public decimal AgreementValue { get; set; } = 0;
        public decimal StampValue { get; set; } = 0;
        public decimal RegistrationFees { get; set; } = 0;
    }

    public class BulkReassignModel
    {
        public List<int> MemberIds { get; set; } = new();
        public string? Group { get; set; }
        public string? Wing { get; set; }
        public string? Building { get; set; }
    }

    public class MemberModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public string MemCode { get; set; } = "";
        public string MemName { get; set; } = "";
        public string? MemName2 { get; set; }
        public string? MemName3 { get; set; }
        public string? MemName4 { get; set; }
        public string? MemName5 { get; set; }
        public string? MemName6 { get; set; }
        public string? MemMarName { get; set; }
        public string? Building { get; set; }
        public string? Wing { get; set; }
        public string? FlatNo { get; set; }
        public string? Floor { get; set; }
        public string? UnitType { get; set; }
        public string? FlatType { get; set; }
        public string? UnitNo { get; set; }
        public decimal AreaSqft { get; set; } = 0;
        public string? AreaType { get; set; }
        public string? AreaCategory { get; set; }
        public string? AreaUnit { get; set; } = "Sq.Ft";
        public string? ContactNo { get; set; }
        public string? ContactNo2 { get; set; }
        public string? Email { get; set; }
        public string? Email2 { get; set; }
        public string? PANNo { get; set; }
        public string? TANNo { get; set; }
        public DateTime? EntryDate { get; set; }
        public string? MemberType { get; set; } = "Owner";
        public int Shares { get; set; } = 0;
        public string? NonOccApplicable { get; set; } = "No";
        public string? NonOccReason { get; set; }
        public string? TenantName { get; set; }
        public string? TenantContact { get; set; }
        public string? ParkingSlot2W { get; set; }
        public string? ParkingSlot4W { get; set; }
        public string? VehicleNo2W { get; set; }
        public string? VehicleNo4W { get; set; }
        public string? ParkingSlot4WPodium { get; set; }
        public string? VehicleNo4WPodium { get; set; }
        public decimal ParkingCharge4W { get; set; } = 0;
        public decimal ParkingCharge4WPodium { get; set; } = 0;
        public string? ParkingSlot2WPodium { get; set; }
        public string? VehicleNo2WPodium { get; set; }
        public decimal ParkingCharge2W { get; set; } = 0;
        public decimal ParkingCharge2WPodium { get; set; } = 0;
        public string? ParkingBillCombined { get; set; } = "Both";
        public decimal ParkingTotal { get; set; } = 0;
        public string? ParkingDetails { get; set; }
        public string? LienBankName { get; set; }
        public string? LienLoanNo { get; set; }
        public decimal LienAmount { get; set; } = 0;
        public string? LienStatus { get; set; } = "None";
        public string? ShareCertNo { get; set; }
        public string? FolioNo { get; set; }
        public int ShareFromNo { get; set; } = 0;
        public int ShareToNo { get; set; } = 0;
        public string? NomineeName { get; set; }
        public string? NomineeRelation { get; set; }
        public string? NomineeAddress { get; set; }
        public decimal NomineeSharePct { get; set; } = 100;
        public string? IsTransferred { get; set; } = "No";
        public DateTime? TransferDate { get; set; }
        public string? TransferType { get; set; }
        public string? TransfereeName { get; set; }
        public decimal OpPrincipal { get; set; } = 0;
        public decimal OpInterest { get; set; } = 0;
        public Dictionary<string, MemberOpBalItemDto>? OpBalances { get; set; }
    }

    public class MemberOpBalItemDto
    {
        [System.Text.Json.Serialization.JsonPropertyName("principal")]
        public decimal Principal { get; set; } = 0;

        [System.Text.Json.Serialization.JsonPropertyName("interest")]
        public decimal Interest { get; set; } = 0;
    }

    public class BulkImportRequestDto
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public List<BulkImportMemberItemDto> Members { get; set; } = new();
    }

    public class BulkImportOpBalItemDto
    {
        public int BillTypeId { get; set; }
        public string? BillTypeName { get; set; }
        public decimal Principal { get; set; } = 0;
        public decimal Interest { get; set; } = 0;
    }

    public class BulkImportMemberItemDto
    {
        public string? MemCode { get; set; }
        public string? Person1 { get; set; }
        public string? Person2 { get; set; }
        public string? Person3 { get; set; }
        public string? Person4 { get; set; }
        public string? Person5 { get; set; }
        public string? Person6 { get; set; }
        public string? Type { get; set; }
        public string? FlatNo { get; set; }
        public string? Wing { get; set; }
        public string? Floor { get; set; }
        public string? UnitType { get; set; }
        public string? FlatType { get; set; }
        public string? Building { get; set; }
        public string? GSTIN { get; set; }
        public string? PANNo { get; set; }
        public decimal? AreaValue { get; set; }
        public string? AreaType { get; set; }
        public string? AreaCategory { get; set; }
        public string? AreaUnit { get; set; }
        public string? ContactNo { get; set; }
        public string? ContactNo2 { get; set; }
        public string? Email { get; set; }
        public string? Email2 { get; set; }
        public string? MobileNo1 { get => ContactNo; set => ContactNo = value; }
        public string? MobileNo2 { get => ContactNo2; set => ContactNo2 = value; }
        public string? EmailID1 { get => Email; set => Email = value; }
        public string? EmailID2 { get => Email2; set => Email2 = value; }
        public List<BulkImportOpBalItemDto>? OpeningBalances { get; set; }
        public string? BillType { get; set; }
        public decimal? OpPrincipal { get; set; }
        public decimal? OpInterest { get; set; }
        public decimal? TotalBalance { get; set; }
        public string? AgreementDate { get; set; }
        public string? RegistrationDate { get; set; }
        public string? StampDate { get; set; }
        public string? AgreementRegNo { get; set; }
        public decimal? AgreementValue { get; set; }
        public decimal? StampValue { get; set; }
        public decimal? RegistrationFees { get; set; }
    }
}
