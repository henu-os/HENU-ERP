// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — SocietyController (3-Tier SQLite)
// GET    /api/societies        → list all active societies
// GET    /api/societies/{id}   → get one society by ID
// POST   /api/societies        → create society + initial FY
// PUT    /api/societies/{id}   → update society
// DELETE /api/societies/{id}   → soft-delete society
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using JeevikaERP.Database.ExportImport;
using JeevikaERP.Database.Foundation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/societies")]
    [AllowAnonymous]
    public class SocietyController : ControllerBase
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true
        };

        // ── GET /api/societies ────────────────────────────
        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll()
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var entries = mgr.Registry.ListSocieties()
                    .Where(s => !string.Equals(s.Status, "INACTIVE", StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(s.Status, "DELETED", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var list = new List<object>();
                foreach (var entry in entries)
                {
                    try
                    {
                        using var conn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = entry.SocietyId, OperationType = "SOCIETY_LIST" });
                        var mapped = ReadSocietyFromConn(conn, entry.SocietyId, entry.SocietyCode, entry.SocietyName);
                        if (mapped != null) list.Add(mapped);
                    }
                    catch
                    {
                        // Skip broken/unreadable society folder without failing entire list
                    }
                }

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
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var entry = mgr.Registry.GetSociety(id);
                if (entry == null || string.Equals(entry.Status, "DELETED", StringComparison.OrdinalIgnoreCase))
                    return NotFound(new { success = false, message = "Society not found." });

                using var conn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = id, OperationType = "SOCIETY_READ" });
                var mapped = ReadSocietyFromConn(conn, id, entry.SocietyCode, entry.SocietyName);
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
            if (model == null ||
                string.IsNullOrWhiteSpace(model.SocietyCode) ||
                string.IsNullOrWhiteSpace(model.SocietyName))
            {
                return BadRequest(new { success = false, message = "Society Code and Name are required." });
            }

            var codeTrim = model.SocietyCode.Trim().ToUpperInvariant();
            var nameTrim = model.SocietyName.Trim();

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var existing = mgr.Registry.ListSocieties().FirstOrDefault(s =>
                    string.Equals(s.SocietyCode?.Trim(), codeTrim, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(s.Status, "DELETED", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(s.Status, "INACTIVE", StringComparison.OrdinalIgnoreCase));

                if (existing != null)
                    return Conflict(new { success = false, message = "Society code already exists." });

                // 1. Register in global.sqlite + initialize society-core.sqlite + folders
                var res = mgr.RegisterAndInitializeSociety(codeTrim, nameTrim, model.RegistrationNo?.Trim());

                // 2. Persist full SocietyInfo fields in society-core.sqlite
                using (var conn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = res.SocietyId, OperationType = "SOCIETY_CREATE" }))
                {
                    UpdateSocietyInfoRow(conn, codeTrim, nameTrim, model);
                }

                // 3. Auto-create initial Financial Year (from StartingYear or current Indian FY)
                var (fyCode, fyLabel, fyStart, fyEnd) = ParseOrDefaultFinancialYear(model.StartingYear);
                var fyRes = mgr.CreateFinancialYearDatabase(res.SocietyId, fyCode, fyLabel, fyStart, fyEnd, setActive: true);

                // 4. Switch active context & export module snapshots
                mgr.SwitchFinancialYear(res.SocietyId, fyRes.NormalizedFyCode);
                try { new ModuleSnapshotExporter(mgr).ExportAll(res.SocietyId, fyRes.NormalizedFyCode); } catch { }

                LiveDataChangePublisher.PublishCommitted(res.SocietyId, fyRes.NormalizedFyCode, "SOCIETY_CORE", "Society", codeTrim, "CREATE");

                return Ok(new
                {
                    success = true,
                    message = "Society created successfully.",
                    societyId = res.SocietyId,
                    societyCode = codeTrim,
                    societyName = nameTrim,
                    gstApplicable = model.GSTApplicable,
                    activeFY = new
                    {
                        fYId = fyRes.FYId,
                        fYCode = fyRes.NormalizedFyCode,
                        fYLabel = fyLabel,
                        fYStart = fyStart,
                        fYEnd = fyEnd
                    }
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
            if (model == null ||
                string.IsNullOrWhiteSpace(model.SocietyCode) ||
                string.IsNullOrWhiteSpace(model.SocietyName))
            {
                return BadRequest(new { success = false, message = "Society Code and Name are required." });
            }

            var codeTrim = model.SocietyCode.Trim().ToUpperInvariant();
            var nameTrim = model.SocietyName.Trim();

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var entry = mgr.Registry.GetSociety(id);
                if (entry == null)
                    return NotFound(new { success = false, message = "Society not found." });

                // Update society-core.sqlite
                using (var conn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = id, OperationType = "SOCIETY_UPDATE" }))
                {
                    UpdateSocietyInfoRow(conn, codeTrim, nameTrim, model);
                }

                // Update global.sqlite SocietyRegistry
                using (var sysConn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "SOCIETY_UPDATE" }))
                using (var cmd = sysConn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocietyRegistry SET SocietyCode = @code, SocietyName = @name WHERE SocietyId = @sid;";
                    cmd.Parameters.AddWithValue("@code", codeTrim);
                    cmd.Parameters.AddWithValue("@name", nameTrim);
                    cmd.Parameters.AddWithValue("@sid", id);
                    cmd.ExecuteNonQuery();
                }

                // Ensure StartingYear FY exists if specified
                object? activeFyPayload = null;
                if (!string.IsNullOrWhiteSpace(model.StartingYear))
                {
                    var (fyCode, fyLabel, fyStart, fyEnd) = ParseOrDefaultFinancialYear(model.StartingYear);
                    try
                    {
                        var fyRes = mgr.CreateFinancialYearDatabase(id, fyCode, fyLabel, fyStart, fyEnd, setActive: false);
                        activeFyPayload = new
                        {
                            fYId = fyRes.FYId,
                            fYCode = fyRes.NormalizedFyCode,
                            fYLabel = fyLabel,
                            fYStart = fyStart,
                            fYEnd = fyEnd
                        };
                    }
                    catch
                    {
                        // FY already exists — safe to ignore
                    }
                }

                try { new ModuleSnapshotExporter(mgr).ExportAll(id, mgr.ActiveFYCode); } catch { }
                LiveDataChangePublisher.PublishCommitted(id, mgr.ActiveFYCode, "SOCIETY_CORE", "Society", codeTrim, "UPDATE");

                return Ok(new
                {
                    success = true,
                    message = "Society updated successfully.",
                    societyId = id,
                    activeFY = activeFyPayload
                });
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
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var entry = mgr.Registry.GetSociety(id);
                if (entry == null)
                    return NotFound(new { success = false, message = "Society not found." });

                using (var conn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = id, OperationType = "SOCIETY_DELETE" }))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocietyInfo SET IsActive = 0, IsDeleted = 1, Status = 'DELETED', DeletedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ','now');";
                    cmd.ExecuteNonQuery();
                }

                var relFolder = string.IsNullOrWhiteSpace(entry.RelativeFolderPath)
                    ? $"Societies/{mgr.Paths.GetSocietyFolderName(entry.SocietyCode, entry.SocietyUid)}"
                    : entry.RelativeFolderPath;
                var srcFolder = mgr.Paths.ResolveFullPath(relFolder);
                var archiveRelativePath = relFolder;

                // Release all SQLite pools & flush WAL before moving the society folder to Archive\Societies
                mgr.ReleaseSocietyConnections(relFolder);

                if (Directory.Exists(srcFolder))
                {
                    var archiveSocietiesDir = Path.Combine(mgr.Paths.ArchiveRootPath, "Societies");
                    Directory.CreateDirectory(archiveSocietiesDir);

                    var baseFolderName = Path.GetFileName(srcFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    var archiveFolderName = $"{baseFolderName}_{DateTime.UtcNow:yyyyMMdd_HHmmss}";
                    var destFolder = Path.Combine(archiveSocietiesDir, archiveFolderName);
                    if (Directory.Exists(destFolder))
                        destFolder = Path.Combine(archiveSocietiesDir, $"{archiveFolderName}_{Guid.NewGuid():N}"[..Math.Min(archiveFolderName.Length + 9, 80)]);

                    Exception? moveEx = null;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        try
                        {
                            Directory.Move(srcFolder, destFolder);
                            moveEx = null;
                            archiveRelativePath = $"Archive/Societies/{Path.GetFileName(destFolder)}";
                            break;
                        }
                        catch (IOException ex)
                        {
                            moveEx = ex;
                            SqliteConnection.ClearAllPools();
                            Thread.Sleep(150);
                        }
                        catch (UnauthorizedAccessException ex)
                        {
                            moveEx = ex;
                            SqliteConnection.ClearAllPools();
                            Thread.Sleep(150);
                        }
                    }

                    if (moveEx != null)
                        return StatusCode(500, new { success = false, message = $"Society marked deleted, but failed to move folder to Archive: {moveEx.Message}" });
                }

                using (var sysConn = mgr.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "SOCIETY_DELETE" }))
                using (var cmd = sysConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SocietyRegistry SET Status = 'DELETED', IsActive = 0, RelativeFolderPath = @archPath WHERE SocietyId = @sid;
                        UPDATE DatabaseRegistry SET Status = 'DELETED' WHERE SocietyId = @sid;";
                    cmd.Parameters.AddWithValue("@sid", id);
                    cmd.Parameters.AddWithValue("@archPath", archiveRelativePath);
                    cmd.ExecuteNonQuery();
                }

                LiveDataChangePublisher.PublishCommitted(id, null, "SOCIETY_CORE", "Society", entry.SocietyCode, "DELETE");
                return Ok(new { success = true, message = "Society deleted and moved to Archive\\Societies.", archivePath = archiveRelativePath });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── Helpers ───────────────────────────────────────
        private static object? ReadSocietyFromConn(SqliteConnection conn, int globalSocietyId, string fallbackCode, string fallbackName)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT SocietyId, SocietyCode, SocietyName, RegionalName,
                       RegNo, PanNo, TanNo, GstNo,
                       Address, City, State, PinCode, Email, Phone,
                       BankName, BankAccountNo, BankIfsc, LogoRef, DocumentRefsJson,
                       IsActive, IsDeleted
                FROM SocietyInfo
                WHERE COALESCE(IsDeleted, 0) = 0 AND COALESCE(IsActive, 1) = 1
                ORDER BY SocietyId ASC
                LIMIT 1;";

            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;

            string S(string col)
            {
                try
                {
                    var ord = r.GetOrdinal(col);
                    return r.IsDBNull(ord) ? "" : (r.GetValue(ord)?.ToString() ?? "");
                }
                catch { return ""; }
            }

            SocietyExtras? extras = null;
            var jsonRaw = S("DocumentRefsJson");
            if (!string.IsNullOrWhiteSpace(jsonRaw))
            {
                try { extras = JsonSerializer.Deserialize<SocietyExtras>(jsonRaw, JsonOpts); }
                catch { extras = null; }
            }
            extras ??= new SocietyExtras();

            return new
            {
                societyId        = globalSocietyId,
                societyCode      = string.IsNullOrWhiteSpace(S("SocietyCode")) ? fallbackCode : S("SocietyCode"),
                societyName      = string.IsNullOrWhiteSpace(S("SocietyName")) ? fallbackName : S("SocietyName"),
                socMarName       = S("RegionalName"),
                startingYear     = extras.StartingYear ?? "",
                address          = S("Address"),
                city             = S("City"),
                pincode          = S("PinCode"),
                phone            = S("Phone"),
                email            = S("Email"),
                registrationNo   = S("RegNo"),
                panNumber        = S("PanNo"),
                tan              = S("TanNo"),
                ptNo             = extras.PTNo ?? "",
                uidNumber        = extras.UIDNumber ?? "",
                areaType         = extras.AreaType ?? "",
                areaCategory     = extras.AreaCategory ?? "",
                areaUnit         = extras.AreaUnit ?? "",
                gstApplicable    = extras.GSTApplicable,
                gstNumber        = S("GstNo"),
                hsnCode          = extras.HSNCode ?? "",
                cgstCode         = extras.CGSTCode ?? "",
                sgstCode         = extras.SGSTCode ?? "",
                cgstPct          = extras.CGSTPct,
                sgstPct          = extras.SGSTPct,
                intDuesGST       = extras.IntDuesGST ?? "",
                exemptLimit      = extras.ExemptLimit,
                exemptAmount     = extras.ExemptAmount,
                chairmanName     = extras.ChairmanName ?? "",
                secretaryName    = extras.SecretaryName ?? "",
                treasurerName    = extras.TreasurerName ?? "",
                honChairman      = extras.HonChairman ?? "",
                honSecretary     = extras.HonSecretary ?? "",
                honTreasurer     = extras.HonTreasurer ?? "",
                contactName1     = extras.ContactName1 ?? "",
                contactPhone1    = extras.ContactPhone1 ?? "",
                contactEmail1    = extras.ContactEmail1 ?? "",
                contactName2     = extras.ContactName2 ?? "",
                contactPhone2    = extras.ContactPhone2 ?? "",
                contactEmail2    = extras.ContactEmail2 ?? "",
                commWhatsApp     = extras.CommWhatsApp ?? "N",
                commSMS          = extras.CommSMS ?? "N",
                commRCS          = extras.CommRCS ?? "N",
                commEmail        = extras.CommEmail ?? "N",
                commNotification = extras.CommNotification ?? "N",
                bankName         = S("BankName"),
                bankAccountNo    = S("BankAccountNo"),
                bankBranch       = extras.BankBranch ?? "",
                ifscCode         = S("BankIfsc"),
                logoPath         = S("LogoRef"),
                isActive         = true
            };
        }

        private static void UpdateSocietyInfoRow(SqliteConnection conn, string code, string name, SocietyModel m)
        {
            var extras = new SocietyExtras
            {
                StartingYear     = m.StartingYear?.Trim(),
                PTNo             = m.PTNo?.Trim(),
                UIDNumber        = m.UIDNumber?.Trim(),
                AreaType         = m.AreaType?.Trim(),
                AreaCategory     = m.AreaCategory?.Trim(),
                AreaUnit         = m.AreaUnit?.Trim(),
                GSTApplicable    = m.GSTApplicable,
                HSNCode          = m.HSNCode?.Trim(),
                CGSTCode         = m.CGSTCode?.Trim(),
                SGSTCode         = m.SGSTCode?.Trim(),
                CGSTPct          = m.CGSTPct,
                SGSTPct          = m.SGSTPct,
                IntDuesGST       = m.IntDuesGST?.Trim(),
                ExemptLimit      = m.ExemptLimit,
                ExemptAmount     = m.ExemptAmount,
                ChairmanName     = m.ChairmanName?.Trim(),
                SecretaryName    = m.SecretaryName?.Trim(),
                TreasurerName    = m.TreasurerName?.Trim(),
                HonChairman      = m.HonChairman?.Trim(),
                HonSecretary     = m.HonSecretary?.Trim(),
                HonTreasurer     = m.HonTreasurer?.Trim(),
                ContactName1     = m.ContactName1?.Trim(),
                ContactPhone1    = m.ContactPhone1?.Trim(),
                ContactEmail1    = m.ContactEmail1?.Trim(),
                ContactName2     = m.ContactName2?.Trim(),
                ContactPhone2    = m.ContactPhone2?.Trim(),
                ContactEmail2    = m.ContactEmail2?.Trim(),
                CommWhatsApp     = m.CommWhatsApp ?? "N",
                CommSMS          = m.CommSMS ?? "N",
                CommRCS          = m.CommRCS ?? "N",
                CommEmail        = m.CommEmail ?? "N",
                CommNotification = m.CommNotification ?? "N",
                BankBranch       = m.BankBranch?.Trim()
            };

            var extrasJson = JsonSerializer.Serialize(extras);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                UPDATE SocietyInfo SET
                    SocietyCode      = @code,
                    SocietyName      = @name,
                    RegionalName     = @marname,
                    RegNo            = @regno,
                    PanNo            = @pan,
                    TanNo            = @tan,
                    GstNo            = @gstno,
                    Address          = @addr,
                    City             = @city,
                    PinCode          = @pin,
                    Email            = @email,
                    Phone            = @phone,
                    BankName         = @bank,
                    BankAccountNo    = @accno,
                    BankIfsc         = @ifsc,
                    DocumentRefsJson = @extras,
                    UpdatedAtUtc     = strftime('%Y-%m-%dT%H:%M:%fZ', 'now');";

            void P(string k, object? v) => cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            P("@code", code);
            P("@name", name);
            P("@marname", m.SocMarName?.Trim());
            P("@regno", m.RegistrationNo?.Trim());
            P("@pan", m.PANNumber?.Trim());
            P("@tan", m.TAN?.Trim());
            P("@gstno", m.GSTNumber?.Trim());
            P("@addr", m.Address?.Trim());
            P("@city", m.City?.Trim());
            P("@pin", m.Pincode?.Trim());
            P("@email", m.Email?.Trim());
            P("@phone", m.Phone?.Trim());
            P("@bank", m.BankName?.Trim());
            P("@accno", m.BankAccountNo?.Trim());
            P("@ifsc", m.IFSCCode?.Trim());
            P("@extras", extrasJson);
            cmd.ExecuteNonQuery();
        }

        private static (string FyCode, string FyLabel, string FyStart, string FyEnd) ParseOrDefaultFinancialYear(string? rawYear)
        {
            int startYear;
            var now = DateTime.Now;
            var defaultStart = now.Month >= 4 ? now.Year : now.Year - 1;

            if (!string.IsNullOrWhiteSpace(rawYear))
            {
                var cleaned = rawYear.Trim();
                // Extract first 4-digit year (e.g. "2026-2027", "F.Y. 2026-2027", "2026-04-01", "2026")
                var digits = new string(cleaned.TakeWhile(c => char.IsDigit(c) || c == '-').ToArray());
                if (cleaned.Length >= 4 && int.TryParse(cleaned.Substring(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    startYear = parsed;
                else
                {
                    var match = System.Text.RegularExpressions.Regex.Match(cleaned, @"\b(20\d{2})\b");
                    startYear = match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : defaultStart;
                }
            }
            else
            {
                startYear = defaultStart;
            }

            var endYear = startYear + 1;
            var fyCode = $"FY_{startYear}_{endYear % 100:D2}";
            var fyLabel = $"{startYear}-{endYear}";
            var fyStart = $"{startYear}-04-01";
            var fyEnd = $"{endYear}-03-31";
            return (fyCode, fyLabel, fyStart, fyEnd);
        }

        private sealed class SocietyExtras
        {
            public string? StartingYear { get; set; }
            public string? PTNo { get; set; }
            public string? UIDNumber { get; set; }
            public string? AreaType { get; set; }
            public string? AreaCategory { get; set; }
            public string? AreaUnit { get; set; }
            public bool GSTApplicable { get; set; }
            public string? HSNCode { get; set; }
            public string? CGSTCode { get; set; }
            public string? SGSTCode { get; set; }
            public decimal CGSTPct { get; set; } = 9;
            public decimal SGSTPct { get; set; } = 9;
            public string? IntDuesGST { get; set; }
            public decimal ExemptLimit { get; set; } = 7500;
            public decimal ExemptAmount { get; set; } = 7500;
            public string? ChairmanName { get; set; }
            public string? SecretaryName { get; set; }
            public string? TreasurerName { get; set; }
            public string? HonChairman { get; set; }
            public string? HonSecretary { get; set; }
            public string? HonTreasurer { get; set; }
            public string? ContactName1 { get; set; }
            public string? ContactPhone1 { get; set; }
            public string? ContactEmail1 { get; set; }
            public string? ContactName2 { get; set; }
            public string? ContactPhone2 { get; set; }
            public string? ContactEmail2 { get; set; }
            public string? CommWhatsApp { get; set; }
            public string? CommSMS { get; set; }
            public string? CommRCS { get; set; }
            public string? CommEmail { get; set; }
            public string? CommNotification { get; set; }
            public string? BankBranch { get; set; }
        }
    }

    // ── Society Model ─────────────────────────────────────
    public class SocietyModel
    {
        public string? SocietyCode { get; set; }
        public string? SocietyName { get; set; }
        public string? SocMarName { get; set; }
        public string? StartingYear { get; set; }
        public string? Address { get; set; }
        public string? City { get; set; }
        public string? Pincode { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? RegistrationNo { get; set; }
        public string? PANNumber { get; set; }
        public string? TAN { get; set; }
        public string? PTNo { get; set; }
        public string? UIDNumber { get; set; }
        public string? AreaType { get; set; }
        public string? AreaCategory { get; set; }
        public string? AreaUnit { get; set; }
        public bool GSTApplicable { get; set; } = false;
        public string? GSTNumber { get; set; }
        public string? HSNCode { get; set; }
        public string? CGSTCode { get; set; }
        public string? SGSTCode { get; set; }
        public decimal CGSTPct { get; set; } = 9;
        public decimal SGSTPct { get; set; } = 9;
        public string? IntDuesGST { get; set; }
        public decimal ExemptLimit { get; set; } = 7500;
        public decimal ExemptAmount { get; set; } = 7500;
        public string? ChairmanName { get; set; }
        public string? SecretaryName { get; set; }
        public string? TreasurerName { get; set; }
        public string? HonChairman { get; set; }
        public string? HonSecretary { get; set; }
        public string? HonTreasurer { get; set; }
        public string? ContactName1 { get; set; }
        public string? ContactPhone1 { get; set; }
        public string? ContactEmail1 { get; set; }
        public string? ContactName2 { get; set; }
        public string? ContactPhone2 { get; set; }
        public string? ContactEmail2 { get; set; }
        public string? CommWhatsApp { get; set; }
        public string? CommSMS { get; set; }
        public string? CommRCS { get; set; }
        public string? CommEmail { get; set; }
        public string? CommNotification { get; set; }
        public string? BankName { get; set; }
        public string? BankAccountNo { get; set; }
        public string? BankBranch { get; set; }
        public string? IFSCCode { get; set; }
    }
}
