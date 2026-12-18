using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using JeevikaERP.Controllers;

namespace JeevikaERP.Services
{
    public static class MemberReportSqliteService
    {
        private sealed class MemberMeta
        {
            public int MemberId { get; set; }
            public string MemberUid { get; set; } = "";
            public string Code { get; set; } = "";
            public string Name { get; set; } = "";
            public string Wing { get; set; } = "";
            public string FlatNo { get; set; } = "";
            public string FlatType { get; set; } = "";
            public string MemberType { get; set; } = "";
            public decimal AreaSqFt { get; set; }
            public string GstNo { get; set; } = "";
            public string FlatDisplay => !string.IsNullOrEmpty(Wing) ? $"{Wing}/{FlatNo}" : FlatNo;
        }

        private static (Dictionary<string, object> SocMeta, DateTime FyStart, DateTime FyEnd, string ResolvedFy, Dictionary<int, MemberMeta> MembersById, Dictionary<string, MemberMeta> MembersByUid) LoadSocietyContext(int societyId, string? fyCode)
        {
            var mgr = SqliteScopeHelper.GetManager();
            var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
            DateTime fyStart = new DateTime(DateTime.Today.Month >= 4 ? DateTime.Today.Year : DateTime.Today.Year - 1, 4, 1);
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var socMeta = new Dictionary<string, object>
            {
                ["SocietyId"] = societyId,
                ["SocietyName"] = "HOUSING SOCIETY LTD.",
                ["Address"] = "",
                ["RegistrationNo"] = "",
                ["PANNumber"] = "",
                ["GSTNumber"] = ""
            };

            var regSoc = mgr.Registry.ListSocieties().FirstOrDefault(s => s.SocietyId == societyId);
            if (regSoc != null && !string.IsNullOrWhiteSpace(regSoc.SocietyName))
                socMeta["SocietyName"] = regSoc.SocietyName;

            var byId = new Dictionary<int, MemberMeta>();
            var byUid = new Dictionary<string, MemberMeta>(StringComparer.OrdinalIgnoreCase);

            using (var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "RPT_SVC_SOC"))
            {
                try
                {
                    using var sc = sConn.CreateCommand();
                    sc.CommandText = "SELECT SocietyName, COALESCE(Address, ''), COALESCE(RegistrationNo, ''), COALESCE(PanNo, ''), COALESCE(GstNo, '') FROM SocietyProfile LIMIT 1;";
                    using var sr = sc.ExecuteReader();
                    if (sr.Read())
                    {
                        if (!sr.IsDBNull(0) && !string.IsNullOrWhiteSpace(sr.GetString(0))) socMeta["SocietyName"] = sr.GetString(0);
                        socMeta["Address"] = sr.IsDBNull(1) ? "" : sr.GetString(1);
                        socMeta["RegistrationNo"] = sr.IsDBNull(2) ? "" : sr.GetString(2);
                        socMeta["PANNumber"] = sr.IsDBNull(3) ? "" : sr.GetString(3);
                        socMeta["GSTNumber"] = sr.IsDBNull(4) ? "" : sr.GetString(4);
                    }
                }
                catch { }

                try
                {
                    using var fyc = sConn.CreateCommand();
                    fyc.CommandText = "SELECT FYStart, FYEnd FROM FinancialYearIndex WHERE FYCode = @fy LIMIT 1;";
                    fyc.Parameters.AddWithValue("@fy", resolvedFy);
                    using var fyr = fyc.ExecuteReader();
                    if (fyr.Read())
                    {
                        if (!fyr.IsDBNull(0) && DateTime.TryParse(fyr.GetString(0), out var fs)) fyStart = fs;
                        if (!fyr.IsDBNull(1) && DateTime.TryParse(fyr.GetString(1), out var fe)) fyEnd = fe;
                    }
                }
                catch { }

                using var mc = sConn.CreateCommand();
                mc.CommandText = @"
                    SELECT m.MemberId, COALESCE(m.MemberUid, ''), COALESCE(m.MemberCode, ''), COALESCE(m.MemberName, ''),
                           COALESCE(u.Wing, ''), COALESCE(u.UnitNo, ''), COALESCE(u.FlatType, ''), COALESCE(m.MemberType, ''),
                           COALESCE(u.AreaSqFt, 0)
                    FROM SocMember m
                    LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                    WHERE m.IsDeleted = 0 AND m.IsActive = 1 AND m.MemberCode NOT LIKE '%\_del\_%' ESCAPE '\';";
                using var mr = mc.ExecuteReader();
                while (mr.Read())
                {
                    var mm = new MemberMeta
                    {
                        MemberId = mr.GetInt32(0),
                        MemberUid = mr.GetString(1),
                        Code = mr.GetString(2),
                        Name = mr.GetString(3),
                        Wing = mr.GetString(4),
                        FlatNo = mr.GetString(5),
                        FlatType = mr.GetString(6),
                        MemberType = mr.GetString(7),
                        AreaSqFt = Convert.ToDecimal(mr.GetValue(8))
                    };
                    byId[mm.MemberId] = mm;
                    if (!string.IsNullOrEmpty(mm.MemberUid)) byUid[mm.MemberUid] = mm;
                }
            }

            return (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid);
        }

        public static object GetDataSheet(
            int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate,
            int? billTypeId, string? wing, string? searchText, string? flatType, string? memberType)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime bFrom = fromDate ?? fyStart;
            DateTime bTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_DATASHEET");

            var billTypesList = new List<object>();
            using (var btc = fConn.CreateCommand())
            {
                btc.CommandText = "SELECT BillTypeId, BillTypeName FROM SocBillType WHERE IsActive = 1 ORDER BY SequenceNo, BillTypeId;";
                using var btr = btc.ExecuteReader();
                while (btr.Read()) billTypesList.Add(new { billTypeId = btr.GetInt32(0), billTypeName = btr.GetString(1) });
            }

            var opByMemberId = new Dictionary<int, decimal>();
            using (var opc = fConn.CreateCommand())
            {
                opc.CommandText = "SELECT MemberUid, SUM(COALESCE(OpPrincipal, 0) + COALESCE(OpInterest, 0)) FROM SocMemberOpBalance GROUP BY MemberUid;";
                using var opr = opc.ExecuteReader();
                while (opr.Read())
                {
                    if (byUid.TryGetValue(opr.GetString(0), out var mm))
                        opByMemberId[mm.MemberId] = Convert.ToDecimal(opr.GetValue(1));
                }
            }

            var rows = new List<Dictionary<string, object>>();
            decimal totBillAmt = 0m, totInt = 0m, totArr = 0m, totDues = 0m, totColl = 0m;
            int billCount = 0;

            using (var bc = fConn.CreateCommand())
            {
                bc.CommandText = @"
                    SELECT BillId, BillNo, BillDate, MemberId, BillTypeId, COALESCE(BillType, 'Maintenance'),
                           COALESCE(PrincipalAmount, 0), COALESCE(InterestAmount, 0), COALESCE(TotalAmount, 0),
                           COALESCE(PaidAmount, 0), COALESCE(BalanceAmount, 0), COALESCE(Status, 'Unpaid')
                    FROM SocMemberBill
                    WHERE SocietyId = @sid AND COALESCE(IsDeleted, 0) = 0
                    ORDER BY BillDate, BillId;";
                bc.Parameters.AddWithValue("@sid", societyId);
                using var br = bc.ExecuteReader();
                while (br.Read())
                {
                    if (!DateTime.TryParse(br.IsDBNull(2) ? "" : br.GetString(2), out var bd)) bd = fyStart;
                    if (bd < bFrom || bd > bTo) continue;
                    int btid = br.IsDBNull(4) ? 0 : br.GetInt32(4);
                    if (billTypeId.HasValue && billTypeId.Value > 0 && btid != billTypeId.Value) continue;

                    int mid = br.GetInt32(3);
                    byId.TryGetValue(mid, out var mm);
                    if (!string.IsNullOrWhiteSpace(wing) && !wing.Equals("All", StringComparison.OrdinalIgnoreCase) && !(mm?.Wing ?? "").Equals(wing, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(flatType) && !flatType.Equals("All", StringComparison.OrdinalIgnoreCase) && !(mm?.FlatType ?? "").Equals(flatType, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(memberType) && !memberType.Equals("All", StringComparison.OrdinalIgnoreCase) && !(mm?.MemberType ?? "").Equals(memberType, StringComparison.OrdinalIgnoreCase)) continue;

                    decimal prin = Convert.ToDecimal(br.GetValue(6));
                    decimal intr = Convert.ToDecimal(br.GetValue(7));
                    decimal tot = Convert.ToDecimal(br.GetValue(8));
                    decimal paid = Convert.ToDecimal(br.GetValue(9));
                    decimal arr = opByMemberId.TryGetValue(mid, out var opv) ? opv : 0m;
                    decimal dues = tot + arr;

                    billCount++;
                    totBillAmt += prin;
                    totInt += intr;
                    totArr += arr;
                    totDues += dues;
                    totColl += paid;

                    rows.Add(new Dictionary<string, object>
                    {
                        ["billId"] = br.GetInt32(0),
                        ["billNo"] = br.IsDBNull(1) ? "" : br.GetString(1),
                        ["date"] = bd.ToString("dd-MM-yyyy"),
                        ["code"] = mm?.FlatDisplay ?? "",
                        ["name"] = mm?.Name ?? "",
                        ["billType"] = br.GetString(5),
                        ["billAmount"] = prin,
                        ["interest"] = intr,
                        ["arrears"] = arr,
                        ["totalDues"] = dues,
                        ["recDate"] = "",
                        ["chqNo"] = "",
                        ["chqDate"] = "",
                        ["bankName"] = "",
                        ["amount"] = paid,
                        ["status"] = br.GetString(11)
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                string st = searchText.Trim().ToLowerInvariant();
                rows = rows.Where(x =>
                    (x["name"]?.ToString()?.ToLowerInvariant().Contains(st) == true) ||
                    (x["code"]?.ToString()?.ToLowerInvariant().Contains(st) == true) ||
                    (x["billNo"]?.ToString()?.ToLowerInvariant().Contains(st) == true)
                ).ToList();
            }

            return new
            {
                success = true,
                reportKey = "MEMBER_DATA_SHEET",
                society = new
                {
                    societyId,
                    societyName = socMeta["SocietyName"],
                    address = socMeta["Address"],
                    registrationNo = socMeta["RegistrationNo"],
                    pan = socMeta["PANNumber"],
                    isGst = !string.IsNullOrWhiteSpace(socMeta["GSTNumber"]?.ToString()),
                    gstin = socMeta["GSTNumber"]
                },
                fyLabel = resolvedFy,
                dateRange = new { from = bFrom.ToString("yyyy-MM-dd"), to = bTo.ToString("yyyy-MM-dd"), displayFrom = bFrom.ToString("dd/MM/yyyy"), displayTo = bTo.ToString("dd/MM/yyyy") },
                defaultBounds = new { start = fyStart.ToString("yyyy-MM-dd"), current = (DateTime.Now.Date >= fyStart && DateTime.Now.Date <= fyEnd ? DateTime.Now.Date : fyEnd).ToString("yyyy-MM-dd") },
                billTypes = billTypesList,
                summary = new
                {
                    totalBills = billCount,
                    totalBillAmount = totBillAmt,
                    totalInterest = totInt,
                    totalArrears = totArr,
                    totalDues = totDues,
                    totalCollections = totColl,
                    outstanding = totDues - totColl,
                    collectionRatio = totDues > 0 ? Math.Round((totColl / totDues) * 100, 2) : 0m
                },
                rows
            };
        }

        public static object GetBillRegister(
            int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate,
            int? billTypeId, string? wing, string? fromBillNo, string? toBillNo)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, _) = LoadSocietyContext(societyId, fyCode);
            DateTime bFrom = fromDate ?? fyStart;
            DateTime bTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_BILLREG");

            var billTypesList = new List<object>();
            using (var btc = fConn.CreateCommand())
            {
                btc.CommandText = "SELECT BillTypeId, BillTypeName FROM SocBillType WHERE IsActive = 1 ORDER BY SequenceNo, BillTypeId;";
                using var btr = btc.ExecuteReader();
                while (btr.Read()) billTypesList.Add(new { billTypeId = btr.GetInt32(0), billTypeName = btr.GetString(1) });
            }

            var billItemsMap = new Dictionary<int, Dictionary<string, decimal>>();
            var headsSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var headsList = new List<object>();
            using (var bic = fConn.CreateCommand())
            {
                bic.CommandText = "SELECT BillId, COALESCE(AccountCode, ''), COALESCE(AccountName, ''), COALESCE(Amount, 0) FROM SocMemberBillItem;";
                using var bir = bic.ExecuteReader();
                while (bir.Read())
                {
                    int bid = bir.GetInt32(0);
                    string acode = bir.GetString(1);
                    string aname = bir.GetString(2).Trim();
                    decimal amt = Convert.ToDecimal(bir.GetValue(3));
                    if (!billItemsMap.TryGetValue(bid, out var d)) { d = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase); billItemsMap[bid] = d; }
                    if (!string.IsNullOrEmpty(aname))
                    {
                        d[aname] = (d.TryGetValue(aname, out var ex) ? ex : 0m) + amt;
                        if (headsSeen.Add(aname)) headsList.Add(new { headCode = acode, headName = aname });
                    }
                }
            }

            var processedBills = new List<Dictionary<string, object>>();
            decimal totPrin = 0m, totInt = 0m, totGrand = 0m;
            using (var bc = fConn.CreateCommand())
            {
                bc.CommandText = @"
                    SELECT BillId, BillNo, BillDate, MemberId, BillTypeId, COALESCE(BillType, 'Maintenance'),
                           COALESCE(Period, ''), COALESCE(PrincipalAmount, 0), COALESCE(InterestAmount, 0),
                           COALESCE(TotalAmount, 0), COALESCE(Status, 'Unpaid')
                    FROM SocMemberBill
                    WHERE SocietyId = @sid AND COALESCE(IsDeleted, 0) = 0
                    ORDER BY BillDate, BillId;";
                bc.Parameters.AddWithValue("@sid", societyId);
                using var br = bc.ExecuteReader();
                while (br.Read())
                {
                    if (!DateTime.TryParse(br.IsDBNull(2) ? "" : br.GetString(2), out var bd)) bd = fyStart;
                    if (bd < bFrom || bd > bTo) continue;
                    int btid = br.IsDBNull(4) ? 0 : br.GetInt32(4);
                    if (billTypeId.HasValue && billTypeId.Value > 0 && btid != billTypeId.Value) continue;
                    string bno = br.IsDBNull(1) ? "" : br.GetString(1);
                    if (!string.IsNullOrWhiteSpace(fromBillNo) && string.Compare(bno, fromBillNo.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!string.IsNullOrWhiteSpace(toBillNo) && string.Compare(bno, toBillNo.Trim(), StringComparison.OrdinalIgnoreCase) > 0) continue;

                    int mid = br.GetInt32(3);
                    byId.TryGetValue(mid, out var mm);
                    if (!string.IsNullOrWhiteSpace(wing) && !wing.Equals("All", StringComparison.OrdinalIgnoreCase) && !(mm?.Wing ?? "").Equals(wing, StringComparison.OrdinalIgnoreCase)) continue;

                    int bid = br.GetInt32(0);
                    decimal prin = Convert.ToDecimal(br.GetValue(7));
                    decimal intr = Convert.ToDecimal(br.GetValue(8));
                    decimal tot = Convert.ToDecimal(br.GetValue(9));
                    totPrin += prin; totInt += intr; totGrand += tot;

                    processedBills.Add(new Dictionary<string, object>
                    {
                        ["billId"] = bid,
                        ["billNo"] = bno,
                        ["date"] = bd.ToString("dd-MM-yyyy"),
                        ["unit"] = mm?.FlatDisplay ?? "",
                        ["memberName"] = mm?.Name ?? "",
                        ["billType"] = br.GetString(5),
                        ["area"] = mm?.AreaSqFt ?? 0m,
                        ["gstNo"] = mm?.GstNo ?? "",
                        ["period"] = br.GetString(6),
                        ["heads"] = billItemsMap.TryGetValue(bid, out var hm) ? hm : new Dictionary<string, decimal>(),
                        ["totalExempt"] = prin,
                        ["totalTaxable"] = 0m,
                        ["cgst"] = 0m,
                        ["sgst"] = 0m,
                        ["totalGst"] = 0m,
                        ["principal"] = prin,
                        ["interest"] = intr,
                        ["arrears"] = 0m,
                        ["arrearsInt"] = 0m,
                        ["totalArrears"] = 0m,
                        ["totalBill"] = tot,
                        ["status"] = br.GetString(10)
                    });
                }
            }

            return new
            {
                success = true,
                reportKey = "MEMBER_BILL_REGISTER",
                society = new
                {
                    societyId,
                    societyName = socMeta["SocietyName"],
                    address = socMeta["Address"],
                    registrationNo = socMeta["RegistrationNo"],
                    isGst = !string.IsNullOrWhiteSpace(socMeta["GSTNumber"]?.ToString()),
                    gstin = socMeta["GSTNumber"],
                    sacCode = "999599",
                    cgstPct = 9m,
                    sgstPct = 9m,
                    exemptLimit = 7500m
                },
                fyLabel = resolvedFy,
                dateRange = new { from = bFrom.ToString("yyyy-MM-dd"), to = bTo.ToString("yyyy-MM-dd") },
                defaultBounds = new { start = fyStart.ToString("yyyy-MM-dd"), current = DateTime.Now.ToString("yyyy-MM-dd") },
                billTypes = billTypesList,
                heads = headsList,
                bills = processedBills,
                totalCount = processedBills.Count,
                summary = new
                {
                    totalExempt = totPrin,
                    totalTaxable = 0m,
                    totalCgst = 0m,
                    totalSgst = 0m,
                    totalGst = 0m,
                    totalPrincipal = totPrin,
                    totalInterest = totInt,
                    totalArrears = 0m,
                    totalArrearsInt = 0m,
                    totalNetArrears = 0m,
                    grandTotal = totGrand
                },
                groups = new { gstGroup = new List<object>(), nonGstGroup = processedBills }
            };
        }

        public static object GetReceiptRegister(
            int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate,
            string? paymentMode, string? bankName, string? wing)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, _) = LoadSocietyContext(societyId, fyCode);
            DateTime rFrom = fromDate ?? fyStart;
            DateTime rTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_RCPTREG");

            var receipts = new List<Dictionary<string, object>>();
            decimal grandTotal = 0m, totCash = 0m, totCheque = 0m, totNeft = 0m, totUpi = 0m;
            int sr = 1;

            using (var vc = fConn.CreateCommand())
            {
                vc.CommandText = @"
                    SELECT VoucherId, VoucherNo, VoucherDate, COALESCE(CashBankCode, ''), COALESCE(CashBankName, ''),
                           COALESCE(Amount, 0), COALESCE(ChqNo, ''), COALESCE(ChqDate, ''), COALESCE(BankName, ''),
                           COALESCE(PersonName, ''), COALESCE(Narration, '')
                    FROM SocVoucherHeader
                    WHERE SocietyId = @sid AND VoucherType IN ('MemberReceipt', 'Receipt')
                      AND COALESCE(IsDeleted, 0) = 0 AND UPPER(COALESCE(Status, '')) != 'DELETED'
                    ORDER BY VoucherDate, VoucherId;";
                vc.Parameters.AddWithValue("@sid", societyId);
                using var r = vc.ExecuteReader();
                while (r.Read())
                {
                    if (!DateTime.TryParse(r.IsDBNull(2) ? "" : r.GetString(2), out var vd)) vd = fyStart;
                    if (vd < rFrom || vd > rTo) continue;

                    string cbName = r.GetString(4);
                    string chq = r.GetString(6);
                    string bName = r.GetString(8);
                    string mode = !string.IsNullOrWhiteSpace(chq) ? "Cheque" : (cbName.IndexOf("cash", StringComparison.OrdinalIgnoreCase) >= 0 ? "Cash" : "NEFT");
                    if (!string.IsNullOrWhiteSpace(paymentMode) && !paymentMode.Equals("All", StringComparison.OrdinalIgnoreCase) && !mode.Equals(paymentMode, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(bankName) && bName.IndexOf(bankName, StringComparison.OrdinalIgnoreCase) < 0 && cbName.IndexOf(bankName, StringComparison.OrdinalIgnoreCase) < 0) continue;

                    decimal amt = Convert.ToDecimal(r.GetValue(5));
                    grandTotal += amt;
                    if (mode == "Cash") totCash += amt;
                    else if (mode == "Cheque") totCheque += amt;
                    else totNeft += amt;

                    string person = r.GetString(9);
                    string flatDisp = "";
                    string nameDisp = person;
                    var m = System.Text.RegularExpressions.Regex.Match(person, @"^(.*?)\s*\((.*?)\)$");
                    if (m.Success) { nameDisp = m.Groups[1].Value.Trim(); flatDisp = m.Groups[2].Value.Trim(); }

                    receipts.Add(new Dictionary<string, object>
                    {
                        ["srNo"] = sr++,
                        ["voucherId"] = r.GetInt32(0),
                        ["receiptNo"] = r.IsDBNull(1) ? "" : r.GetString(1),
                        ["date"] = vd.ToString("dd/MM/yyyy"),
                        ["flatNo"] = flatDisp,
                        ["name"] = nameDisp,
                        ["cashBank"] = string.IsNullOrWhiteSpace(cbName) ? "Cash in Hand" : cbName,
                        ["cashBankCode"] = r.GetString(3),
                        ["cashBankName"] = cbName,
                        ["chqNo"] = !string.IsNullOrWhiteSpace(chq) ? chq : mode,
                        ["chqDate"] = r.GetString(7),
                        ["bankName"] = bName,
                        ["amount"] = amt,
                        ["mode"] = mode,
                        ["narration"] = r.GetString(10)
                    });
                }
            }

            return new
            {
                success = true,
                reportKey = "MEMBER_RECEIPT_REGISTER",
                society = socMeta,
                fyLabel = resolvedFy,
                dateRange = new { from = rFrom.ToString("yyyy-MM-dd"), to = rTo.ToString("yyyy-MM-dd") },
                defaultBounds = new { start = fyStart.ToString("yyyy-MM-dd"), current = DateTime.Now.ToString("yyyy-MM-dd") },
                totalAmount = grandTotal,
                summary = new { cash = totCash, cheque = totCheque, neft = totNeft, upi = totUpi, totalReceipts = grandTotal },
                receipts,
                totalCount = receipts.Count
            };
        }

        public static object GetBillTypeTransferRegister(
            int societyId, string? fyCode, DateTime? fromDate, DateTime? toDate,
            string? wing, string? fromMember, string? toMember)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, _) = LoadSocietyContext(societyId, fyCode);
            DateTime tFrom = fromDate ?? fyStart;
            DateTime tTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_TRFREG");

            var transfers = new List<Dictionary<string, object>>();
            decimal grandTotal = 0m;
            int sr = 1;

            using (var vc = fConn.CreateCommand())
            {
                vc.CommandText = @"
                    SELECT VoucherId, VoucherNo, VoucherDate, COALESCE(Amount, 0),
                           COALESCE(PersonName, ''), COALESCE(RefNo, ''), COALESCE(Particular1, ''),
                           COALESCE(Particular2, ''), COALESCE(Narration, ''), COALESCE(Status, 'POSTED')
                    FROM SocVoucherHeader
                    WHERE SocietyId = @sid AND VoucherType IN ('MemberBillTypeTransfer', 'BillTypeTransfer')
                      AND COALESCE(IsDeleted, 0) = 0 AND UPPER(COALESCE(Status, '')) != 'DELETED'
                    ORDER BY VoucherDate, VoucherId;";
                vc.Parameters.AddWithValue("@sid", societyId);
                using var r = vc.ExecuteReader();
                while (r.Read())
                {
                    if (!DateTime.TryParse(r.IsDBNull(2) ? "" : r.GetString(2), out var vd)) vd = fyStart;
                    if (vd < tFrom || vd > tTo) continue;

                    string person = r.GetString(4);
                    string code = r.GetString(5);
                    string name = person;
                    string flat = "";
                    var m = System.Text.RegularExpressions.Regex.Match(person, @"^(.*?)\s*\((.*?)\)$");
                    if (m.Success) { name = m.Groups[1].Value.Trim(); flat = m.Groups[2].Value.Trim(); }

                    if (!string.IsNullOrWhiteSpace(fromMember) && name.IndexOf(fromMember, StringComparison.OrdinalIgnoreCase) < 0 && code.IndexOf(fromMember, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!string.IsNullOrWhiteSpace(toMember) && name.IndexOf(toMember, StringComparison.OrdinalIgnoreCase) < 0 && code.IndexOf(toMember, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!string.IsNullOrWhiteSpace(wing) && !wing.Equals("All", StringComparison.OrdinalIgnoreCase) && !flat.StartsWith(wing, StringComparison.OrdinalIgnoreCase)) continue;

                    decimal amt = Convert.ToDecimal(r.GetValue(3));
                    grandTotal += amt;
                    string part1 = r.GetString(6);
                    string narr = r.GetString(8);

                    transfers.Add(new Dictionary<string, object>
                    {
                        ["srNo"] = sr++,
                        ["voucherId"] = r.GetInt32(0),
                        ["trfNo"] = r.IsDBNull(1) ? "" : r.GetString(1),
                        ["date"] = vd.ToString("dd-MM-yyyy"),
                        ["memberName"] = name,
                        ["code"] = code,
                        ["flatNo"] = flat,
                        ["fromBillType"] = !string.IsNullOrWhiteSpace(part1) ? part1 : "Maintenance",
                        ["toBillType"] = !string.IsNullOrWhiteSpace(r.GetString(7)) ? r.GetString(7) : "Major Repair",
                        ["amount"] = amt,
                        ["narration"] = narr,
                        ["status"] = r.GetString(9)
                    });
                }
            }

            return new
            {
                success = true,
                reportKey = "MEMBER_BILL_TYPE_TRF_REGISTER",
                society = socMeta,
                fyLabel = resolvedFy,
                dateRange = new { from = tFrom.ToString("yyyy-MM-dd"), to = tTo.ToString("yyyy-MM-dd") },
                totalCount = transfers.Count,
                totalAmount = grandTotal,
                transfers
            };
        }
    }
}
