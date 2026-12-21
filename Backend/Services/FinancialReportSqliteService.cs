using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using JeevikaERP.Controllers;

namespace JeevikaERP.Services
{
    public static class FinancialReportSqliteService
    {
        private sealed class AccRow
        {
            public int AccountId { get; set; }
            public string AccCode { get; set; } = "";
            public string AccName { get; set; } = "";
            public int GroupId { get; set; }
            public string GroupCode { get; set; } = "";
            public string GroupName { get; set; } = "General";
            public int GrpMainId { get; set; } // 1=Asset, 2=Liability, 3=Income, 4=Expenditure
            public string GrpMainName { get; set; } = "Asset";
            public decimal OpBal { get; set; }
            public string OpDrCr { get; set; } = "Dr";
            public decimal PrevBal { get; set; }
            public string PrevDrCr { get; set; } = "Dr";
            public bool IsBankOrCash { get; set; }
        }

        private static (int MainId, string MainName) ParseMainGroup(string? mainGroup, string? groupCode, string? accCode)
        {
            var mg = (mainGroup ?? "").Trim().ToLowerInvariant();
            if (mg.Contains("asset")) return (1, "Asset");
            if (mg.Contains("liab")) return (2, "Liability");
            if (mg.Contains("inc")) return (3, "Income");
            if (mg.Contains("exp")) return (4, "Expenditure");

            var gc = (groupCode ?? accCode ?? "").Trim().ToUpperInvariant();
            if (gc.StartsWith("AS")) return (1, "Asset");
            if (gc.StartsWith("LI")) return (2, "Liability");
            if (gc.StartsWith("IN")) return (3, "Income");
            if (gc.StartsWith("EX")) return (4, "Expenditure");
            return (1, "Asset");
        }

        private static (string SocName, string RegNo, string Addr, string City, DateTime FyStart, DateTime FyEnd, string ResolvedFy) LoadMeta(int societyId, string? fyCode)
        {
            var mgr = SqliteScopeHelper.GetManager();
            var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
            string socName = "HOUSING SOCIETY LTD.", regNo = "", addr = "", city = "";
            DateTime fyStart = new DateTime(DateTime.Today.Month >= 4 ? DateTime.Today.Year : DateTime.Today.Year - 1, 4, 1);
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var regSoc = mgr.Registry.ListSocieties().FirstOrDefault(s => s.SocietyId == societyId);
            if (regSoc != null && !string.IsNullOrWhiteSpace(regSoc.SocietyName)) socName = regSoc.SocietyName;

            using var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "FIN_RPT_META");
            try
            {
                using var sc = sConn.CreateCommand();
                sc.CommandText = "SELECT SocietyName, COALESCE(RegistrationNo, ''), COALESCE(Address, ''), COALESCE(City, '') FROM SocietyProfile LIMIT 1;";
                using var sr = sc.ExecuteReader();
                if (sr.Read())
                {
                    if (!sr.IsDBNull(0) && !string.IsNullOrWhiteSpace(sr.GetString(0))) socName = sr.GetString(0);
                    regNo = sr.IsDBNull(1) ? "" : sr.GetString(1);
                    addr = sr.IsDBNull(2) ? "" : sr.GetString(2);
                    city = sr.IsDBNull(3) ? "" : sr.GetString(3);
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

            return (socName, regNo, addr, city, fyStart, fyEnd, resolvedFy);
        }

        private static List<AccRow> LoadAccounts(SqliteConnection fConn)
        {
            var list = new List<AccRow>();
            using var cmd = fConn.CreateCommand();
            cmd.CommandText = @"
                SELECT a.AccountId, COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, ''),
                       COALESCE(a.GroupId, 0), COALESCE(g.GroupCode, ''), COALESCE(g.GroupName, 'General'),
                       COALESCE(g.MainGroup, ''), COALESCE(a.OpeningBalance, 0), COALESCE(a.DrCrNature, 'Dr'),
                       COALESCE(a.PrevYearBalance, 0), COALESCE(a.PrevYearDrCr, 'Dr'), COALESCE(a.IsBankOrCash, 0)
                FROM SocAccount a
                LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                WHERE COALESCE(a.IsDeleted, 0) = 0 AND COALESCE(a.IsActive, 1) = 1
                ORDER BY a.AccountCode, a.AccountName;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var accCode = r.GetString(1);
                var grpCode = r.GetString(4);
                var (mId, mName) = ParseMainGroup(r.GetString(6), grpCode, accCode);
                list.Add(new AccRow
                {
                    AccountId = r.GetInt32(0),
                    AccCode = accCode,
                    AccName = r.GetString(2),
                    GroupId = r.GetInt32(3),
                    GroupCode = grpCode,
                    GroupName = r.GetString(5),
                    GrpMainId = mId,
                    GrpMainName = mName,
                    OpBal = Convert.ToDecimal(r.GetValue(7)),
                    OpDrCr = r.GetString(8),
                    PrevBal = Convert.ToDecimal(r.GetValue(9)),
                    PrevDrCr = r.GetString(10),
                    IsBankOrCash = Convert.ToInt32(r.GetValue(11)) == 1
                });
            }
            return list;
        }

        private static Dictionary<int, (decimal Dr, decimal Cr)> LoadVoucherTotalsByAccount(SqliteConnection fConn, int societyId, DateTime? fromDate, DateTime? toDate)
        {
            var map = new Dictionary<int, (decimal Dr, decimal Cr)>();
            using var cmd = fConn.CreateCommand();
            cmd.CommandText = @"
                SELECT d.AccountId, h.VoucherDate, COALESCE(d.DrAmount, 0), COALESCE(d.CrAmount, 0)
                FROM SocVoucherDetail d
                JOIN SocVoucherHeader h ON d.VoucherId = h.VoucherId
                WHERE d.AccountId IS NOT NULL
                  AND UPPER(COALESCE(h.Status, '')) != 'DELETED';";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (fromDate.HasValue || toDate.HasValue)
                {
                    if (!DateTime.TryParse(r.IsDBNull(1) ? "" : r.GetString(1), out var vd)) continue;
                    if (fromDate.HasValue && vd.Date < fromDate.Value.Date) continue;
                    if (toDate.HasValue && vd.Date > toDate.Value.Date) continue;
                }
                int aid = r.GetInt32(0);
                decimal dr = Convert.ToDecimal(r.GetValue(2));
                decimal cr = Convert.ToDecimal(r.GetValue(3));
                var cur = map.TryGetValue(aid, out var ex) ? ex : (Dr: 0m, Cr: 0m);
                map[aid] = (cur.Dr + dr, cur.Cr + cr);
            }
            return map;
        }

        public static object GetTrialBalance(int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate)
        {
            if (societyId <= 0) societyId = 1;
            var (_, _, _, _, fyStart, fyEnd, resolvedFy) = LoadMeta(societyId, fyCode);
            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FIN_TB");

            var accounts = LoadAccounts(fConn);
            var txns = LoadVoucherTotalsByAccount(fConn, societyId, fromDate ?? fyStart, toDate ?? fyEnd);

            var list = new List<object>();
            decimal gOpDr = 0m, gOpCr = 0m, gTxDr = 0m, gTxCr = 0m, gClDr = 0m, gClCr = 0m;

            foreach (var a in accounts)
            {
                decimal opDr = a.OpDrCr.Equals("Dr", StringComparison.OrdinalIgnoreCase) ? a.OpBal : 0m;
                decimal opCr = a.OpDrCr.Equals("Cr", StringComparison.OrdinalIgnoreCase) ? a.OpBal : 0m;
                var (tDr, tCr) = txns.TryGetValue(a.AccountId, out var t) ? t : (0m, 0m);
                decimal net = (opDr + tDr) - (opCr + tCr);
                decimal clDr = net >= 0 ? net : 0m;
                decimal clCr = net < 0 ? -net : 0m;
                if (opDr == 0m && opCr == 0m && tDr == 0m && tCr == 0m) continue;

                gOpDr += opDr; gOpCr += opCr;
                gTxDr += tDr; gTxCr += tCr;
                gClDr += clDr; gClCr += clCr;

                list.Add(new
                {
                    accountId = a.AccountId,
                    accCode = a.AccCode,
                    accName = a.AccName,
                    groupName = a.GroupName,
                    grpMainId = a.GrpMainId,
                    grpMainName = a.GrpMainName,
                    opBal = a.OpBal,
                    opDrCr = a.OpDrCr,
                    openingDr = opDr,
                    openingCr = opCr,
                    totalDebit = tDr,
                    totalCredit = tCr,
                    closingDr = clDr,
                    closingCr = clCr,
                    status = "Active"
                });
            }

            return new
            {
                success = true,
                data = list,
                totalDr = gClDr,
                totalCr = gClCr,
                difference = Math.Abs(gClDr - gClCr),
                totals = new
                {
                    openingDr = gOpDr,
                    openingCr = gOpCr,
                    txnDr = gTxDr,
                    txnCr = gTxCr,
                    closingDr = gClDr,
                    closingCr = gClCr,
                    diffOpening = Math.Abs(gOpDr - gOpCr),
                    diffTxn = Math.Abs(gTxDr - gTxCr),
                    diffClosing = Math.Abs(gClDr - gClCr),
                    isBalanced = (gClDr == gClCr)
                }
            };
        }

        public static object GetIncomeExpenditure(int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate)
        {
            if (societyId <= 0) societyId = 1;
            var (socName, _, _, _, fyStart, fyEnd, resolvedFy) = LoadMeta(societyId, fyCode);
            DateTime effFrom = fromDate ?? fyStart;
            DateTime effTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FIN_IE");
            var accounts = LoadAccounts(fConn);
            var txns = LoadVoucherTotalsByAccount(fConn, societyId, effFrom, effTo);

            var expGroups = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
            var incGroups = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
            decimal totExpCur = 0m, totIncCur = 0m, totExpPrev = 0m, totIncPrev = 0m;

            foreach (var a in accounts.Where(x => x.GrpMainId == 3 || x.GrpMainId == 4))
            {
                var (tDr, tCr) = txns.TryGetValue(a.AccountId, out var t) ? t : (0m, 0m);
                decimal curAmt = a.GrpMainId == 4 ? (tDr - tCr) : (tCr - tDr);
                decimal prevAmt = a.PrevBal;
                if (curAmt == 0m && prevAmt == 0m) continue;

                var item = new { accCode = a.AccCode, accName = a.AccName, currentAmount = curAmt, prevAmount = prevAmt };
                if (a.GrpMainId == 4)
                {
                    totExpCur += curAmt; totExpPrev += prevAmt;
                    if (!expGroups.TryGetValue(a.GroupName, out var l)) { l = new List<object>(); expGroups[a.GroupName] = l; }
                    l.Add(item);
                }
                else
                {
                    totIncCur += curAmt; totIncPrev += prevAmt;
                    if (!incGroups.TryGetValue(a.GroupName, out var l)) { l = new List<object>(); incGroups[a.GroupName] = l; }
                    l.Add(item);
                }
            }

            var expenditureList = expGroups.Select(g => new { groupName = g.Key, accounts = g.Value }).ToList();
            var incomeList = incGroups.Select(g => new { groupName = g.Key, accounts = g.Value }).ToList();
            decimal netSurplus = totIncCur - totExpCur;
            decimal prevNetSurplus = totIncPrev - totExpPrev;
            decimal grandCur = Math.Max(totExpCur, totIncCur);
            decimal grandPrev = Math.Max(totExpPrev, totIncPrev);

            return new
            {
                success = true,
                societyName = socName,
                currentPeriod = new
                {
                    fromDate = effFrom.ToString("yyyy-MM-dd"),
                    toDate = effTo.ToString("yyyy-MM-dd"),
                    fromDisplay = effFrom.ToString("dd/MM/yyyy"),
                    toDisplay = effTo.ToString("dd/MM/yyyy"),
                    fyLabel = resolvedFy
                },
                prevPeriod = (object?)null,
                expenditure = expenditureList,
                income = incomeList,
                surplusDeficit = new
                {
                    totalIncome = totIncCur,
                    totalExpenditure = totExpCur,
                    prevTotalIncome = totIncPrev,
                    prevTotalExpenditure = totExpPrev,
                    netAmount = netSurplus,
                    prevNetAmount = prevNetSurplus,
                    isSurplus = netSurplus >= 0,
                    label = netSurplus >= 0 ? "Excess of Income over Expenditure A/c" : "Excess of Expenditure over Income A/c"
                },
                totals = new
                {
                    totalExpCurrent = totExpCur,
                    totalIncCurrent = totIncCur,
                    totalExpPrev = totExpPrev,
                    totalIncPrev = totIncPrev,
                    grandTotalCurrent = grandCur,
                    grandTotalPrev = grandPrev,
                    difference = 0m,
                    isBalanced = true
                }
            };
        }

        public static object GetBalanceSheet(int societyId, int fyId, string? fyCode, DateTime? asOnDate)
        {
            if (societyId <= 0) societyId = 1;
            var (socName, _, _, _, fyStart, fyEnd, resolvedFy) = LoadMeta(societyId, fyCode);
            DateTime effAsOn = asOnDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FIN_BS");
            var accounts = LoadAccounts(fConn);
            var txns = LoadVoucherTotalsByAccount(fConn, societyId, fyStart, effAsOn);

            var liabGroups = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
            var assetGroups = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
            decimal totLiabCur = 0m, totAssetCur = 0m, totLiabPrev = 0m, totAssetPrev = 0m;
            decimal totIncome = 0m, totExpense = 0m;

            foreach (var a in accounts)
            {
                decimal opSigned = a.OpDrCr.Equals("Dr", StringComparison.OrdinalIgnoreCase) ? a.OpBal : -a.OpBal;
                var (tDr, tCr) = txns.TryGetValue(a.AccountId, out var t) ? t : (0m, 0m);
                if (a.GrpMainId == 3) { totIncome += (tCr - tDr); continue; }
                if (a.GrpMainId == 4) { totExpense += (tDr - tCr); continue; }

                decimal curBal = a.GrpMainId == 1 ? (opSigned + tDr - tCr) : -(opSigned + tDr - tCr);
                decimal prevBal = a.PrevBal;
                if (curBal == 0m && prevBal == 0m) continue;

                var item = new { accCode = a.AccCode, accName = a.AccName, currentAmount = curBal, prevAmount = prevBal };
                if (a.GrpMainId == 2)
                {
                    totLiabCur += curBal; totLiabPrev += prevBal;
                    if (!liabGroups.TryGetValue(a.GroupName, out var l)) { l = new List<object>(); liabGroups[a.GroupName] = l; }
                    l.Add(item);
                }
                else
                {
                    totAssetCur += curBal; totAssetPrev += prevBal;
                    if (!assetGroups.TryGetValue(a.GroupName, out var l)) { l = new List<object>(); assetGroups[a.GroupName] = l; }
                    l.Add(item);
                }
            }

            decimal currentSurplus = totIncome - totExpense;
            if (currentSurplus != 0m)
            {
                if (currentSurplus >= 0m)
                {
                    totLiabCur += currentSurplus;
                    liabGroups["Income & Expenditure"] = new List<object> { new { accCode = "LIA-1999", accName = "Excess of Income over Expenditure", currentAmount = currentSurplus, prevAmount = 0m } };
                }
                else
                {
                    totAssetCur += Math.Abs(currentSurplus);
                    assetGroups["Income & Expenditure"] = new List<object> { new { accCode = "INC-1999", accName = "Excess of Expenditure over Income", currentAmount = Math.Abs(currentSurplus), prevAmount = 0m } };
                }
            }

            var liabilitiesList = liabGroups.Select(g => new { groupName = g.Key, accounts = g.Value }).ToList();
            var assetsList = assetGroups.Select(g => new { groupName = g.Key, accounts = g.Value }).ToList();

            return new
            {
                success = true,
                societyName = socName,
                asOnDate = effAsOn.ToString("yyyy-MM-dd"),
                asOnDateDisplay = effAsOn.ToString("dd/MM/yyyy"),
                currentFY = new { fyId, fyLabel = resolvedFy, fyStart = fyStart.ToString("yyyy-MM-dd"), fyEnd = fyEnd.ToString("yyyy-MM-dd") },
                prevFY = (object?)null,
                surplusDeficit = new { totalIncome = totIncome, totalExpense = totExpense, surplus = currentSurplus, isSurplus = currentSurplus >= 0 },
                liabilities = liabilitiesList,
                assets = assetsList,
                memberDues = new List<object>(),
                memberAdvances = new List<object>(),
                totalMemberDues = 0m,
                totalMemberAdvances = 0m,
                totals = new
                {
                    currentLiabilities = totLiabCur,
                    currentAssets = totAssetCur,
                    prevLiabilities = totLiabPrev,
                    prevAssets = totAssetPrev,
                    difference = Math.Abs(totLiabCur - totAssetCur),
                    isBalanced = Math.Abs(totLiabCur - totAssetCur) <= 0.05m
                }
            };
        }

        public static object GetReceiptPayment(int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate)
        {
            if (societyId <= 0) societyId = 1;
            var (socName, regNo, addr, city, fyStart, fyEnd, resolvedFy) = LoadMeta(societyId, fyCode);
            DateTime effFrom = fromDate ?? fyStart;
            DateTime effTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FIN_RP");
            var accounts = LoadAccounts(fConn);
            var txns = LoadVoucherTotalsByAccount(fConn, societyId, effFrom, effTo);

            var openingList = new List<object>();
            var closingList = new List<object>();
            decimal totOp = 0m, totCl = 0m;

            foreach (var a in accounts.Where(x => x.IsBankOrCash || x.GroupName.IndexOf("Cash & Bank", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                decimal op = a.OpDrCr.Equals("Dr", StringComparison.OrdinalIgnoreCase) ? a.OpBal : -a.OpBal;
                var (tDr, tCr) = txns.TryGetValue(a.AccountId, out var t) ? t : (0m, 0m);
                decimal cl = op + tDr - tCr;
                totOp += op; totCl += cl;
                openingList.Add(new { accCode = a.AccCode, accName = a.AccName, amount = op });
                closingList.Add(new { accCode = a.AccCode, accName = a.AccName, amount = cl });
            }

            var recGroups = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
            var payGroups = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
            decimal totRec = 0m, totPay = 0m;

            foreach (var a in accounts.Where(x => !x.IsBankOrCash && x.GroupName.IndexOf("Cash & Bank", StringComparison.OrdinalIgnoreCase) < 0))
            {
                var (tDr, tCr) = txns.TryGetValue(a.AccountId, out var t) ? t : (0m, 0m);
                if (tCr > 0)
                {
                    totRec += tCr;
                    if (!recGroups.TryGetValue(a.GroupName, out var l)) { l = new List<object>(); recGroups[a.GroupName] = l; }
                    l.Add(new { accCode = a.AccCode, accName = a.AccName, amount = tCr });
                }
                if (tDr > 0)
                {
                    totPay += tDr;
                    if (!payGroups.TryGetValue(a.GroupName, out var l)) { l = new List<object>(); payGroups[a.GroupName] = l; }
                    l.Add(new { accCode = a.AccCode, accName = a.AccName, amount = tDr });
                }
            }

            var receiptsList = recGroups.Select(g => new { groupName = g.Key, accounts = g.Value }).ToList();
            var paymentsList = payGroups.Select(g => new { groupName = g.Key, accounts = g.Value }).ToList();
            decimal grandRec = totOp + totRec;
            decimal grandPay = totPay + totCl;
            decimal diff = Math.Abs(grandRec - grandPay);

            return new
            {
                success = true,
                society = new { societyName = socName, registrationNo = regNo, address = addr, city },
                fromDate = effFrom.ToString("yyyy-MM-dd"),
                toDate = effTo.ToString("yyyy-MM-dd"),
                fromDateDisplay = effFrom.ToString("dd/MM/yyyy"),
                toDateDisplay = effTo.ToString("dd/MM/yyyy"),
                fyLabel = resolvedFy,
                openingBalances = openingList,
                totalOpening = totOp,
                receipts = receiptsList,
                totalReceipts = totRec,
                payments = paymentsList,
                totalPayments = totPay,
                closingBalances = closingList,
                totalClosing = totCl,
                grandTotalReceiptSide = grandRec,
                grandTotalPaymentSide = grandPay,
                difference = diff,
                isBalanced = diff <= 0.05m
            };
        }

        public static object GetMonthlyAccountSummary(int societyId, string? fyCode, int? mainGroupId, bool hideZero)
        {
            if (societyId <= 0) societyId = 1;
            var (socName, _, _, _, fyStart, fyEnd, resolvedFy) = LoadMeta(societyId, fyCode);
            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FIN_MONTHLY");

            var accounts = LoadAccounts(fConn);
            if (mainGroupId.HasValue && mainGroupId.Value > 0)
                accounts = accounts.Where(a => a.GrpMainId == mainGroupId.Value).ToList();

            var monthlyMap = new Dictionary<(int AccId, int MonthIdx), (decimal Dr, decimal Cr)>();
            using (var cmd = fConn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT d.AccountId, h.VoucherDate, COALESCE(d.DrAmount, 0), COALESCE(d.CrAmount, 0)
                    FROM SocVoucherDetail d
                    JOIN SocVoucherHeader h ON d.VoucherId = h.VoucherId
                    WHERE d.AccountId IS NOT NULL
                      AND UPPER(COALESCE(h.Status, '')) != 'DELETED';";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!DateTime.TryParse(r.IsDBNull(1) ? "" : r.GetString(1), out var vd)) continue;
                    if (vd.Date < fyStart.Date || vd.Date > fyEnd.Date) continue;
                    int mIdx = (vd.Month >= 4) ? (vd.Month - 4) : (vd.Month + 8);
                    int aid = r.GetInt32(0);
                    decimal dr = Convert.ToDecimal(r.GetValue(2));
                    decimal cr = Convert.ToDecimal(r.GetValue(3));
                    var cur = monthlyMap.TryGetValue((aid, mIdx), out var ex) ? ex : (Dr: 0m, Cr: 0m);
                    monthlyMap[(aid, mIdx)] = (cur.Dr + dr, cur.Cr + cr);
                }
            }

            var flatRows = new List<(string GroupName, int GrpMainId, object Acc)>();
            decimal grandOp = 0m, grandTot = 0m;
            decimal[] grandMonths = new decimal[12];
            int totalAccCount = 0;

            foreach (var a in accounts)
            {
                decimal[] months = new decimal[12];
                decimal totalMov = 0m;
                for (int m = 0; m < 12; m++)
                {
                    if (monthlyMap.TryGetValue((a.AccountId, m), out var v))
                    {
                        decimal val = (a.GrpMainId == 1 || a.GrpMainId == 4) ? (v.Dr - v.Cr) : (v.Cr - v.Dr);
                        months[m] = val;
                        totalMov += Math.Abs(val);
                    }
                }
                if (hideZero && totalMov == 0m && a.OpBal == 0m) continue;

                decimal accTot = a.OpBal + months.Sum();
                grandOp += a.OpBal;
                grandTot += accTot;
                for (int m = 0; m < 12; m++) grandMonths[m] += months[m];
                totalAccCount++;

                flatRows.Add((a.GroupName, a.GrpMainId, new
                {
                    accountId = a.AccountId,
                    accCode = a.AccCode,
                    accName = a.AccName,
                    groupName = a.GroupName,
                    grpMainId = a.GrpMainId,
                    opening = a.OpBal,
                    months,
                    total = accTot
                }));
            }

            var groups = flatRows
                .GroupBy(x => x.GroupName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    groupName = g.Key,
                    grpMainId = g.First().GrpMainId,
                    accounts = g.Select(x => x.Acc).ToList()
                })
                .ToList();

            return new
            {
                success = true,
                society = new { societyId, societyName = socName },
                societyName = socName,
                fyLabel = resolvedFy,
                period = new
                {
                    fromDate = fyStart.ToString("yyyy-MM-dd"),
                    toDate = fyEnd.ToString("yyyy-MM-dd"),
                    asOnDateDisplay = fyEnd.ToString("dd-MMM-yyyy")
                },
                totalAccounts = totalAccCount,
                grandOpening = grandOp,
                grandMonths,
                grandTotal = grandTot,
                groups,
                data = flatRows.Select(x => x.Acc).ToList()
            };
        }

        public static object GetLedger(
            int societyId, string? fyCode, int? accountId, int? mainGroupId, int? groupId,
            string? fromAccCode, string? toAccCode, DateTime? fromDate, DateTime? toDate, bool hideBlank)
        {
            if (societyId <= 0) societyId = 1;
            var (socName, _, _, _, fyStart, fyEnd, resolvedFy) = LoadMeta(societyId, fyCode);
            DateTime dFrom = fromDate ?? fyStart;
            DateTime dTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "FIN_LEDGER");

            var allAccounts = LoadAccounts(fConn);
            var filtered = allAccounts.AsEnumerable();
            if (accountId.HasValue && accountId.Value > 0)
                filtered = filtered.Where(a => a.AccountId == accountId.Value);
            else
            {
                if (mainGroupId.HasValue && mainGroupId.Value > 0)
                    filtered = filtered.Where(a => a.GrpMainId == mainGroupId.Value);
                if (groupId.HasValue && groupId.Value > 0)
                    filtered = filtered.Where(a => a.GroupId == groupId.Value);
                if (!string.IsNullOrWhiteSpace(fromAccCode))
                    filtered = filtered.Where(a => string.Compare(a.AccCode, fromAccCode.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
                if (!string.IsNullOrWhiteSpace(toAccCode))
                    filtered = filtered.Where(a => string.Compare(a.AccCode, toAccCode.Trim(), StringComparison.OrdinalIgnoreCase) <= 0);
            }

            var targetAccounts = filtered.ToList();

            var vhCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pc = fConn.CreateCommand())
            {
                pc.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var pr = pc.ExecuteReader();
                while (pr.Read()) vhCols.Add(pr.GetString(1));
            }
            string selChq = vhCols.Contains("ChqNo") ? "COALESCE(h.ChqNo, d.InstrumentNo, '')" : "COALESCE(d.InstrumentNo, '')";
            string selChqDt = vhCols.Contains("ChqDate") ? "COALESCE(h.ChqDate, d.InstrumentDate, '')" : "COALESCE(d.InstrumentDate, '')";
            string selBank = vhCols.Contains("BankName") ? "COALESCE(h.BankName, '')" : "''";
            string selPerson = vhCols.Contains("PersonName") ? "COALESCE(h.PersonName, '')" : "''";
            string selRef = vhCols.Contains("ReferenceNo") ? "COALESCE(h.ReferenceNo, '')" : "''";

            var allLines = new List<(int AccId, int DetailId, int VoucherId, string VNo, string VType, DateTime VDate, string ChqNo, string ChqDate, string BankName, string PersonName, string RefNo, string HeaderNarr, string LineNarr, decimal Dr, decimal Cr)>();
            var contraMap = new Dictionary<int, List<(int AccId, string Label)>>();

            using (var cmd = fConn.CreateCommand())
            {
                cmd.CommandText = $@"
                    SELECT d.AccountId, d.DetailId, h.VoucherId, COALESCE(h.VoucherNo, ''), COALESCE(h.VoucherType, ''),
                           h.VoucherDate, {selChq}, {selChqDt}, {selBank}, {selPerson}, {selRef},
                           COALESCE(h.Narration, ''), COALESCE(d.Narration, ''),
                           COALESCE(d.DrAmount, 0), COALESCE(d.CrAmount, 0),
                           COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, '')
                    FROM SocVoucherDetail d
                    JOIN SocVoucherHeader h ON d.VoucherId = h.VoucherId
                    LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                    WHERE d.AccountId IS NOT NULL
                      AND UPPER(COALESCE(h.Status, '')) != 'DELETED'
                    ORDER BY h.VoucherDate ASC, h.VoucherId ASC, d.LineNo ASC, d.DetailId ASC;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    int aid = r.GetInt32(0);
                    int vid = r.GetInt32(2);
                    DateTime vdt = DateTime.TryParse(r.IsDBNull(5) ? "" : r.GetString(5), out var d) ? d : fyStart;
                    string aCode = r.GetString(15);
                    string aName = r.GetString(16);
                    string lbl = string.IsNullOrWhiteSpace(aCode) ? aName : $"[{aCode}] {aName}";
                    if (!contraMap.TryGetValue(vid, out var cl)) { cl = new List<(int, string)>(); contraMap[vid] = cl; }
                    cl.Add((aid, lbl));

                    allLines.Add((aid, r.GetInt32(1), vid, r.GetString(3), r.GetString(4), vdt,
                        r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10),
                        r.GetString(11), r.GetString(12), Convert.ToDecimal(r.GetValue(13)), Convert.ToDecimal(r.GetValue(14))));
                }
            }

            var accountsOut = new List<object>();
            var flatTxs = new List<object>();
            decimal firstOpBal = 0m;
            string firstOpDrCr = "Dr";

            foreach (var acc in targetAccounts)
            {
                decimal baseNet = acc.OpDrCr.Equals("Cr", StringComparison.OrdinalIgnoreCase) ? -acc.OpBal : acc.OpBal;
                var accLines = allLines.Where(l => l.AccId == acc.AccountId).ToList();

                decimal priorNet = 0m;
                foreach (var l in accLines.Where(l => l.VDate.Date < dFrom.Date))
                    priorNet += (l.Dr - l.Cr);

                decimal totalOpNet = baseNet + priorNet;
                decimal effOpBal = Math.Abs(totalOpNet);
                string effOpDrCr = totalOpNet >= 0 ? "Dr" : "Cr";

                var periodLines = accLines.Where(l => l.VDate.Date >= dFrom.Date && l.VDate.Date <= dTo.Date).ToList();
                if (hideBlank && effOpBal == 0m && periodLines.Count == 0) continue;

                decimal running = totalOpNet;
                decimal totDr = 0m, totCr = 0m;
                var txDtos = new List<object>();

                foreach (var l in periodLines)
                {
                    totDr += l.Dr;
                    totCr += l.Cr;
                    running += (l.Dr - l.Cr);

                    string contra = contraMap.TryGetValue(l.VoucherId, out var cl)
                        ? string.Join(" / ", cl.Where(x => x.AccId != acc.AccountId).Select(x => x.Label).Distinct())
                        : "";

                    string narr = !string.IsNullOrWhiteSpace(l.LineNarr) ? l.LineNarr : l.HeaderNarr;
                    if (!string.IsNullOrWhiteSpace(contra) && string.IsNullOrWhiteSpace(narr)) narr = contra;

                    var dto = new
                    {
                        detailId = l.DetailId,
                        voucherId = l.VoucherId,
                        voucherNo = l.VNo,
                        voucherType = l.VType,
                        voucherDate = l.VDate.ToString("yyyy-MM-dd"),
                        chqNo = !string.IsNullOrWhiteSpace(l.ChqNo) ? l.ChqNo : l.RefNo,
                        chqDate = l.ChqDate,
                        bankName = l.BankName,
                        personName = l.PersonName,
                        narration = narr,
                        contraAccount = contra,
                        debit = l.Dr,
                        credit = l.Cr,
                        runningBalance = Math.Abs(running),
                        runningDrCr = running >= 0 ? "Dr" : "Cr"
                    };
                    txDtos.Add(dto);
                    if (accountId.HasValue && accountId.Value > 0) flatTxs.Add(dto);
                }

                if (accountsOut.Count == 0)
                {
                    firstOpBal = effOpBal;
                    firstOpDrCr = effOpDrCr;
                }

                accountsOut.Add(new
                {
                    accountId = acc.AccountId,
                    accCode = acc.AccCode,
                    accName = acc.AccName,
                    groupName = acc.GroupName,
                    grpMainId = acc.GrpMainId,
                    opBal = effOpBal,
                    opDrCr = effOpDrCr,
                    totalDebit = totDr,
                    totalCredit = totCr,
                    closingBal = Math.Abs(running),
                    closingDrCr = running >= 0 ? "Dr" : "Cr",
                    transactions = txDtos
                });
            }

            return new
            {
                success = true,
                societyName = socName,
                fyLabel = resolvedFy,
                opBal = firstOpBal,
                opDrCr = firstOpDrCr,
                accounts = accountsOut,
                transactions = flatTxs
            };
        }
    }
}
