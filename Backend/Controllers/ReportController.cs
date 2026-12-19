// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — ReportController
// Financial Accounting Reports & Member Reporting Engine
// ═══════════════════════════════════════════════════════════

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/reports")]
    [AllowAnonymous]
    public class ReportController : ControllerBase
    {
        // ── GET /api/reports/trial-balance?societyId=X&fyId=Y&fromDate=Z&toDate=W&mainGroupId=A ───
        [HttpGet("trial-balance")]
        public IActionResult GetTrialBalance(
            [FromQuery] int societyId,
            [FromQuery] int fyId,
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null,
            [FromQuery] int? mainGroupId = null,
            [FromQuery] string? fyCode = null)
        {
            try
            {
                return Ok(Services.FinancialReportSqliteService.GetTrialBalance(societyId, fyCode, fromDate, toDate));
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
        [HttpGet("balance-sheet")]
        public IActionResult GetBalanceSheet(
            [FromQuery] int societyId,
            [FromQuery] int fyId,
            [FromQuery] DateTime? asOnDate = null,
            [FromQuery] bool comparePrevFY = true,
            [FromQuery] bool includeMemberBreakup = true,
            [FromQuery] string? fyCode = null)
        {
            try
            {
                return Ok(Services.FinancialReportSqliteService.GetBalanceSheet(societyId, fyId, fyCode, asOnDate));
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
        [HttpGet("income-expenditure")]
        public IActionResult GetIncomeExpenditure(
            [FromQuery] int societyId,
            [FromQuery] int fyId,
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null,
            [FromQuery] bool comparePrevFY = true,
            [FromQuery] string? fyCode = null)
        {
            try
            {
                return Ok(Services.FinancialReportSqliteService.GetIncomeExpenditure(societyId, fyCode, fromDate, toDate));
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
        [HttpGet("ledger")]
        public IActionResult GetLedger(
            [FromQuery] int societyId, 
            [FromQuery] int fyId, 
            [FromQuery] int? accountId = null,
            [FromQuery] int? mainGroupId = null,
            [FromQuery] int? groupId = null,
            [FromQuery] string? fromAccCode = null,
            [FromQuery] string? toAccCode = null,
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null,
            [FromQuery] string? billingMode = "summary",
            [FromQuery] bool hideBlank = false,
            [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode, fyId);
                using var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "REPORT_LEDGER_SOC");
                using var conn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "REPORT_LEDGER_FY");
                MemberReceiptController.EnsureReceiptLedgerEntries(conn, societyId);

                // Resolve FY date bounds
                DateTime? fyStart = fromDate;
                DateTime? fyEnd = toDate;
                if (!fyStart.HasValue || !fyEnd.HasValue)
                {
                    using var fyCmd = sConn.CreateCommand();
                    fyCmd.CommandText = "SELECT FYId, FYStart, FYEnd FROM FinancialYearIndex WHERE FYCode = @fyCode OR FYId = @fyid LIMIT 1";
                    fyCmd.Parameters.AddWithValue("@fyCode", resolvedFy);
                    fyCmd.Parameters.AddWithValue("@fyid", fyId);
                    using var rFy = fyCmd.ExecuteReader();
                    if (rFy.Read())
                    {
                        if (fyId <= 0 && rFy["FYId"] != DBNull.Value) fyId = Convert.ToInt32(rFy["FYId"]);
                        if (!fyStart.HasValue && DateTime.TryParse(rFy["FYStart"]?.ToString(), out var ds)) fyStart = ds;
                        if (!fyEnd.HasValue && DateTime.TryParse(rFy["FYEnd"]?.ToString(), out var de)) fyEnd = de;
                    }
                }

                var memberMap = new Dictionary<int, (string Name, string Wing, string Flat)>();
                using (var mMapCmd = sConn.CreateCommand())
                {
                    mMapCmd.CommandText = @"
                        SELECT m.MemberId, m.MemberName, COALESCE(u.Wing, '') AS Wing, COALESCE(u.UnitNo, '') AS UnitNo
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId";
                    using var rm = mMapCmd.ExecuteReader();
                    while (rm.Read())
                    {
                        memberMap[Convert.ToInt32(rm["MemberId"])] = (
                            rm["MemberName"]?.ToString() ?? "",
                            rm["Wing"]?.ToString() ?? "",
                            rm["UnitNo"]?.ToString() ?? ""
                        );
                    }
                }

                // 1. Fetch matching accounts
                using var cmdA = conn.CreateCommand();
                var sqlA = @"
                    SELECT a.AccountId, a.AccountCode, a.AccountName,
                           CASE UPPER(COALESCE(g.MainGroup, g.Nature, ''))
                               WHEN 'ASSET' THEN 1 WHEN 'LIABILITY' THEN 2 WHEN 'INCOME' THEN 3 WHEN 'EXPENSE' THEN 4
                               ELSE 0
                           END AS GrpMainId,
                           COALESCE(g.GroupName, 'General') AS GrpName
                    FROM SocAccount a
                    LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                    WHERE COALESCE(a.IsDeleted, 0) = 0";

                if (accountId.HasValue && accountId.Value > 0)
                {
                    sqlA += " AND a.AccountId = @aid";
                    cmdA.Parameters.AddWithValue("@aid", accountId.Value);
                }
                else
                {
                    if (mainGroupId.HasValue && mainGroupId.Value > 0)
                    {
                        sqlA += " AND (CASE UPPER(COALESCE(g.MainGroup, g.Nature, '')) WHEN 'ASSET' THEN 1 WHEN 'LIABILITY' THEN 2 WHEN 'INCOME' THEN 3 WHEN 'EXPENSE' THEN 4 ELSE 0 END) = @mgid";
                        cmdA.Parameters.AddWithValue("@mgid", mainGroupId.Value);
                    }
                    if (groupId.HasValue && groupId.Value > 0)
                    {
                        sqlA += " AND a.GroupId = @gid";
                        cmdA.Parameters.AddWithValue("@gid", groupId.Value);
                    }
                    if (!string.IsNullOrWhiteSpace(fromAccCode))
                    {
                        sqlA += " AND a.AccountCode >= @fromCode";
                        cmdA.Parameters.AddWithValue("@fromCode", fromAccCode.Trim());
                    }
                    if (!string.IsNullOrWhiteSpace(toAccCode))
                    {
                        sqlA += " AND a.AccountCode <= @toCode";
                        cmdA.Parameters.AddWithValue("@toCode", toAccCode.Trim());
                    }
                }

                sqlA += @" ORDER BY 
                            CASE GrpMainId 
                                WHEN 3 THEN 1 -- Income
                                WHEN 4 THEN 2 -- Expenditure
                                WHEN 1 THEN 3 -- Asset
                                WHEN 2 THEN 4 -- Liability
                                ELSE 5 
                            END, a.AccountCode, a.AccountName";

                cmdA.CommandText = sqlA;

                var targetAccounts = new List<(int aid, string code, string name, int grpMain, string grpName)>();
                using (var rA = cmdA.ExecuteReader())
                {
                    while (rA.Read())
                    {
                        targetAccounts.Add((
                            Convert.ToInt32(rA["AccountId"]),
                            rA["AccountCode"].ToString() ?? "",
                            rA["AccountName"].ToString() ?? "",
                            rA["GrpMainId"] != DBNull.Value ? Convert.ToInt32(rA["GrpMainId"]) : 0,
                            rA["GrpName"].ToString() ?? ""
                        ));
                    }
                }

                if (targetAccounts.Count == 0)
                {
                    return Ok(new
                    {
                        success = true,
                        accounts = new List<object>(),
                        totalDebit = 0,
                        totalCredit = 0,
                        count = 0
                    });
                }

                var reportAccounts = new List<object>();
                decimal grandTotalDr = 0;
                decimal grandTotalCr = 0;

                foreach (var acc in targetAccounts)
                {
                    // 2. Fetch Base Opening Balance & Prev Year Balance
                    using var cmdOB = conn.CreateCommand();
                    cmdOB.CommandText = @"
                        SELECT COALESCE(CASE WHEN ob.OpeningId IS NOT NULL THEN ABS(COALESCE(ob.DrAmount, 0) - COALESCE(ob.CrAmount, 0)) ELSE NULL END, a.OpeningBalance, 0) AS OpenBal,
                               COALESCE(CASE WHEN ob.OpeningId IS NOT NULL THEN (CASE WHEN COALESCE(ob.CrAmount, 0) > COALESCE(ob.DrAmount, 0) THEN 'Cr' ELSE 'Dr' END) ELSE NULL END, a.DrCrNature, 'Dr') AS DrCr,
                               COALESCE(a.PrevYearBalance, 0) AS PrBal, COALESCE(a.PrevYearDrCr, 'Dr') AS PrDrCr
                        FROM SocAccount a
                        LEFT JOIN SocOpeningBalance ob ON a.AccountId = ob.AccountId
                        WHERE a.AccountId = @aid";
                    cmdOB.Parameters.AddWithValue("@aid",  acc.aid);

                    decimal baseOpBal = 0;
                    string baseOpDrCr = "Dr";
                    decimal prBal = 0;
                    string prDrCr = "Dr";
                    using (var rOB = cmdOB.ExecuteReader())
                    {
                        if (rOB.Read())
                        {
                            baseOpBal = Convert.ToDecimal(rOB["OpenBal"]);
                            baseOpDrCr = rOB["DrCr"].ToString() ?? "Dr";
                            prBal = Convert.ToDecimal(rOB["PrBal"]);
                            prDrCr = rOB["PrDrCr"].ToString() ?? "Dr";
                        }
                    }

                    // For Nominal accounts (Income GrpMain=3, Expenditure GrpMain=4):
                    // Operating ledger starts at 0.00 for the current financial year.
                    // Previous year balance is preserved in prBal for statutory comparative reference only.
                    if (acc.grpMain == 3 || acc.grpMain == 4)
                    {
                        baseOpBal = 0;
                        baseOpDrCr = acc.grpMain == 3 ? "Cr" : "Dr";
                    }

                    // 3. Compute Effective Opening Balance if fromDate is provided
                    decimal effectiveOpBal = baseOpBal;
                    string effectiveOpDrCr = baseOpDrCr;
                    decimal baseNet = (baseOpDrCr == "Dr" ? baseOpBal : -baseOpBal);

                    if (fromDate.HasValue)
                    {
                        using var cmdPrior = conn.CreateCommand();
                        cmdPrior.CommandText = @"
                            SELECT COALESCE(SUM(vd.Debit), 0) AS PriorDebit,
                                   COALESCE(SUM(vd.Credit), 0) AS PriorCredit
                            FROM SocVoucherDetail vd
                            JOIN SocVoucherHeader vh ON vd.VoucherId = vh.VoucherId
                            WHERE vd.AccountId = @aid 
                              AND vh.VoucherDate < @fromDate 
                              AND COALESCE(vh.IsDeleted, 0) = 0";

                        cmdPrior.Parameters.AddWithValue("@aid", acc.aid);
                        cmdPrior.Parameters.AddWithValue("@fromDate", fromDate.Value.ToString("yyyy-MM-dd"));

                        using var rPrior = cmdPrior.ExecuteReader();
                        if (rPrior.Read())
                        {
                            decimal priorDebit = Convert.ToDecimal(rPrior["PriorDebit"]);
                            decimal priorCredit = Convert.ToDecimal(rPrior["PriorCredit"]);
                            decimal priorNet = priorDebit - priorCredit;
                            decimal totalOpNet = baseNet + priorNet;

                            effectiveOpBal = Math.Abs(totalOpNet);
                            effectiveOpDrCr = totalOpNet >= 0 ? "Dr" : "Cr";
                        }
                    }

                    // 4. Fetch Detailed Transactions (from SocVoucherHeader/SocVoucherDetail)
                    using var cmdT = conn.CreateCommand();
                    var sqlT = @"
                        SELECT vd.DetailId, vh.VoucherId, vh.VoucherNo, vh.VoucherType, vh.VoucherDate,
                               vh.ChqNo, vh.ChqDate, vh.BankName, vh.PersonName,
                               vh.Narration AS HeaderNarr, vd.Narration AS LineNarr,
                               vd.Debit, vd.Credit,
                               (
                                   SELECT GROUP_CONCAT('[' || COALESCE(a2.AccountCode, vd2.AccountCode, '') || '] ' || COALESCE(a2.AccountName, vd2.AccountName, ''), ' / ')
                                   FROM SocVoucherDetail vd2
                                   LEFT JOIN SocAccount a2 ON vd2.AccountId = a2.AccountId
                                   WHERE vd2.VoucherId = vh.VoucherId 
                                      AND (
                                          (vd2.AccountId IS NOT NULL AND vd.AccountId IS NOT NULL AND vd2.AccountId != vd.AccountId)
                                          OR (vd2.AccountId IS NULL AND vd.AccountId IS NOT NULL)
                                          OR (vd2.AccountId IS NOT NULL AND vd.AccountId IS NULL)
                                          OR (vd2.DetailId != vd.DetailId AND COALESCE(vd2.AccountCode, '') != COALESCE(vd.AccountCode, ''))
                                      )
                               ) AS ContraAccount
                        FROM SocVoucherDetail vd
                        JOIN SocVoucherHeader vh ON vd.VoucherId = vh.VoucherId
                        WHERE (vd.AccountId = @aid OR (vd.AccountCode IS NOT NULL AND vd.AccountCode = @accCode))
                          AND COALESCE(vh.IsDeleted, 0) = 0";

                    if (fromDate.HasValue)
                    {
                        sqlT += " AND vh.VoucherDate >= @fromDate";
                        cmdT.Parameters.AddWithValue("@fromDate", fromDate.Value.ToString("yyyy-MM-dd"));
                    }
                    if (toDate.HasValue)
                    {
                        sqlT += " AND vh.VoucherDate <= @toDate";
                        cmdT.Parameters.AddWithValue("@toDate", toDate.Value.ToString("yyyy-MM-dd"));
                    }

                    sqlT += " ORDER BY vh.VoucherDate ASC, vh.VoucherId ASC, vd.DetailId ASC";
                    cmdT.CommandText = sqlT;
                    cmdT.Parameters.AddWithValue("@aid", acc.aid);
                    cmdT.Parameters.AddWithValue("@accCode", acc.code);

                    bool isSummaryBilling = !string.Equals(billingMode, "detail", StringComparison.OrdinalIgnoreCase);
                    var rawTxList = new List<LedgerItemInternal>();

                    using (var rT = cmdT.ExecuteReader())
                    {
                        while (rT.Read())
                        {
                            decimal dr = Convert.ToDecimal(rT["Debit"]);
                            decimal cr = Convert.ToDecimal(rT["Credit"]);
                            string contra = rT["ContraAccount"] != DBNull.Value ? rT["ContraAccount"].ToString() ?? "" : "";
                            string headerNarr = rT["HeaderNarr"] != DBNull.Value ? rT["HeaderNarr"].ToString() ?? "" : "";
                            string lineNarr = rT["LineNarr"] != DBNull.Value ? rT["LineNarr"].ToString() ?? "" : "";
                            string person = rT["PersonName"] != DBNull.Value ? rT["PersonName"].ToString() ?? "" : "";
                            string chqNo = rT["ChqNo"] != DBNull.Value ? rT["ChqNo"].ToString() ?? "" : "";
                            string bankName = rT["BankName"] != DBNull.Value ? rT["BankName"].ToString() ?? "" : "";
                            string chqDateRaw = rT["ChqDate"] != DBNull.Value ? rT["ChqDate"].ToString() ?? "" : "";
                            string chqDate = DateTime.TryParse(chqDateRaw, out var parsedChqDate) ? parsedChqDate.ToString("yyyy-MM-dd") : chqDateRaw;

                            string displayNarr = person;
                            if (!string.IsNullOrWhiteSpace(headerNarr))
                            {
                                if (!string.IsNullOrWhiteSpace(displayNarr)) displayNarr += " | " + headerNarr;
                                else displayNarr = headerNarr;
                            }
                            if (!string.IsNullOrWhiteSpace(lineNarr) && lineNarr != headerNarr)
                            {
                                if (!string.IsNullOrWhiteSpace(displayNarr)) displayNarr += " (" + lineNarr + ")";
                                else displayNarr = lineNarr;
                            }

                            DateTime vDate = DateTime.TryParse(rT["VoucherDate"]?.ToString(), out var parsedVDate) ? parsedVDate : DateTime.Today;

                            rawTxList.Add(new LedgerItemInternal
                            {
                                DetailId = Convert.ToInt32(rT["DetailId"]),
                                VoucherId = Convert.ToInt32(rT["VoucherId"]),
                                VoucherNo = rT["VoucherNo"].ToString() ?? "",
                                VoucherType = rT["VoucherType"].ToString() ?? "",
                                VoucherDate = vDate,
                                ContraAccount = string.IsNullOrWhiteSpace(contra) ? "—" : contra,
                                PersonName = person,
                                Narration = displayNarr,
                                ChqNo = chqNo,
                                ChqDate = chqDate,
                                BankName = bankName,
                                Debit = dr,
                                Credit = cr
                            });
                        }
                    }

                    // 5. Fetch Member Bill transactions for Dues From Members and Income Heads
                    if (acc.code.Equals("ASS-1025", StringComparison.OrdinalIgnoreCase) || 
                        acc.name.Equals("Dues From Members", StringComparison.OrdinalIgnoreCase))
                    {
                        if (isSummaryBilling)
                        {
                            using var cmdBSum = conn.CreateCommand();
                            var sqlBSum = @"
                                SELECT b.BillDate, COUNT(DISTINCT b.BillId) AS BillCount,
                                       MIN(b.BillNo) AS MinBillNo, MAX(b.BillNo) AS MaxBillNo,
                                       SUM(b.TotalAmount) AS TotalAmount,
                                       MIN(b.MemberId) AS SingleMemberId
                                FROM SocMemberBill b
                                WHERE COALESCE(b.IsDeleted, 0) = 0";
                            if (fromDate.HasValue) sqlBSum += " AND b.BillDate >= @fromDate";
                            if (toDate.HasValue) sqlBSum += " AND b.BillDate <= @toDate";
                            sqlBSum += " GROUP BY b.BillDate ORDER BY b.BillDate ASC";

                            cmdBSum.CommandText = sqlBSum;
                            if (fromDate.HasValue) cmdBSum.Parameters.AddWithValue("@fromDate", fromDate.Value.ToString("yyyy-MM-dd"));
                            if (toDate.HasValue) cmdBSum.Parameters.AddWithValue("@toDate", toDate.Value.ToString("yyyy-MM-dd"));

                            using var rBSum = cmdBSum.ExecuteReader();
                            while (rBSum.Read())
                            {
                                decimal amt = Convert.ToDecimal(rBSum["TotalAmount"]);
                                int count = Convert.ToInt32(rBSum["BillCount"]);
                                DateTime bDate = DateTime.TryParse(rBSum["BillDate"]?.ToString(), out var pdB) ? pdB : DateTime.Today;
                                string minB = rBSum["MinBillNo"] != DBNull.Value ? rBSum["MinBillNo"].ToString() ?? "" : "";
                                string maxB = rBSum["MaxBillNo"] != DBNull.Value ? rBSum["MaxBillNo"].ToString() ?? "" : "";
                                string bNoDisplay = (minB == maxB || string.IsNullOrEmpty(maxB)) ? minB : $"{minB}..{maxB}";
                                if (string.IsNullOrWhiteSpace(bNoDisplay)) bNoDisplay = "MBIL";

                                int singleMid = rBSum["SingleMemberId"] != DBNull.Value ? Convert.ToInt32(rBSum["SingleMemberId"]) : 0;
                                var mInfo = memberMap.TryGetValue(singleMid, out var mi) ? mi : ("", "", "");
                                string sMem = mInfo.Item1;
                                string sWing = mInfo.Item2;
                                string sFlat = mInfo.Item3;
                                string sFlatDisp = string.IsNullOrWhiteSpace(sWing) ? sFlat : (string.IsNullOrWhiteSpace(sFlat) ? sWing : $"{sWing}-{sFlat}");
                                string sPerson = (count == 1 && !string.IsNullOrWhiteSpace(sMem))
                                    ? (string.IsNullOrWhiteSpace(sFlatDisp) ? sMem : $"{sMem} ({sFlatDisp})")
                                    : "By Member Billing";

                                rawTxList.Add(new LedgerItemInternal
                                {
                                    DetailId = 0,
                                    VoucherId = 0,
                                    VoucherNo = bNoDisplay,
                                    VoucherType = "Member Bill",
                                    VoucherDate = bDate,
                                    ContraAccount = "Member Income Heads",
                                    PersonName = sPerson,
                                    Narration = $"By Monthly Member Billing ({count} {(count == 1 ? "Member" : "Members")})",
                                    ChqNo = "—",
                                    ChqDate = "",
                                    BankName = "",
                                    Debit = amt,
                                    Credit = 0m
                                });
                            }
                        }
                        else
                        {
                            using var cmdB = conn.CreateCommand();
                            var sqlB = @"
                                SELECT b.BillId, b.BillNo, b.BillDate, b.MemberId, b.TotalAmount, b.Period, b.Particular1
                                FROM SocMemberBill b
                                WHERE COALESCE(b.IsDeleted, 0) = 0";
                            if (fromDate.HasValue) sqlB += " AND b.BillDate >= @fromDate";
                            if (toDate.HasValue) sqlB += " AND b.BillDate <= @toDate";
                            sqlB += " ORDER BY b.BillDate ASC, b.BillId ASC";

                            cmdB.CommandText = sqlB;
                            if (fromDate.HasValue) cmdB.Parameters.AddWithValue("@fromDate", fromDate.Value.ToString("yyyy-MM-dd"));
                            if (toDate.HasValue) cmdB.Parameters.AddWithValue("@toDate", toDate.Value.ToString("yyyy-MM-dd"));

                            using var rB = cmdB.ExecuteReader();
                            while (rB.Read())
                            {
                                decimal amt = Convert.ToDecimal(rB["TotalAmount"]);
                                string bNo = rB["BillNo"].ToString() ?? "";
                                int midB = rB["MemberId"] != DBNull.Value ? Convert.ToInt32(rB["MemberId"]) : 0;
                                var mInfoB = memberMap.TryGetValue(midB, out var miB) ? miB : ("", "", "");
                                string bMem = mInfoB.Item1;
                                string bWing = mInfoB.Item2;
                                string bFlat = mInfoB.Item3;
                                string bFlatDisp = string.IsNullOrWhiteSpace(bWing) ? bFlat : (string.IsNullOrWhiteSpace(bFlat) ? bWing : $"{bWing}-{bFlat}");
                                string bMemDisplay = string.IsNullOrWhiteSpace(bFlatDisp) ? bMem : $"{bMem} ({bFlatDisp})";
                                string bPeriod = rB["Period"]?.ToString() ?? "";
                                string bPart = rB["Particular1"]?.ToString() ?? "";
                                string narr = $"{bMemDisplay} - {bPeriod} ({bPart})";
                                DateTime bDate = DateTime.TryParse(rB["BillDate"]?.ToString(), out var pdB2) ? pdB2 : DateTime.Today;

                                rawTxList.Add(new LedgerItemInternal
                                {
                                    DetailId = 0,
                                    VoucherId = Convert.ToInt32(rB["BillId"]),
                                    VoucherNo = bNo,
                                    VoucherType = "Member Bill",
                                    VoucherDate = bDate,
                                    ContraAccount = "Member Income Heads",
                                    PersonName = bMemDisplay,
                                    Narration = narr,
                                    ChqNo = "—",
                                    ChqDate = "",
                                    BankName = "",
                                    Debit = amt,
                                    Credit = 0m
                                });
                            }
                        }
                    }
                    else
                    {
                        if (isSummaryBilling)
                        {
                            using var cmdBISum = conn.CreateCommand();
                            var sqlBISum = @"
                                SELECT b.BillDate, COUNT(DISTINCT b.BillId) AS BillCount,
                                       MIN(b.BillNo) AS MinBillNo, MAX(b.BillNo) AS MaxBillNo,
                                       SUM(bi.Amount) AS TotalAmount,
                                       MIN(b.MemberId) AS SingleMemberId
                                FROM SocMemberBillItem bi
                                JOIN SocMemberBill b ON bi.BillId = b.BillId
                                WHERE (bi.AccountCode = @accCode OR LOWER(bi.AccountName) = LOWER(@accName))
                                  AND COALESCE(b.IsDeleted, 0) = 0";
                            if (fromDate.HasValue) sqlBISum += " AND b.BillDate >= @fromDate";
                            if (toDate.HasValue) sqlBISum += " AND b.BillDate <= @toDate";
                            sqlBISum += " GROUP BY b.BillDate ORDER BY b.BillDate ASC";

                            cmdBISum.CommandText = sqlBISum;
                            cmdBISum.Parameters.AddWithValue("@accCode", acc.code);
                            cmdBISum.Parameters.AddWithValue("@accName", acc.name);
                            if (fromDate.HasValue) cmdBISum.Parameters.AddWithValue("@fromDate", fromDate.Value.ToString("yyyy-MM-dd"));
                            if (toDate.HasValue) cmdBISum.Parameters.AddWithValue("@toDate", toDate.Value.ToString("yyyy-MM-dd"));

                            using var rBISum = cmdBISum.ExecuteReader();
                            while (rBISum.Read())
                            {
                                decimal amt = Convert.ToDecimal(rBISum["TotalAmount"]);
                                int count = Convert.ToInt32(rBISum["BillCount"]);
                                DateTime bDate = DateTime.TryParse(rBISum["BillDate"]?.ToString(), out var pdBI) ? pdBI : DateTime.Today;
                                string minB = rBISum["MinBillNo"] != DBNull.Value ? rBISum["MinBillNo"].ToString() ?? "" : "";
                                string maxB = rBISum["MaxBillNo"] != DBNull.Value ? rBISum["MaxBillNo"].ToString() ?? "" : "";
                                string bNoDisplay = (minB == maxB || string.IsNullOrEmpty(maxB)) ? minB : $"{minB}..{maxB}";
                                if (string.IsNullOrWhiteSpace(bNoDisplay)) bNoDisplay = "MBIL";

                                int singleMid = rBISum["SingleMemberId"] != DBNull.Value ? Convert.ToInt32(rBISum["SingleMemberId"]) : 0;
                                var mInfo = memberMap.TryGetValue(singleMid, out var mi) ? mi : ("", "", "");
                                string sMem = mInfo.Item1;
                                string sWing = mInfo.Item2;
                                string sFlat = mInfo.Item3;
                                string sFlatDisp = string.IsNullOrWhiteSpace(sWing) ? sFlat : (string.IsNullOrWhiteSpace(sFlat) ? sWing : $"{sWing}-{sFlat}");
                                string sPerson = (count == 1 && !string.IsNullOrWhiteSpace(sMem))
                                    ? (string.IsNullOrWhiteSpace(sFlatDisp) ? sMem : $"{sMem} ({sFlatDisp})")
                                    : "By Member Billing";

                                rawTxList.Add(new LedgerItemInternal
                                {
                                    DetailId = 0,
                                    VoucherId = 0,
                                    VoucherNo = bNoDisplay,
                                    VoucherType = "Member Bill",
                                    VoucherDate = bDate,
                                    ContraAccount = "[ASS-1025] Dues From Members",
                                    PersonName = sPerson,
                                    Narration = $"By Monthly Member Billing ({count} {(count == 1 ? "Bill" : "Bills")})",
                                    ChqNo = "—",
                                    ChqDate = "",
                                    BankName = "",
                                    Debit = 0m,
                                    Credit = amt
                                });
                            }
                        }
                        else
                        {
                            using var cmdBI = conn.CreateCommand();
                            var sqlBI = @"
                                SELECT bi.ItemId, b.BillId, b.BillNo, b.BillDate, b.MemberId, bi.AccountCode, bi.AccountName, bi.Amount
                                FROM SocMemberBillItem bi
                                JOIN SocMemberBill b ON bi.BillId = b.BillId
                                WHERE (bi.AccountCode = @accCode OR LOWER(bi.AccountName) = LOWER(@accName))
                                  AND COALESCE(b.IsDeleted, 0) = 0";
                            if (fromDate.HasValue) sqlBI += " AND b.BillDate >= @fromDate";
                            if (toDate.HasValue) sqlBI += " AND b.BillDate <= @toDate";
                            sqlBI += " ORDER BY b.BillDate ASC, b.BillId ASC";

                            cmdBI.CommandText = sqlBI;
                            cmdBI.Parameters.AddWithValue("@accCode", acc.code);
                            cmdBI.Parameters.AddWithValue("@accName", acc.name);
                            if (fromDate.HasValue) cmdBI.Parameters.AddWithValue("@fromDate", fromDate.Value.ToString("yyyy-MM-dd"));
                            if (toDate.HasValue) cmdBI.Parameters.AddWithValue("@toDate", toDate.Value.ToString("yyyy-MM-dd"));

                            using var rBI = cmdBI.ExecuteReader();
                            while (rBI.Read())
                            {
                                decimal amt = Convert.ToDecimal(rBI["Amount"]);
                                string bNo = rBI["BillNo"].ToString() ?? "";
                                int midBI = rBI["MemberId"] != DBNull.Value ? Convert.ToInt32(rBI["MemberId"]) : 0;
                                var mInfoBI = memberMap.TryGetValue(midBI, out var miBI) ? miBI : ("", "", "");
                                string bMem = mInfoBI.Item1;
                                string bWing = mInfoBI.Item2;
                                string bFlat = mInfoBI.Item3;
                                string bFlatDisp = string.IsNullOrWhiteSpace(bWing) ? bFlat : (string.IsNullOrWhiteSpace(bFlat) ? bWing : $"{bWing}-{bFlat}");
                                string bMemDisplay = string.IsNullOrWhiteSpace(bFlatDisp) ? bMem : $"{bMem} ({bFlatDisp})";
                                string hName = rBI["AccountName"]?.ToString() ?? "";
                                DateTime bDate = DateTime.TryParse(rBI["BillDate"]?.ToString(), out var pdBI2) ? pdBI2 : DateTime.Today;

                                rawTxList.Add(new LedgerItemInternal
                                {
                                    DetailId = Convert.ToInt32(rBI["ItemId"]),
                                    VoucherId = Convert.ToInt32(rBI["BillId"]),
                                    VoucherNo = bNo,
                                    VoucherType = "Member Bill",
                                    VoucherDate = bDate,
                                    ContraAccount = "[ASS-1025] Dues From Members",
                                    PersonName = bMemDisplay,
                                    Narration = $"{bMemDisplay} - {hName}",
                                    ChqNo = "—",
                                    ChqDate = "",
                                    BankName = "",
                                    Debit = 0m,
                                    Credit = amt
                                });
                            }
                        }
                    }

                    // Sort chronologically
                    rawTxList = rawTxList.OrderBy(x => x.VoucherDate).ThenBy(x => x.VoucherId).ThenBy(x => x.DetailId).ToList();

                    // Calculate running balance
                    decimal runningBal = effectiveOpDrCr == "Dr" ? effectiveOpBal : -effectiveOpBal;
                    decimal totalDr = 0, totalCr = 0;
                    var transactions = new List<object>();

                    foreach (var txItem in rawTxList)
                    {
                        totalDr += txItem.Debit;
                        totalCr += txItem.Credit;
                        runningBal += (txItem.Debit - txItem.Credit);

                        transactions.Add(new
                        {
                            detailId      = txItem.DetailId,
                            voucherId     = txItem.VoucherId,
                            voucherNo     = txItem.VoucherNo,
                            voucherType   = txItem.VoucherType,
                            voucherDate   = txItem.VoucherDate.ToString("yyyy-MM-dd"),
                            contraAccount = txItem.ContraAccount,
                            personName    = txItem.PersonName,
                            narration     = txItem.Narration,
                            chqNo         = txItem.ChqNo,
                            chqDate       = txItem.ChqDate,
                            bankName      = txItem.BankName,
                            debit         = txItem.Debit,
                            credit        = txItem.Credit,
                            runningBal    = Math.Abs(runningBal),
                            balanceDrCr   = runningBal >= 0 ? "Dr" : "Cr"
                        });
                    }

                    // If hideBlank is requested, skip accounts with 0 opening balance and 0 transactions
                    if (hideBlank && effectiveOpBal == 0 && totalDr == 0 && totalCr == 0 && transactions.Count == 0)
                    {
                        continue;
                    }

                    decimal closingBal = Math.Abs(runningBal);
                    string closingDrCr = runningBal >= 0 ? "Dr" : "Cr";

                    grandTotalDr += totalDr;
                    grandTotalCr += totalCr;

                    reportAccounts.Add(new
                    {
                        accountId   = acc.aid,
                        accCode     = acc.code,
                        accName     = acc.name,
                        grpMainId   = acc.grpMain,
                        grpName     = acc.grpName,
                        opBal       = effectiveOpBal,
                        opDrCr      = effectiveOpDrCr,
                        prBal       = prBal,
                        prDrCr      = prDrCr,
                        totalDebit  = totalDr,
                        totalCredit = totalCr,
                        closingBalance = closingBal,
                        closingDrCr = closingDrCr,
                        transactions
                    });
                }

                // If single account requested, maintain flat compatibility fields
                object? firstAcc = reportAccounts.FirstOrDefault();
                decimal singleOp = 0; string singleOpDrCr = "Dr";
                decimal singleClose = 0; string singleCloseDrCr = "Dr";
                object? singleAccInfo = null;
                var singleTx = new List<object>();

                if (reportAccounts.Count == 1 && firstAcc != null)
                {
                    dynamic f = firstAcc;
                    singleOp = f.opBal;
                    singleOpDrCr = f.opDrCr;
                    singleClose = f.closingBalance;
                    singleCloseDrCr = f.closingDrCr;
                    singleAccInfo = new { accountId = f.accountId, accCode = f.accCode, accName = f.accName, grpMainId = f.grpMainId, grpName = f.grpName };
                    singleTx = f.transactions;
                }

                return Ok(new
                {
                    success = true,
                    accounts = reportAccounts,
                    accountCount = reportAccounts.Count,
                    totalDebit = grandTotalDr,
                    totalCredit = grandTotalCr,
                    // Backwards compatibility for single account queries:
                    accountInfo = singleAccInfo,
                    opBal = singleOp,
                    opDrCr = singleOpDrCr,
                    closingBalance = singleClose,
                    closingDrCr = singleCloseDrCr,
                    transactions = singleTx
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/reports/outstanding?societyId=X&fyId=Y ──────
        [HttpGet("outstanding")]
        public IActionResult GetOutstandingList([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode, fyId);
                using var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "REPORT_OUTSTANDING_SOC");
                using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "REPORT_OUTSTANDING_FY");

                var outByMember = new Dictionary<int, decimal>();
                using (var bCmd = fConn.CreateCommand())
                {
                    bCmd.CommandText = @"
                        SELECT MemberId, COALESCE(SUM(BalanceAmount), 0) AS TotalOutstanding
                        FROM SocMemberBill
                        WHERE COALESCE(IsDeleted, 0) = 0
                        GROUP BY MemberId
                        HAVING COALESCE(SUM(BalanceAmount), 0) > 0";
                    using var rb = bCmd.ExecuteReader();
                    while (rb.Read())
                    {
                        outByMember[Convert.ToInt32(rb["MemberId"])] = Convert.ToDecimal(rb["TotalOutstanding"]);
                    }
                }

                var list = new List<object>();
                decimal grandTotal = 0;

                using (var mCmd = sConn.CreateCommand())
                {
                    mCmd.CommandText = @"
                        SELECT m.MemberId, m.MemberCode, m.MemberName, COALESCE(u.Wing, '') AS Wing, COALESCE(u.UnitNo, '') AS UnitNo, COALESCE(m.Mobile, '') AS Mobile
                        FROM SocMember m
                        LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                        WHERE COALESCE(m.IsDeleted, 0) = 0
                        ORDER BY Wing, UnitNo";
                    using var rm = mCmd.ExecuteReader();
                    while (rm.Read())
                    {
                        int mid = Convert.ToInt32(rm["MemberId"]);
                        if (!outByMember.TryGetValue(mid, out decimal amt) || amt <= 0) continue;
                        grandTotal += amt;

                        list.Add(new
                        {
                            memberId  = mid,
                            memCode   = rm["MemberCode"]?.ToString() ?? "",
                            memName   = rm["MemberName"]?.ToString() ?? "",
                            wing      = rm["Wing"]?.ToString() ?? "",
                            flatNo    = rm["UnitNo"]?.ToString() ?? "",
                            contactNo = rm["Mobile"]?.ToString() ?? "",
                            totalOutstanding = amt
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    data = list,
                    totalOutstanding = grandTotal,
                    count = list.Count
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/reports/receipt-payment?societyId=X&fyId=Y&fromDate=Z&toDate=W ───
        [HttpGet("receipt-payment")]
        public IActionResult GetReceiptPayment(
            [FromQuery] int societyId,
            [FromQuery] int fyId,
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null,
            [FromQuery] string? fyCode = null)
        {
            try
            {
                return Ok(Services.FinancialReportSqliteService.GetReceiptPayment(societyId, fyCode, fromDate, toDate));
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("monthly-account-summary")]
        public IActionResult GetMonthlyAccountSummary(
            [FromQuery] int societyId,
            [FromQuery] int fyId,
            [FromQuery] string reportType = "EXPENDITURE",
            [FromQuery] int? groupId = null,
            [FromQuery] DateTime? asOnDate = null,
            [FromQuery] string? fyCode = null)
        {
            try
            {
                int? effMain = null;
                var rt = (reportType ?? "").ToLowerInvariant();
                if (rt.Contains("asset")) effMain = 1;
                else if (rt.Contains("liab")) effMain = 2;
                else if (rt.Contains("inc")) effMain = 3;
                else if (rt.Contains("exp")) effMain = 4;
                return Ok(Services.FinancialReportSqliteService.GetMonthlyAccountSummary(societyId, fyCode, effMain, false));
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
        private class LedgerItemInternal
        {
            public int DetailId { get; set; }
            public int VoucherId { get; set; }
            public string VoucherNo { get; set; } = "";
            public string VoucherType { get; set; } = "";
            public DateTime VoucherDate { get; set; }
            public string ContraAccount { get; set; } = "";
            public string PersonName { get; set; } = "";
            public string Narration { get; set; } = "";
            public string ChqNo { get; set; } = "";
            public string ChqDate { get; set; } = "";
            public string BankName { get; set; } = "";
            public decimal Debit { get; set; }
            public decimal Credit { get; set; }
        }
    }
}
