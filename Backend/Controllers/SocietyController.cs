// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — SocietyController
// GET    /api/societies        → list all societies
// GET    /api/societies/{id}   → get one society by ID
// POST   /api/societies        → create society
// PUT    /api/societies/{id}   → update society
// DELETE /api/societies/{id}   → soft-delete society
// ═══════════════════════════════════════════════════════════

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/societies")]
    [AllowAnonymous]
    public class SocietyController : ControllerBase
    {
        // ── GET /api/societies ────────────────────────────
        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll()
        {
            try
            {
                using var conn = DbHelper.GetConn();
                using var cmd  = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT SocietyId, SocietyCode, SocietyName, SocMarName,
                           StartingYear, Address, City, Pincode, Phone, Email,
                           RegistrationNo, PANNumber, TAN, PTNo, UIDNumber,
                           AreaType, AreaCategory, AreaUnit,
                           GSTApplicable, GSTNumber, HSNCode, CGSTCode, SGSTCode,
                           CGSTPct, SGSTPct, IntDuesGST, ExemptLimit, ExemptAmount,
                           ChairmanName, SecretaryName, TreasurerName,
                           HonChairman, HonSecretary, HonTreasurer,
                           ContactName1, ContactPhone1, ContactEmail1,
                           ContactName2, ContactPhone2, ContactEmail2,
                           CommWhatsApp, CommSMS, CommRCS, CommEmail, CommNotification,
                           BankName, BankAccountNo, BankBranch, IFSCCode,
                           LogoPath, IsActive, CreatedAt, UpdatedAt
                    FROM jeevika_erp.SocietyInfo
                    WHERE IsActive = TRUE
                    ORDER BY SocietyName";

                var list = new List<object>();
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    list.Add(MapSociety(reader));

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/societies/{id} ───────────────────────
        [HttpGet("{id:int}")]
        public IActionResult GetById(int id)
        {
            try
            {
                using var conn = DbHelper.GetConn();
                using var cmd  = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT * FROM jeevika_erp.SocietyInfo
                    WHERE SocietyId = @id AND IsActive = TRUE
                    LIMIT 1";
                cmd.Parameters.AddWithValue("@id", id);

                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    return NotFound(new { success = false, message = "Society not found." });

                return Ok(new { success = true, data = MapSociety(reader) });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/societies ───────────────────────────
        // ── POST /api/societies ───────────────────────────
        [HttpPost]
        public IActionResult Create([FromBody] SocietyModel model)
        {
            if (string.IsNullOrWhiteSpace(model.SocietyCode) ||
                string.IsNullOrWhiteSpace(model.SocietyName))
                return BadRequest(new { success = false, message = "Society Code and Name are required." });

            var codeTrim = model.SocietyCode.Trim();

            try
            {
                using var conn = DbHelper.GetConn();

                // 1. Check if an ACTIVE society already exists with this code
                using (var checkActive = conn.CreateCommand())
                {
                    checkActive.CommandText = "SELECT SocietyId FROM jeevika_erp.SocietyInfo WHERE UPPER(TRIM(SocietyCode)) = UPPER(TRIM(@code)) AND IsActive = TRUE LIMIT 1";
                    checkActive.Parameters.AddWithValue("@code", codeTrim);
                    var existingActive = checkActive.ExecuteScalar();
                    if (existingActive != null)
                    {
                        return Conflict(new { success = false, message = "Society code already exists." });
                    }
                }

                // 2. Clean up any inactive zombie records with this code so they never block creation
                using (var checkInactive = conn.CreateCommand())
                {
                    checkInactive.CommandText = "SELECT SocietyId FROM jeevika_erp.SocietyInfo WHERE UPPER(TRIM(SocietyCode)) = UPPER(TRIM(@code)) AND IsActive = FALSE";
                    checkInactive.Parameters.AddWithValue("@code", codeTrim);
                    var inactiveIds = new List<int>();
                    using (var reader = checkInactive.ExecuteReader())
                    {
                        while (reader.Read())
                            inactiveIds.Add(Convert.ToInt32(reader[0]));
                    }
                    foreach (var oldId in inactiveIds)
                    {
                        HardDeleteSociety(conn, oldId);
                    }
                }

                using var cmd  = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO jeevika_erp.SocietyInfo
                        (SocietyCode, SocietyName, SocMarName,
                         StartingYear, Address, City, Pincode, Phone, Email,
                         RegistrationNo, PANNumber, TAN, PTNo, UIDNumber,
                         AreaType, AreaCategory, AreaUnit,
                         GSTApplicable, GSTNumber, HSNCode, CGSTCode, SGSTCode,
                         CGSTPct, SGSTPct, IntDuesGST, ExemptLimit, ExemptAmount,
                         ChairmanName, SecretaryName, TreasurerName,
                         HonChairman, HonSecretary, HonTreasurer,
                         ContactName1, ContactPhone1, ContactEmail1,
                         ContactName2, ContactPhone2, ContactEmail2,
                         CommWhatsApp, CommSMS, CommRCS, CommEmail, CommNotification,
                         BankName, BankAccountNo, BankBranch, IFSCCode,
                         IsActive, CreatedAt, UpdatedAt)
                    VALUES
                        (@code, @name, @marname,
                         @startyear, @addr, @city, @pin, @phone, @email,
                         @regno, @pan, @tan, @ptno, @uid,
                         @areatype, @areacat, @areaunit,
                         @gstapp, @gstno, @hsn, @cgstcode, @sgstcode,
                         @cgstpct, @sgstpct, @intdues, @exemptlimit, @exemptamt,
                         @chair, @sec, @trea, @honchair, @honsec, @hontrea,
                         @cn1, @cp1, @ce1, @cn2, @cp2, @ce2,
                         @cwa, @csms, @crcs, @cemail, @cnotif,
                         @bank, @bankno, @branch, @ifsc,
                         TRUE, NOW(), NOW())
                    RETURNING SocietyId";

                AddParams(cmd, model);
                var newId = Convert.ToInt32(cmd.ExecuteScalar());

                // Auto-create user's selected Starting Financial Year for this new society
                string? createdFyLabel = null;
                DateTime? createdFyStart = null;
                DateTime? createdFyEnd = null;
                object? createdActiveFy = null;
                if (!string.IsNullOrWhiteSpace(model.StartingYear))
                {
                    var fyLabel = model.StartingYear.Trim();
                    DateTime fyStart = new DateTime(DateTime.Now.Year, 4, 1);
                    DateTime fyEnd   = new DateTime(DateTime.Now.Year + 1, 3, 31);

                    var match = System.Text.RegularExpressions.Regex.Match(fyLabel, @"^(\d{4})");
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int startYr))
                    {
                        fyStart = new DateTime(startYr, 4, 1);
                        fyEnd   = new DateTime(startYr + 1, 3, 31);
                    }

                    using var fyCmd = conn.CreateCommand();
                    fyCmd.CommandText = @"
                        INSERT INTO jeevika_erp.FinancialYear
                            (SocietyId, FYLabel, FYStart, FYEnd, IsActive, IsClosed, CreatedAt)
                        VALUES
                            (@sid, @label, @start, @end, TRUE, FALSE, NOW())
                        ON CONFLICT (SocietyId, FYLabel) DO NOTHING";
                    fyCmd.Parameters.AddWithValue("@sid",   newId);
                    fyCmd.Parameters.AddWithValue("@label", fyLabel);
                    fyCmd.Parameters.AddWithValue("@start", fyStart);
                    fyCmd.Parameters.AddWithValue("@end",   fyEnd);
                    fyCmd.ExecuteNonQuery();

                    createdFyLabel = fyLabel;
                    createdFyStart = fyStart;
                    createdFyEnd   = fyEnd;

                    using var getFyCmd = conn.CreateCommand();
                    getFyCmd.CommandText = "SELECT FYId, FYLabel, FYStart, FYEnd FROM jeevika_erp.FinancialYear WHERE SocietyId = @sid AND FYLabel = @label LIMIT 1";
                    getFyCmd.Parameters.AddWithValue("@sid", newId);
                    getFyCmd.Parameters.AddWithValue("@label", fyLabel);
                    using var rFy = getFyCmd.ExecuteReader();
                    if (rFy.Read())
                    {
                        createdActiveFy = new
                        {
                            fYId = Convert.ToInt32(rFy["FYId"]),
                            fYLabel = rFy["FYLabel"].ToString() ?? fyLabel,
                            fYStart = ((DateTime)rFy["FYStart"]).ToString("yyyy-MM-dd"),
                            fYEnd = ((DateTime)rFy["FYEnd"]).ToString("yyyy-MM-dd")
                        };
                    }
                }

                // Auto-seed independent default Groups & Accounts for this new society with 0 balances
                try
                {
                    GroupController.EnsureDefaultGroups(conn, newId);
                    AccountController.EnsureDefaultAccounts(conn, newId);
                }
                catch { }

                // Auto-initialize 3-tier SQLite Society Core storage, starting FY database, folder hierarchy & metadata
                bool storageInitialized = false;
                bool fyStorageInitialized = false;
                string? storageFolder = null;
                string? fyStorageCode = null;
                string? storageError = null;
                try
                {
                    var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                    var existing = mgr.Registry.ListSocieties()
                        .FirstOrDefault(s => string.Equals(s.SocietyCode, codeTrim, StringComparison.OrdinalIgnoreCase));
                    int sqliteSocId;
                    if (existing != null)
                    {
                        mgr.EnsureExistingSocietyStructure(existing.SocietyId);
                        sqliteSocId = existing.SocietyId;
                        storageFolder = existing.RelativeFolderPath;
                        storageInitialized = true;
                    }
                    else
                    {
                        var init = mgr.RegisterAndInitializeSociety(codeTrim, model.SocietyName.Trim(), model.RegistrationNo);
                        sqliteSocId = init.SocietyId;
                        storageFolder = init.RelativeFolderPath;
                        storageInitialized = true;
                    }

                    // Ensure Starting Financial Year DB and all module/sub-module folders are created immediately
                    if (!string.IsNullOrWhiteSpace(createdFyLabel) && createdFyStart.HasValue && createdFyEnd.HasValue)
                    {
                        var normFy = JeevikaERP.Database.Foundation.DatabasePathResolver.NormalizeFyCode(
                            $"{createdFyStart.Value:yyyy}_{createdFyEnd.Value:yy}");
                        var existingFy = mgr.Registry.GetDatabaseEntry(
                            JeevikaERP.Database.Foundation.DatabaseTier.FinancialYear, sqliteSocId, normFy);
                        if (existingFy != null)
                        {
                            mgr.EnsureExistingFinancialYearStructure(sqliteSocId, normFy);
                            fyStorageCode = normFy;
                            fyStorageInitialized = true;
                        }
                        else
                        {
                            var fyInit = mgr.CreateFinancialYearDatabase(
                                sqliteSocId, normFy, createdFyLabel,
                                createdFyStart.Value.ToString("yyyy-MM-dd"),
                                createdFyEnd.Value.ToString("yyyy-MM-dd"),
                                setActive: true);
                            fyStorageCode = fyInit.NormalizedFyCode;
                            fyStorageInitialized = true;
                        }
                    }

                    // Write read-only data.json snapshots into all module & sub-module folders
                    try
                    {
                        new JeevikaERP.Database.ExportImport.ModuleSnapshotExporter(mgr).ExportAll(sqliteSocId, fyStorageCode);
                    }
                    catch (Exception snapEx)
                    {
                        Console.WriteLine($"[SocietyController] Snapshot export warning for '{codeTrim}': {snapEx.Message}");
                    }
                }
                catch (Exception storageEx)
                {
                    storageError = storageEx.Message;
                    Console.WriteLine($"[SocietyController] Storage initialization failed for '{codeTrim}': {storageEx}");
                }

                return Ok(new
                {
                    success = true,
                    message = storageInitialized && (string.IsNullOrWhiteSpace(createdFyLabel) || fyStorageInitialized)
                        ? "Society created and local storage (including Financial Year module folders) initialized successfully."
                        : $"Society created, but local storage initialization was incomplete: {storageError ?? "Financial Year folder was not initialized."}",
                    societyId = newId,
                    storageInitialized,
                    storageFolder,
                    fyStorageInitialized,
                    fyCode = fyStorageCode,
                    activeFY = createdActiveFy,
                    storageError
                });
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return Conflict(new { success = false, message = "Society code already exists." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── PUT /api/societies/{id} ───────────────────────
        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] SocietyModel model)
        {
            try
            {
                using var conn = DbHelper.GetConn();

                string? oldCode = null;
                using (var oldCmd = conn.CreateCommand())
                {
                    oldCmd.CommandText = "SELECT SocietyCode FROM jeevika_erp.SocietyInfo WHERE SocietyId = @id AND IsActive = TRUE LIMIT 1";
                    oldCmd.Parameters.AddWithValue("@id", id);
                    oldCode = oldCmd.ExecuteScalar()?.ToString()?.Trim();
                }

                // If SocietyCode is provided, check if another active society uses it
                if (!string.IsNullOrWhiteSpace(model.SocietyCode))
                {
                    using var chk = conn.CreateCommand();
                    chk.CommandText = "SELECT SocietyId FROM jeevika_erp.SocietyInfo WHERE UPPER(TRIM(SocietyCode)) = UPPER(TRIM(@code)) AND SocietyId != @id AND IsActive = TRUE LIMIT 1";
                    chk.Parameters.AddWithValue("@code", model.SocietyCode.Trim());
                    chk.Parameters.AddWithValue("@id", id);
                    if (chk.ExecuteScalar() != null)
                    {
                        return Conflict(new { success = false, message = "Society code already exists." });
                    }
                }

                using var cmd  = conn.CreateCommand();
                cmd.CommandText = @"
                    UPDATE jeevika_erp.SocietyInfo SET
                        SocietyCode   = COALESCE(NULLIF(@code, ''), SocietyCode),
                        SocietyName   = @name,       SocMarName    = @marname,
                        StartingYear  = @startyear,
                        Address       = @addr,        City          = @city,
                        Pincode       = @pin,         Phone         = @phone,
                        Email         = @email,       RegistrationNo= @regno,
                        PANNumber     = @pan,         TAN           = @tan,
                        PTNo          = @ptno,        UIDNumber     = @uid,
                        AreaType      = @areatype,    AreaCategory  = @areacat,
                        AreaUnit      = @areaunit,
                        GSTApplicable = @gstapp,      GSTNumber     = @gstno,
                        HSNCode       = @hsn,         CGSTCode      = @cgstcode,
                        SGSTCode      = @sgstcode,    CGSTPct       = @cgstpct,
                        SGSTPct       = @sgstpct,     IntDuesGST    = @intdues,
                        ExemptLimit   = @exemptlimit, ExemptAmount  = @exemptamt,
                        ChairmanName  = @chair,       SecretaryName = @sec,
                        TreasurerName = @trea,        HonChairman   = @honchair,
                        HonSecretary  = @honsec,      HonTreasurer  = @hontrea,
                        ContactName1  = @cn1,         ContactPhone1 = @cp1,
                        ContactEmail1 = @ce1,         ContactName2  = @cn2,
                        ContactPhone2 = @cp2,         ContactEmail2 = @ce2,
                        CommWhatsApp  = @cwa,         CommSMS       = @csms,
                        CommRCS       = @crcs,        CommEmail     = @cemail,
                        CommNotification = @cnotif,
                        BankName      = @bank,        BankAccountNo = @bankno,
                        BankBranch    = @branch,      IFSCCode      = @ifsc,
                        UpdatedAt     = NOW()
                    WHERE SocietyId = @id AND IsActive = TRUE";

                AddParams(cmd, model);
                cmd.Parameters.AddWithValue("@id", id);

                var rows = cmd.ExecuteNonQuery();
                if (rows == 0)
                    return NotFound(new { success = false, message = "Society not found." });

                // Auto-create/ensure active FinancialYear for updated StartingYear
                object? activeFY = null;
                if (!string.IsNullOrWhiteSpace(model.StartingYear))
                {
                    string rawYear = model.StartingYear.Trim();
                    var match = System.Text.RegularExpressions.Regex.Match(rawYear, @"^(\d{4})");
                    int startYr = match.Success && int.TryParse(match.Groups[1].Value, out int sy) ? sy : DateTime.Now.Year;
                    int endYr = startYr + 1;
                    string fyLabel = $"{startYr}-{(endYr % 100):D2}";
                    DateTime fyStart = new DateTime(startYr, 4, 1);
                    DateTime fyEnd = new DateTime(endYr, 3, 31);

                    using var fyCmd = conn.CreateCommand();
                    fyCmd.CommandText = @"
                        INSERT INTO jeevika_erp.FinancialYear
                            (SocietyId, FYLabel, FYStart, FYEnd, IsActive, IsClosed, CreatedAt)
                        VALUES
                            (@sid, @label, @start, @end, TRUE, FALSE, NOW())
                        ON CONFLICT (SocietyId, FYLabel) DO UPDATE
                        SET IsActive = TRUE";
                    fyCmd.Parameters.AddWithValue("@sid", id);
                    fyCmd.Parameters.AddWithValue("@label", fyLabel);
                    fyCmd.Parameters.AddWithValue("@start", fyStart);
                    fyCmd.Parameters.AddWithValue("@end",   fyEnd);
                    fyCmd.ExecuteNonQuery();

                    using var getIdCmd = conn.CreateCommand();
                    getIdCmd.CommandText = "SELECT FYId, FYLabel, FYStart, FYEnd FROM jeevika_erp.FinancialYear WHERE SocietyId = @sid AND FYLabel = @label LIMIT 1";
                    getIdCmd.Parameters.AddWithValue("@sid", id);
                    getIdCmd.Parameters.AddWithValue("@label", fyLabel);
                    using var rFy = getIdCmd.ExecuteReader();
                    if (rFy.Read())
                    {
                        activeFY = new
                        {
                            fYId = Convert.ToInt32(rFy["FYId"]),
                            fYLabel = rFy["FYLabel"].ToString() ?? fyLabel,
                            fYStart = ((DateTime)rFy["FYStart"]).ToString("yyyy-MM-dd"),
                            fYEnd = ((DateTime)rFy["FYEnd"]).ToString("yyyy-MM-dd")
                        };
                    }
                }

                // Sync Society update & GST config to 3-tier SQLite
                try
                {
                    var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                    var targetCode = !string.IsNullOrWhiteSpace(oldCode) ? oldCode : (model.SocietyCode?.Trim() ?? "");
                    var existing = mgr.Registry.ListSocieties()
                        .FirstOrDefault(s =>
                            string.Equals(s.SocietyCode, targetCode, StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrWhiteSpace(model.SocietyCode) && string.Equals(s.SocietyCode, model.SocietyCode.Trim(), StringComparison.OrdinalIgnoreCase)));
                    if (existing != null)
                    {
                        var newCode = string.IsNullOrWhiteSpace(model.SocietyCode) ? existing.SocietyCode : model.SocietyCode.Trim();
                        var newName = string.IsNullOrWhiteSpace(model.SocietyName) ? existing.SocietyName : model.SocietyName.Trim();

                        using (var sysConn = mgr.OpenConnection(new JeevikaERP.Database.Foundation.DatabaseOperationContext
                        {
                            Tier = JeevikaERP.Database.Foundation.DatabaseTier.System,
                            OperationType = "SOCIETY_UPDATE"
                        }))
                        using (var sysCmd = sysConn.CreateCommand())
                        {
                            sysCmd.CommandText = "UPDATE SocietyRegistry SET SocietyCode = @code, SocietyName = @name WHERE SocietyId = @sid;";
                            sysCmd.Parameters.AddWithValue("@code", newCode);
                            sysCmd.Parameters.AddWithValue("@name", newName);
                            sysCmd.Parameters.AddWithValue("@sid", existing.SocietyId);
                            sysCmd.ExecuteNonQuery();
                        }

                        using (var socConn = SqliteScopeHelper.OpenSociety(mgr, existing.SocietyId, "SOCIETY_UPDATE"))
                        using (var tx = socConn.BeginTransaction())
                        {
                            using (var uCmd = socConn.CreateCommand())
                            {
                                uCmd.Transaction = tx;
                                uCmd.CommandText = @"
                                    UPDATE SocietyInfo
                                    SET SocietyCode = @code,
                                        SocietyName = @name,
                                        RegNo = COALESCE(@reg, RegNo),
                                        PanNo = COALESCE(@pan, PanNo),
                                        TanNo = COALESCE(@tan, TanNo),
                                        GstNo = COALESCE(@gst, GstNo),
                                        Address = COALESCE(@addr, Address),
                                        Email = COALESCE(@email, Email),
                                        UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                                    WHERE SocietyId = @sid;";
                                uCmd.Parameters.AddWithValue("@code", newCode);
                                uCmd.Parameters.AddWithValue("@name", newName);
                                uCmd.Parameters.AddWithValue("@reg", (object?)model.RegistrationNo ?? DBNull.Value);
                                uCmd.Parameters.AddWithValue("@pan", (object?)model.PANNumber ?? DBNull.Value);
                                uCmd.Parameters.AddWithValue("@tan", (object?)model.TAN ?? DBNull.Value);
                                uCmd.Parameters.AddWithValue("@gst", (object?)model.GSTNumber ?? DBNull.Value);
                                uCmd.Parameters.AddWithValue("@addr", (object?)model.Address ?? DBNull.Value);
                                uCmd.Parameters.AddWithValue("@email", (object?)model.Email ?? DBNull.Value);
                                uCmd.Parameters.AddWithValue("@sid", existing.SocietyId);
                                uCmd.ExecuteNonQuery();
                            }

                            using (var cfgCmd = socConn.CreateCommand())
                            {
                                cfgCmd.Transaction = tx;
                                cfgCmd.CommandText = @"
                                    INSERT INTO SocConfig (ConfigKey, ConfigValue, UpdatedAtUtc)
                                    VALUES ('GST.Applicable', @val, datetime('now'))
                                    ON CONFLICT(ConfigKey) DO UPDATE SET
                                        ConfigValue = excluded.ConfigValue,
                                        UpdatedAtUtc = excluded.UpdatedAtUtc;";
                                cfgCmd.Parameters.AddWithValue("@val", model.GSTApplicable ? "true" : "false");
                                cfgCmd.ExecuteNonQuery();
                            }
                            tx.Commit();
                        }

                        SqliteScopeHelper.NotifyCommitted(mgr, existing.SocietyId, null, "SOCIETY_CORE", "SocietyInfo", existing.SocietyId.ToString(), "UPDATE");
                    }
                }
                catch (Exception syncEx)
                {
                    Console.WriteLine($"[SocietyController] SQLite update sync warning for id={id}: {syncEx.Message}");
                }

                return Ok(new { success = true, message = "Society updated successfully.", activeFY });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── DELETE /api/societies/{id} ────────────────────
        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id)
        {
            try
            {
                using var conn = DbHelper.GetConn();

                string? socCode = null;
                using (var codeCmd = conn.CreateCommand())
                {
                    codeCmd.CommandText = "SELECT SocietyCode FROM jeevika_erp.SocietyInfo WHERE SocietyId = @id LIMIT 1";
                    codeCmd.Parameters.AddWithValue("@id", id);
                    socCode = codeCmd.ExecuteScalar()?.ToString()?.Trim();
                }

                var deleted = HardDeleteSociety(conn, id);
                if (!deleted)
                    return NotFound(new { success = false, message = "Society not found." });

                // Sync soft-delete to 3-tier SQLite registry & core DB
                if (!string.IsNullOrWhiteSpace(socCode))
                {
                    try
                    {
                        var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                        var existing = mgr.Registry.ListSocieties()
                            .FirstOrDefault(s => string.Equals(s.SocietyCode, socCode, StringComparison.OrdinalIgnoreCase));
                        if (existing != null)
                        {
                            using (var sysConn = mgr.OpenConnection(new JeevikaERP.Database.Foundation.DatabaseOperationContext
                            {
                                Tier = JeevikaERP.Database.Foundation.DatabaseTier.System,
                                OperationType = "SOCIETY_DELETE"
                            }))
                            using (var sysCmd = sysConn.CreateCommand())
                            {
                                sysCmd.CommandText = "UPDATE SocietyRegistry SET Status = 'DELETED', IsActive = 0 WHERE SocietyId = @sid;";
                                sysCmd.Parameters.AddWithValue("@sid", existing.SocietyId);
                                sysCmd.ExecuteNonQuery();
                            }

                            using (var socConn = SqliteScopeHelper.OpenSociety(mgr, existing.SocietyId, "SOCIETY_DELETE"))
                            using (var socCmd = socConn.CreateCommand())
                            {
                                socCmd.CommandText = @"
                                    UPDATE SocietyInfo
                                    SET IsActive = 0,
                                        IsDeleted = 1,
                                        Status = 'DELETED',
                                        DeletedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                                        UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                                    WHERE SocietyId = @sid;";
                                socCmd.Parameters.AddWithValue("@sid", existing.SocietyId);
                                socCmd.ExecuteNonQuery();
                            }
                        }
                    }
                    catch (Exception syncEx)
                    {
                        Console.WriteLine($"[SocietyController] SQLite delete sync warning for '{socCode}': {syncEx.Message}");
                    }
                }

                return Ok(new { success = true, message = "Society deleted successfully from database." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── Comprehensive Hard-Delete for Society ───────────
        public static bool HardDeleteSociety(NpgsqlConnection conn, int id)
        {
            using var tx = conn.BeginTransaction();
            try
            {
                void Exec(string sql)
                {
                    try
                    {
                        using var c = conn.CreateCommand();
                        c.Transaction = tx;
                        c.CommandText = sql;
                        c.ExecuteNonQuery();
                    }
                    catch { }
                }

                // 1. Communication tables
                Exec($"DELETE FROM jeevika_erp.communication_outbox WHERE society_id = {id}");
                Exec($"DELETE FROM jeevika_erp.communication_messages WHERE society_id = {id}");
                Exec($"DELETE FROM jeevika_erp.communication_conversations WHERE society_id = {id}");
                Exec($"DELETE FROM jeevika_erp.communication_logs WHERE society_id = {id}");
                Exec($"DELETE FROM jeevika_erp.communication_quick_replies WHERE society_id = {id}");
                Exec($"DELETE FROM jeevika_erp.communication_templates WHERE society_id = {id}");
                Exec($"DELETE FROM jeevika_erp.communication_configurations WHERE society_id = {id}");

                // 2. Report configs
                Exec($"DELETE FROM jeevika_erp.socmultireportsetting WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socsavedreportconfig WHERE societyid = {id}");

                // 3. Taxes & TDS
                Exec($"DELETE FROM jeevika_erp.soctdstransaction WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.soctdschallan WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.soctdsdeductee WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.soctdsrule WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socgstchargemap WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socgstrule WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socgstcategory WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socgstrate WHERE societyid = {id}");

                // 4. Funds
                Exec($"DELETE FROM jeevika_erp.socfundinvestment WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socfundtransaction WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socfundmaster WHERE societyid = {id}");

                // 5. Purchase Orders
                Exec($"DELETE FROM jeevika_erp.socpurchaseorderitem WHERE poid IN (SELECT poid FROM jeevika_erp.socpurchaseorder WHERE societyid = {id})");
                Exec($"DELETE FROM jeevika_erp.socpurchaseorder WHERE societyid = {id}");

                // 6. Member transactions, bills, overrides
                Exec($"DELETE FROM jeevika_erp.socmemberbillitem WHERE billid IN (SELECT billid FROM jeevika_erp.socmemberbill WHERE societyid = {id})");
                Exec($"DELETE FROM jeevika_erp.socmemberbill WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmembernote WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmemberbilloverride WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socbillingmatrix WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socbillingsetting WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmemberopbalance WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmembertenant WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmembernominee WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmemberlien WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmembertransfer WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.soctenant WHERE societyid = {id}");

                // 7. Vouchers
                Exec($"DELETE FROM jeevika_erp.socvoucherdetail WHERE voucherid IN (SELECT voucherid FROM jeevika_erp.socvoucherheader WHERE societyid = {id})");
                Exec($"DELETE FROM jeevika_erp.socvoucherheader WHERE societyid = {id}");

                // 8. Bill Types
                Exec($"DELETE FROM jeevika_erp.socbillingmaster WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socbilltypenote WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socbilltypehead WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socbilltype WHERE societyid = {id}");

                // 9. Banking & Balances
                Exec($"DELETE FROM jeevika_erp.socopeningbankreco WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socopeningbalance WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socfixeddeposit WHERE societyid = {id}");

                // 10. Staff, Committee, Vendor, Member
                Exec($"DELETE FROM jeevika_erp.socstaff WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.soccommittee WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socvendor WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socmember WHERE societyid = {id}");

                // 11. Accounts & Groups
                Exec($"DELETE FROM jeevika_erp.socaccount WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.socgroup WHERE societyid = {id}");

                // 12. Configs & FY & Audit
                Exec($"DELETE FROM jeevika_erp.txnumberconfig WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.financialyear WHERE societyid = {id}");
                Exec($"DELETE FROM jeevika_erp.auditlog WHERE societyid = {id}");

                // 13. Finally delete the society row itself
                using var delCmd = conn.CreateCommand();
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM jeevika_erp.SocietyInfo WHERE SocietyId = @id";
                delCmd.Parameters.AddWithValue("@id", id);
                var rows = delCmd.ExecuteNonQuery();

                tx.Commit();
                return rows > 0;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        // ── Helper: Map reader → anonymous object ─────────
        private static object MapSociety(NpgsqlDataReader r)
        {
            string S(string col)
            {
                try { var v = r[col]; return v == DBNull.Value ? "" : v.ToString() ?? ""; }
                catch { return ""; }
            }
            bool B(string col)
            {
                try { var v = r[col]; return v != DBNull.Value && Convert.ToBoolean(v); }
                catch { return false; }
            }
            decimal D(string col)
            {
                try { var v = r[col]; return v == DBNull.Value ? 0 : Convert.ToDecimal(v); }
                catch { return 0; }
            }
            int I(string col)
            {
                try { var v = r[col]; return v == DBNull.Value ? 0 : Convert.ToInt32(v); }
                catch { return 0; }
            }

            return new
            {
                societyId         = I("SocietyId"),
                societyCode       = S("SocietyCode"),
                societyName       = S("SocietyName"),
                socMarName        = S("SocMarName"),
                startingYear      = S("StartingYear"),
                address           = S("Address"),
                city              = S("City"),
                pincode           = S("Pincode"),
                phone             = S("Phone"),
                email             = S("Email"),
                registrationNo    = S("RegistrationNo"),
                panNumber         = S("PANNumber"),
                tan               = S("TAN"),
                ptNo              = S("PTNo"),
                uidNumber         = S("UIDNumber"),
                areaType          = S("AreaType"),
                areaCategory      = S("AreaCategory"),
                areaUnit          = S("AreaUnit"),
                gstApplicable     = B("GSTApplicable"),
                gstNumber         = S("GSTNumber"),
                hsnCode           = S("HSNCode"),
                cgstCode          = S("CGSTCode"),
                sgstCode          = S("SGSTCode"),
                cgstPct           = D("CGSTPct"),
                sgstPct           = D("SGSTPct"),
                intDuesGST        = S("IntDuesGST"),
                exemptLimit       = D("ExemptLimit"),
                exemptAmount      = D("ExemptAmount"),
                chairmanName      = S("ChairmanName"),
                secretaryName     = S("SecretaryName"),
                treasurerName     = S("TreasurerName"),
                honChairman       = S("HonChairman"),
                honSecretary      = S("HonSecretary"),
                honTreasurer      = S("HonTreasurer"),
                contactName1      = S("ContactName1"),
                contactPhone1     = S("ContactPhone1"),
                contactEmail1     = S("ContactEmail1"),
                contactName2      = S("ContactName2"),
                contactPhone2     = S("ContactPhone2"),
                contactEmail2     = S("ContactEmail2"),
                commWhatsApp      = S("CommWhatsApp"),
                commSMS           = S("CommSMS"),
                commRCS           = S("CommRCS"),
                commEmail         = S("CommEmail"),
                commNotification  = S("CommNotification"),
                bankName          = S("BankName"),
                bankAccountNo     = S("BankAccountNo"),
                bankBranch        = S("BankBranch"),
                ifscCode          = S("IFSCCode"),
                logoPath          = S("LogoPath"),
                isActive          = B("IsActive")
            };
        }

        // ── Helper: Bind all model params to command ──────
        private static void AddParams(NpgsqlCommand cmd, SocietyModel m)
        {
            void P(string k, object? v) => cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);

            P("@code",        m.SocietyCode);
            P("@name",        m.SocietyName);
            P("@marname",     m.SocMarName);
            P("@startyear",   m.StartingYear);
            P("@addr",        m.Address);
            P("@city",        m.City);
            P("@pin",         m.Pincode);
            P("@phone",       m.Phone);
            P("@email",       m.Email);
            P("@regno",       m.RegistrationNo);
            P("@pan",         m.PANNumber);
            P("@tan",         m.TAN);
            P("@ptno",        m.PTNo);
            P("@uid",         m.UIDNumber);
            P("@areatype",    m.AreaType);
            P("@areacat",     m.AreaCategory);
            P("@areaunit",    m.AreaUnit ?? "Sq.Ft");
            cmd.Parameters.AddWithValue("@gstapp", m.GSTApplicable);
            P("@gstno",       m.GSTNumber);
            P("@hsn",         m.HSNCode);
            P("@cgstcode",    m.CGSTCode);
            P("@sgstcode",    m.SGSTCode);
            cmd.Parameters.AddWithValue("@cgstpct",      m.CGSTPct);
            cmd.Parameters.AddWithValue("@sgstpct",      m.SGSTPct);
            P("@intdues",     m.IntDuesGST ?? "No");
            cmd.Parameters.AddWithValue("@exemptlimit",  m.ExemptLimit);
            cmd.Parameters.AddWithValue("@exemptamt",    m.ExemptAmount);
            P("@chair",       m.ChairmanName);
            P("@sec",         m.SecretaryName);
            P("@trea",        m.TreasurerName);
            P("@honchair",    m.HonChairman);
            P("@honsec",      m.HonSecretary);
            P("@hontrea",     m.HonTreasurer);
            P("@cn1",         m.ContactName1);
            P("@cp1",         m.ContactPhone1);
            P("@ce1",         m.ContactEmail1);
            P("@cn2",         m.ContactName2);
            P("@cp2",         m.ContactPhone2);
            P("@ce2",         m.ContactEmail2);
            P("@cwa",         m.CommWhatsApp ?? "N");
            P("@csms",        m.CommSMS      ?? "N");
            P("@crcs",        m.CommRCS      ?? "N");
            P("@cemail",      m.CommEmail    ?? "N");
            P("@cnotif",      m.CommNotification ?? "N");
            P("@bank",        m.BankName);
            P("@bankno",      m.BankAccountNo);
            P("@branch",      m.BankBranch);
            P("@ifsc",        m.IFSCCode);
        }
    }

    // ── Society Model ─────────────────────────────────────
    public class SocietyModel
    {
        public string?  SocietyCode       { get; set; }
        public string?  SocietyName       { get; set; }
        public string?  SocMarName        { get; set; }
        public string?  StartingYear      { get; set; }
        public string?  Address           { get; set; }
        public string?  City              { get; set; }
        public string?  Pincode           { get; set; }
        public string?  Phone             { get; set; }
        public string?  Email             { get; set; }
        public string?  RegistrationNo    { get; set; }
        public string?  PANNumber         { get; set; }
        public string?  TAN               { get; set; }
        public string?  PTNo              { get; set; }
        public string?  UIDNumber         { get; set; }
        public string?  AreaType          { get; set; }
        public string?  AreaCategory      { get; set; }
        public string?  AreaUnit          { get; set; }
        public bool     GSTApplicable     { get; set; } = false;
        public string?  GSTNumber         { get; set; }
        public string?  HSNCode           { get; set; }
        public string?  CGSTCode          { get; set; }
        public string?  SGSTCode          { get; set; }
        public decimal  CGSTPct           { get; set; } = 9;
        public decimal  SGSTPct           { get; set; } = 9;
        public string?  IntDuesGST        { get; set; }
        public decimal  ExemptLimit       { get; set; } = 7500;
        public decimal  ExemptAmount      { get; set; } = 7500;
        public string?  ChairmanName      { get; set; }
        public string?  SecretaryName     { get; set; }
        public string?  TreasurerName     { get; set; }
        public string?  HonChairman       { get; set; }
        public string?  HonSecretary      { get; set; }
        public string?  HonTreasurer      { get; set; }
        public string?  ContactName1      { get; set; }
        public string?  ContactPhone1     { get; set; }
        public string?  ContactEmail1     { get; set; }
        public string?  ContactName2      { get; set; }
        public string?  ContactPhone2     { get; set; }
        public string?  ContactEmail2     { get; set; }
        public string?  CommWhatsApp      { get; set; }
        public string?  CommSMS           { get; set; }
        public string?  CommRCS           { get; set; }
        public string?  CommEmail         { get; set; }
        public string?  CommNotification  { get; set; }
        public string?  BankName          { get; set; }
        public string?  BankAccountNo     { get; set; }
        public string?  BankBranch        { get; set; }
        public string?  IFSCCode          { get; set; }
    }
}
