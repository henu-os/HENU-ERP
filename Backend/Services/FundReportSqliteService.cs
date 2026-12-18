using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using JeevikaERP.Controllers;

namespace JeevikaERP.Services
{
    public static class FundReportSqliteService
    {
        private static (object SocInfo, DateTime FyStart, DateTime FyEnd, string ResolvedFy) LoadSocietyAndFy(int societyId, string? fyCode)
        {
            if (societyId <= 0) societyId = 1;
            var mgr = SqliteScopeHelper.GetManager();
            var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
            string socName = "HOUSING SOCIETY LTD.", address = "", pan = "", tan = "", regNo = "";
            DateTime fyStart = new DateTime(DateTime.Today.Month >= 4 ? DateTime.Today.Year : DateTime.Today.Year - 1, 4, 1);
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var regSoc = mgr.Registry.ListSocieties().FirstOrDefault(s => s.SocietyId == societyId);
            if (regSoc != null && !string.IsNullOrWhiteSpace(regSoc.SocietyName)) socName = regSoc.SocietyName;

            using var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "FUND_RPT_SOC");
            try
            {
                using var sc = sConn.CreateCommand();
                sc.CommandText = "SELECT SocietyName, COALESCE(Address, ''), COALESCE(PanNo, ''), COALESCE(TanNo, ''), COALESCE(RegistrationNo, '') FROM SocietyProfile LIMIT 1;";
                using var sr = sc.ExecuteReader();
                if (sr.Read())
                {
                    if (!sr.IsDBNull(0) && !string.IsNullOrWhiteSpace(sr.GetString(0))) socName = sr.GetString(0);
                    address = sr.IsDBNull(1) ? "" : sr.GetString(1);
                    pan = sr.IsDBNull(2) ? "" : sr.GetString(2);
                    tan = sr.IsDBNull(3) ? "" : sr.GetString(3);
                    regNo = sr.IsDBNull(4) ? "" : sr.GetString(4);
                }
            }
            catch { }

            try
            {
                using var fc = sConn.CreateCommand();
                fc.CommandText = "SELECT FYStart, FYEnd FROM FinancialYearIndex WHERE FYCode = @fy LIMIT 1;";
                fc.Parameters.AddWithValue("@fy", resolvedFy);
                using var fr = fc.ExecuteReader();
                if (fr.Read())
                {
                    if (!fr.IsDBNull(0) && DateTime.TryParse(fr.GetString(0), out var fs)) fyStart = fs;
                    if (!fr.IsDBNull(1) && DateTime.TryParse(fr.GetString(1), out var fe)) fyEnd = fe;
                }
            }
            catch { }

            return (new { societyId, societyName = socName, address, pan, tan, registrationNo = regNo }, fyStart, fyEnd, resolvedFy);
        }

        private static decimal GetTotalFdInvestments(SqliteConnection fConn)
        {
            try
            {
                using var cmd = fConn.CreateCommand();
                cmd.CommandText = "SELECT COALESCE(SUM(PrincipalAmount), 0) FROM SocFixedDeposit WHERE UPPER(COALESCE(Status, 'ACTIVE')) != 'DELETED';";
                return Convert.ToDecimal(cmd.ExecuteScalar() ?? 0m);
            }
            catch { return 0m; }
        }

        public static object GetFundReport(int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate, string? fundId)
        {
            if (societyId <= 0) societyId = 1;
            var (socInfo, fyStart, fyEnd, resolvedFy) = LoadSocietyAndFy(societyId, fyCode);
            DateTime fDate = fromDate ?? fyStart;
            DateTime tDate = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FUND_REPORT");

            var fundAccounts = new List<(int AccountId, string Code, string Name, decimal OpBal, string DrCr)>();
            using (var cmd = fConn.CreateCommand())
            {
                var sql = @"
                    SELECT a.AccountId, COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, ''),
                           COALESCE(a.OpeningBalance, 0), COALESCE(a.DrCrNature, 'Cr')
                    FROM SocAccount a
                    LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                    WHERE COALESCE(a.IsDeleted, 0) = 0 AND COALESCE(a.IsActive, 1) = 1
                      AND (
                          LOWER(COALESCE(g.GroupName, '')) LIKE '%fund%'
                          OR LOWER(COALESCE(g.GroupName, '')) LIKE '%reserve%'
                          OR LOWER(COALESCE(g.GroupName, '')) LIKE '%capital%'
                          OR LOWER(COALESCE(a.AccountName, '')) LIKE '%fund%'
                          OR LOWER(COALESCE(a.AccountName, '')) LIKE '%reserve%'
                          OR LOWER(COALESCE(a.AccountName, '')) LIKE '%capital%'
                          OR UPPER(COALESCE(a.AccountCode, '')) LIKE '%FND%'
                          OR UPPER(COALESCE(a.AccountCode, '')) LIKE '%RES%'
                      )";
                if (!string.IsNullOrWhiteSpace(fundId) && fundId != "ALL" && int.TryParse(fundId, out int targetAccId) && targetAccId > 0)
                {
                    sql += " AND a.AccountId = @targetAccId";
                    cmd.Parameters.AddWithValue("@targetAccId", targetAccId);
                }
                sql += " ORDER BY a.AccountCode, a.AccountName;";
                cmd.CommandText = sql;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    fundAccounts.Add((r.GetInt32(0), r.GetString(1), r.GetString(2), Convert.ToDecimal(r.GetValue(3)), r.GetString(4)));
            }

            var fundSections = new List<object>();
            decimal grandOpening = 0m, grandDebits = 0m, grandCredits = 0m, grandClosing = 0m;

            foreach (var fa in fundAccounts)
            {
                decimal opSigned = fa.DrCr.Equals("Dr", StringComparison.OrdinalIgnoreCase) ? -fa.OpBal : fa.OpBal;
                decimal fundDebits = 0m, fundCredits = 0m;
                var txRows = new List<object>();

                using (var tCmd = fConn.CreateCommand())
                {
                    tCmd.CommandText = @"
                        SELECT h.VoucherDate, h.VoucherNo, h.VoucherType, COALESCE(NULLIF(d.Narration, ''), h.Narration, ''),
                               COALESCE(d.Debit, 0), COALESCE(d.Credit, 0)
                        FROM SocVoucherDetail d
                        JOIN SocVoucherHeader h ON d.VoucherId = h.VoucherId
                        WHERE d.AccountId = @aid AND h.SocietyId = @sid
                          AND COALESCE(h.IsDeleted, 0) = 0 AND UPPER(COALESCE(h.Status, '')) != 'DELETED'
                        ORDER BY h.VoucherDate, h.VoucherId;";
                    tCmd.Parameters.AddWithValue("@aid", fa.AccountId);
                    tCmd.Parameters.AddWithValue("@sid", societyId);
                    decimal running = opSigned;
                    using var tr = tCmd.ExecuteReader();
                    while (tr.Read())
                    {
                        if (!DateTime.TryParse(tr.IsDBNull(0) ? "" : tr.GetString(0), out var vd)) vd = fDate;
                        decimal dr = Convert.ToDecimal(tr.GetValue(4));
                        decimal cr = Convert.ToDecimal(tr.GetValue(5));
                        if (vd.Date < fDate.Date) { running += (cr - dr); continue; }
                        if (vd.Date > tDate.Date) continue;

                        running += (cr - dr);
                        fundDebits += dr;
                        fundCredits += cr;
                        txRows.Add(new
                        {
                            date = vd.ToString("yyyy-MM-dd"),
                            voucherNo = tr.IsDBNull(1) ? "" : tr.GetString(1),
                            voucherType = tr.IsDBNull(2) ? "" : tr.GetString(2),
                            narration = tr.GetString(3),
                            debit = dr,
                            credit = cr,
                            balance = running
                        });
                    }
                }

                decimal closingBalance = opSigned + fundCredits - fundDebits;
                grandOpening += opSigned;
                grandDebits += fundDebits;
                grandCredits += fundCredits;
                grandClosing += closingBalance;

                fundSections.Add(new
                {
                    fundId = fa.AccountId,
                    fundCode = fa.Code,
                    fundName = fa.Name,
                    sectionTitle = $"[ {fa.Code}-{fa.Name.ToUpperInvariant()} ]",
                    openingBalance = opSigned,
                    transactions = txRows,
                    totalDebit = fundDebits,
                    totalCredit = fundCredits,
                    netMovement = fundCredits - fundDebits,
                    closingBalance
                });
            }

            decimal totalFd = GetTotalFdInvestments(fConn);
            decimal shortfall = Math.Max(0m, grandClosing - totalFd);

            return new
            {
                success = true,
                society = socInfo,
                fyLabel = resolvedFy,
                period = $"Fund Details From {fDate:dd/MM/yyyy} To {tDate:dd/MM/yyyy}",
                fromDate = fDate.ToString("yyyy-MM-dd"),
                toDate = tDate.ToString("yyyy-MM-dd"),
                funds = fundSections,
                grandTotals = new
                {
                    totalOpeningBalance = grandOpening,
                    totalDebits = grandDebits,
                    totalCredits = grandCredits,
                    totalClosingBalance = grandClosing
                },
                statutoryCompliance = new
                {
                    totalInvestedFds = totalFd,
                    statutoryShortfall = shortfall,
                    isCompliant = (grandClosing <= totalFd),
                    statusNote = (grandClosing <= totalFd)
                        ? "Fully Compliant: 100% Statutory Funds Invested in Earmarked Fixed Deposits (Model Bye-Laws 13 & 14)"
                        : $"Statutory Shortfall: ₹{shortfall:N2} must be invested in earmarked FDs within 30 days under Model Bye-Laws 13 & 14"
                }
            };
        }

        public static object GetFundsSummary(int societyId, string? fyCode)
        {
            if (societyId <= 0) societyId = 1;
            var mgr = SqliteScopeHelper.GetManager();
            var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FUND_SUMMARY");

            var funds = new List<object>();
            decimal totalOp = 0m, totalAdd = 0m, totalUtil = 0m, totalClose = 0m;
            try
            {
                using var cmd = fConn.CreateCommand();
                cmd.CommandText = "SELECT FundId, FundCode, FundName, COALESCE(FundType, 'Statutory'), COALESCE(OpeningBalance, 0), COALESCE(Purpose, ''), COALESCE(IsRestricted, 1) FROM SocFundMaster WHERE COALESCE(IsActive, 1) = 1 ORDER BY FundId;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    decimal op = Convert.ToDecimal(r.GetValue(4));
                    totalOp += op;
                    totalClose += op;
                    funds.Add(new
                    {
                        fundId = r.GetInt32(0),
                        fundCode = r.GetString(1),
                        fundName = r.GetString(2),
                        fundType = r.GetString(3),
                        category = r.GetString(3),
                        openingBalance = op,
                        additions = 0m,
                        utilization = 0m,
                        closingBalance = op,
                        status = "Active"
                    });
                }
            }
            catch { }

            return new
            {
                success = true,
                totalFunds = funds.Count,
                totalOpening = totalOp,
                totalAdditions = totalAdd,
                totalUtilization = totalUtil,
                totalInvestments = GetTotalFdInvestments(fConn),
                totalClosing = totalClose,
                data = funds
            };
        }

        public static object GetFundMasterList(int societyId, string? fyCode)
        {
            if (societyId <= 0) societyId = 1;
            var mgr = SqliteScopeHelper.GetManager();
            var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FUND_MASTER");

            var list = new List<object>();
            try
            {
                using var cmd = fConn.CreateCommand();
                cmd.CommandText = "SELECT FundId, FundName, FundCode, COALESCE(FundType, 'Statutory'), COALESCE(OpeningBalance, 0), COALESCE(Purpose, ''), COALESCE(IsRestricted, 1) FROM SocFundMaster WHERE COALESCE(IsActive, 1) = 1 ORDER BY FundId;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        fundId = r.GetInt32(0),
                        fundName = r.GetString(1),
                        fundCode = r.GetString(2),
                        fundType = r.GetString(3),
                        openingBalance = Convert.ToDecimal(r.GetValue(4)),
                        purpose = r.GetString(5),
                        isRestricted = Convert.ToInt32(r.GetValue(6)) == 1
                    });
                }
            }
            catch { }
            return new { success = true, count = list.Count, data = list };
        }

        public static object GetFundInvestments(int societyId, string? fyCode)
        {
            if (societyId <= 0) societyId = 1;
            var mgr = SqliteScopeHelper.GetManager();
            var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FUND_INV");

            var list = new List<object>();
            try
            {
                using var cmd = fConn.CreateCommand();
                cmd.CommandText = "SELECT FdId, FdNumber, BankName, PrincipalAmount, InterestRate, StartDate, MaturityDate, Status FROM SocFixedDeposit WHERE UPPER(COALESCE(Status, 'ACTIVE')) != 'DELETED' ORDER BY StartDate DESC;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new
                    {
                        investmentId = r.GetInt32(0),
                        fundId = 0,
                        fundName = "Earmarked FD",
                        fundCode = "FD",
                        bankName = r.IsDBNull(2) ? "" : r.GetString(2),
                        investmentType = "Fixed Deposit",
                        investmentNo = r.IsDBNull(1) ? "" : r.GetString(1),
                        principal = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3)),
                        startDate = r.IsDBNull(5) ? "" : r.GetString(5),
                        maturityDate = r.IsDBNull(6) ? "" : r.GetString(6),
                        interestRate = r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4)),
                        expectedInterest = 0m,
                        actualInterest = 0m,
                        maturityAmount = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3)),
                        status = r.IsDBNull(7) ? "Active" : r.GetString(7)
                    });
                }
            }
            catch { }
            return new { success = true, count = list.Count, data = list };
        }
    }
}
