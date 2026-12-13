using System;
using System.Collections.Generic;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Modules
{
    public sealed class TrialBalanceRow
    {
        public string AccountCode { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string Nature { get; set; } = string.Empty;
        public decimal DebitBalance { get; set; }
        public decimal CreditBalance { get; set; }
    }

    public sealed class MemberOutstandingRow
    {
        public string MemberUid { get; set; } = string.Empty;
        public string MemberCode { get; set; } = string.Empty;
        public string MemberName { get; set; } = string.Empty;
        public decimal BilledAmount { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal OutstandingAmount { get; set; }
    }

    /// <summary>
    /// Read-only reporting engine for Account Reports, Member Reports, and Additional Reports.
    /// Reads actual persisted POSTED records only; never generates fake sample data.
    /// </summary>
    public sealed class UnifiedReportingService
    {
        private readonly DatabaseManager _dbManager;

        public UnifiedReportingService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        // ── D. ACCOUNT REPORTS ────────────────────────────────────
        public List<TrialBalanceRow> GetTrialBalance(int societyId, string fyCode, string? fromDate = null, string? toDate = null)
        {
            var rows = new List<TrialBalanceRow>();
            using var conn = OpenFy(societyId, fyCode, "RPT_TRIAL_BALANCE");

            var dateFilter = (!string.IsNullOrEmpty(fromDate) && !string.IsNullOrEmpty(toDate))
                ? "AND h.VoucherDate BETWEEN @fd AND @td"
                : "";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                SELECT a.AccountCode, a.AccountName, g.Nature,
                       COALESCE((SELECT SUM(ob.DrAmount) FROM SocOpeningBalance ob WHERE ob.AccountId = a.AccountId AND (ob.MemberUid IS NULL OR ob.MemberUid = '')), 0)
                     + COALESCE((SELECT SUM(vd.DrAmount) FROM SocVoucherDetail vd JOIN SocVoucherHeader h ON h.VoucherId = vd.VoucherId WHERE vd.AccountId = a.AccountId AND h.Status = 'POSTED' {dateFilter}), 0) AS TotalDr,
                       COALESCE((SELECT SUM(ob.CrAmount) FROM SocOpeningBalance ob WHERE ob.AccountId = a.AccountId AND (ob.MemberUid IS NULL OR ob.MemberUid = '')), 0)
                     + COALESCE((SELECT SUM(vd.CrAmount) FROM SocVoucherDetail vd JOIN SocVoucherHeader h ON h.VoucherId = vd.VoucherId WHERE vd.AccountId = a.AccountId AND h.Status = 'POSTED' {dateFilter}), 0) AS TotalCr
                FROM SocAccount a
                JOIN SocGroup g ON g.GroupId = a.GroupId
                WHERE a.IsDeleted = 0
                ORDER BY a.AccountCode;";
            if (!string.IsNullOrEmpty(fromDate) && !string.IsNullOrEmpty(toDate))
            {
                cmd.Parameters.AddWithValue("@fd", fromDate);
                cmd.Parameters.AddWithValue("@td", toDate);
            }

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var net = r.GetDecimal(3) - r.GetDecimal(4);
                if (net == 0m) continue;
                rows.Add(new TrialBalanceRow
                {
                    AccountCode = r.GetString(0),
                    AccountName = r.GetString(1),
                    Nature = r.GetString(2),
                    DebitBalance = net > 0 ? net : 0m,
                    CreditBalance = net < 0 ? Math.Abs(net) : 0m
                });
            }
            return rows;
        }

        public (decimal TotalIncome, decimal TotalExpense, decimal SurplusOrDeficit) GetIncomeAndExpenditure(int societyId, string fyCode)
        {
            var tb = GetTrialBalance(societyId, fyCode);
            decimal inc = 0m, exp = 0m;
            foreach (var r in tb)
            {
                if (r.Nature == "INCOME") inc += r.CreditBalance - r.DebitBalance;
                else if (r.Nature == "EXPENSE") exp += r.DebitBalance - r.CreditBalance;
            }
            return (inc, exp, inc - exp);
        }

        public (decimal TotalAssets, decimal TotalLiabilitiesIncludingSurplus) GetBalanceSheetSummary(int societyId, string fyCode)
        {
            var tb = GetTrialBalance(societyId, fyCode);
            var (_, _, surplus) = GetIncomeAndExpenditure(societyId, fyCode);
            decimal assets = 0m, liab = 0m;
            foreach (var r in tb)
            {
                if (r.Nature == "ASSET") assets += r.DebitBalance - r.CreditBalance;
                else if (r.Nature == "LIABILITY") liab += r.CreditBalance - r.DebitBalance;
            }
            return (assets, liab + surplus);
        }

        // ── E. MEMBER REPORTS (Cross-DB lookup with society-core.sqlite) ──
        public List<MemberOutstandingRow> GetMemberOutstandingReport(int societyId, string fyCode)
        {
            var memberNames = new Dictionary<string, (string Code, string Name)>(StringComparer.OrdinalIgnoreCase);
            using (var socConn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = societyId, OperationType = "RPT_MEM_LOOKUP" }))
            using (var mCmd = socConn.CreateCommand())
            {
                mCmd.CommandText = "SELECT MemberUid, MemberCode, MemberName FROM SocMember WHERE IsDeleted = 0;";
                using var mr = mCmd.ExecuteReader();
                while (mr.Read()) memberNames[mr.GetString(0)] = (mr.GetString(1), mr.GetString(2));
            }

            var list = new List<MemberOutstandingRow>();
            using var fyConn = OpenFy(societyId, fyCode, "RPT_MEM_OUTSTANDING");
            using var cmd = fyConn.CreateCommand();
            cmd.CommandText = @"
                SELECT MemberUid, SUM(TotalAmount) AS Billed, SUM(PaidAmount) AS Paid
                FROM SocMemberBill
                WHERE Status = 'POSTED'
                GROUP BY MemberUid;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var mUid = r.GetString(0);
                var billed = r.GetDecimal(1);
                var paid = r.GetDecimal(2);
                var info = memberNames.TryGetValue(mUid, out var m) ? m : ("UNKNOWN", "Unknown Member");
                list.Add(new MemberOutstandingRow
                {
                    MemberUid = mUid,
                    MemberCode = info.Item1,
                    MemberName = info.Item2,
                    BilledAmount = billed,
                    PaidAmount = paid,
                    OutstandingAmount = billed - paid
                });
            }
            return list;
        }

        // ── F. ADDITIONAL REPORTS (Budget, GST, TDS) ──────────────
        public (decimal TotalBudget, decimal TotalTds, decimal TotalGst) GetAdditionalReportSummary(int societyId, string fyCode)
        {
            using var conn = OpenFy(societyId, fyCode, "RPT_ADDITIONAL");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT
                    COALESCE((SELECT SUM(BudgetAmount) FROM SocBudgetEntry), 0),
                    COALESCE((SELECT SUM(TdsAmount) FROM SocVoucherDetail d JOIN SocVoucherHeader h ON h.VoucherId = d.VoucherId WHERE h.Status = 'POSTED'), 0),
                    COALESCE((SELECT SUM(GstAmount) FROM SocVoucherDetail d JOIN SocVoucherHeader h ON h.VoucherId = d.VoucherId WHERE h.Status = 'POSTED'), 0);";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return (0m, 0m, 0m);
            return (r.GetDecimal(0), r.GetDecimal(1), r.GetDecimal(2));
        }

        private Microsoft.Data.Sqlite.SqliteConnection OpenFy(int societyId, string fyCode, string op) =>
            _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                OperationType = op
            });
    }
}
