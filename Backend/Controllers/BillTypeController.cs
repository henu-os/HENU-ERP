// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — BillTypeController (SQLite Financial Year)
// CRUD for Bill Types, Bill Type Heads, Notes & Settings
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
    [Route("api/bill-types")]
    [AllowAnonymous]
    public class BillTypeController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return Ok(new { success = true, data = new List<object>(), count = 0 });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BILLTYPE_LIST");
                EnsureDefaultBillTypes(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT BillTypeId, BillTypeCode, BillTypeName, Description, IsActive, SequenceNo
                    FROM SocBillType
                    WHERE IsActive = 1
                    ORDER BY SequenceNo, BillTypeId;";

                var list = new List<object>();
                var seenNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var btName = r.IsDBNull(2) ? "" : r.GetString(2);
                    var normKey = System.Text.RegularExpressions.Regex.Replace(btName.Trim().ToUpperInvariant(), @"[^A-Z0-9]", "");
                    if (!string.IsNullOrEmpty(normKey) && !seenNorm.Add(normKey))
                        continue;

                    list.Add(new
                    {
                        billTypeId = r.GetInt32(0),
                        societyId,
                        billTypeCode = r.IsDBNull(1) ? "" : r.GetString(1),
                        billTypeName = btName,
                        description = r.IsDBNull(3) ? "" : r.GetString(3),
                        isActive = !r.IsDBNull(4) && r.GetInt32(4) != 0,
                        sequenceNo = r.IsDBNull(5) ? 0 : r.GetInt32(5)
                    });
                }

                return Ok(new { success = true, data = list, count = list.Count, fyCode = resolvedFy });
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
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BILLTYPE_GET");

                object? billType = null;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT BillTypeId, BillTypeCode, BillTypeName, Description, IsActive, SequenceNo FROM SocBillType WHERE BillTypeId = @id LIMIT 1;";
                    cmd.Parameters.AddWithValue("@id", id);
                    using var r = cmd.ExecuteReader();
                    if (!r.Read()) return NotFound(new { success = false, message = "Bill type not found." });
                    billType = new
                    {
                        billTypeId = r.GetInt32(0),
                        societyId,
                        billTypeCode = r.IsDBNull(1) ? "" : r.GetString(1),
                        billTypeName = r.IsDBNull(2) ? "" : r.GetString(2),
                        description = r.IsDBNull(3) ? "" : r.GetString(3),
                        isActive = !r.IsDBNull(4) && r.GetInt32(4) != 0,
                        sequenceNo = r.IsDBNull(5) ? 0 : r.GetInt32(5)
                    };
                }

                var heads = new List<object>();
                using (var hCmd = conn.CreateCommand())
                {
                    hCmd.CommandText = @"
                        SELECT h.HeadId, h.SrNo, h.AccountId, h.DisplayName, h.GSTApplicable,
                               COALESCE(a.AccountCode, '') AS AccountCode, COALESCE(a.AccountName, '') AS AccountName
                        FROM SocBillTypeHead h
                        LEFT JOIN SocAccount a ON h.AccountId = a.AccountId
                        WHERE h.BillTypeId = @id
                        ORDER BY h.SrNo, h.HeadId;";
                    hCmd.Parameters.AddWithValue("@id", id);
                    using var r = hCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var gstApp = !r.IsDBNull(4) && r.GetInt32(4) != 0;
                        heads.Add(new
                        {
                            headId = r.GetInt32(0),
                            srNo = r.IsDBNull(1) ? 0 : r.GetInt32(1),
                            accountId = r.IsDBNull(2) ? (int?)null : r.GetInt32(2),
                            accCode = r.IsDBNull(5) ? "" : r.GetString(5),
                            accName = r.IsDBNull(6) ? "" : r.GetString(6),
                            displayName = r.IsDBNull(3) ? "" : r.GetString(3),
                            gstApplicable = gstApp,
                            gstExempted = !gstApp
                        });
                    }
                }

                string note1 = "", note2 = "", note3 = "", note4 = "";
                SaveBillTypeConfigModel? extraCfg = null;
                using (var nCmd = conn.CreateCommand())
                {
                    nCmd.CommandText = "SELECT Note1, Note2, Note3, Note4 FROM SocBillTypeNote WHERE BillTypeId = @id LIMIT 1;";
                    nCmd.Parameters.AddWithValue("@id", id);
                    using var r = nCmd.ExecuteReader();
                    if (r.Read())
                    {
                        note1 = r.IsDBNull(0) ? "" : r.GetString(0);
                        note2 = r.IsDBNull(1) ? "" : r.GetString(1);
                        note3 = r.IsDBNull(2) ? "" : r.GetString(2);
                        note4 = r.IsDBNull(3) ? "" : r.GetString(3);
                        if (!string.IsNullOrWhiteSpace(note4) && note4.TrimStart().StartsWith("{"))
                        {
                            try { extraCfg = JsonSerializer.Deserialize<SaveBillTypeConfigModel>(note4); } catch { }
                        }
                    }
                }

                // Enrich heads with GstCategory / IncludeThreshold / GSTExempted from extraCfg if saved
                var enrichedHeads = new List<object>();
                var cfgHeadBySr = new Dictionary<int, HeadItemModel>();
                if (extraCfg?.Heads != null)
                {
                    for (int i = 0; i < extraCfg.Heads.Count; i++)
                    {
                        var ch = extraCfg.Heads[i];
                        cfgHeadBySr[ch.SrNo ?? (i + 1)] = ch;
                    }
                }
                foreach (var hObj in heads)
                {
                    dynamic h = hObj;
                    int sr = h.srNo;
                    if (cfgHeadBySr.TryGetValue(sr, out var ch))
                    {
                        enrichedHeads.Add(new
                        {
                            h.headId,
                            h.srNo,
                            h.accountId,
                            h.accCode,
                            h.accName,
                            h.displayName,
                            gstCategory = ch.GstCategory ?? (h.gstApplicable ? "GST Applicable" : "Non-GST"),
                            includeThreshold = ch.IncludeThreshold,
                            gstApplicable = ch.GSTApplicable || h.gstApplicable,
                            gstExempted = ch.GSTExempted
                        });
                    }
                    else
                    {
                        enrichedHeads.Add(hObj);
                    }
                }

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        billType,
                        heads = enrichedHeads,
                        notes = new
                        {
                            note1,
                            note2,
                            note3,
                            note4 = extraCfg?.Note4 ?? note4,
                            note5 = extraCfg?.Note5 ?? "",
                            note6 = extraCfg?.Note6 ?? "",
                            note7 = extraCfg?.Note7 ?? "",
                            note8 = extraCfg?.Note8 ?? "",
                            bankName = extraCfg?.BankName ?? "",
                            accountNo = extraCfg?.AccountNo ?? "",
                            ifscCode = extraCfg?.IFSCCode ?? "",
                            accountType = extraCfg?.AccountType ?? "saving",
                            upiNote = extraCfg?.UPINote ?? "",
                            qrCodePath = extraCfg?.QRCodePath ?? "",
                            signaturePath = extraCfg?.SignaturePath ?? "",
                            dynamicQR = extraCfg?.DynamicQR ?? false,
                            interestMethod = extraCfg?.InterestMethod ?? "M-CM",
                            interestRate = extraCfg?.InterestRate ?? "21%",
                            interestType = extraCfg?.InterestType ?? "Simple",
                            grossDays = extraCfg?.GrossDays ?? "",
                            interestPriority = extraCfg?.InterestPriority ?? "Interest First",
                            showBillPeriodNotes = extraCfg?.ShowBillPeriodNotes ?? false,
                            billMethod = extraCfg?.BillMethod ?? "Monthly",
                            billMonths = extraCfg?.BillMonths ?? "1",
                            billDate = extraCfg?.BillDate ?? "01",
                            billDue = extraCfg?.BillDue ?? "15",
                            billPeriod = extraCfg?.BillPeriod ?? ""
                        }
                    },
                    fyCode = resolvedFy
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] SaveBillTypeModel model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.BillTypeName))
                return BadRequest(new { success = false, message = "BillTypeName is required." });
            if (model.SocietyId <= 0) model.SocietyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, model.FyCode);
                int newId;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "BILLTYPE_CREATE"))
                using (var cmd = conn.CreateCommand())
                {
                    var code = string.IsNullOrWhiteSpace(model.BillTypeCode)
                        ? model.BillTypeName.Trim().ToUpperInvariant().Replace(" ", "_")
                        : model.BillTypeCode.Trim();
                    cmd.CommandText = @"
                        INSERT INTO SocBillType (BillTypeCode, BillTypeName, Description, IsActive, SequenceNo)
                        VALUES (@code, @name, @desc, 1, 1);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@code", code);
                    cmd.Parameters.AddWithValue("@name", model.BillTypeName.Trim());
                    cmd.Parameters.AddWithValue("@desc", (object?)model.Description ?? DBNull.Value);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocBillType", newId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Bill type created successfully.", billTypeId = newId });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Bill type code already exists." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] SaveBillTypeConfigModel model, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = model.SocietyId > 0 ? model.SocietyId : 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode ?? model.FyCode);

                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BILLTYPE_UPDATE"))
                using (var tx = conn.BeginTransaction())
                {
                    EnsureDefaultBillTypes(conn, tx);
                    int targetBillTypeId = id;
                    using (var chkBt = conn.CreateCommand())
                    {
                        chkBt.Transaction = tx;
                        chkBt.CommandText = "SELECT BillTypeId FROM SocBillType WHERE BillTypeId = @id LIMIT 1;";
                        chkBt.Parameters.AddWithValue("@id", id);
                        var foundBt = chkBt.ExecuteScalar();
                        if (foundBt == null || foundBt == DBNull.Value)
                        {
                            using var firstBt = conn.CreateCommand();
                            firstBt.Transaction = tx;
                            firstBt.CommandText = "SELECT BillTypeId FROM SocBillType ORDER BY SequenceNo, BillTypeId LIMIT 1;";
                            var fObj = firstBt.ExecuteScalar();
                            if (fObj != null && fObj != DBNull.Value) targetBillTypeId = Convert.ToInt32(fObj);
                        }
                    }

                    var metaJson = JsonSerializer.Serialize(model);
                    using (var delN = conn.CreateCommand())
                    {
                        delN.Transaction = tx;
                        delN.CommandText = "DELETE FROM SocBillTypeNote WHERE BillTypeId = @id;";
                        delN.Parameters.AddWithValue("@id", targetBillTypeId);
                        delN.ExecuteNonQuery();
                    }
                    using (var insN = conn.CreateCommand())
                    {
                        insN.Transaction = tx;
                        insN.CommandText = "INSERT INTO SocBillTypeNote (BillTypeId, Note1, Note2, Note3, Note4) VALUES (@id, @n1, @n2, @n3, @n4);";
                        insN.Parameters.AddWithValue("@id", targetBillTypeId);
                        insN.Parameters.AddWithValue("@n1", (object?)model.Note1 ?? DBNull.Value);
                        insN.Parameters.AddWithValue("@n2", (object?)model.Note2 ?? DBNull.Value);
                        insN.Parameters.AddWithValue("@n3", (object?)model.Note3 ?? DBNull.Value);
                        insN.Parameters.AddWithValue("@n4", metaJson);
                        insN.ExecuteNonQuery();
                    }

                    if (model.Heads != null)
                    {
                        using (var delH = conn.CreateCommand())
                        {
                            delH.Transaction = tx;
                            delH.CommandText = "DELETE FROM SocBillTypeHead WHERE BillTypeId = @id;";
                            delH.Parameters.AddWithValue("@id", targetBillTypeId);
                            delH.ExecuteNonQuery();
                        }
                        int sr = 1;
                        foreach (var h in model.Heads)
                        {
                            int? resolvedAccId = (h.AccountId.HasValue && h.AccountId.Value > 0) ? h.AccountId.Value : (int?)null;
                            if (!resolvedAccId.HasValue && (!string.IsNullOrWhiteSpace(h.AccCode) || !string.IsNullOrWhiteSpace(h.AccName)))
                            {
                                using var findAcc = conn.CreateCommand();
                                findAcc.Transaction = tx;
                                findAcc.CommandText = @"
                                    SELECT AccountId FROM SocAccount
                                    WHERE COALESCE(IsDeleted, 0) = 0
                                      AND ((@code <> '' AND LOWER(AccountCode) = LOWER(@code))
                                           OR (@name <> '' AND LOWER(AccountName) = LOWER(@name)))
                                    LIMIT 1;";
                                findAcc.Parameters.AddWithValue("@code", (h.AccCode ?? "").Trim());
                                findAcc.Parameters.AddWithValue("@name", (h.AccName ?? "").Trim());
                                var aObj = findAcc.ExecuteScalar();
                                if (aObj != null && aObj != DBNull.Value) resolvedAccId = Convert.ToInt32(aObj);
                            }

                            if (!resolvedAccId.HasValue) continue;

                            using var insH = conn.CreateCommand();
                            insH.Transaction = tx;
                            insH.CommandText = @"
                                INSERT INTO SocBillTypeHead (BillTypeId, SrNo, AccountId, DisplayName, GSTApplicable)
                                VALUES (@id, @sr, @accId, @disp, @gst);";
                            insH.Parameters.AddWithValue("@id", targetBillTypeId);
                            insH.Parameters.AddWithValue("@sr", h.SrNo ?? sr);
                            insH.Parameters.AddWithValue("@accId", resolvedAccId.HasValue ? (object)resolvedAccId.Value : DBNull.Value);
                            insH.Parameters.AddWithValue("@disp", (object?)(h.DisplayName ?? h.AccName) ?? DBNull.Value);
                            insH.Parameters.AddWithValue("@gst", h.GSTApplicable ? 1 : 0);
                            insH.ExecuteNonQuery();
                            sr++;
                        }
                    }

                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocBillType", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Bill type configuration saved successfully." });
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
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BILLTYPE_DELETE"))
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var sql in new[]
                    {
                        "DELETE FROM SocBillTypeNote WHERE BillTypeId = @id;",
                        "DELETE FROM SocBillTypeHead WHERE BillTypeId = @id;",
                        "DELETE FROM SocBillingSetting WHERE BillTypeId = @id;",
                        "DELETE FROM SocBillType WHERE BillTypeId = @id;"
                    })
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = sql;
                        cmd.Parameters.AddWithValue("@id", id);
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocBillType", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Bill type deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static void EnsureDefaultBillTypes(SqliteConnection conn, SqliteTransaction? tx = null)
        {
            using var chk = conn.CreateCommand();
            if (tx != null) chk.Transaction = tx;
            chk.CommandText = "SELECT COUNT(1) FROM SocBillType WHERE IsActive = 1;";
            if (Convert.ToInt32(chk.ExecuteScalar() ?? 0) > 0) return;

            foreach (var (code, name, seq) in new[] { ("MAINT", "Maintenance", 1), ("MAJOR", "Major Repair", 2) })
            {
                using var ins = conn.CreateCommand();
                if (tx != null) ins.Transaction = tx;
                ins.CommandText = @"
                    INSERT INTO SocBillType (BillTypeCode, BillTypeName, Description, IsActive, SequenceNo)
                    VALUES (@code, @name, @desc, 1, @seq);";
                ins.Parameters.AddWithValue("@code", code);
                ins.Parameters.AddWithValue("@name", name);
                ins.Parameters.AddWithValue("@desc", $"{name} Billing");
                ins.Parameters.AddWithValue("@seq", seq);
                ins.ExecuteNonQuery();
            }
        }
    }

    public class SaveBillTypeModel
    {
        public int SocietyId { get; set; } = 1;
        public string? FyCode { get; set; }
        public string? BillTypeCode { get; set; }
        public string BillTypeName { get; set; } = "";
        public string? Description { get; set; }
    }

    public class SaveBillTypeConfigModel
    {
        public int SocietyId { get; set; } = 1;
        public string? FyCode { get; set; }
        public string? Note1 { get; set; }
        public string? Note2 { get; set; }
        public string? Note3 { get; set; }
        public string? Note4 { get; set; }
        public string? Note5 { get; set; }
        public string? Note6 { get; set; }
        public string? Note7 { get; set; }
        public string? Note8 { get; set; }
        public string? BankName { get; set; }
        public string? AccountNo { get; set; }
        public string? IFSCCode { get; set; }
        public string AccountType { get; set; } = "saving";
        public string? UPINote { get; set; }
        public string? QRCodePath { get; set; }
        public string? SignaturePath { get; set; }
        public bool DynamicQR { get; set; }
        public string InterestMethod { get; set; } = "M-CM";
        public string InterestRate { get; set; } = "21%";
        public string InterestType { get; set; } = "Simple";
        public string GrossDays { get; set; } = "";
        public string InterestPriority { get; set; } = "Interest First";
        public bool ShowBillPeriodNotes { get; set; }
        public string BillMethod { get; set; } = "Monthly";
        public string BillMonths { get; set; } = "1";
        public string BillDate { get; set; } = "01";
        public string BillDue { get; set; } = "15";
        public string? BillPeriod { get; set; }
        public List<HeadItemModel>? Heads { get; set; }
    }

    public class HeadItemModel
    {
        public int? SrNo { get; set; }
        public int? AccountId { get; set; }
        public string? AccCode { get; set; }
        public string? AccName { get; set; }
        public string? DisplayName { get; set; }
        public string? GstCategory { get; set; }
        public bool IncludeThreshold { get; set; }
        public bool GSTApplicable { get; set; }
        public bool GSTExempted { get; set; }
    }
}
