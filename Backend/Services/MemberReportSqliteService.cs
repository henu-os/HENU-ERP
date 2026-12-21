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

            var opByMemberId = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            using (var opc = fConn.CreateCommand())
            {
                opc.CommandText = "SELECT MemberUid, COALESCE(BillType, 'Maintenance'), SUM(COALESCE(OpPrincipal, 0) + COALESCE(OpInterest, 0)) FROM SocMemberOpBalance GROUP BY MemberUid, COALESCE(BillType, 'Maintenance');";
                using var opr = opc.ExecuteReader();
                while (opr.Read())
                {
                    if (byUid.TryGetValue(opr.GetString(0), out var mm))
                    {
                        var btName = string.IsNullOrWhiteSpace(opr.GetString(1)) ? "Maintenance" : opr.GetString(1).Trim();
                        opByMemberId[$"{mm.MemberId}|{btName}"] = Convert.ToDecimal(opr.GetValue(2));
                    }
                }
            }

            // Load receipts from 3-Tier FY DB (SocVoucherHeader + SocVoucherDetail)
            var vhColsDs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pc = fConn.CreateCommand())
            {
                pc.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var pr = pc.ExecuteReader();
                while (pr.Read()) vhColsDs.Add(pr.GetString(1));
            }
            string dsBankExpr = vhColsDs.Contains("BankName") ? "COALESCE(vh.BankName, '')" : "''";

            var receiptsByMemBt = new Dictionary<string, (DateTime RecDate, string ChqNo, string ChqDate, string BankName, decimal Amt)>(StringComparer.OrdinalIgnoreCase);
            var receiptsByBillNo = new Dictionary<string, (DateTime RecDate, string ChqNo, string ChqDate, string BankName, decimal Amt)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var rc = fConn.CreateCommand();
                rc.CommandText = $@"
                    SELECT vh.VoucherDate, COALESCE(d.InstrumentNo, ''), COALESCE(d.InstrumentDate, ''), {dsBankExpr},
                           COALESCE(vh.TotalAmount, 0), COALESCE(d.MemberUid, ''), COALESCE(vh.ReferenceNo, ''), COALESCE(vh.Narration, '')
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                    WHERE vh.VoucherType IN ('MemberReceipt', 'Receipt')
                      AND UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                    ORDER BY vh.VoucherDate, vh.VoucherId;";
                using var rr = rc.ExecuteReader();
                while (rr.Read())
                {
                    DateTime rdt = DateTime.TryParse(rr.IsDBNull(0) ? "" : rr.GetString(0), out var d) ? d : fyStart;
                    string chqNo = rr.GetString(1);
                    string chqDt = rr.GetString(2);
                    string bName = rr.GetString(3);
                    decimal amt = Convert.ToDecimal(rr.GetValue(4));
                    string mUid = rr.GetString(5).Trim();
                    string refNo = rr.GetString(6).Trim();
                    string narr = rr.GetString(7);

                    int rMid = 0;
                    if (!string.IsNullOrEmpty(mUid) && byUid.TryGetValue(mUid, out var mmU)) rMid = mmU.MemberId;
                    else if (!string.IsNullOrEmpty(refNo))
                    {
                        var mmC = byId.Values.FirstOrDefault(x => x.Code.Equals(refNo, StringComparison.OrdinalIgnoreCase));
                        if (mmC != null) rMid = mmC.MemberId;
                    }

                    string rBt = "Maintenance";
                    var btM = System.Text.RegularExpressions.Regex.Match(narr, @"\[BillType:\s*([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (btM.Success) rBt = btM.Groups[1].Value.Trim();

                    string fmtChqDt = DateTime.TryParse(chqDt, out var cd) ? cd.ToString("dd-MM-yyyy") : chqDt;
                    if (!string.IsNullOrEmpty(refNo) && refNo.Contains('/'))
                    {
                        var prev = receiptsByBillNo.TryGetValue(refNo, out var ex) ? ex.Amt : 0m;
                        receiptsByBillNo[refNo] = (rdt, chqNo, fmtChqDt, bName, prev + amt);
                    }
                    if (rMid > 0)
                    {
                        var k = $"{rMid}|{rBt}";
                        var prev = receiptsByMemBt.TryGetValue(k, out var ex) ? ex.Amt : 0m;
                        receiptsByMemBt[k] = (rdt, chqNo, fmtChqDt, bName, prev + amt);
                    }
                }
            }
            catch { }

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

                    string bno = br.IsDBNull(1) ? "" : br.GetString(1);
                    string btype = br.GetString(5);
                    decimal prin = Convert.ToDecimal(br.GetValue(6));
                    decimal intr = Convert.ToDecimal(br.GetValue(7));
                    decimal tot = Convert.ToDecimal(br.GetValue(8));
                    decimal paid = Convert.ToDecimal(br.GetValue(9));
                    decimal arr = opByMemberId.TryGetValue($"{mid}|{btype}", out var opv) ? opv : 0m;
                    decimal dues = tot + arr;

                    string recDateStr = "", recChqNo = "", recChqDate = "", recBank = "";
                    decimal collAmt = paid;
                    if (receiptsByBillNo.TryGetValue(bno, out var rByBill))
                    {
                        recDateStr = rByBill.RecDate.ToString("dd-MM-yyyy");
                        recChqNo = rByBill.ChqNo;
                        recChqDate = rByBill.ChqDate;
                        recBank = rByBill.BankName;
                        if (rByBill.Amt > collAmt) collAmt = rByBill.Amt;
                    }
                    else if (receiptsByMemBt.TryGetValue($"{mid}|{btype}", out var rByMem))
                    {
                        recDateStr = rByMem.RecDate.ToString("dd-MM-yyyy");
                        recChqNo = rByMem.ChqNo;
                        recChqDate = rByMem.ChqDate;
                        recBank = rByMem.BankName;
                        if (rByMem.Amt > collAmt) collAmt = rByMem.Amt;
                    }

                    string rowStatus = collAmt >= dues && dues > 0 ? "Paid" : (collAmt > 0 ? "PartPaid" : br.GetString(11));

                    billCount++;
                    totBillAmt += prin;
                    totInt += intr;
                    totArr += arr;
                    totDues += dues;
                    totColl += collAmt;

                    rows.Add(new Dictionary<string, object>
                    {
                        ["billId"] = br.GetInt32(0),
                        ["billNo"] = bno,
                        ["date"] = bd.ToString("dd-MM-yyyy"),
                        ["code"] = mm?.FlatDisplay ?? "",
                        ["name"] = mm?.Name ?? "",
                        ["billType"] = btype,
                        ["billAmount"] = prin,
                        ["interest"] = intr,
                        ["arrears"] = arr,
                        ["totalDues"] = dues,
                        ["recDate"] = recDateStr,
                        ["chqNo"] = recChqNo,
                        ["chqDate"] = recChqDate,
                        ["bankName"] = recBank,
                        ["amount"] = collAmt,
                        ["status"] = rowStatus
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
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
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

            // 1. Load Opening Balances (3-Tier FY DB: SocMemberOpBalance)
            var opMap = new Dictionary<string, (decimal Prin, decimal Int)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var opCmd = fConn.CreateCommand();
                opCmd.CommandText = "SELECT COALESCE(MemberUid, ''), COALESCE(BillType, 'Maintenance'), COALESCE(OpPrincipal, 0), COALESCE(OpInterest, 0) FROM SocMemberOpBalance;";
                using var opr = opCmd.ExecuteReader();
                while (opr.Read())
                {
                    var mUid = opr.GetString(0).Trim();
                    var btName = string.IsNullOrWhiteSpace(opr.GetString(1)) ? "Maintenance" : opr.GetString(1).Trim();
                    var key = $"{mUid}|{btName}";
                    opMap[key] = (Convert.ToDecimal(opr.GetValue(2)), Convert.ToDecimal(opr.GetValue(3)));
                }
            }
            catch { }

            // 2. Load Receipts & Reversals (SocVoucherHeader + SocVoucherDetail)
            var voucherEvents = new List<(DateTime Date, int MemberId, string BillType, decimal Prin, decimal Int, decimal Amt, bool IsReversal)>();
            try
            {
                using var vc = fConn.CreateCommand();
                vc.CommandText = @"
                    SELECT vh.VoucherDate, vh.VoucherType, COALESCE(d.MemberUid, ''), COALESCE(vh.ReferenceNo, ''),
                           COALESCE(vh.Narration, ''), COALESCE(vh.TotalAmount, 0)
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                    WHERE UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                      AND vh.VoucherType IN ('MemberReceipt', 'Receipt', 'MemberReceiptReversal', 'ReceiptReversal', 'REV')
                    ORDER BY vh.VoucherDate, vh.VoucherId;";
                using var vr = vc.ExecuteReader();
                while (vr.Read())
                {
                    DateTime vdt = DateTime.TryParse(vr.IsDBNull(0) ? "" : vr.GetString(0), out var d) ? d : fyStart;
                    string vType = vr.IsDBNull(1) ? "" : vr.GetString(1);
                    string mUid = vr.GetString(2).Trim();
                    string refNo = vr.GetString(3).Trim();
                    string narr = vr.GetString(4);
                    decimal amt = Convert.ToDecimal(vr.GetValue(5));

                    int resolvedMid = 0;
                    if (!string.IsNullOrEmpty(mUid) && byUid.TryGetValue(mUid, out var mmByU)) resolvedMid = mmByU.MemberId;
                    else if (!string.IsNullOrEmpty(refNo))
                    {
                        var mmByC = byId.Values.FirstOrDefault(x => x.Code.Equals(refNo, StringComparison.OrdinalIgnoreCase));
                        if (mmByC != null) resolvedMid = mmByC.MemberId;
                    }
                    if (resolvedMid <= 0) continue;

                    string bType = "Maintenance";
                    var btMatch = System.Text.RegularExpressions.Regex.Match(narr, @"\[BillType:\s*([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (btMatch.Success) bType = btMatch.Groups[1].Value.Trim();

                    decimal pAmt = amt, iAmt = 0m;
                    var bifMatch = System.Text.RegularExpressions.Regex.Match(narr, @"\[Bifurcation:\s*Principal=([\d\.]+),\s*Interest=([\d\.]+)\]");
                    if (bifMatch.Success)
                    {
                        decimal.TryParse(bifMatch.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out pAmt);
                        decimal.TryParse(bifMatch.Groups[2].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out iAmt);
                    }

                    bool isRev = vType.Contains("Reversal", StringComparison.OrdinalIgnoreCase) || vType.Equals("REV", StringComparison.OrdinalIgnoreCase);
                    voucherEvents.Add((vdt, resolvedMid, bType, pAmt, iAmt, amt, isRev));
                }
            }
            catch { }

            // 3. Load Member Debit/Credit Notes (SocMemberNote)
            var noteEvents = new List<(DateTime Date, int MemberId, string BillType, decimal Amt, bool IsCredit)>();
            try
            {
                using var nc = fConn.CreateCommand();
                nc.CommandText = @"
                    SELECT NoteDate, NoteType, COALESCE(MemberUid, ''), COALESCE(Amount, 0)
                    FROM SocMemberNote
                    WHERE UPPER(COALESCE(Status, '')) != 'DELETED'
                    ORDER BY NoteDate, NoteId;";
                using var nr = nc.ExecuteReader();
                while (nr.Read())
                {
                    DateTime ndt = DateTime.TryParse(nr.IsDBNull(0) ? "" : nr.GetString(0), out var d) ? d : fyStart;
                    string nType = nr.IsDBNull(1) ? "DEBIT" : nr.GetString(1);
                    string mUid = nr.GetString(2).Trim();
                    decimal amt = Convert.ToDecimal(nr.GetValue(3));
                    if (!byUid.TryGetValue(mUid, out var mm)) continue;
                    noteEvents.Add((ndt, mm.MemberId, "Maintenance", amt, nType.Contains("Credit", StringComparison.OrdinalIgnoreCase)));
                }
            }
            catch { }

            // 4. Load all bills chronologically so cumulative arrears can be computed accurately per (MemberId, BillType)
            var rawBills = new List<(int Bid, string Bno, DateTime Bd, int Mid, int Btid, string BtName, string Period, decimal Prin, decimal Intr, decimal Tot, string Status)>();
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
                    rawBills.Add((
                        br.GetInt32(0),
                        br.IsDBNull(1) ? "" : br.GetString(1),
                        bd,
                        br.GetInt32(3),
                        br.IsDBNull(4) ? 0 : br.GetInt32(4),
                        br.GetString(5),
                        br.GetString(6),
                        Convert.ToDecimal(br.GetValue(7)),
                        Convert.ToDecimal(br.GetValue(8)),
                        Convert.ToDecimal(br.GetValue(9)),
                        br.GetString(10)
                    ));
                }
            }

            var processedBills = new List<Dictionary<string, object>>();
            decimal totPrin = 0m, totInt = 0m, totArr = 0m, totArrInt = 0m, totTotalArr = 0m, totGrand = 0m;

            foreach (var grp in rawBills.GroupBy(x => $"{x.Mid}|{x.BtName}", StringComparer.OrdinalIgnoreCase))
            {
                var first = grp.First();
                byId.TryGetValue(first.Mid, out var mm);
                decimal cumPrin = 0m, cumInt = 0m;
                if (mm != null && opMap.TryGetValue($"{mm.MemberUid}|{first.BtName}", out var op))
                {
                    cumPrin = op.Prin;
                    cumInt = op.Int;
                }

                var mVouchers = voucherEvents
                    .Where(v => v.MemberId == first.Mid && v.BillType.Equals(first.BtName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(v => v.Date)
                    .ToList();
                var mNotes = noteEvents
                    .Where(n => n.MemberId == first.Mid && n.BillType.Equals(first.BtName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n.Date)
                    .ToList();
                int vIdx = 0, nIdx = 0;

                foreach (var rb in grp)
                {
                    while (vIdx < mVouchers.Count && mVouchers[vIdx].Date <= rb.Bd)
                    {
                        var ve = mVouchers[vIdx++];
                        if (ve.IsReversal)
                        {
                            cumPrin += ve.Amt;
                        }
                        else
                        {
                            if (ve.Int > 0m)
                            {
                                cumInt -= ve.Int;
                                cumPrin -= ve.Prin;
                            }
                            else
                            {
                                decimal rem = ve.Amt;
                                if (cumInt > 0m)
                                {
                                    decimal takeInt = Math.Min(cumInt, rem);
                                    cumInt -= takeInt;
                                    rem -= takeInt;
                                }
                                cumPrin -= rem;
                            }
                        }
                    }

                    while (nIdx < mNotes.Count && mNotes[nIdx].Date <= rb.Bd)
                    {
                        var ne = mNotes[nIdx++];
                        if (ne.IsCredit) cumPrin -= ne.Amt;
                        else cumPrin += ne.Amt;
                    }

                    decimal arrears = cumPrin;
                    decimal arrearsInt = Math.Max(0m, cumInt);
                    decimal totalArrears = arrears + arrearsInt;
                    decimal netTotalBill = rb.Tot + totalArrears;

                    cumPrin += rb.Prin;
                    cumInt += rb.Intr;

                    if (rb.Bd < bFrom || rb.Bd > bTo) continue;
                    if (billTypeId.HasValue && billTypeId.Value > 0 && rb.Btid != billTypeId.Value) continue;
                    if (!string.IsNullOrWhiteSpace(fromBillNo) && string.Compare(rb.Bno, fromBillNo.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!string.IsNullOrWhiteSpace(toBillNo) && string.Compare(rb.Bno, toBillNo.Trim(), StringComparison.OrdinalIgnoreCase) > 0) continue;
                    if (!string.IsNullOrWhiteSpace(wing) && !wing.Equals("All", StringComparison.OrdinalIgnoreCase) && !(mm?.Wing ?? "").Equals(wing, StringComparison.OrdinalIgnoreCase)) continue;

                    totPrin += rb.Prin;
                    totInt += rb.Intr;
                    totArr += arrears;
                    totArrInt += arrearsInt;
                    totTotalArr += totalArrears;
                    totGrand += netTotalBill;

                    processedBills.Add(new Dictionary<string, object>
                    {
                        ["billId"] = rb.Bid,
                        ["billNo"] = rb.Bno,
                        ["date"] = rb.Bd.ToString("dd-MM-yyyy"),
                        ["unit"] = mm?.FlatDisplay ?? "",
                        ["memberName"] = mm?.Name ?? "",
                        ["billType"] = rb.BtName,
                        ["area"] = mm?.AreaSqFt ?? 0m,
                        ["gstNo"] = mm?.GstNo ?? "",
                        ["period"] = rb.Period,
                        ["heads"] = billItemsMap.TryGetValue(rb.Bid, out var hm) ? hm : new Dictionary<string, decimal>(),
                        ["totalExempt"] = rb.Prin,
                        ["totalTaxable"] = 0m,
                        ["cgst"] = 0m,
                        ["sgst"] = 0m,
                        ["totalGst"] = 0m,
                        ["principal"] = rb.Prin,
                        ["interest"] = rb.Intr,
                        ["arrears"] = arrears,
                        ["arrearsInt"] = arrearsInt,
                        ["totalArrears"] = totalArrears,
                        ["totalBill"] = netTotalBill,
                        ["status"] = rb.Status
                    });
                }
            }

            processedBills = processedBills
                .OrderBy(b => DateTime.TryParseExact(b["date"]?.ToString(), "dd-MM-yyyy", null, System.Globalization.DateTimeStyles.None, out var d) ? d : fyStart)
                .ThenBy(b => Convert.ToInt32(b["billId"]))
                .ToList();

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
                    totalArrears = totArr,
                    totalArrearsInt = totArrInt,
                    totalNetArrears = totTotalArr,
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
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime rFrom = fromDate ?? fyStart;
            DateTime rTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_RCPTREG");

            var receipts = new List<Dictionary<string, object>>();
            decimal grandTotal = 0m, totCash = 0m, totCheque = 0m, totNeft = 0m, totUpi = 0m;
            int sr = 1;

            var vhColsRr = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pc = fConn.CreateCommand())
            {
                pc.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var pr = pc.ExecuteReader();
                while (pr.Read()) vhColsRr.Add(pr.GetString(1));
            }
            string rrBankExpr = vhColsRr.Contains("BankName") ? "COALESCE(vh.BankName, '')" : "''";

            using (var vc = fConn.CreateCommand())
            {
                vc.CommandText = $@"
                    SELECT vh.VoucherId, vh.VoucherNo, vh.VoucherDate,
                           COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, 'Cash in Hand'),
                           COALESCE(vh.TotalAmount, 0), COALESCE(d.InstrumentNo, ''), COALESCE(d.InstrumentDate, ''),
                           {rrBankExpr}, COALESCE(d.MemberUid, ''), COALESCE(vh.ReferenceNo, ''), COALESCE(vh.Narration, '')
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                    LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                    WHERE vh.VoucherType IN ('MemberReceipt', 'Receipt')
                      AND UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                    ORDER BY vh.VoucherDate, vh.VoucherId;";
                using var r = vc.ExecuteReader();
                while (r.Read())
                {
                    if (!DateTime.TryParse(r.IsDBNull(2) ? "" : r.GetString(2), out var vd)) vd = fyStart;
                    if (vd < rFrom || vd > rTo) continue;

                    string cbCode = r.GetString(3);
                    string cbName = r.GetString(4);
                    string chq = r.GetString(6);
                    string chqDt = r.GetString(7);
                    string bName = r.GetString(8);
                    string mUid = r.GetString(9).Trim();
                    string refNo = r.GetString(10).Trim();
                    string narr = r.GetString(11);

                    string mode = !string.IsNullOrWhiteSpace(chq) ? "Cheque" : (cbName.IndexOf("cash", StringComparison.OrdinalIgnoreCase) >= 0 ? "Cash" : "NEFT");
                    if (!string.IsNullOrWhiteSpace(paymentMode) && !paymentMode.Equals("All", StringComparison.OrdinalIgnoreCase) && !mode.Equals(paymentMode, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(bankName) && bName.IndexOf(bankName, StringComparison.OrdinalIgnoreCase) < 0 && cbName.IndexOf(bankName, StringComparison.OrdinalIgnoreCase) < 0) continue;

                    MemberMeta? mm = null;
                    if (!string.IsNullOrEmpty(mUid)) byUid.TryGetValue(mUid, out mm);
                    if (mm == null && !string.IsNullOrEmpty(refNo))
                        mm = byId.Values.FirstOrDefault(x => x.Code.Equals(refNo, StringComparison.OrdinalIgnoreCase));

                    string flatDisp = mm?.FlatDisplay ?? "";
                    string nameDisp = mm?.Name ?? "";
                    if (!string.IsNullOrWhiteSpace(wing) && !wing.Equals("All", StringComparison.OrdinalIgnoreCase) && !(mm?.Wing ?? "").Equals(wing, StringComparison.OrdinalIgnoreCase)) continue;

                    decimal amt = Convert.ToDecimal(r.GetValue(5));
                    grandTotal += amt;
                    if (mode == "Cash") totCash += amt;
                    else if (mode == "Cheque") totCheque += amt;
                    else totNeft += amt;

                    receipts.Add(new Dictionary<string, object>
                    {
                        ["srNo"] = sr++,
                        ["voucherId"] = r.GetInt32(0),
                        ["receiptNo"] = r.IsDBNull(1) ? "" : r.GetString(1),
                        ["date"] = vd.ToString("dd/MM/yyyy"),
                        ["flatNo"] = flatDisp,
                        ["name"] = nameDisp,
                        ["cashBank"] = string.IsNullOrWhiteSpace(cbName) ? "Cash in Hand" : cbName,
                        ["cashBankCode"] = cbCode,
                        ["cashBankName"] = cbName,
                        ["chqNo"] = !string.IsNullOrWhiteSpace(chq) ? chq : mode,
                        ["chqDate"] = DateTime.TryParse(chqDt, out var cd) ? cd.ToString("dd/MM/yyyy") : chqDt,
                        ["bankName"] = bName,
                        ["amount"] = amt,
                        ["mode"] = mode,
                        ["narration"] = narr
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
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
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

        public static object GetMemberNoteSingle(
            int societyId, string? fyCode, bool isCredit,
            string? fromNoteNo, string? toNoteNo, string? fromMember, string? toMember,
            DateTime? fromDate, DateTime? toDate)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime nFrom = fromDate ?? fyStart;
            DateTime nTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, isCredit ? "RPT_CN_SINGLE" : "RPT_DN_SINGLE");

            var noteCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pc = fConn.CreateCommand())
            {
                pc.CommandText = "PRAGMA table_info(SocMemberNote);";
                using var pr = pc.ExecuteReader();
                while (pr.Read()) noteCols.Add(pr.GetString(1));
            }
            string selDue = noteCols.Contains("DueDate") ? "COALESCE(DueDate, '')" : "''";
            string selPer = noteCols.Contains("Period") ? "COALESCE(Period, '')" : "''";
            string selBt = noteCols.Contains("BillType") ? "COALESCE(BillType, 'Maintenance')" : "'Maintenance'";
            string selP2 = noteCols.Contains("Particular2") ? "COALESCE(Particular2, '')" : "''";
            string selItems = noteCols.Contains("ItemsJson") ? "COALESCE(ItemsJson, '')" : "''";
            string selStatus = noteCols.Contains("Status") ? "COALESCE(Status, 'POSTED')" : "'POSTED'";

            var notes = new List<object>();
            using (var cmd = fConn.CreateCommand())
            {
                cmd.CommandText = $@"
                    SELECT NoteId, NoteNo, NoteDate, NoteType, COALESCE(MemberUid, ''), COALESCE(Amount, 0),
                           COALESCE(Reason, ''), {selDue}, {selPer}, {selBt}, {selP2}, {selItems}, {selStatus}
                    FROM SocMemberNote
                    WHERE UPPER(NoteType) LIKE @nt || '%' AND UPPER({selStatus}) != 'DELETED'
                    ORDER BY NoteDate DESC, NoteId DESC;";
                cmd.Parameters.AddWithValue("@nt", isCredit ? "CREDIT" : "DEBIT");
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    DateTime nd = DateTime.TryParse(r.IsDBNull(2) ? "" : r.GetString(2), out var d) ? d : fyStart;
                    if (nd < nFrom || nd > nTo) continue;

                    string noteNo = r.IsDBNull(1) ? "" : r.GetString(1);
                    if (!string.IsNullOrWhiteSpace(fromNoteNo) && noteNo.IndexOf(fromNoteNo.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!string.IsNullOrWhiteSpace(toNoteNo) && string.Compare(noteNo, toNoteNo.Trim(), StringComparison.OrdinalIgnoreCase) > 0) continue;

                    string mUid = r.GetString(4).Trim();
                    byUid.TryGetValue(mUid, out var mm);
                    string mCode = mm?.Code ?? "";
                    string mName = mm?.Name ?? "";
                    if (!string.IsNullOrWhiteSpace(fromMember) &&
                        !mCode.Equals(fromMember.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        mName.IndexOf(fromMember.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    decimal amt = Convert.ToDecimal(r.GetValue(5));
                    string reason = r.GetString(6);
                    string itemsJson = r.GetString(11);
                    var itemsList = new List<object>();
                    if (!string.IsNullOrWhiteSpace(itemsJson))
                    {
                        try
                        {
                            var parsed = System.Text.Json.JsonSerializer.Deserialize<List<MemberNoteItemModel>>(itemsJson);
                            if (parsed != null)
                            {
                                int sr = 1;
                                foreach (var it in parsed)
                                {
                                    itemsList.Add(new
                                    {
                                        srNo = sr++,
                                        accountCode = it.AccountCode ?? "",
                                        accountHead = it.AccountName ?? "",
                                        particulars = string.IsNullOrWhiteSpace(it.AccountName) ? reason : $"{it.AccountCode} - {it.AccountName}",
                                        narration = reason,
                                        amount = it.Amount
                                    });
                                }
                            }
                        }
                        catch { }
                    }
                    if (itemsList.Count == 0)
                    {
                        itemsList.Add(new
                        {
                            srNo = 1,
                            accountCode = "",
                            accountHead = reason,
                            particulars = string.IsNullOrWhiteSpace(reason) ? (isCredit ? "Credit Note" : "Debit Note") : reason,
                            narration = r.GetString(10),
                            amount = amt
                        });
                    }

                    notes.Add(new
                    {
                        note = new
                        {
                            noteId = r.GetInt32(0),
                            noteNo,
                            voucherNo = noteNo,
                            noteDate = nd.ToString("yyyy-MM-dd"),
                            date = nd.ToString("yyyy-MM-dd"),
                            dueDate = r.GetString(7),
                            period = r.GetString(8),
                            billType = r.GetString(9),
                            totalAmount = amt,
                            amount = amt,
                            reason,
                            narration = reason,
                            personName = mName,
                            status = r.GetString(12)
                        },
                        member = new
                        {
                            memberId = mm?.MemberId ?? 0,
                            code = mCode,
                            memberCode = mCode,
                            name = mName,
                            memberName = mName,
                            wing = mm?.Wing ?? "",
                            flatNo = mm?.FlatNo ?? "",
                            flat = mm?.FlatDisplay ?? ""
                        },
                        items = itemsList
                    });
                }
            }

            return new
            {
                success = true,
                reportKey = isCredit ? "MEMBER_CREDIT_NOTE" : "MEMBER_DEBIT_NOTE",
                society = socMeta,
                fyLabel = resolvedFy,
                notes,
                totalCount = notes.Count
            };
        }

        public static object GetMemberNoteRegister(
            int societyId, string? fyCode, bool isCredit,
            DateTime? fromDate, DateTime? toDate, string? wing, string? fromMember, string? toMember)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime nFrom = fromDate ?? fyStart;
            DateTime nTo = toDate ?? fyEnd;

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, isCredit ? "RPT_CN_REG" : "RPT_DN_REG");

            var noteCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pc = fConn.CreateCommand())
            {
                pc.CommandText = "PRAGMA table_info(SocMemberNote);";
                using var pr = pc.ExecuteReader();
                while (pr.Read()) noteCols.Add(pr.GetString(1));
            }
            string selDue = noteCols.Contains("DueDate") ? "COALESCE(DueDate, '')" : "''";
            string selBt = noteCols.Contains("BillType") ? "COALESCE(BillType, 'Maintenance')" : "'Maintenance'";
            string selItems = noteCols.Contains("ItemsJson") ? "COALESCE(ItemsJson, '')" : "''";
            string selStatus = noteCols.Contains("Status") ? "COALESCE(Status, 'POSTED')" : "'POSTED'";

            var list = new List<Dictionary<string, object>>();
            decimal grandTotal = 0m;

            using (var cmd = fConn.CreateCommand())
            {
                cmd.CommandText = $@"
                    SELECT NoteId, NoteNo, NoteDate, COALESCE(MemberUid, ''), COALESCE(Amount, 0),
                           COALESCE(Reason, ''), {selDue}, {selBt}, {selItems}, {selStatus}
                    FROM SocMemberNote
                    WHERE UPPER(NoteType) LIKE @nt || '%' AND UPPER({selStatus}) != 'DELETED'
                    ORDER BY NoteDate DESC, NoteId DESC;";
                cmd.Parameters.AddWithValue("@nt", isCredit ? "CREDIT" : "DEBIT");
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    DateTime nd = DateTime.TryParse(r.IsDBNull(2) ? "" : r.GetString(2), out var d) ? d : fyStart;
                    if (nd < nFrom || nd > nTo) continue;

                    string mUid = r.GetString(3).Trim();
                    byUid.TryGetValue(mUid, out var mm);
                    string mCode = mm?.Code ?? "";
                    string mName = mm?.Name ?? "";
                    string mWing = mm?.Wing ?? "";
                    string mFlat = mm?.FlatNo ?? "";

                    if (!string.IsNullOrWhiteSpace(wing) && !wing.Equals("All", StringComparison.OrdinalIgnoreCase) && !mWing.Equals(wing.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(fromMember) && mName.IndexOf(fromMember.Trim(), StringComparison.OrdinalIgnoreCase) < 0 && mCode.IndexOf(fromMember.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;

                    decimal amt = Convert.ToDecimal(r.GetValue(4));
                    grandTotal += amt;
                    string noteNo = r.IsDBNull(1) ? "" : r.GetString(1);
                    string reason = r.GetString(5);
                    string itemsJson = r.GetString(8);

                    string accHead = r.GetString(7);
                    if (!string.IsNullOrWhiteSpace(itemsJson))
                    {
                        try
                        {
                            var parsed = System.Text.Json.JsonSerializer.Deserialize<List<MemberNoteItemModel>>(itemsJson);
                            if (parsed != null && parsed.Count > 0)
                                accHead = string.Join(", ", parsed.Select(x => x.AccountName).Where(x => !string.IsNullOrWhiteSpace(x)));
                        }
                        catch { }
                    }

                    list.Add(new Dictionary<string, object>
                    {
                        ["noteId"] = r.GetInt32(0),
                        ["noteNo"] = noteNo,
                        ["debitNoteNumber"] = noteNo,
                        ["creditNoteNumber"] = noteNo,
                        ["date"] = nd.ToString("yyyy-MM-dd"),
                        ["noteDate"] = nd.ToString("yyyy-MM-dd"),
                        ["dueDate"] = r.GetString(6),
                        ["memberId"] = mm?.MemberId ?? 0,
                        ["memberCode"] = mCode,
                        ["memberName"] = mName,
                        ["wing"] = mWing,
                        ["flatNo"] = mFlat,
                        ["unit"] = mm?.FlatDisplay ?? "",
                        ["reason"] = reason,
                        ["description"] = reason,
                        ["accountHead"] = accHead,
                        ["amount"] = amt,
                        ["debitAmount"] = isCredit ? 0m : amt,
                        ["creditAmount"] = isCredit ? amt : 0m,
                        ["status"] = r.GetString(9)
                    });
                }
            }

            return new
            {
                success = true,
                reportKey = isCredit ? "MEMBER_CREDIT_NOTE_REGISTER" : "MEMBER_DEBIT_NOTE_REGISTER",
                society = socMeta,
                fyLabel = resolvedFy,
                dateRange = new { from = nFrom.ToString("yyyy-MM-dd"), to = nTo.ToString("yyyy-MM-dd") },
                totalCount = list.Count,
                totalAmount = grandTotal,
                notes = list,
                items = list
            };
        }
    }
}
