// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — SocietyController (3-Tier SQLite)
// GET    /api/societies        → list all societies
// GET    /api/societies/{id}   → get one society by ID
// POST   /api/societies        → create society
// PUT    /api/societies/{id}   → update society
// DELETE /api/societies/{id}   → soft-delete society
// ═══════════════════════════════════════════════════════════

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/societies")]
    [AllowAnonymous]
    public class SocietyController : ControllerBase
    {
        private const string ProfileConfigKey = "SOCIETY_PROFILE_JSON";

        // ── GET /api/societies ────────────────────────────
        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll()
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var list = new List<(string Name, object Item)>();

                using var sysConn = SqliteScopeHelper.OpenGlobal(mgr, "SOCIETY_LIST");
                var activeIds = new List<int>();
                using (var sysCmd = sysConn.CreateCommand())
                {
                    sysCmd.CommandText = @"
                        SELECT SocietyId
                        FROM SocietyRegistry
                        WHERE IsActive = 1 AND UPPER(COALESCE(Status, 'READY')) != 'DELETED'
                        ORDER BY SocietyName;";
                    using var sr = sysCmd.ExecuteReader();
                    while (sr.Read())
                        activeIds.Add(Convert.ToInt32(sr[0]));
                }

                foreach (var sid in activeIds)
                {
                    try
                    {
                        using var socConn = SqliteScopeHelper.OpenSociety(mgr, sid, "SOCIETY_LIST_READ");
                        var mapped = ReadSocietyFromSqlite(socConn, sid);
                        if (mapped != null)
                        {
                            var nameProp = mapped.GetType().GetProperty("societyName")?.GetValue(mapped)?.ToString() ?? "";
                            list.Add((nameProp, mapped));
                        }
                    }
                    catch (Exception exSoc)
                    {
                        Console.WriteLine($"[SocietyController] Skipping society {sid} in GetAll: {exSoc.Message}");
                    }
                }

                var ordered = list
                    .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(x => x.Item)
                    .ToList();

                return Ok(new { success = true, data = ordered, count = ordered.Count });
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
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedId = SqliteScopeHelper.ResolveSocietyId(mgr, id);
                if (mgr.Registry.GetSociety(resolvedId) == null)
                    return NotFound(new { success = false, message = "Society not found." });

                using var socConn = SqliteScopeHelper.OpenSociety(mgr, resolvedId, "SOCIETY_GET");
                var mapped = ReadSocietyFromSqlite(socConn, resolvedId);
                if (mapped == null)
                    return NotFound(new { success = false, message = "Society not found." });

                return Ok(new { success = true, data = mapped });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/societies ───────────────────────────
        [HttpPost]
        public IActionResult Create([FromBody] SocietyModel model)
        {
            if (string.IsNullOrWhiteSpace(model.SocietyCode) ||
                string.IsNullOrWhiteSpace(model.SocietyName))
                return BadRequest(new { success = false, message = "Society Code and Name are required." });

            var codeTrim = model.SocietyCode.Trim();
            var nameTrim = model.SocietyName.Trim();

            try
            {
                var mgr = SqliteScopeHelper.GetManager();

                using (var sysConn = SqliteScopeHelper.OpenGlobal(mgr, "SOCIETY_CREATE_CHECK"))
                using (var chk = sysConn.CreateCommand())
                {
                    chk.CommandText = @"
                        SELECT SocietyId
                        FROM SocietyRegistry
                        WHERE UPPER(TRIM(SocietyCode)) = UPPER(TRIM(@code))
                          AND IsActive = 1
                          AND UPPER(COALESCE(Status, 'READY')) != 'DELETED'
                        LIMIT 1;";
                    chk.Parameters.AddWithValue("@code", codeTrim);
                    if (chk.ExecuteScalar() != null)
                        return Conflict(new { success = false, message = "Society code already exists." });
                }

                var init = mgr.RegisterAndInitializeSociety(codeTrim, nameTrim, model.RegistrationNo);
                int newId = init.SocietyId;
                string storageFolder = init.RelativeFolderPath;

                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, newId, "SOCIETY_CREATE_WRITE"))
                {
                    UpsertSocietyInfoAndConfig(socConn, newId, model, codeTrim, nameTrim);
                }

                // Auto-create user's selected Starting Financial Year for this new society
                bool fyStorageInitialized = false;
                string? fyStorageCode = null;
                object? createdActiveFy = null;

                if (!string.IsNullOrWhiteSpace(model.StartingYear))
                {
                    var fyLabel = model.StartingYear.Trim();
                    DateTime fyStart = new DateTime(DateTime.Now.Year, 4, 1);
                    DateTime fyEnd = new DateTime(DateTime.Now.Year + 1, 3, 31);

                    var match = Regex.Match(fyLabel, @"^(\d{4})");
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int startYr))
                    {
                        fyStart = new DateTime(startYr, 4, 1);
                        fyEnd = new DateTime(startYr + 1, 3, 31);
                    }

                    var normFy = DatabasePathResolver.NormalizeFyCode($"{fyStart:yyyy}_{fyEnd:yy}");
                    var existingFy = mgr.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, newId, normFy);
                    if (existingFy != null)
                    {
                        mgr.EnsureExistingFinancialYearStructure(newId, normFy);
                        fyStorageCode = normFy;
                        fyStorageInitialized = true;
                    }
                    else
                    {
                        var fyInit = mgr.CreateFinancialYearDatabase(
                            newId, normFy, fyLabel,
                            fyStart.ToString("yyyy-MM-dd"),
                            fyEnd.ToString("yyyy-MM-dd"),
                            setActive: true);
                        fyStorageCode = fyInit.NormalizedFyCode;
                        fyStorageInitialized = true;
                    }

                    // Auto-seed default Groups & Accounts inside the FY SQLite DB
                    try
                    {
                        using var fyConn = SqliteScopeHelper.OpenFy(mgr, newId, fyStorageCode!, "SOCIETY_SEED_ACCOUNTS");
                        GroupController.EnsureDefaultGroups(fyConn);
                        AccountController.EnsureDefaultAccounts(fyConn);
                        BillTypeController.EnsureDefaultBillTypes(fyConn);
                    }
                    catch (Exception seedEx)
                    {
                        Console.WriteLine($"[SocietyController] Default accounts seed warning for '{codeTrim}': {seedEx.Message}");
                    }

                    using (var socConn = SqliteScopeHelper.OpenSociety(mgr, newId, "SOCIETY_FY_READ"))
                    using (var getFyCmd = socConn.CreateCommand())
                    {
                        getFyCmd.CommandText = "SELECT FYId, FYLabel, FYStart, FYEnd FROM FinancialYearIndex WHERE FYCode = @code LIMIT 1;";
                        getFyCmd.Parameters.AddWithValue("@code", fyStorageCode!);
                        using var rFy = getFyCmd.ExecuteReader();
                        if (rFy.Read())
                        {
                            createdActiveFy = new
                            {
                                fYId = Convert.ToInt32(rFy["FYId"]),
                                fYLabel = rFy["FYLabel"]?.ToString() ?? fyLabel,
                                fYStart = rFy["FYStart"]?.ToString() ?? fyStart.ToString("yyyy-MM-dd"),
                                fYEnd = rFy["FYEnd"]?.ToString() ?? fyEnd.ToString("yyyy-MM-dd")
                            };
                        }
                    }
                }

                SqliteScopeHelper.NotifyCommitted(mgr, newId, fyStorageCode, "SOCIETY_CORE", "SocietyInfo", newId.ToString(), "CREATE");

                return Ok(new
                {
                    success = true,
                    message = string.IsNullOrWhiteSpace(model.StartingYear) || fyStorageInitialized
                        ? "Society created and local storage (including Financial Year module folders) initialized successfully."
                        : "Society created, but Financial Year folder was not initialized.",
                    societyId = newId,
                    storageInitialized = true,
                    storageFolder,
                    fyStorageInitialized,
                    fyCode = fyStorageCode,
                    activeFY = createdActiveFy
                });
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
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedId = SqliteScopeHelper.ResolveSocietyId(mgr, id);
                var existing = mgr.Registry.GetSociety(resolvedId);
                if (existing == null)
                    return NotFound(new { success = false, message = "Society not found." });

                var newCode = string.IsNullOrWhiteSpace(model.SocietyCode) ? existing.SocietyCode : model.SocietyCode.Trim();
                var newName = string.IsNullOrWhiteSpace(model.SocietyName) ? existing.SocietyName : model.SocietyName.Trim();

                if (!string.IsNullOrWhiteSpace(model.SocietyCode))
                {
                    using var sysConn = SqliteScopeHelper.OpenGlobal(mgr, "SOCIETY_UPDATE_CHECK");
                    using var chk = sysConn.CreateCommand();
                    chk.CommandText = @"
                        SELECT SocietyId
                        FROM SocietyRegistry
                        WHERE UPPER(TRIM(SocietyCode)) = UPPER(TRIM(@code))
                          AND SocietyId != @id
                          AND IsActive = 1
                          AND UPPER(COALESCE(Status, 'READY')) != 'DELETED'
                        LIMIT 1;";
                    chk.Parameters.AddWithValue("@code", newCode);
                    chk.Parameters.AddWithValue("@id", resolvedId);
                    if (chk.ExecuteScalar() != null)
                        return Conflict(new { success = false, message = "Society code already exists." });
                }

                using (var sysConn = SqliteScopeHelper.OpenGlobal(mgr, "SOCIETY_UPDATE_REG"))
                using (var sysCmd = sysConn.CreateCommand())
                {
                    sysCmd.CommandText = "UPDATE SocietyRegistry SET SocietyCode = @code, SocietyName = @name WHERE SocietyId = @sid;";
                    sysCmd.Parameters.AddWithValue("@code", newCode);
                    sysCmd.Parameters.AddWithValue("@name", newName);
                    sysCmd.Parameters.AddWithValue("@sid", resolvedId);
                    sysCmd.ExecuteNonQuery();
                }

                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, resolvedId, "SOCIETY_UPDATE"))
                {
                    UpsertSocietyInfoAndConfig(socConn, resolvedId, model, newCode, newName);
                }

                object? activeFY = null;
                if (!string.IsNullOrWhiteSpace(model.StartingYear))
                {
                    string rawYear = model.StartingYear.Trim();
                    var match = Regex.Match(rawYear, @"^(\d{4})");
                    int startYr = match.Success && int.TryParse(match.Groups[1].Value, out int sy) ? sy : DateTime.Now.Year;
                    int endYr = startYr + 1;
                    string fyLabel = $"{startYr}-{(endYr % 100):D2}";
                    DateTime fyStart = new DateTime(startYr, 4, 1);
                    DateTime fyEnd = new DateTime(endYr, 3, 31);
                    var normFy = DatabasePathResolver.NormalizeFyCode($"{startYr}_{endYr % 100:D2}");

                    var existingFy = mgr.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, resolvedId, normFy);
                    if (existingFy == null)
                    {
                        mgr.CreateFinancialYearDatabase(
                            resolvedId, normFy, fyLabel,
                            fyStart.ToString("yyyy-MM-dd"),
                            fyEnd.ToString("yyyy-MM-dd"),
                            setActive: true);
                    }

                    using var socConn = SqliteScopeHelper.OpenSociety(mgr, resolvedId, "SOCIETY_FY_ACTIVATE");
                    using (var actCmd = socConn.CreateCommand())
                    {
                        actCmd.CommandText = "UPDATE FinancialYearIndex SET IsActive = CASE WHEN FYCode = @code THEN 1 ELSE 0 END;";
                        actCmd.Parameters.AddWithValue("@code", normFy);
                        actCmd.ExecuteNonQuery();
                    }
                    using var getIdCmd = socConn.CreateCommand();
                    getIdCmd.CommandText = "SELECT FYId, FYLabel, FYStart, FYEnd FROM FinancialYearIndex WHERE FYCode = @code LIMIT 1;";
                    getIdCmd.Parameters.AddWithValue("@code", normFy);
                    using var rFy = getIdCmd.ExecuteReader();
                    if (rFy.Read())
                    {
                        activeFY = new
                        {
                            fYId = Convert.ToInt32(rFy["FYId"]),
                            fYLabel = rFy["FYLabel"]?.ToString() ?? fyLabel,
                            fYStart = rFy["FYStart"]?.ToString() ?? fyStart.ToString("yyyy-MM-dd"),
                            fYEnd = rFy["FYEnd"]?.ToString() ?? fyEnd.ToString("yyyy-MM-dd")
                        };
                    }
                }

                SqliteScopeHelper.NotifyCommitted(mgr, resolvedId, null, "SOCIETY_CORE", "SocietyInfo", resolvedId.ToString(), "UPDATE");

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
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedId = SqliteScopeHelper.ResolveSocietyId(mgr, id);
                if (mgr.Registry.GetSociety(resolvedId) == null)
                    return NotFound(new { success = false, message = "Society not found." });

                using (var sysConn = SqliteScopeHelper.OpenGlobal(mgr, "SOCIETY_DELETE"))
                using (var sysCmd = sysConn.CreateCommand())
                {
                    sysCmd.CommandText = "UPDATE SocietyRegistry SET Status = 'DELETED', IsActive = 0 WHERE SocietyId = @sid;";
                    sysCmd.Parameters.AddWithValue("@sid", resolvedId);
                    var affected = sysCmd.ExecuteNonQuery();
                    if (affected == 0)
                        return NotFound(new { success = false, message = "Society not found." });
                }

                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, resolvedId, "SOCIETY_DELETE"))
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
                    socCmd.Parameters.AddWithValue("@sid", resolvedId);
                    socCmd.ExecuteNonQuery();
                }

                return Ok(new { success = true, message = "Society deleted successfully from database." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static void UpsertSocietyInfoAndConfig(SqliteConnection socConn, int societyId, SocietyModel m, string code, string name)
        {
            using var tx = socConn.BeginTransaction();

            using (var uCmd = socConn.CreateCommand())
            {
                uCmd.Transaction = tx;
                uCmd.CommandText = @"
                    UPDATE SocietyInfo
                    SET SocietyCode = @code,
                        SocietyName = @name,
                        RegionalName = COALESCE(@marname, RegionalName),
                        RegNo = COALESCE(@reg, RegNo),
                        PanNo = COALESCE(@pan, PanNo),
                        TanNo = COALESCE(@tan, TanNo),
                        GstNo = COALESCE(@gst, GstNo),
                        Address = COALESCE(@addr, Address),
                        City = COALESCE(@city, City),
                        PinCode = COALESCE(@pin, PinCode),
                        Phone = COALESCE(@phone, Phone),
                        Email = COALESCE(@email, Email),
                        BankName = COALESCE(@bank, BankName),
                        BankAccountNo = COALESCE(@bankno, BankAccountNo),
                        BankIfsc = COALESCE(@ifsc, BankIfsc),
                        UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                    WHERE SocietyId = @sid;";
                uCmd.Parameters.AddWithValue("@code", code);
                uCmd.Parameters.AddWithValue("@name", name);
                uCmd.Parameters.AddWithValue("@marname", (object?)m.SocMarName ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@reg", (object?)m.RegistrationNo ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@pan", (object?)m.PANNumber ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@tan", (object?)m.TAN ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@gst", (object?)m.GSTNumber ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@addr", (object?)m.Address ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@city", (object?)m.City ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@pin", (object?)m.Pincode ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@phone", (object?)m.Phone ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@email", (object?)m.Email ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@bank", (object?)m.BankName ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@bankno", (object?)m.BankAccountNo ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@ifsc", (object?)m.IFSCCode ?? DBNull.Value);
                uCmd.Parameters.AddWithValue("@sid", societyId);
                uCmd.ExecuteNonQuery();
            }

            var profileJson = JsonSerializer.Serialize(m);
            using (var cfgCmd = socConn.CreateCommand())
            {
                cfgCmd.Transaction = tx;
                cfgCmd.CommandText = @"
                    INSERT INTO SocConfig (ConfigKey, ConfigValue, UpdatedAtUtc)
                    VALUES (@k, @v, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
                    ON CONFLICT(ConfigKey) DO UPDATE SET
                        ConfigValue = excluded.ConfigValue,
                        UpdatedAtUtc = excluded.UpdatedAtUtc;";
                cfgCmd.Parameters.AddWithValue("@k", ProfileConfigKey);
                cfgCmd.Parameters.AddWithValue("@v", profileJson);
                cfgCmd.ExecuteNonQuery();
            }

            using (var gstCmd = socConn.CreateCommand())
            {
                gstCmd.Transaction = tx;
                gstCmd.CommandText = @"
                    INSERT INTO SocConfig (ConfigKey, ConfigValue, UpdatedAtUtc)
                    VALUES ('GST.Applicable', @val, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
                    ON CONFLICT(ConfigKey) DO UPDATE SET
                        ConfigValue = excluded.ConfigValue,
                        UpdatedAtUtc = excluded.UpdatedAtUtc;";
                gstCmd.Parameters.AddWithValue("@val", m.GSTApplicable ? "true" : "false");
                gstCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        private static object? ReadSocietyFromSqlite(SqliteConnection socConn, int societyId)
        {
            SocietyModel? extra = null;
            using (var cfgCmd = socConn.CreateCommand())
            {
                cfgCmd.CommandText = "SELECT ConfigValue FROM SocConfig WHERE ConfigKey = @k LIMIT 1;";
                cfgCmd.Parameters.AddWithValue("@k", ProfileConfigKey);
                var raw = cfgCmd.ExecuteScalar()?.ToString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    try { extra = JsonSerializer.Deserialize<SocietyModel>(raw); }
                    catch { }
                }
            }

            bool? gstFlag = null;
            using (var gstCmd = socConn.CreateCommand())
            {
                gstCmd.CommandText = "SELECT ConfigValue FROM SocConfig WHERE ConfigKey = 'GST.Applicable' LIMIT 1;";
                var raw = gstCmd.ExecuteScalar()?.ToString();
                if (bool.TryParse(raw, out var parsedGst))
                    gstFlag = parsedGst;
            }

            using var cmd = socConn.CreateCommand();
            cmd.CommandText = @"
                SELECT SocietyId, SocietyCode, SocietyName, RegionalName,
                       RegNo, PanNo, TanNo, GstNo, Address, City, PinCode,
                       Phone, Email, BankName, BankAccountNo, BankIfsc, LogoRef, IsActive
                FROM SocietyInfo
                WHERE SocietyId = @sid AND COALESCE(IsDeleted, 0) = 0 AND IsActive = 1
                LIMIT 1;";
            cmd.Parameters.AddWithValue("@sid", societyId);

            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;

            string S(string col)
            {
                try { var v = r[col]; return v == DBNull.Value ? "" : v.ToString() ?? ""; }
                catch { return ""; }
            }

            return new
            {
                societyId = Convert.ToInt32(r["SocietyId"]),
                societyCode = S("SocietyCode"),
                societyName = S("SocietyName"),
                socMarName = !string.IsNullOrEmpty(S("RegionalName")) ? S("RegionalName") : (extra?.SocMarName ?? ""),
                startingYear = extra?.StartingYear ?? "",
                address = !string.IsNullOrEmpty(S("Address")) ? S("Address") : (extra?.Address ?? ""),
                city = !string.IsNullOrEmpty(S("City")) ? S("City") : (extra?.City ?? ""),
                pincode = !string.IsNullOrEmpty(S("PinCode")) ? S("PinCode") : (extra?.Pincode ?? ""),
                phone = !string.IsNullOrEmpty(S("Phone")) ? S("Phone") : (extra?.Phone ?? ""),
                email = !string.IsNullOrEmpty(S("Email")) ? S("Email") : (extra?.Email ?? ""),
                registrationNo = !string.IsNullOrEmpty(S("RegNo")) ? S("RegNo") : (extra?.RegistrationNo ?? ""),
                panNumber = !string.IsNullOrEmpty(S("PanNo")) ? S("PanNo") : (extra?.PANNumber ?? ""),
                tan = !string.IsNullOrEmpty(S("TanNo")) ? S("TanNo") : (extra?.TAN ?? ""),
                ptNo = extra?.PTNo ?? "",
                uidNumber = extra?.UIDNumber ?? "",
                areaType = extra?.AreaType ?? "",
                areaCategory = extra?.AreaCategory ?? "",
                areaUnit = extra?.AreaUnit ?? "Sq.Ft",
                gstApplicable = gstFlag ?? extra?.GSTApplicable ?? false,
                gstNumber = !string.IsNullOrEmpty(S("GstNo")) ? S("GstNo") : (extra?.GSTNumber ?? ""),
                hsnCode = extra?.HSNCode ?? "",
                cgstCode = extra?.CGSTCode ?? "",
                sgstCode = extra?.SGSTCode ?? "",
                cgstPct = extra?.CGSTPct ?? 9m,
                sgstPct = extra?.SGSTPct ?? 9m,
                intDuesGST = extra?.IntDuesGST ?? "No",
                exemptLimit = extra?.ExemptLimit ?? 7500m,
                exemptAmount = extra?.ExemptAmount ?? 7500m,
                chairmanName = extra?.ChairmanName ?? "",
                secretaryName = extra?.SecretaryName ?? "",
                treasurerName = extra?.TreasurerName ?? "",
                honChairman = extra?.HonChairman ?? "",
                honSecretary = extra?.HonSecretary ?? "",
                honTreasurer = extra?.HonTreasurer ?? "",
                contactName1 = extra?.ContactName1 ?? "",
                contactPhone1 = extra?.ContactPhone1 ?? "",
                contactEmail1 = extra?.ContactEmail1 ?? "",
                contactName2 = extra?.ContactName2 ?? "",
                contactPhone2 = extra?.ContactPhone2 ?? "",
                contactEmail2 = extra?.ContactEmail2 ?? "",
                commWhatsApp = extra?.CommWhatsApp ?? "N",
                commSMS = extra?.CommSMS ?? "N",
                commRCS = extra?.CommRCS ?? "N",
                commEmail = extra?.CommEmail ?? "N",
                commNotification = extra?.CommNotification ?? "N",
                bankName = !string.IsNullOrEmpty(S("BankName")) ? S("BankName") : (extra?.BankName ?? ""),
                bankAccountNo = !string.IsNullOrEmpty(S("BankAccountNo")) ? S("BankAccountNo") : (extra?.BankAccountNo ?? ""),
                bankBranch = extra?.BankBranch ?? "",
                ifscCode = !string.IsNullOrEmpty(S("BankIfsc")) ? S("BankIfsc") : (extra?.IFSCCode ?? ""),
                logoPath = S("LogoRef"),
                isActive = Convert.ToInt32(r["IsActive"]) == 1
            };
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
