// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — DashboardController (SQLite Society Core + FY)
// Real-time Executive KPI, Analytics & Activity Stream API
// Zero fabricated numbers. Zero PostgreSQL dependency.
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/dashboard")]
    [AllowAnonymous]
    public class DashboardController : ControllerBase
    {
        [HttpGet("summary")]
        public IActionResult GetDashboardSummary([FromQuery] int societyId = 1, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);

                string societyCode = "", societyName = "";
                int totalMembers = 0, activeFlats = 0;
                var memberNames = new Dictionary<string, (string Code, string Name)>(StringComparer.OrdinalIgnoreCase);

                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "DASH_SOC"))
                {
                    using (var cmd = socConn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT SocietyCode, SocietyName FROM SocietyInfo LIMIT 1;";
                        using var r = cmd.ExecuteReader();
                        if (r.Read())
                        {
                            societyCode = r.IsDBNull(0) ? "" : r.GetString(0);
                            societyName = r.IsDBNull(1) ? "" : r.GetString(1);
                        }
                    }
                    using (var cmd = socConn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT MemberUid, MemberCode, MemberName FROM SocMember WHERE IsDeleted = 0;";
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                        {
                            var uid = r.GetString(0);
                            var code = r.IsDBNull(1) ? "" : r.GetString(1);
                            var name = r.IsDBNull(2) ? "" : r.GetString(2);
                            memberNames[uid] = (code, name);
                        }
                        totalMembers = memberNames.Count;
                        activeFlats = memberNames.Count;
                    }
                }

                decimal totalBilled = 0m, totalPaid = 0m, totalOutstanding = 0m;
                int overdueCount = 0, totalVouchers = 0;
                decimal totalReceipts = 0m, totalPayments = 0m, bankAndCashBal = 0m;
                var pendingApprovals = new List<object>();

                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "DASH_FY"))
                {
                    using (var cmd = fyConn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT
                                COALESCE(SUM(TotalAmount), 0),
                                COALESCE(SUM(PaidAmount), 0),
                                COALESCE(SUM(MAX(0, TotalAmount - PaidAmount)), 0),
                                COALESCE(SUM(CASE WHEN TotalAmount > PaidAmount THEN 1 ELSE 0 END), 0)
                            FROM SocMemberBill
                            WHERE COALESCE(IsDeleted, 0) = 0
                              AND UPPER(COALESCE(Status, '')) NOT IN ('CANCELLED', 'DELETED');";
                        using var r = cmd.ExecuteReader();
                        if (r.Read())
                        {
                            totalBilled = Convert.ToDecimal(r.GetValue(0));
                            totalPaid = Convert.ToDecimal(r.GetValue(1));
                            totalOutstanding = Convert.ToDecimal(r.GetValue(2));
                            overdueCount = Convert.ToInt32(r.GetValue(3));
                        }
                    }

                    using (var cmd = fyConn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT
                                COUNT(*),
                                COALESCE(SUM(CASE WHEN UPPER(VoucherType) IN ('RV', 'OR', 'MRV', 'RECEIPT', 'OTHERRECEIPT', 'MEMBER_RCP') THEN TotalAmount ELSE 0 END), 0),
                                COALESCE(SUM(CASE WHEN UPPER(VoucherType) IN ('PV', 'PAY', 'PAYMENT') THEN TotalAmount ELSE 0 END), 0)
                            FROM SocVoucherHeader
                            WHERE UPPER(Status) != 'DELETED';";
                        using var r = cmd.ExecuteReader();
                        if (r.Read())
                        {
                            totalVouchers = Convert.ToInt32(r.GetValue(0));
                            totalReceipts = Convert.ToDecimal(r.GetValue(1));
                            totalPayments = Convert.ToDecimal(r.GetValue(2));
                        }
                    }

                    using (var cmd = fyConn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT COALESCE(SUM(vd.DrAmount - vd.CrAmount), 0)
                            FROM SocVoucherDetail vd
                            JOIN SocVoucherHeader vh ON vd.VoucherId = vh.VoucherId
                            JOIN SocAccount a ON vd.AccountId = a.AccountId
                            WHERE UPPER(vh.Status) != 'DELETED'
                              AND (a.IsBankOrCash = 1 OR LOWER(a.AccountName) LIKE '%bank%' OR LOWER(a.AccountName) LIKE '%cash%');";
                        bankAndCashBal = Convert.ToDecimal(cmd.ExecuteScalar() ?? 0m);
                    }

                    using (var cmd = fyConn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT BillId, BillNo, BillDate, DueDate, MemberUid, TotalAmount, PaidAmount
                            FROM SocMemberBill
                            WHERE COALESCE(IsDeleted, 0) = 0
                              AND UPPER(COALESCE(Status, '')) NOT IN ('CANCELLED', 'DELETED')
                              AND TotalAmount > PaidAmount
                            ORDER BY (TotalAmount - PaidAmount) DESC, DueDate ASC
                            LIMIT 6;";
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                        {
                            var bal = Convert.ToDecimal(r.GetValue(5)) - Convert.ToDecimal(r.GetValue(6));
                            var uid = r.IsDBNull(4) ? "" : r.GetString(4);
                            var (mCode, mName) = memberNames.TryGetValue(uid, out var info) ? info : ("", "");
                            var dueStr = r.IsDBNull(3) ? "" : r.GetString(3);
                            int daysOverdue = DateTime.TryParse(dueStr, out var dd) ? Math.Max(0, (DateTime.Today - dd).Days) : 0;

                            pendingApprovals.Add(new
                            {
                                billId = r.GetInt32(0),
                                billNo = r.IsDBNull(1) ? "" : r.GetString(1),
                                billType = "Maintenance",
                                memberCode = mCode,
                                memberName = mName,
                                unit = mCode,
                                amount = bal,
                                daysOverdue
                            });
                        }
                    }
                }

                decimal effectiveReceived = Math.Max(totalPaid, totalReceipts);
                decimal collectionRate = totalBilled > 0 ? Math.Round((effectiveReceived / totalBilled) * 100m, 1) : 0m;

                // Monthly billed & received series for KPI sparklines
                var monthLabels = new[] { "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec", "Jan", "Feb", "Mar" };
                var billedSeries = new decimal[12];
                var receivedSeries = new decimal[12];

                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "DASH_FY_TREND"))
                {
                    using (var cmd = fyConn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT CAST(strftime('%m', BillDate) AS INTEGER) AS M, COALESCE(SUM(TotalAmount), 0)
                            FROM SocMemberBill
                            WHERE COALESCE(IsDeleted, 0) = 0
                              AND UPPER(COALESCE(Status, '')) NOT IN ('CANCELLED', 'DELETED')
                              AND BillDate IS NOT NULL
                            GROUP BY M;";
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                        {
                            int m = r.IsDBNull(0) ? 0 : r.GetInt32(0);
                            if (m >= 1 && m <= 12)
                            {
                                int fyIdx = m >= 4 ? m - 4 : m + 8;
                                billedSeries[fyIdx] = Convert.ToDecimal(r.GetValue(1));
                            }
                        }
                    }

                    using (var cmd = fyConn.CreateCommand())
                    {
                        cmd.CommandText = @"
                            SELECT CAST(strftime('%m', VoucherDate) AS INTEGER) AS M, COALESCE(SUM(TotalAmount), 0)
                            FROM SocVoucherHeader
                            WHERE UPPER(Status) != 'DELETED'
                              AND UPPER(VoucherType) IN ('RV', 'OR', 'MRV', 'RECEIPT', 'OTHERRECEIPT', 'MEMBER_RCP')
                              AND VoucherDate IS NOT NULL
                            GROUP BY M;";
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                        {
                            int m = r.IsDBNull(0) ? 0 : r.GetInt32(0);
                            if (m >= 1 && m <= 12)
                            {
                                int fyIdx = m >= 4 ? m - 4 : m + 8;
                                receivedSeries[fyIdx] = Convert.ToDecimal(r.GetValue(1));
                            }
                        }
                    }
                }

                return Ok(new
                {
                    success = true,
                    societyId,
                    societyCode,
                    societyName,
                    fyCode = resolvedFy,
                    fyLabel = resolvedFy,
                    kpis = new
                    {
                        totalMembers,
                        activeMembers = totalMembers,
                        activeFlats,
                        totalBilled,
                        totalPaid,
                        totalReceived = effectiveReceived,
                        totalOutstanding,
                        overdueCount,
                        pendingActionsCount = overdueCount,
                        collectionRate,
                        totalVouchers,
                        totalExpenses = totalPayments,
                        bankAndCashBalance = bankAndCashBal,
                        bankAndCashBal = bankAndCashBal
                    },
                    analytics = new
                    {
                        labels = monthLabels,
                        billed = billedSeries,
                        received = receivedSeries
                    },
                    pendingApprovals
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }
}
