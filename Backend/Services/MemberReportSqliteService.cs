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

            var byCode = new Dictionary<string, MemberMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in byId.Values)
            {
                if (!string.IsNullOrWhiteSpace(m.Code) && !byCode.ContainsKey(m.Code))
                    byCode[m.Code] = m;
            }

            using (var vc = fConn.CreateCommand())
            {
                vc.CommandText = @"
                    SELECT VoucherId, COALESCE(VoucherNo, ''), COALESCE(VoucherDate, ''),
                           COALESCE(TotalAmount, 0), COALESCE(ReferenceNo, ''),
                           COALESCE(Narration, ''), COALESCE(Status, 'POSTED')
                    FROM SocVoucherHeader
                    WHERE VoucherType IN ('MemberBillTypeTransfer', 'BillTypeTransfer')
                      AND UPPER(COALESCE(Status, 'POSTED')) != 'DELETED'
                    ORDER BY VoucherDate ASC, VoucherId ASC;";
                using var r = vc.ExecuteReader();
                while (r.Read())
                {
                    if (!DateTime.TryParse(r.GetString(2), out var vd)) vd = fyStart;
                    if (vd.Date < tFrom.Date || vd.Date > tTo.Date) continue;

                    string trfNo = r.GetString(1).Trim();
                    decimal amt = Convert.ToDecimal(r.GetValue(3));
                    string refStr = r.GetString(4).Trim();
                    string narr = r.GetString(5).Trim();
                    string status = r.GetString(6).Trim();

                    var parts = refStr.Split('|');
                    string leftBt = parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0]) ? parts[0].Trim() : "Major Repair";
                    string leftType = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1].Trim() : "Dr";
                    string rightBt = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : "Maintenance";
                    string rightType = parts.Length > 3 && !string.IsNullOrWhiteSpace(parts[3]) ? parts[3].Trim() : "Cr";
                    string flatNo = parts.Length > 4 ? parts[4].Trim() : "";
                    string part2 = parts.Length > 5 ? parts[5].Trim() : "";
                    string m1IdStr = parts.Length > 6 ? parts[6].Trim() : "";
                    string m1CodeStr = parts.Length > 8 ? parts[8].Trim() : "";
                    string m2NameStr = parts.Length > 11 ? parts[11].Trim() : "";

                    MemberMeta? mm = null;
                    if (int.TryParse(m1IdStr, out int m1Id) && byId.TryGetValue(m1Id, out var mByI)) mm = mByI;
                    else if (!string.IsNullOrEmpty(m1CodeStr) && byCode.TryGetValue(m1CodeStr, out var mByC)) mm = mByC;

                    string name = mm?.Name ?? m2NameStr;
                    string code = mm?.Code ?? m1CodeStr;
                    string flat = mm?.FlatDisplay ?? flatNo;
                    string mWing = mm?.Wing ?? "";

                    if (!string.IsNullOrWhiteSpace(fromMember) &&
                        name.IndexOf(fromMember, StringComparison.OrdinalIgnoreCase) < 0 &&
                        code.IndexOf(fromMember, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (!string.IsNullOrWhiteSpace(toMember) &&
                        name.IndexOf(toMember, StringComparison.OrdinalIgnoreCase) < 0 &&
                        code.IndexOf(toMember, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (!string.IsNullOrWhiteSpace(wing) && !wing.Equals("All", StringComparison.OrdinalIgnoreCase) &&
                        !mWing.Equals(wing.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        flat.IndexOf(wing.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    grandTotal += amt;

                    transfers.Add(new Dictionary<string, object>
                    {
                        ["srNo"] = sr++,
                        ["voucherId"] = r.GetInt32(0),
                        ["trfNo"] = trfNo,
                        ["transferNumber"] = trfNo,
                        ["date"] = vd.ToString("yyyy-MM-dd"),
                        ["voucherDate"] = vd.ToString("yyyy-MM-dd"),
                        ["member"] = name,
                        ["memberName"] = name,
                        ["code"] = code,
                        ["memberCode"] = code,
                        ["wing"] = mWing,
                        ["flatNo"] = flat,
                        ["unit"] = flat,
                        ["fromBillType"] = $"{leftBt} ({leftType})",
                        ["toBillType"] = $"{rightBt} ({rightType})",
                        ["amount"] = amt,
                        ["narration"] = !string.IsNullOrEmpty(narr) ? narr : part2,
                        ["status"] = status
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
                transfers,
                items = transfers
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

        // ── 6. MEMBER REVERSAL RECEIPTS / ADJUSTMENTS (SQLite) ────
        public static object GetMemberAdjustment(
            int societyId,
            string? fyCode,
            string? fromVoucherNo,
            string? toVoucherNo,
            string? fromMember,
            string? toMember,
            DateTime? fromDate,
            DateTime? toDate)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime aFrom = fromDate ?? fyStart;
            DateTime aTo = toDate ?? fyEnd;

            var byCode = new Dictionary<string, MemberMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in byId.Values)
            {
                if (!string.IsNullOrWhiteSpace(m.Code) && !byCode.ContainsKey(m.Code))
                    byCode[m.Code] = m;
            }

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_ADJ_SINGLE");

            // Check optional columns on SocVoucherHeader
            var vhCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pc = fConn.CreateCommand())
            {
                pc.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var pr = pc.ExecuteReader();
                while (pr.Read()) vhCols.Add(pr.GetString(1));
            }
            string selRevReason = vhCols.Contains("ReversalReason") ? "COALESCE(vh.ReversalReason, '')" : "''";

            // Preload SocVoucherDetail lines grouped by VoucherId
            var detailsByVid = new Dictionary<int, List<(string AccountHead, decimal Debit, decimal Credit, string MemberUid)>>();
            try
            {
                using var dCmd = fConn.CreateCommand();
                dCmd.CommandText = @"
                    SELECT d.VoucherId,
                           CASE WHEN COALESCE(a.AccountCode, '') != '' THEN '[' || a.AccountCode || '] ' || COALESCE(a.AccountName, '') ELSE COALESCE(a.AccountName, 'Account') END AS AccHead,
                           COALESCE(d.DrAmount, 0), COALESCE(d.CrAmount, 0), COALESCE(d.MemberUid, '')
                    FROM SocVoucherDetail d
                    LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                    ORDER BY d.VoucherId, d.LineNo;";
                using var dr = dCmd.ExecuteReader();
                while (dr.Read())
                {
                    int vid = dr.GetInt32(0);
                    if (!detailsByVid.TryGetValue(vid, out var list))
                    {
                        list = new List<(string, decimal, decimal, string)>();
                        detailsByVid[vid] = list;
                    }
                    list.Add((
                        dr.IsDBNull(1) ? "" : dr.GetString(1),
                        Convert.ToDecimal(dr.GetValue(2)),
                        Convert.ToDecimal(dr.GetValue(3)),
                        dr.IsDBNull(4) ? "" : dr.GetString(4)
                    ));
                }
            }
            catch { }

            var vouchers = new List<object>();
            using (var cmd = fConn.CreateCommand())
            {
                cmd.CommandText = $@"
                    SELECT vh.VoucherId, COALESCE(vh.VoucherNo, ''), COALESCE(vh.VoucherDate, ''),
                           COALESCE(vh.VoucherType, ''), COALESCE(vh.TotalAmount, 0),
                           COALESCE(vh.ReferenceNo, ''), COALESCE(vh.Narration, ''), {selRevReason},
                           COALESCE(mr.MemberUid, ''), COALESCE(a.AccountName, '')
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocMemberReceipt mr ON mr.ReceiptNo = vh.ReferenceNo
                    LEFT JOIN SocAccount a ON a.AccountId = mr.CashBankAccountId
                    WHERE UPPER(vh.VoucherType) IN ('MEMBERRECEIPTREVERSAL', 'RECEIPTREVERSAL', 'REV', 'ADJUSTMENT', 'BILLTYPETRANSFER')
                      AND UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                    ORDER BY vh.VoucherDate DESC, vh.VoucherId DESC;";

                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    int vid = r.GetInt32(0);
                    string vNo = r.GetString(1).Trim();
                    DateTime vDate = DateTime.TryParse(r.GetString(2), out var dt) ? dt : fyStart;
                    string vType = r.GetString(3).Trim();
                    decimal amt = Convert.ToDecimal(r.GetValue(4));
                    string refNo = r.GetString(5).Trim();
                    string narr = r.GetString(6).Trim();
                    string revReason = r.GetString(7).Trim();
                    string mrMemUid = r.GetString(8).Trim();
                    string cbAccName = r.GetString(9).Trim();

                    if (vDate.Date < aFrom.Date || vDate.Date > aTo.Date) continue;

                    if (!string.IsNullOrWhiteSpace(fromVoucherNo) && !string.IsNullOrWhiteSpace(toVoucherNo))
                    {
                        if (string.Compare(vNo, fromVoucherNo.Trim(), StringComparison.OrdinalIgnoreCase) < 0 ||
                            string.Compare(vNo, toVoucherNo.Trim(), StringComparison.OrdinalIgnoreCase) > 0)
                            continue;
                    }
                    else if (!string.IsNullOrWhiteSpace(fromVoucherNo))
                    {
                        if (vNo.IndexOf(fromVoucherNo.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                    }

                    // Resolve member from SocVoucherDetail MemberUid, SocMemberReceipt MemberUid, or ReferenceNo
                    MemberMeta? mm = null;
                    if (!string.IsNullOrEmpty(mrMemUid) && byUid.TryGetValue(mrMemUid, out var mFromMr))
                        mm = mFromMr;

                    detailsByVid.TryGetValue(vid, out var dLines);
                    if (mm == null && dLines != null && dLines.Count > 0)
                    {
                        var uidLine = dLines.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.MemberUid));
                        if (!string.IsNullOrWhiteSpace(uidLine.MemberUid) && byUid.TryGetValue(uidLine.MemberUid, out var mFromD))
                            mm = mFromD;
                    }
                    if (mm == null && !string.IsNullOrEmpty(refNo) && byCode.TryGetValue(refNo, out var mFromRef))
                        mm = mFromRef;

                    string mCode = mm?.Code ?? "";
                    string mName = mm?.Name ?? "";

                    if (!string.IsNullOrWhiteSpace(fromMember) && !string.IsNullOrWhiteSpace(toMember))
                    {
                        if (string.Compare(mCode, fromMember.Trim(), StringComparison.OrdinalIgnoreCase) < 0 ||
                            string.Compare(mCode, toMember.Trim(), StringComparison.OrdinalIgnoreCase) > 0)
                            continue;
                    }
                    else if (!string.IsNullOrWhiteSpace(fromMember))
                    {
                        var fm = fromMember.Trim();
                        bool match = string.Equals(mCode, fm, StringComparison.OrdinalIgnoreCase) ||
                                     (mm != null && mm.MemberId.ToString() == fm) ||
                                     mName.IndexOf(fm, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!match) continue;
                    }

                    var entries = new List<object>();
                    string sourceHead = "";
                    string destHead = "";
                    if (dLines != null && dLines.Count > 0)
                    {
                        foreach (var dl in dLines)
                        {
                            entries.Add(new { accountHead = dl.AccountHead, debit = dl.Debit, credit = dl.Credit });
                            if (dl.Debit > 0 && string.IsNullOrEmpty(destHead)) destHead = dl.AccountHead;
                            if (dl.Credit > 0 && string.IsNullOrEmpty(sourceHead)) sourceHead = dl.AccountHead;
                        }
                    }
                    else
                    {
                        sourceHead = !string.IsNullOrEmpty(cbAccName) ? cbAccName : "Cash / Bank Account";
                        destHead = "Member Dues (Receivable)";
                        entries.Add(new { accountHead = destHead, debit = amt, credit = 0m });
                        entries.Add(new { accountHead = sourceHead, debit = 0m, credit = amt });
                    }

                    bool isRev = vType.IndexOf("Reversal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 vType.Equals("REV", StringComparison.OrdinalIgnoreCase);

                    vouchers.Add(new
                    {
                        voucherId = vid,
                        voucherNo = vNo,
                        adjustmentNo = vNo,
                        voucherDate = vDate.ToString("yyyy-MM-dd"),
                        date = vDate.ToString("yyyy-MM-dd"),
                        amount = amt,
                        totalAmount = amt,
                        personName = mName,
                        adjType = isRev ? "Receipt Reversal" : vType,
                        type = isRev ? "Receipt Reversal" : vType,
                        refNo,
                        sourceHead = !string.IsNullOrEmpty(sourceHead) ? sourceHead : "Cash / Bank Account",
                        destHead = !string.IsNullOrEmpty(destHead) ? destHead : "Member Dues",
                        narration = !string.IsNullOrEmpty(revReason) ? revReason : (!string.IsNullOrEmpty(narr) ? narr : "Receipt Reversal Voucher"),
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
                        entries
                    });
                }
            }

            return new
            {
                success = true,
                society = socMeta,
                fyLabel = resolvedFy,
                vouchers,
                items = vouchers
            };
        }

        // ── 7. BANK DEPOSIT / PAY-IN LIST (SQLite) ────────────────
        public static object GetMemberBankDepositList(
            int societyId,
            string? fyCode,
            string? bankName,
            DateTime? fromDate,
            DateTime? toDate,
            string? paymentMode,
            string? billType = null)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime dFrom = fromDate ?? fyStart;
            DateTime dTo = toDate ?? fyEnd;

            var byCode = new Dictionary<string, MemberMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in byId.Values)
            {
                if (!string.IsNullOrWhiteSpace(m.Code) && !byCode.ContainsKey(m.Code))
                    byCode[m.Code] = m;
            }

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_BANK_DEP");

            var vhCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pc = fConn.CreateCommand())
            {
                pc.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                using var pr = pc.ExecuteReader();
                while (pr.Read()) vhCols.Add(pr.GetString(1));
            }
            string selBankName = vhCols.Contains("BankName") ? "COALESCE(vh.BankName, '')" : "''";
            string selUserRef = vhCols.Contains("UserRefNo") ? "COALESCE(vh.UserRefNo, '')" : "''";

            var billTypes = new List<string>();
            var seenBt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var btCmd = fConn.CreateCommand();
                btCmd.CommandText = "SELECT BillTypeName FROM SocBillType WHERE COALESCE(IsActive, 1) = 1 ORDER BY BillTypeId ASC;";
                using var btr = btCmd.ExecuteReader();
                while (btr.Read())
                {
                    var bn = btr.IsDBNull(0) ? "" : btr.GetString(0).Trim();
                    if (!string.IsNullOrEmpty(bn) && seenBt.Add(bn)) billTypes.Add(bn);
                }
            }
            catch { }

            var deposits = new List<object>();
            using (var cmd = fConn.CreateCommand())
            {
                cmd.CommandText = $@"
                    SELECT vh.VoucherId,
                           COALESCE(vh.VoucherNo, ''),
                           COALESCE(vh.VoucherDate, ''),
                           COALESCE(a.AccountCode, ''),
                           COALESCE(a.AccountName, 'Cash in Hand'),
                           COALESCE(vh.TotalAmount, 0),
                           COALESCE(d.InstrumentNo, ''),
                           COALESCE(d.InstrumentDate, ''),
                           COALESCE(vh.ReferenceNo, ''),
                           COALESCE(vh.Narration, ''),
                           COALESCE(vh.Status, 'Posted'),
                           COALESCE(d.MemberUid, ''),
                           {selUserRef},
                           {selBankName}
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                    LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                    WHERE vh.VoucherType IN ('MemberReceipt', 'Receipt')
                      AND UPPER(COALESCE(vh.Status, '')) != 'DELETED'
                    ORDER BY vh.VoucherDate DESC, vh.VoucherId DESC;";

                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    DateTime vDate = DateTime.TryParse(r.GetString(2), out var dt) ? dt : fyStart;
                    if (vDate.Date < dFrom.Date || vDate.Date > dTo.Date) continue;

                    string cbCode = r.GetString(3).Trim();
                    string cbName = r.GetString(4).Trim();
                    decimal amt = Convert.ToDecimal(r.GetValue(5));
                    string instNo = r.GetString(6).Trim();
                    string refNo = r.GetString(8).Trim();
                    string narr = r.GetString(9);
                    string status = r.GetString(10).Trim();
                    string memUid = r.GetString(11).Trim();
                    string userRef = r.GetString(12).Trim();
                    string drawnBank = r.GetString(13).Trim();

                    string parsedBillType = "Maintenance";
                    var btMatch = System.Text.RegularExpressions.Regex.Match(narr, @"\[BillType:\s*([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (btMatch.Success) parsedBillType = btMatch.Groups[1].Value.Trim();
                    else if (narr.IndexOf("major repair", StringComparison.OrdinalIgnoreCase) >= 0) parsedBillType = "Major Repair";
                    else if (narr.IndexOf("sinking", StringComparison.OrdinalIgnoreCase) >= 0) parsedBillType = "Sinking Fund";
                    else if (narr.IndexOf("club", StringComparison.OrdinalIgnoreCase) >= 0) parsedBillType = "Club House";
                    if (seenBt.Add(parsedBillType)) billTypes.Add(parsedBillType);

                    if (!string.IsNullOrWhiteSpace(billType) && !billType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!parsedBillType.Equals(billType.Trim(), StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    bool isCash = string.Equals(cbCode, "ASS-1001", StringComparison.OrdinalIgnoreCase) ||
                                  cbName.ToLowerInvariant().Contains("cash in hand") ||
                                  (cbName.ToLowerInvariant().Contains("cash") && !cbName.ToLowerInvariant().Contains("bank"));
                    string mode = isCash ? "Cash" : (!string.IsNullOrWhiteSpace(instNo) ? "Cheque" : "NEFT");

                    if (!string.IsNullOrWhiteSpace(paymentMode))
                    {
                        var pm = paymentMode.Trim();
                        if (!mode.Equals(pm, StringComparison.OrdinalIgnoreCase) &&
                            mode.IndexOf(pm, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                    }

                    string depositAccountLabel = !string.IsNullOrEmpty(cbCode) ? $"[{cbCode}] {cbName}" : cbName;
                    if (!string.IsNullOrWhiteSpace(bankName))
                    {
                        var bn = bankName.Trim();
                        bool bankMatch = depositAccountLabel.IndexOf(bn, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         drawnBank.IndexOf(bn, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!bankMatch) continue;
                    }

                    MemberMeta? mm = null;
                    if (!string.IsNullOrEmpty(memUid) && byUid.TryGetValue(memUid, out var mByU)) mm = mByU;
                    else if (!string.IsNullOrEmpty(refNo) && byCode.TryGetValue(refNo, out var mByC)) mm = mByC;

                    deposits.Add(new
                    {
                        voucherId = r.GetInt32(0),
                        receiptNo = r.GetString(1).Trim(),
                        voucherNo = r.GetString(1).Trim(),
                        depositDate = vDate.ToString("yyyy-MM-dd"),
                        date = vDate.ToString("yyyy-MM-dd"),
                        billType = parsedBillType,
                        member = mm?.Name ?? "",
                        memberName = mm?.Name ?? "",
                        personName = mm?.Name ?? "",
                        flat = mm?.FlatDisplay ?? "",
                        flatNo = mm?.FlatDisplay ?? "",
                        paymentMode = mode,
                        instrument = mode,
                        chequeNo = !string.IsNullOrEmpty(instNo) ? instNo : userRef,
                        instrumentNo = instNo,
                        transactionRef = userRef,
                        bankName = !string.IsNullOrEmpty(drawnBank) ? drawnBank : cbName,
                        drawnOnBank = drawnBank,
                        depositAccount = depositAccountLabel,
                        amount = amt,
                        clearanceStatus = string.IsNullOrEmpty(status) ? "Received" : status,
                        status = string.IsNullOrEmpty(status) ? "Received" : status
                    });
                }
            }

            return new
            {
                success = true,
                society = socMeta,
                fyLabel = resolvedFy,
                billTypes,
                deposits,
                items = deposits
            };
        }

        // ── 8. BALANCE CONFIRMATION LETTER (SQLite) ───────────────
        public static object GetMemberBalanceConfirmation(
            int societyId,
            string? fyCode,
            DateTime? fromDate,
            DateTime? toDate,
            DateTime? asOnDate,
            string? fromMember,
            string? toMember,
            string? wing,
            string? flatNo,
            string? billType)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime pFrom = (fromDate ?? fyStart).Date;
            DateTime pTo = (toDate ?? asOnDate ?? fyEnd).Date;
            if (pTo < pFrom) pTo = pFrom;

            string btFilter = string.IsNullOrWhiteSpace(billType) || billType.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                ? ""
                : billType.Trim();

            var byCode = new Dictionary<string, MemberMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in byId.Values)
            {
                if (!string.IsNullOrWhiteSpace(m.Code) && !byCode.ContainsKey(m.Code))
                    byCode[m.Code] = m;
            }

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_BAL_CONF");

            // 1. Dynamic Bill Types
            var billTypes = new List<string>();
            var seenBt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var btCmd = fConn.CreateCommand();
                btCmd.CommandText = "SELECT BillTypeName FROM SocBillType WHERE COALESCE(IsActive, 1) = 1 ORDER BY BillTypeId ASC;";
                using var btr = btCmd.ExecuteReader();
                while (btr.Read())
                {
                    var bn = btr.IsDBNull(0) ? "" : btr.GetString(0).Trim();
                    if (!string.IsNullOrEmpty(bn) && seenBt.Add(bn)) billTypes.Add(bn);
                }
            }
            catch { }

            // Per-member state: opening + transactions
            var opByUid = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var txByUid = new Dictionary<string, List<(DateTime Date, int Order, string TypeNo, string Particular, decimal Debit, decimal Credit)>>(StringComparer.OrdinalIgnoreCase);

            void AddOpening(string uid, decimal delta)
            {
                if (string.IsNullOrWhiteSpace(uid) || delta == 0m) return;
                opByUid[uid] = opByUid.TryGetValue(uid, out var cur) ? cur + delta : delta;
            }

            void AddTx(string uid, DateTime dt, int order, string typeNo, string particular, decimal debit, decimal credit)
            {
                if (string.IsNullOrWhiteSpace(uid)) return;
                if (!txByUid.TryGetValue(uid, out var list))
                {
                    list = new List<(DateTime, int, string, string, decimal, decimal)>();
                    txByUid[uid] = list;
                }
                list.Add((dt, order, typeNo, particular, debit, credit));
            }

            // 2. Opening Balances (SocMemberOpBalance)
            try
            {
                using var opCmd = fConn.CreateCommand();
                opCmd.CommandText = "SELECT COALESCE(MemberUid, ''), COALESCE(BillType, 'Maintenance'), COALESCE(OpPrincipal, 0), COALESCE(OpInterest, 0) FROM SocMemberOpBalance;";
                using var opr = opCmd.ExecuteReader();
                while (opr.Read())
                {
                    var uid = opr.GetString(0).Trim();
                    var bt = opr.GetString(1).Trim();
                    if (string.IsNullOrEmpty(uid)) continue;
                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    decimal opAmt = Convert.ToDecimal(opr.GetValue(2)) + Convert.ToDecimal(opr.GetValue(3));
                    AddOpening(uid, opAmt);
                }
            }
            catch { }

            // 3. Bills (SocMemberBill)
            try
            {
                var billCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pc = fConn.CreateCommand())
                {
                    pc.CommandText = "PRAGMA table_info(SocMemberBill);";
                    using var pr = pc.ExecuteReader();
                    while (pr.Read()) billCols.Add(pr.GetString(1));
                }
                string selPeriod = billCols.Contains("Period") ? "COALESCE(b.Period, '')" : (billCols.Contains("BillPeriod") ? "COALESCE(b.BillPeriod, '')" : "''");
                string selNarr = billCols.Contains("Narration") ? "COALESCE(b.Narration, '')" : "''";

                using var bCmd = fConn.CreateCommand();
                bCmd.CommandText = $@"
                    SELECT COALESCE(b.MemberUid, ''), COALESCE(b.BillNo, ''), COALESCE(b.BillDate, ''),
                           COALESCE(b.TotalAmount, 0), COALESCE(bt.BillTypeName, 'Maintenance'),
                           {selPeriod}, {selNarr}
                    FROM SocMemberBill b
                    LEFT JOIN SocBillType bt ON bt.BillTypeId = b.BillTypeId
                    WHERE UPPER(COALESCE(b.Status, 'POSTED')) != 'DELETED'
                    ORDER BY b.BillDate ASC, b.BillId ASC;";
                using var br = bCmd.ExecuteReader();
                while (br.Read())
                {
                    var uid = br.GetString(0).Trim();
                    var billNo = br.GetString(1).Trim();
                    DateTime bDate = DateTime.TryParse(br.GetString(2), out var d) ? d.Date : fyStart;
                    decimal amt = Convert.ToDecimal(br.GetValue(3));
                    var bt = br.GetString(4).Trim();
                    var period = br.GetString(5).Trim();
                    var narr = br.GetString(6).Trim();

                    if (string.IsNullOrEmpty(uid) || amt == 0m) continue;
                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (bDate > pTo) continue;

                    if (bDate < pFrom)
                    {
                        AddOpening(uid, amt);
                    }
                    else
                    {
                        string desc = !string.IsNullOrEmpty(period) ? period : (!string.IsNullOrEmpty(narr) ? narr : $"{bt} Bill");
                        AddTx(uid, bDate, 1, billNo, desc, amt, 0m);
                    }
                }
            }
            catch { }

            // 4. Receipts & Reversals (SocVoucherHeader + SocVoucherDetail)
            try
            {
                var vhCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pc = fConn.CreateCommand())
                {
                    pc.CommandText = "PRAGMA table_info(SocVoucherHeader);";
                    using var pr = pc.ExecuteReader();
                    while (pr.Read()) vhCols.Add(pr.GetString(1));
                }
                string selBankName = vhCols.Contains("BankName") ? "COALESCE(vh.BankName, '')" : "''";
                string selUserRef = vhCols.Contains("UserRefNo") ? "COALESCE(vh.UserRefNo, '')" : "''";

                using var vCmd = fConn.CreateCommand();
                vCmd.CommandText = $@"
                    SELECT vh.VoucherDate, COALESCE(vh.VoucherNo, ''), COALESCE(vh.VoucherType, ''),
                           COALESCE(d.MemberUid, ''), COALESCE(vh.ReferenceNo, ''),
                           COALESCE(vh.TotalAmount, 0), COALESCE(vh.Narration, ''),
                           COALESCE(d.InstrumentNo, ''), COALESCE(d.InstrumentDate, ''),
                           COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, ''),
                           {selBankName}, {selUserRef}
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                    LEFT JOIN SocAccount a ON a.AccountId = d.AccountId
                    WHERE vh.VoucherType IN ('MemberReceipt', 'Receipt', 'MemberReceiptReversal', 'ReceiptReversal', 'REV')
                      AND UPPER(COALESCE(vh.Status, 'POSTED')) != 'DELETED'
                    ORDER BY vh.VoucherDate ASC, vh.VoucherId ASC;";
                using var vr = vCmd.ExecuteReader();
                while (vr.Read())
                {
                    DateTime vDate = DateTime.TryParse(vr.GetString(0), out var d) ? d.Date : fyStart;
                    if (vDate > pTo) continue;

                    string vNo = vr.GetString(1).Trim();
                    string vType = vr.GetString(2).Trim();
                    string uid = vr.GetString(3).Trim();
                    string refNo = vr.GetString(4).Trim();
                    decimal amt = Convert.ToDecimal(vr.GetValue(5));
                    string narr = vr.GetString(6).Trim();
                    string instNo = vr.GetString(7).Trim();
                    string instDate = vr.GetString(8).Trim();
                    string accCode = vr.GetString(9).Trim();
                    string accName = vr.GetString(10).Trim();
                    string drawnBank = vr.GetString(11).Trim();
                    string userRef = vr.GetString(12).Trim();

                    if (string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(refNo) && byCode.TryGetValue(refNo, out var mByRef))
                        uid = mByRef.MemberUid;
                    if (string.IsNullOrEmpty(uid) || amt == 0m) continue;

                    string bt = "Maintenance";
                    var btMatch = System.Text.RegularExpressions.Regex.Match(narr, @"\[BillType:\s*([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (btMatch.Success) bt = btMatch.Groups[1].Value.Trim();
                    else if (narr.IndexOf("major repair", StringComparison.OrdinalIgnoreCase) >= 0) bt = "Major Repair";
                    else if (narr.IndexOf("sinking", StringComparison.OrdinalIgnoreCase) >= 0) bt = "Sinking Fund";
                    else if (narr.IndexOf("club", StringComparison.OrdinalIgnoreCase) >= 0) bt = "Club House";

                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;

                    bool isRev = vType.IndexOf("Reversal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 vType.Equals("REV", StringComparison.OrdinalIgnoreCase);

                    if (vDate < pFrom)
                    {
                        AddOpening(uid, isRev ? amt : -amt);
                    }
                    else
                    {
                        var partLines = new List<string>();
                        string instLine = string.Join(" ", new[] { instNo, instDate, drawnBank }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (!string.IsNullOrWhiteSpace(refNo) && !refNo.Equals(byUid.GetValueOrDefault(uid)?.Code, StringComparison.OrdinalIgnoreCase))
                            instLine = string.IsNullOrWhiteSpace(instLine) ? $"Against: {refNo}" : $"{instLine} | Against: {refNo}";
                        else if (!string.IsNullOrWhiteSpace(userRef))
                            instLine = string.IsNullOrWhiteSpace(instLine) ? $"Ref: {userRef}" : $"{instLine} | Ref: {userRef}";

                        if (!string.IsNullOrWhiteSpace(instLine)) partLines.Add(instLine);
                        if (!string.IsNullOrWhiteSpace(accName))
                            partLines.Add(!string.IsNullOrWhiteSpace(accCode) ? $"{accCode} - {accName}" : accName);
                        if (partLines.Count == 0)
                        {
                            var cleanNarr = System.Text.RegularExpressions.Regex.Replace(narr, @"\[(BillType|Bifurcation):[^\]]*\]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim(' ', '|');
                            partLines.Add(!string.IsNullOrWhiteSpace(cleanNarr) ? cleanNarr : (isRev ? "Receipt Reversal" : $"{bt} Receipt"));
                        }

                        AddTx(uid, vDate, isRev ? 3 : 2, vNo, string.Join("\n", partLines), isRev ? amt : 0m, isRev ? 0m : amt);
                    }
                }
            }
            catch { }

            // 5. Debit & Credit Notes (SocMemberNote)
            try
            {
                var noteCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pc = fConn.CreateCommand())
                {
                    pc.CommandText = "PRAGMA table_info(SocMemberNote);";
                    using var pr = pc.ExecuteReader();
                    while (pr.Read()) noteCols.Add(pr.GetString(1));
                }
                string selBt = noteCols.Contains("BillType") ? "COALESCE(BillType, 'Maintenance')" : "'Maintenance'";
                string selStatus = noteCols.Contains("Status") ? "COALESCE(Status, 'POSTED')" : "'POSTED'";

                using var nCmd = fConn.CreateCommand();
                nCmd.CommandText = $@"
                    SELECT COALESCE(MemberUid, ''), COALESCE(NoteNo, ''), COALESCE(NoteDate, ''),
                           COALESCE(NoteType, ''), COALESCE(Amount, 0), COALESCE(Reason, ''), {selBt}
                    FROM SocMemberNote
                    WHERE UPPER({selStatus}) != 'DELETED'
                    ORDER BY NoteDate ASC, NoteId ASC;";
                using var nr = nCmd.ExecuteReader();
                while (nr.Read())
                {
                    var uid = nr.GetString(0).Trim();
                    var noteNo = nr.GetString(1).Trim();
                    DateTime nDate = DateTime.TryParse(nr.GetString(2), out var d) ? d.Date : fyStart;
                    var noteType = nr.GetString(3).Trim();
                    decimal amt = Convert.ToDecimal(nr.GetValue(4));
                    var reason = nr.GetString(5).Trim();
                    var bt = nr.GetString(6).Trim();

                    if (string.IsNullOrEmpty(uid) || amt == 0m) continue;
                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (nDate > pTo) continue;

                    bool isCredit = noteType.StartsWith("CREDIT", StringComparison.OrdinalIgnoreCase);
                    if (nDate < pFrom)
                    {
                        AddOpening(uid, isCredit ? -amt : amt);
                    }
                    else
                    {
                        string desc = !string.IsNullOrEmpty(reason) ? reason : (isCredit ? "Credit Note" : "Debit Note");
                        AddTx(uid, nDate, 4, noteNo, desc, isCredit ? 0m : amt, isCredit ? amt : 0m);
                    }
                }
            }
            catch { }

            // 6. Build per-member confirmation letters
            var letters = new List<object>();
            var orderedMembers = byId.Values
                .OrderBy(m => m.Wing, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.FlatNo, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Code, StringComparer.OrdinalIgnoreCase);

            foreach (var m in orderedMembers)
            {
                if (!string.IsNullOrWhiteSpace(wing) && !m.Wing.Equals(wing.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrWhiteSpace(flatNo) && m.FlatNo.IndexOf(flatNo.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                if (!string.IsNullOrWhiteSpace(fromMember) && !string.IsNullOrWhiteSpace(toMember))
                {
                    if (string.Compare(m.Code, fromMember.Trim(), StringComparison.OrdinalIgnoreCase) < 0 ||
                        string.Compare(m.Code, toMember.Trim(), StringComparison.OrdinalIgnoreCase) > 0)
                        continue;
                }
                else if (!string.IsNullOrWhiteSpace(fromMember))
                {
                    var fm = fromMember.Trim();
                    bool match = string.Equals(m.Code, fm, StringComparison.OrdinalIgnoreCase) ||
                                 m.MemberId.ToString() == fm ||
                                 m.Name.IndexOf(fm, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!match) continue;
                }

                decimal opening = opByUid.TryGetValue(m.MemberUid, out var opVal) ? opVal : 0m;
                txByUid.TryGetValue(m.MemberUid, out var rawTx);
                rawTx ??= new List<(DateTime, int, string, string, decimal, decimal)>();
                rawTx.Sort((a, b) => a.Date != b.Date ? a.Date.CompareTo(b.Date) : a.Order.CompareTo(b.Order));

                decimal running = opening;
                decimal totDr = 0m;
                decimal totCr = 0m;
                var txOut = new List<object>();
                foreach (var t in rawTx)
                {
                    running += t.Debit - t.Credit;
                    totDr += t.Debit;
                    totCr += t.Credit;
                    txOut.Add(new
                    {
                        date = t.Date.ToString("yyyy-MM-dd"),
                        typeNo = t.TypeNo,
                        particular = t.Particular,
                        debit = t.Debit,
                        credit = t.Credit,
                        balance = running
                    });
                }

                letters.Add(new
                {
                    member = new
                    {
                        memberId = m.MemberId,
                        code = m.Code,
                        memberCode = m.Code,
                        name = m.Name,
                        memberName = m.Name,
                        wing = m.Wing,
                        flatNo = m.FlatNo,
                        flat = m.FlatDisplay
                    },
                    openingBalance = opening,
                    totalDebit = totDr,
                    totalCredit = totCr,
                    closingBalance = running,
                    closingDue = running,
                    transactions = txOut
                });
            }

            return new
            {
                success = true,
                society = socMeta,
                fyLabel = resolvedFy,
                fromDate = pFrom.ToString("yyyy-MM-dd"),
                toDate = pTo.ToString("yyyy-MM-dd"),
                asOnDate = pTo.ToString("yyyy-MM-dd"),
                billType = string.IsNullOrEmpty(btFilter) ? "ALL" : btFilter,
                billTypes,
                letters,
                items = letters
            };
        }

        // ── 9. MEMBER CONTROL ACCOUNT — HEAD-WISE MATRIX (SQLite) ─
        public static object GetMemberControlAccount(
            int societyId,
            string? fyCode,
            int? billTypeId,
            string? billType,
            DateTime? fromDate,
            DateTime? toDate,
            string? fromMember,
            string? toMember)
        {
            if (societyId <= 0) societyId = 1;
            var (socMeta, fyStart, fyEnd, resolvedFy, byId, byUid) = LoadSocietyContext(societyId, fyCode);
            DateTime cFrom = (fromDate ?? fyStart).Date;
            DateTime cTo = (toDate ?? fyEnd).Date;
            if (cTo < cFrom) cTo = cFrom;

            var byCode = new Dictionary<string, MemberMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in byId.Values)
            {
                if (!string.IsNullOrWhiteSpace(m.Code) && !byCode.ContainsKey(m.Code))
                    byCode[m.Code] = m;
            }

            var mgr = SqliteScopeHelper.GetManager();
            using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "RPT_CTRL_ACC");

            // 1. Dynamic Bill Types & Configured Heads (SocBillType + SocBillTypeHead)
            var billTypes = new List<string>();
            var seenBt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var btIdByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            string btFilter = string.IsNullOrWhiteSpace(billType) || billType.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                ? ""
                : billType.Trim();

            try
            {
                using var btCmd = fConn.CreateCommand();
                btCmd.CommandText = "SELECT BillTypeId, BillTypeName FROM SocBillType WHERE COALESCE(IsActive, 1) = 1 ORDER BY BillTypeId ASC;";
                using var btr = btCmd.ExecuteReader();
                while (btr.Read())
                {
                    int btid = btr.IsDBNull(0) ? 0 : btr.GetInt32(0);
                    var bn = btr.IsDBNull(1) ? "" : btr.GetString(1).Trim();
                    if (!string.IsNullOrEmpty(bn) && seenBt.Add(bn)) billTypes.Add(bn);
                    if (!string.IsNullOrEmpty(bn) && btid > 0 && !btIdByName.ContainsKey(bn)) btIdByName[bn] = btid;
                    if (string.IsNullOrEmpty(btFilter) && billTypeId.HasValue && billTypeId.Value > 0 && btid == billTypeId.Value)
                        btFilter = bn;
                }
            }
            catch { }

            // Per-member accumulators
            var openingByUid = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var debitByUid = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var creditByUid = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var interestByUid = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var headsByUid = new Dictionary<string, Dictionary<string, decimal>>(StringComparer.OrdinalIgnoreCase);
            var headsSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var headsList = new List<string>();

            // Preload configured heads from SocBillTypeHead for the selected Bill Type (or all active Bill Types)
            try
            {
                using var bhCmd = fConn.CreateCommand();
                if (!string.IsNullOrEmpty(btFilter) && btIdByName.TryGetValue(btFilter, out int targetBtId))
                {
                    bhCmd.CommandText = @"
                        SELECT COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, '')
                        FROM SocBillTypeHead h
                        LEFT JOIN SocAccount a ON h.AccountId = a.AccountId
                        WHERE h.BillTypeId = @btId
                        ORDER BY h.SrNo, h.HeadId;";
                    bhCmd.Parameters.AddWithValue("@btId", targetBtId);
                }
                else
                {
                    bhCmd.CommandText = @"
                        SELECT COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, '')
                        FROM SocBillTypeHead h
                        INNER JOIN SocBillType bt ON bt.BillTypeId = h.BillTypeId AND COALESCE(bt.IsActive, 1) = 1
                        LEFT JOIN SocAccount a ON h.AccountId = a.AccountId
                        ORDER BY bt.BillTypeId, h.SrNo, h.HeadId;";
                }
                using var bhr = bhCmd.ExecuteReader();
                while (bhr.Read())
                {
                    var hc = bhr.GetString(0).Trim().ToUpperInvariant();
                    var hn = bhr.GetString(1).Trim();
                    var hnl = hn.ToLowerInvariant();
                    if (hc == "INC-1008" || hc == "LIA-1032" || hc == "LIA-1033" ||
                        hnl == "interest" || hnl == "interest from member" ||
                        hnl == "cgst" || hnl == "cgst 9%" ||
                        hnl == "sgst" || hnl == "sgst 9%")
                        continue;
                    if (!string.IsNullOrEmpty(hn) && headsSeen.Add(hn))
                        headsList.Add(hn);
                }
            }
            catch { }

            void AddAmt(Dictionary<string, decimal> dict, string uid, decimal amt)
            {
                if (string.IsNullOrWhiteSpace(uid) || amt == 0m) return;
                dict[uid] = dict.TryGetValue(uid, out var cur) ? cur + amt : amt;
            }

            // 2. Opening Balances (SocMemberOpBalance)
            try
            {
                using var opCmd = fConn.CreateCommand();
                opCmd.CommandText = "SELECT COALESCE(MemberUid, ''), COALESCE(BillType, 'Maintenance'), COALESCE(OpPrincipal, 0), COALESCE(OpInterest, 0) FROM SocMemberOpBalance;";
                using var opr = opCmd.ExecuteReader();
                while (opr.Read())
                {
                    var uid = opr.GetString(0).Trim();
                    var bt = opr.GetString(1).Trim();
                    if (string.IsNullOrEmpty(uid)) continue;
                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    AddAmt(openingByUid, uid, Convert.ToDecimal(opr.GetValue(2)) + Convert.ToDecimal(opr.GetValue(3)));
                }
            }
            catch { }

            // 3. Preload SocMemberBillItem (BillId -> list of (AccountName, Amount))
            var itemsByBillId = new Dictionary<int, List<(string HeadName, decimal Amount)>>();
            try
            {
                using var biCmd = fConn.CreateCommand();
                biCmd.CommandText = "SELECT BillId, COALESCE(AccountName, ''), COALESCE(Amount, 0) FROM SocMemberBillItem;";
                using var bir = biCmd.ExecuteReader();
                while (bir.Read())
                {
                    int bid = bir.GetInt32(0);
                    string hName = bir.GetString(1).Trim();
                    decimal hAmt = Convert.ToDecimal(bir.GetValue(2));
                    if (string.IsNullOrEmpty(hName)) continue;
                    if (!itemsByBillId.TryGetValue(bid, out var list))
                    {
                        list = new List<(string, decimal)>();
                        itemsByBillId[bid] = list;
                    }
                    list.Add((hName, hAmt));
                }
            }
            catch { }

            // 4. Bills (SocMemberBill)
            try
            {
                using var bCmd = fConn.CreateCommand();
                bCmd.CommandText = @"
                    SELECT b.BillId, COALESCE(b.MemberUid, ''), COALESCE(b.BillDate, ''),
                           COALESCE(b.InterestAmount, 0), COALESCE(b.TotalAmount, 0),
                           COALESCE(bt.BillTypeName, 'Maintenance')
                    FROM SocMemberBill b
                    LEFT JOIN SocBillType bt ON bt.BillTypeId = b.BillTypeId
                    WHERE UPPER(COALESCE(b.Status, 'POSTED')) != 'DELETED';";
                using var br = bCmd.ExecuteReader();
                while (br.Read())
                {
                    int bid = br.GetInt32(0);
                    string uid = br.GetString(1).Trim();
                    DateTime bDate = DateTime.TryParse(br.GetString(2), out var d) ? d.Date : fyStart;
                    decimal intAmt = Convert.ToDecimal(br.GetValue(3));
                    decimal totAmt = Convert.ToDecimal(br.GetValue(4));
                    string bt = br.GetString(5).Trim();

                    if (string.IsNullOrEmpty(uid)) continue;
                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (bDate > cTo) continue;

                    if (bDate < cFrom)
                    {
                        AddAmt(openingByUid, uid, totAmt);
                    }
                    else
                    {
                        AddAmt(debitByUid, uid, totAmt);
                        AddAmt(interestByUid, uid, intAmt);
                        if (itemsByBillId.TryGetValue(bid, out var bItems))
                        {
                            if (!headsByUid.TryGetValue(uid, out var hMap))
                            {
                                hMap = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                                headsByUid[uid] = hMap;
                            }
                            foreach (var it in bItems)
                            {
                                if (headsSeen.Add(it.HeadName)) headsList.Add(it.HeadName);
                                hMap[it.HeadName] = hMap.TryGetValue(it.HeadName, out var ex) ? ex + it.Amount : it.Amount;
                            }
                        }
                    }
                }
            }
            catch { }

            // 5. Receipts & Reversals (SocVoucherHeader + SocVoucherDetail)
            try
            {
                using var vCmd = fConn.CreateCommand();
                vCmd.CommandText = @"
                    SELECT vh.VoucherDate, COALESCE(vh.VoucherType, ''),
                           COALESCE(d.MemberUid, ''), COALESCE(vh.ReferenceNo, ''),
                           COALESCE(vh.TotalAmount, 0), COALESCE(vh.Narration, '')
                    FROM SocVoucherHeader vh
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = vh.VoucherId AND d.LineNo = 1
                    WHERE vh.VoucherType IN ('MemberReceipt', 'Receipt', 'MemberReceiptReversal', 'ReceiptReversal', 'REV')
                      AND UPPER(COALESCE(vh.Status, 'POSTED')) != 'DELETED';";
                using var vr = vCmd.ExecuteReader();
                while (vr.Read())
                {
                    DateTime vDate = DateTime.TryParse(vr.GetString(0), out var d) ? d.Date : fyStart;
                    if (vDate > cTo) continue;

                    string vType = vr.GetString(1).Trim();
                    string uid = vr.GetString(2).Trim();
                    string refNo = vr.GetString(3).Trim();
                    decimal amt = Convert.ToDecimal(vr.GetValue(4));
                    string narr = vr.GetString(5).Trim();

                    if (string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(refNo) && byCode.TryGetValue(refNo, out var mByRef))
                        uid = mByRef.MemberUid;
                    if (string.IsNullOrEmpty(uid) || amt == 0m) continue;

                    string bt = "Maintenance";
                    var btMatch = System.Text.RegularExpressions.Regex.Match(narr, @"\[BillType:\s*([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (btMatch.Success) bt = btMatch.Groups[1].Value.Trim();
                    else if (narr.IndexOf("major repair", StringComparison.OrdinalIgnoreCase) >= 0) bt = "Major Repair";
                    else if (narr.IndexOf("sinking", StringComparison.OrdinalIgnoreCase) >= 0) bt = "Sinking Fund";
                    else if (narr.IndexOf("club", StringComparison.OrdinalIgnoreCase) >= 0) bt = "Club House";

                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;

                    bool isRev = vType.IndexOf("Reversal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 vType.Equals("REV", StringComparison.OrdinalIgnoreCase);

                    if (vDate < cFrom)
                    {
                        AddAmt(openingByUid, uid, isRev ? amt : -amt);
                    }
                    else
                    {
                        if (isRev) AddAmt(debitByUid, uid, amt);
                        else AddAmt(creditByUid, uid, amt);
                    }
                }
            }
            catch { }

            // 6. Debit & Credit Notes (SocMemberNote)
            try
            {
                var noteCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var pc = fConn.CreateCommand())
                {
                    pc.CommandText = "PRAGMA table_info(SocMemberNote);";
                    using var pr = pc.ExecuteReader();
                    while (pr.Read()) noteCols.Add(pr.GetString(1));
                }
                string selBt = noteCols.Contains("BillType") ? "COALESCE(BillType, 'Maintenance')" : "'Maintenance'";
                string selStatus = noteCols.Contains("Status") ? "COALESCE(Status, 'POSTED')" : "'POSTED'";

                using var nCmd = fConn.CreateCommand();
                nCmd.CommandText = $@"
                    SELECT COALESCE(MemberUid, ''), COALESCE(NoteDate, ''), COALESCE(NoteType, ''),
                           COALESCE(Amount, 0), {selBt}
                    FROM SocMemberNote
                    WHERE UPPER({selStatus}) != 'DELETED';";
                using var nr = nCmd.ExecuteReader();
                while (nr.Read())
                {
                    string uid = nr.GetString(0).Trim();
                    DateTime nDate = DateTime.TryParse(nr.GetString(1), out var d) ? d.Date : fyStart;
                    string noteType = nr.GetString(2).Trim();
                    decimal amt = Convert.ToDecimal(nr.GetValue(3));
                    string bt = nr.GetString(4).Trim();

                    if (string.IsNullOrEmpty(uid) || amt == 0m) continue;
                    if (!string.IsNullOrEmpty(bt) && seenBt.Add(bt)) billTypes.Add(bt);
                    if (!string.IsNullOrEmpty(btFilter) && !bt.Equals(btFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (nDate > cTo) continue;

                    bool isCredit = noteType.StartsWith("CREDIT", StringComparison.OrdinalIgnoreCase);
                    if (nDate < cFrom)
                    {
                        AddAmt(openingByUid, uid, isCredit ? -amt : amt);
                    }
                    else
                    {
                        if (isCredit) AddAmt(creditByUid, uid, amt);
                        else AddAmt(debitByUid, uid, amt);
                    }
                }
            }
            catch { }

            // 7. Order members & apply Member From / To range
            var orderedMembers = byId.Values
                .OrderBy(m => m.Wing, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.FlatNo, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int startIdx = 0;
            int endIdx = orderedMembers.Count - 1;
            if (!string.IsNullOrWhiteSpace(fromMember))
            {
                var fm = fromMember.Trim();
                int idx = orderedMembers.FindIndex(m => m.Code.Equals(fm, StringComparison.OrdinalIgnoreCase) || m.MemberId.ToString() == fm);
                if (idx >= 0) startIdx = idx;
            }
            if (!string.IsNullOrWhiteSpace(toMember))
            {
                var tm = toMember.Trim();
                int idx = orderedMembers.FindIndex(m => m.Code.Equals(tm, StringComparison.OrdinalIgnoreCase) || m.MemberId.ToString() == tm);
                if (idx >= 0) endIdx = idx;
            }
            if (endIdx < startIdx)
            {
                (startIdx, endIdx) = (endIdx, startIdx);
            }

            var rows = new List<object>();
            var headTotals = headsList.ToDictionary(h => h, _ => 0m, StringComparer.OrdinalIgnoreCase);
            decimal totOpening = 0m, totInterest = 0m, totDebit = 0m, totCredit = 0m, totBalance = 0m;

            for (int i = startIdx; i <= endIdx && i < orderedMembers.Count; i++)
            {
                var m = orderedMembers[i];
                decimal op = openingByUid.TryGetValue(m.MemberUid, out var ov) ? ov : 0m;
                decimal dr = debitByUid.TryGetValue(m.MemberUid, out var dv) ? dv : 0m;
                decimal cr = creditByUid.TryGetValue(m.MemberUid, out var cv) ? cv : 0m;
                decimal intr = interestByUid.TryGetValue(m.MemberUid, out var iv) ? iv : 0m;
                decimal bal = op + dr - cr;

                var hMap = headsByUid.TryGetValue(m.MemberUid, out var hm) ? hm : null;
                var headAmounts = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in headsList)
                {
                    decimal hVal = (hMap != null && hMap.TryGetValue(h, out var v)) ? v : 0m;
                    headAmounts[h] = hVal;
                    headTotals[h] += hVal;
                }

                totOpening += op;
                totInterest += intr;
                totDebit += dr;
                totCredit += cr;
                totBalance += bal;

                rows.Add(new
                {
                    memberId = m.MemberId,
                    memberCode = m.Code,
                    memberName = m.Name,
                    wing = m.Wing,
                    flatNo = m.FlatNo,
                    flat = m.FlatDisplay,
                    opening = op,
                    headAmounts,
                    interest = intr,
                    debit = dr,
                    credit = cr,
                    balance = bal
                });
            }

            return new
            {
                success = true,
                society = socMeta,
                fyLabel = resolvedFy,
                fromDate = cFrom.ToString("yyyy-MM-dd"),
                toDate = cTo.ToString("yyyy-MM-dd"),
                billType = string.IsNullOrEmpty(btFilter) ? "ALL" : btFilter,
                billTypes,
                heads = headsList,
                rows,
                items = rows,
                totals = new
                {
                    opening = totOpening,
                    headAmounts = headTotals,
                    interest = totInterest,
                    debit = totDebit,
                    credit = totCredit,
                    balance = totBalance
                },
                summary = new
                {
                    openingDebtors = totOpening,
                    totalDemandRaised = totDebit,
                    totalCollections = totCredit,
                    closingReceivable = totBalance
                }
            };
        }
    }
}
