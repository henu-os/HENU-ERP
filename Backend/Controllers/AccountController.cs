// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — AccountController (SQLite Financial Year)
// GET    /api/accounts?societyId=X&groupId=Y&fyCode=FY_YYYY_YY
// GET    /api/accounts/{id}?societyId=X&fyCode=FY_YYYY_YY
// POST   /api/accounts
// PUT    /api/accounts/{id}
// DELETE /api/accounts/{id}?societyId=X&fyCode=FY_YYYY_YY
// POST   /api/accounts/restore/{id}?societyId=X&fyCode=FY_YYYY_YY
// POST   /api/accounts/restore-by-name
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/accounts")]
    [AllowAnonymous]
    public class AccountController : ControllerBase
    {
        private static readonly HashSet<string> ProtectedDefaultAccountCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            "INC-1005", "INC-1006", "INC-1007", "INC-1008", "INC-1999",
            "EXP-1028", "EXP-1999",
            "ASS-1025", "ASS-1026", "ASS-1027", "ASS-1028", "ASS-1029", "ASS-1999",
            "LIA-1001", "LIA-1002", "LIA-1004", "LIA-1020", "LIA-1021", "LIA-1023", "LIA-1032", "LIA-1033", "LIA-1999"
        };

        private static readonly (string code, string name, string groupName, int mainId)[] DefaultAccounts = new[]
        {
            ("INC-1001", "Property Tax", "Rent & Taxes", 3),
            ("INC-1002", "Water Charges", "Rent & Taxes", 3),
            ("INC-1003", "Electricity Charges", "Rent & Taxes", 3),
            ("INC-1004", "Service Charges", "Maintenance & Service Charges", 3),
            ("INC-1005", "Non Occupancy Charges", "Maintenance & Service Charges", 3),
            ("INC-1006", "4-Wheeler Parking Charges", "Maintenance & Service Charges", 3),
            ("INC-1007", "2-Wheeler Parking Charges", "Maintenance & Service Charges", 3),
            ("INC-1008", "Interest", "Interest Received From", 3),
            ("INC-1009", "Bank SB A/c. Interest", "Interest Received From", 3),
            ("INC-1010", "Interest on FDR", "Interest Received From", 3),
            ("INC-1011", "Bank Charges", "Interest Received From", 3),
            ("INC-1012", "Other Income", "Other Sources", 3),
            ("INC-1013", "Sale of Scrap", "Other Sources", 3),
            ("INC-1999", "Excess of Expenditure over Income", "Other Sources", 3),

            ("EXP-1001", "Property Tax Exp.", "Rent, Rates & Taxes", 4),
            ("EXP-1002", "Water Charges Exp.", "Rent, Rates & Taxes", 4),
            ("EXP-1003", "Electricity Charges Exp.", "Rent, Rates & Taxes", 4),
            ("EXP-1004", "Security Charges Exp.", "Establishment Expenses", 4),
            ("EXP-1005", "Housekeeping Charges Exp.", "Establishment Expenses", 4),
            ("EXP-1006", "Building Insurance Exp.", "Establishment Expenses", 4),
            ("EXP-1007", "CCTV Maintance & AMC Exp.", "Establishment Expenses", 4),
            ("EXP-1008", "Lift Maintenace & AMC Exp.", "Establishment Expenses", 4),
            ("EXP-1009", "Pest Control Exp.", "Establishment Expenses", 4),
            ("EXP-1010", "Repair & Maintenance Exp.", "Maintenance", 4),
            ("EXP-1011", "Salary & Wages Exp.", "Establishment Expenses", 4),
            ("EXP-1012", "Managerial Salary Exp.", "Establishment Expenses", 4),
            ("EXP-1013", "Legal Fees Exp.", "Others", 4),
            ("EXP-1014", "Professional Fees Exp.", "Others", 4),
            ("EXP-1015", "Accounting Charges Exp.", "Others", 4),
            ("EXP-1016", "Audit Fees Exp.", "Others", 4),
            ("EXP-1017", "Accounting Software AMC Exp", "Others", 4),
            ("EXP-1018", "Printing & Stationary Exp.", "Others", 4),
            ("EXP-1019", "Postage & Telegram Exp.", "Others", 4),
            ("EXP-1020", "Function & Festival Exp.", "Others", 4),
            ("EXP-1021", "Travel & Conveyance Exp.", "Others", 4),
            ("EXP-1022", "Telephone Exp.", "Others", 4),
            ("EXP-1023", "Education & Training Fund", "Others", 4),
            ("EXP-1024", "Miscellaneous Exp.", "Others", 4),
            ("EXP-1025", "Meeting Exp. (AGM,SGM & MCM)", "Others", 4),
            ("EXP-1026", "Housing Federation Subscription Exp.", "Others", 4),
            ("EXP-1027", "Bank Charges Exp.", "Others", 4),
            ("EXP-1028", "Depreciation", "Others", 4),
            ("EXP-1029", "Special Maintenance Charges", "Maintenance", 4),
            ("EXP-1030", "Temp Test Cleaning Expense", "Others", 4),
            ("EXP-1999", "Excess of Income over Expenditure", "Others", 4),

            ("ASS-1001", "Cash in Hand", "Cash & Bank Balance", 1),
            ("ASS-1002", "The M.D C.C. Bank A/C No.", "Cash & Bank Balance", 1),
            ("ASS-1003", "The Saraswat Bank A/C No.", "Cash & Bank Balance", 1),
            ("ASS-1004", "One Share of Housing Federation", "Investments", 1),
            ("ASS-1005", "One Share of MDCC Bank", "Investments", 1),
            ("ASS-1006", "FDR Share Capital - (Bank name)", "Investments", 1),
            ("ASS-1007", "FDR Reserve Fund - (Bank Name)", "Investments", 1),
            ("ASS-1008", "FDR Sinking Fund - (Bank Name)", "Investments", 1),
            ("ASS-1009", "FDR Repair & Maintenance Fund - (Bank Name)", "Investments", 1),
            ("ASS-1010", "FDR General Fund - (Bank Name)", "Investments", 1),
            ("ASS-1011", "Accrued Int on-MDCC Share Capital", "Accrued Interest", 1),
            ("ASS-1012", "Accrued Int on MDCC Bank - Reserve Fund", "Accrued Interest", 1),
            ("ASS-1013", "Accrued Int on MDCC Bank - Sinking Fund", "Accrued Interest", 1),
            ("ASS-1014", "Accrued Int on MDCC Bank - Repair & Maint Fund", "Accrued Interest", 1),
            ("ASS-1015", "Accrued Int on MDCC Bank - General Fund", "Accrued Interest", 1),
            ("ASS-1016", "Deposit With MSEDC", "Advance & Deposit", 1),
            ("ASS-1017", "Deposit With Water Connection", "Advance & Deposit", 1),
            ("ASS-1018", "Furniture and Fixture", "Fixed Assets", 1),
            ("ASS-1019", "Fire Fighting Equipments", "Fixed Assets", 1),
            ("ASS-1020", "Water Moter Pump", "Fixed Assets", 1),
            ("ASS-1021", "CCTV System", "Fixed Assets", 1),
            ("ASS-1022", "Computer System", "Fixed Assets", 1),
            ("ASS-1023", "Mobile Phone", "Fixed Assets", 1),
            ("ASS-1024", "Epson Printer", "Fixed Assets", 1),
            ("ASS-1025", "Dues From Members", "Dues from Members", 1),
            ("ASS-1026", "TDS Receivable", "Advance & Deposit", 1),
            ("ASS-1027", "Input CGST", "INPUT GST", 1),
            ("ASS-1028", "Input SGST", "INPUT GST", 1),
            ("ASS-1029", "Input IGST", "INPUT GST", 1),
            ("ASS-1999", "INCOME & EXPENDITURE A/C", "Income & Expenditure", 1),

            ("LIA-1001", "Paidup Share Capital", "Issued, Sub. & Paid Up Captial", 2),
            ("LIA-1002", "Reserve Fund", "Reserve Fund", 2),
            ("LIA-1003", "Common Amenity Fund", "Ammenity Fund", 2),
            ("LIA-1004", "Sinking Fund", "Sinking Fund", 2),
            ("LIA-1005", "Repair & Major Repair Fund", "Building Repair Fund", 2),
            ("LIA-1006", "Education & Training Fund", "Education Fund", 2),
            ("LIA-1007", "Social Welfare Fund", "Common Welfare Fund", 2),
            ("LIA-1008", "TDS Payable", "Current Liabilities & Provisions", 2),
            ("LIA-1009", "Prov. Audit Fees Payable", "Current Liabilities & Provisions", 2),
            ("LIA-1010", "Prov. Accounting Charges", "Current Liabilities & Provisions", 2),
            ("LIA-1011", "Prov. Professional Fees", "Current Liabilities & Provisions", 2),
            ("LIA-1012", "Prov. Salary & Wages", "Current Liabilities & Provisions", 2),
            ("LIA-1013", "Prov. Managerial Salary", "Current Liabilities & Provisions", 2),
            ("LIA-1014", "Prov. Security Charges", "Current Liabilities & Provisions", 2),
            ("LIA-1015", "Prov. Houekeeping Charges", "Current Liabilities & Provisions", 2),
            ("LIA-1016", "Prov. Waste Manegment", "Current Liabilities & Provisions", 2),
            ("LIA-1017", "Prov. Pest Control Exp.", "Current Liabilities & Provisions", 2),
            ("LIA-1018", "Prov. Accounting Software AMC Exp.", "Current Liabilities & Provisions", 2),
            ("LIA-1019", "Prov. Income Tax", "Current Liabilities & Provisions", 2),
            ("LIA-1020", "Advance From Members", "Advance from Members", 2),
            ("LIA-1021", "Professional Tax Payable", "Current Liabilities & Provisions", 2),
            ("LIA-1023", "Output IGST", "OUTPUT GST", 2),
            ("LIA-1032", "CGST 9%", "OUTPUT GST", 2),
            ("LIA-1033", "SGST 9%", "OUTPUT GST", 2),
            ("LIA-1999", "INCOME & EXPENDITURE A/C", "Income & Expenditure", 2)
        };

        private static string MainIdToType(int mainId) => mainId switch
        {
            1 => "ASSET",
            2 => "LIABILITY",
            3 => "INCOME",
            4 => "EXPENSE",
            _ => "ASSET"
        };

        private static int NatureToMainId(string? nature, string? mainGroup)
        {
            if (int.TryParse(mainGroup, out var parsed) && parsed is >= 1 and <= 4) return parsed;
            return (nature ?? "").Trim().ToUpperInvariant() switch
            {
                "LIABILITY" => 2,
                "INCOME" => 3,
                "EXPENSE" or "EXPENDITURE" => 4,
                _ => 1
            };
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult GetAll([FromQuery] int societyId = 0, [FromQuery] int? groupId = null, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return Ok(new { success = true, data = new List<object>(), count = 0 });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ACCOUNT_LIST");
                EnsureDefaultAccounts(conn);

                using var cmd = conn.CreateCommand();
                var grpFilter = groupId.HasValue && groupId.Value > 0 ? "AND a.GroupId = @gid" : "";
                cmd.CommandText = $@"
                    SELECT a.AccountId, a.AccountUid, a.GroupId, a.AccountCode, a.AccountName, a.AccountType,
                           a.IsBankOrCash, a.IsActive, a.IsDeleted, a.BalanceSheetName, a.OpeningBalance, a.DrCrNature,
                           a.PrevYearBalance, a.PrevYearDrCr, a.DepAnnualRate, a.DepHalfYearRate,
                           a.Address, a.Contact1, a.Contact2, a.Email, a.PanNo, a.TanNo, a.GstNo,
                           a.TdsSection, a.TdsRate, a.IsDefaultAccount, a.UpdatedAtUtc,
                           COALESCE(g.GroupName, '') AS GroupName, COALESCE(g.Nature, a.AccountType) AS GroupNature, COALESCE(g.MainGroup, '') AS MainGroup
                    FROM SocAccount a
                    LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                    WHERE a.IsDeleted = 0 {grpFilter}
                    ORDER BY a.AccountCode, a.AccountName;";
                if (groupId.HasValue && groupId.Value > 0)
                    cmd.Parameters.AddWithValue("@gid", groupId.Value);

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(MapAccount(r, societyId));

                return Ok(new { success = true, data = list, count = list.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId = 0, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ACCOUNT_GET");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT a.AccountId, a.AccountUid, a.GroupId, a.AccountCode, a.AccountName, a.AccountType,
                           a.IsBankOrCash, a.IsActive, a.IsDeleted, a.BalanceSheetName, a.OpeningBalance, a.DrCrNature,
                           a.PrevYearBalance, a.PrevYearDrCr, a.DepAnnualRate, a.DepHalfYearRate,
                           a.Address, a.Contact1, a.Contact2, a.Email, a.PanNo, a.TanNo, a.GstNo,
                           a.TdsSection, a.TdsRate, a.IsDefaultAccount, a.UpdatedAtUtc,
                           COALESCE(g.GroupName, '') AS GroupName, COALESCE(g.Nature, a.AccountType) AS GroupNature, COALESCE(g.MainGroup, '') AS MainGroup
                    FROM SocAccount a
                    LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                    WHERE a.AccountId = @id AND a.IsDeleted = 0 LIMIT 1;";
                cmd.Parameters.AddWithValue("@id", id);

                using var r = cmd.ExecuteReader();
                if (!r.Read()) return NotFound(new { success = false, message = "Account not found." });

                return Ok(new { success = true, data = MapAccount(r, societyId) });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult Create([FromBody] AccountModel model)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            if (string.IsNullOrWhiteSpace(model.AccCode) || string.IsNullOrWhiteSpace(model.AccName))
                return BadRequest(new { success = false, message = "AccCode and AccName are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, model.FyCode);
                int newId;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "ACCOUNT_CREATE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocAccount
                            (AccountUid, GroupId, AccountCode, AccountName, AccountType, IsBankOrCash, IsActive, IsDeleted,
                             BalanceSheetName, OpeningBalance, DrCrNature, PrevYearBalance, PrevYearDrCr,
                             DepAnnualRate, DepHalfYearRate, Address, Contact1, Contact2, Email, PanNo, TanNo, GstNo,
                             TdsSection, TdsRate, IsDefaultAccount, UpdatedAtUtc)
                        VALUES
                            (@uid, @gid, @code, @name, @atype, @bank, 1, 0,
                             @bsname, @opbal, @drcr, @prbal, @prdrcr,
                             @depAnn, @depHalf, @addr, @m1, @m2, @email, @pan, @tan, @gst,
                             @tdsSec, @tdsRate, 0, datetime('now'));
                        SELECT last_insert_rowid();";
                    AddAccountParams(cmd, model);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocAccount", newId.ToString(), "CREATE");
                return Ok(new { success = true, message = "Account created successfully.", accountId = newId });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Account code already exists in this financial year." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        public IActionResult Update(int id, [FromBody] AccountModel model)
        {
            if (model.SocietyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, model.FyCode);
                int rows;
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "ACCOUNT_UPDATE"))
                {
                    using (var chk = conn.CreateCommand())
                    {
                        chk.CommandText = "SELECT IsDefaultAccount, AccountCode, AccountName FROM SocAccount WHERE AccountId = @id AND IsDeleted = 0;";
                        chk.Parameters.AddWithValue("@id", id);
                        using var r = chk.ExecuteReader();
                        if (!r.Read())
                            return NotFound(new { success = false, message = "Account not found." });
                        var isDef = !r.IsDBNull(0) && Convert.ToInt32(r.GetValue(0)) != 0;
                        if (isDef)
                        {
                            var curCode = r.IsDBNull(1) ? "" : r.GetString(1);
                            var curName = r.IsDBNull(2) ? "" : r.GetString(2);
                            if (!string.Equals((model.AccCode ?? "").Trim(), curCode, StringComparison.OrdinalIgnoreCase) ||
                                !string.Equals((model.AccName ?? "").Trim(), curName, StringComparison.OrdinalIgnoreCase))
                            {
                                return BadRequest(new { success = false, message = "Default system accounts cannot be renamed or recoded." });
                            }
                        }
                    }

                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        UPDATE SocAccount SET
                            GroupId          = @gid,
                            AccountCode      = @code,
                            AccountName      = @name,
                            AccountType      = @atype,
                            IsBankOrCash     = @bank,
                            BalanceSheetName = @bsname,
                            OpeningBalance   = @opbal,
                            DrCrNature       = @drcr,
                            PrevYearBalance  = @prbal,
                            PrevYearDrCr     = @prdrcr,
                            DepAnnualRate    = @depAnn,
                            DepHalfYearRate  = @depHalf,
                            Address          = @addr,
                            Contact1         = @m1,
                            Contact2         = @m2,
                            Email            = @email,
                            PanNo            = @pan,
                            TanNo            = @tan,
                            GstNo            = @gst,
                            TdsSection       = @tdsSec,
                            TdsRate          = @tdsRate,
                            UpdatedAtUtc     = datetime('now')
                        WHERE AccountId = @id AND IsDeleted = 0;";
                    AddAccountParams(cmd, model);
                    cmd.Parameters.AddWithValue("@id", id);
                    rows = cmd.ExecuteNonQuery();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Account not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocAccount", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Account updated successfully." });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Account code already exists in this financial year." });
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
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ACCOUNT_DELETE"))
                {
                    using (var chk = conn.CreateCommand())
                    {
                        chk.CommandText = "SELECT IsDefaultAccount FROM SocAccount WHERE AccountId = @id AND IsDeleted = 0;";
                        chk.Parameters.AddWithValue("@id", id);
                        var obj = chk.ExecuteScalar();
                        if (obj == null) return NotFound(new { success = false, message = "Account not found." });
                        if (Convert.ToInt32(obj) != 0)
                            return BadRequest(new { success = false, message = "Default system accounts cannot be deleted." });
                    }

                    try
                    {
                        using var del = conn.CreateCommand();
                        del.CommandText = "DELETE FROM SocAccount WHERE AccountId = @id AND IsDefaultAccount = 0;";
                        del.Parameters.AddWithValue("@id", id);
                        del.ExecuteNonQuery();
                    }
                    catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
                    {
                        // Referenced by historical vouchers/balances: soft-delete so it is hidden from active masters
                        using var softDel = conn.CreateCommand();
                        softDel.CommandText = "UPDATE SocAccount SET IsDeleted = 1, IsActive = 0, UpdatedAtUtc = datetime('now') WHERE AccountId = @id AND IsDefaultAccount = 0;";
                        softDel.Parameters.AddWithValue("@id", id);
                        softDel.ExecuteNonQuery();
                    }
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocAccount", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Account deleted successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("restore/{id:int}")]
        public IActionResult Restore(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "ACCOUNT_RESTORE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocAccount SET IsDeleted = 0, IsActive = 1, UpdatedAtUtc = datetime('now') WHERE AccountId = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    if (cmd.ExecuteNonQuery() == 0)
                        return NotFound(new { success = false, message = "Account not found." });
                }

                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "MASTERS", "SocAccount", id.ToString(), "UPDATE");
                return Ok(new { success = true, message = "Account restored successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("restore-by-name")]
        public IActionResult RestoreByName([FromBody] AccountModel model)
        {
            if (model.SocietyId <= 0 || string.IsNullOrWhiteSpace(model.AccName))
                return BadRequest(new { success = false, message = "SocietyId and AccName are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, model.FyCode);
                using (var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "ACCOUNT_RESTORE_NAME"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocAccount SET IsDeleted = 0, IsActive = 1, UpdatedAtUtc = datetime('now') WHERE LOWER(TRIM(AccountName)) = LOWER(TRIM(@name));";
                    cmd.Parameters.AddWithValue("@name", model.AccName.Trim());
                    cmd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "MASTERS", "SocAccount", model.AccName.Trim(), "UPDATE");
                return Ok(new { success = true, message = "Account restored." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        public static void EnsureDefaultAccounts(SqliteConnection conn)
        {
            GroupController.EnsureDefaultGroups(conn);

            var grpMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (var gc = conn.CreateCommand())
            {
                gc.CommandText = "SELECT GroupId, GroupName FROM SocGroup WHERE IsActive = 1;";
                using var r = gc.ExecuteReader();
                while (r.Read()) grpMap[r.GetString(1)] = r.GetInt32(0);
            }

            using var tx = conn.BeginTransaction();

            // 1. Remove duplicate Output SGST (LIA-1024) if LIA-1022 Output SGST already exists,
            //    and clean up leftover deleted test rows (LAKSAAAAAAA / 1212 / LAKSHITAAAAAAAAA)
            void RemoveJunkRow(string whereSql)
            {
                try
                {
                    using var d = conn.CreateCommand();
                    d.Transaction = tx;
                    d.CommandText = $"DELETE FROM SocAccount WHERE {whereSql};";
                    d.ExecuteNonQuery();
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
                {
                    using var s = conn.CreateCommand();
                    s.Transaction = tx;
                    s.CommandText = $"UPDATE SocAccount SET IsDeleted = 1, IsActive = 0, UpdatedAtUtc = datetime('now') WHERE {whereSql};";
                    s.ExecuteNonQuery();
                }
            }

            RemoveJunkRow("AccountCode = 'LIA-1024' AND LOWER(TRIM(AccountName)) = 'output sgst' AND EXISTS (SELECT 1 FROM SocAccount o WHERE o.AccountCode = 'LIA-1022' AND LOWER(TRIM(o.AccountName)) = 'output sgst' AND o.IsDeleted = 0)");
            RemoveJunkRow("(AccountCode = 'INC-1014' AND UPPER(TRIM(AccountName)) = 'LAKSAAAAAAA') OR (AccountCode = 'INC-1015' AND TRIM(AccountName) = '1212') OR (AccountCode = 'INC-1088' AND UPPER(TRIM(AccountName)) = 'LAKSHITAAAAAAAAA')");

            // 2. Seed & sync DefaultAccounts
            foreach (var a in DefaultAccounts)
            {
                var gid = grpMap.TryGetValue(a.groupName, out var g) ? (object)g : DBNull.Value;
                var isBank = a.name.Contains("Bank", StringComparison.OrdinalIgnoreCase) || a.name.Contains("Cash", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                var isDef = ProtectedDefaultAccountCodes.Contains(a.code) ? 1 : 0;
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = @"
                    INSERT OR IGNORE INTO SocAccount
                        (AccountUid, GroupId, AccountCode, AccountName, AccountType, IsBankOrCash, IsActive, IsDeleted, BalanceSheetName, IsDefaultAccount, UpdatedAtUtc)
                    VALUES
                        (@uid, @gid, @code, @name, @atype, @bank, 1, 0, @name, @isDef, datetime('now'));";
                ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@gid", gid);
                ins.Parameters.AddWithValue("@code", a.code);
                ins.Parameters.AddWithValue("@name", a.name);
                ins.Parameters.AddWithValue("@atype", MainIdToType(a.mainId));
                ins.Parameters.AddWithValue("@bank", isBank);
                ins.Parameters.AddWithValue("@isDef", isDef);
                ins.ExecuteNonQuery();

                // Sync IsDefaultAccount to the exact system-linked accounts and heal GroupId / soft-deleted default rows
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = @"
                    UPDATE SocAccount
                    SET IsDefaultAccount = @isDef,
                        IsDeleted = CASE WHEN @isDef = 1 THEN 0 ELSE IsDeleted END,
                        IsActive = CASE WHEN @isDef = 1 THEN 1 ELSE IsActive END,
                        GroupId = COALESCE(GroupId, @gid)
                    WHERE AccountCode = @code
                      AND (IsDefaultAccount != @isDef OR (@isDef = 1 AND IsDeleted = 1) OR GroupId IS NULL);";
                upd.Parameters.AddWithValue("@code", a.code);
                upd.Parameters.AddWithValue("@gid", gid);
                upd.Parameters.AddWithValue("@isDef", isDef);
                upd.ExecuteNonQuery();
            }

            // Migrate CGST 9% (LIA-1032) & SGST 9% (LIA-1033) from Current Liabilities & Provisions to OUTPUT GST
            if (grpMap.TryGetValue("OUTPUT GST", out var outputGstGid) &&
                grpMap.TryGetValue("Current Liabilities & Provisions", out var currLiabGid))
            {
                using var gstUpd = conn.CreateCommand();
                gstUpd.Transaction = tx;
                gstUpd.CommandText = @"
                    UPDATE SocAccount
                    SET GroupId = @outGid, UpdatedAtUtc = datetime('now')
                    WHERE AccountCode IN ('LIA-1032', 'LIA-1033')
                      AND (GroupId IS NULL OR GroupId = @currLiabGid);";
                gstUpd.Parameters.AddWithValue("@outGid", outputGstGid);
                gstUpd.Parameters.AddWithValue("@currLiabGid", currLiabGid);
                gstUpd.ExecuteNonQuery();
            }

            // Rename INC-1008 ("Interest From Member") -> "Interest" on existing FY databases
            using (var inc1008Upd = conn.CreateCommand())
            {
                inc1008Upd.Transaction = tx;
                inc1008Upd.CommandText = @"
                    UPDATE SocAccount
                    SET AccountName = 'Interest',
                        BalanceSheetName = CASE
                            WHEN BalanceSheetName IS NULL OR TRIM(BalanceSheetName) = '' OR LOWER(TRIM(BalanceSheetName)) = 'interest from member'
                            THEN 'Interest'
                            ELSE BalanceSheetName
                        END,
                        UpdatedAtUtc = datetime('now')
                    WHERE AccountCode = 'INC-1008'
                      AND (LOWER(TRIM(AccountName)) = 'interest from member'
                           OR LOWER(TRIM(COALESCE(BalanceSheetName, ''))) = 'interest from member');";
                inc1008Upd.ExecuteNonQuery();
            }

            // 3. Guarantee Professional Tax Payable exists even if LIA-1021 is occupied by Output CGST
            using (var ptChk = conn.CreateCommand())
            {
                ptChk.Transaction = tx;
                ptChk.CommandText = "SELECT COUNT(*) FROM SocAccount WHERE LOWER(TRIM(AccountName)) = 'professional tax payable' AND IsDeleted = 0;";
                if (Convert.ToInt64(ptChk.ExecuteScalar() ?? 0L) == 0)
                {
                    string ptCode = "LIA-1021";
                    for (int n = 1021; n <= 1099; n++)
                    {
                        var candidate = $"LIA-{n}";
                        using var codeChk = conn.CreateCommand();
                        codeChk.Transaction = tx;
                        codeChk.CommandText = "SELECT COUNT(*) FROM SocAccount WHERE AccountCode = @c;";
                        codeChk.Parameters.AddWithValue("@c", candidate);
                        if (Convert.ToInt64(codeChk.ExecuteScalar() ?? 0L) == 0)
                        {
                            ptCode = candidate;
                            break;
                        }
                    }

                    var ptGid = grpMap.TryGetValue("Current Liabilities & Provisions", out var pg) ? (object)pg : DBNull.Value;
                    using var ptIns = conn.CreateCommand();
                    ptIns.Transaction = tx;
                    ptIns.CommandText = @"
                        INSERT OR IGNORE INTO SocAccount
                            (AccountUid, GroupId, AccountCode, AccountName, AccountType, IsBankOrCash, IsActive, IsDeleted, BalanceSheetName, IsDefaultAccount, UpdatedAtUtc)
                        VALUES
                            (@uid, @gid, @code, 'Professional Tax Payable', 'LIABILITY', 0, 1, 0, 'Professional Tax Payable', 1, datetime('now'));";
                    ptIns.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                    ptIns.Parameters.AddWithValue("@gid", ptGid);
                    ptIns.Parameters.AddWithValue("@code", ptCode);
                    ptIns.ExecuteNonQuery();
                }
            }

            tx.Commit();
        }

        [Obsolete("Legacy PostgreSQL shim kept only for unmigrated SocietyController. Remove when SocietyController migrates to SQLite.")]
        public static void EnsureDefaultAccounts(Npgsql.NpgsqlConnection conn, int societyId)
        {
            if (societyId <= 0) return;
#pragma warning disable CS0618
            GroupController.EnsureDefaultGroups(conn, societyId);
#pragma warning restore CS0618
            foreach (var a in DefaultAccounts)
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = @"
                    INSERT INTO jeevika_erp.SocAccount
                        (SocietyId, AccCode, AccName, AccBSName, GrpMainId, IsDefault, IsDeleted, CreatedAt)
                    SELECT @sid, @code, @name, @name, @mainId, @isDef, FALSE, NOW()
                    WHERE NOT EXISTS (
                        SELECT 1 FROM jeevika_erp.SocAccount
                        WHERE SocietyId = @sid AND AccCode = @code
                    );";
                ins.Parameters.AddWithValue("@sid", societyId);
                ins.Parameters.AddWithValue("@code", a.code);
                ins.Parameters.AddWithValue("@name", a.name);
                ins.Parameters.AddWithValue("@mainId", a.mainId);
                ins.Parameters.AddWithValue("@isDef", ProtectedDefaultAccountCodes.Contains(a.code));
                ins.ExecuteNonQuery();
            }
        }

        private static object MapAccount(SqliteDataReader r, int societyId)
        {
            string S(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? ""; }
            int I(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i)); }
            decimal D(string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetValue(i)); }
            bool B(string col) { var i = r.GetOrdinal(col); return !r.IsDBNull(i) && Convert.ToInt32(r.GetValue(i)) != 0; }

            var id = I("AccountId");
            var code = S("AccountCode");
            var isDef = B("IsDefaultAccount");
            var gidOrd = r.GetOrdinal("GroupId");
            int? gid = r.IsDBNull(gidOrd) ? null : Convert.ToInt32(r.GetValue(gidOrd));
            var mainId = NatureToMainId(S("GroupNature"), S("MainGroup"));

            return new
            {
                accountId = id,
                societyId,
                accCode = code,
                _code = isDef ? $"{code} (D)" : code,
                accName = S("AccountName"),
                accMarName = "",
                accBSName = string.IsNullOrWhiteSpace(S("BalanceSheetName")) ? S("AccountName") : S("BalanceSheetName"),
                socSubGroupId = gid,
                groupId = gid,
                groupName = S("GroupName"),
                grpMainId = mainId,
                opBal = D("OpeningBalance"),
                opDrCr = string.IsNullOrWhiteSpace(S("DrCrNature")) ? "Dr" : S("DrCrNature"),
                prBal = D("PrevYearBalance"),
                prDrCr = string.IsNullOrWhiteSpace(S("PrevYearDrCr")) ? "Dr" : S("PrevYearDrCr"),
                clBal = 0m,
                depAnnual = D("DepAnnualRate"),
                depHalf = D("DepHalfYearRate"),
                accAddress = S("Address"),
                accPAN = S("PanNo"),
                accTAN = S("TanNo"),
                gstin = S("GstNo"),
                mobile = S("Contact1"),
                mobile2 = S("Contact2"),
                email = S("Email"),
                tdsRate = D("TdsRate"),
                tdsSection = S("TdsSection"),
                parentAccountId = (int?)null,
                assetId = (int?)null,
                accountSubType = S("AccountType"),
                isDefault = isDef,
                isDeleted = B("IsDeleted"),
                createdAt = S("UpdatedAtUtc")
            };
        }

        private static void AddAccountParams(SqliteCommand cmd, AccountModel m)
        {
            var isBank = m.AccName.Contains("Bank", StringComparison.OrdinalIgnoreCase) || m.AccName.Contains("Cash", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@gid", m.GroupId.HasValue ? (object)m.GroupId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@code", m.AccCode.Trim());
            cmd.Parameters.AddWithValue("@name", m.AccName.Trim());
            cmd.Parameters.AddWithValue("@atype", MainIdToType(m.GrpMainId <= 0 ? 1 : m.GrpMainId));
            cmd.Parameters.AddWithValue("@bank", isBank);
            cmd.Parameters.AddWithValue("@bsname", string.IsNullOrWhiteSpace(m.AccBSName) ? m.AccName.Trim() : m.AccBSName.Trim());
            cmd.Parameters.AddWithValue("@opbal", m.OpBal);
            cmd.Parameters.AddWithValue("@drcr", string.IsNullOrWhiteSpace(m.OpDrCr) ? "DR" : m.OpDrCr.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("@prbal", m.PrBal);
            cmd.Parameters.AddWithValue("@prdrcr", string.IsNullOrWhiteSpace(m.PrDrCr) ? "DR" : m.PrDrCr.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("@depAnn", m.DepAnnual);
            cmd.Parameters.AddWithValue("@depHalf", m.DepHalf);
            cmd.Parameters.AddWithValue("@addr", (object?)m.AccAddress ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@m1", (object?)m.Mobile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@m2", (object?)m.Mobile2 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@email", (object?)m.Email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@pan", (object?)m.AccPAN ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tan", (object?)m.AccTAN ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@gst", (object?)m.GSTIN ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tdsSec", (object?)m.TdsSection ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tdsRate", m.TdsRate);
        }
    }

    public class AccountModel
    {
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public string AccCode { get; set; } = "";
        public string AccName { get; set; } = "";
        public string? AccMarName { get; set; }
        public string? AccBSName { get; set; }
        public int? GroupId { get; set; }
        public int GrpMainId { get; set; } = 1;
        public decimal OpBal { get; set; } = 0;
        public string OpDrCr { get; set; } = "Dr";
        public decimal PrBal { get; set; } = 0;
        public string PrDrCr { get; set; } = "Dr";
        public decimal ClBal { get; set; } = 0;
        public decimal DepAnnual { get; set; } = 0;
        public decimal DepHalf { get; set; } = 0;
        public string? AccAddress { get; set; }
        public string? AccPAN { get; set; }
        public string? AccTAN { get; set; }
        public string? GSTIN { get; set; }
        public string? Mobile { get; set; }
        public string? Mobile2 { get; set; }
        public string? Email { get; set; }
        public decimal TdsRate { get; set; } = 0;
        public string? TdsSection { get; set; }
        public int? ParentAccountId { get; set; }
        public int? AssetId { get; set; }
        public string? AccountSubType { get; set; }
        public int? FYId { get; set; }
    }
}
