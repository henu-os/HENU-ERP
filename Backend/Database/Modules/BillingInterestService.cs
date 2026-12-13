using System;
using JeevikaERP.Database.FinancialYear;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Modules
{
    public sealed class BillingInterestService
    {
        private readonly DatabaseManager _dbManager;
        private readonly FinancialYearLifecycleService _fyLifecycle;

        public BillingInterestService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
            _fyLifecycle = new FinancialYearLifecycleService(_dbManager);
        }

        public int CreateBillSchedule(int societyId, string fyCode, int billTypeId, string cycle, string frequency, string billDate, string dueDate)
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "BILL_SCHEDULE");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocBillScheduleMaster (BillTypeId, BillingCycle, Frequency, BillDate, DueDate)
                VALUES (@bt, @cyc, @frq, @bdt, @ddt);
                SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@bt", billTypeId);
            cmd.Parameters.AddWithValue("@cyc", cycle);
            cmd.Parameters.AddWithValue("@frq", frequency);
            cmd.Parameters.AddWithValue("@bdt", billDate);
            cmd.Parameters.AddWithValue("@ddt", dueDate);
            int id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
            return id;
        }

        public void ConfigureInterestRule(int societyId, string fyCode, string mode, decimal annualRate, int graceDays, string roundingMode)
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "INTEREST_RULE");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                UPDATE SocInterestRule SET IsActive = 0;
                INSERT INTO SocInterestRule (InterestType, CompoundMode, AnnualRate, GraceDays, RoundingMode, IsActive)
                VALUES (@m, @m, @r, @g, @rm, 1);";
            cmd.Parameters.AddWithValue("@m", mode);
            cmd.Parameters.AddWithValue("@r", annualRate);
            cmd.Parameters.AddWithValue("@g", graceDays);
            cmd.Parameters.AddWithValue("@rm", roundingMode);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public void AddZeroInterestExemption(int societyId, string fyCode, string memberUid, string fromDate, string toDate, string reason, string approvalRef, string approvedBy)
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "INTEREST_ZERO_WISE");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocInterestZeroOverride (MemberUid, FromDate, ToDate, Reason, ExemptionApprovalRef, ApprovedBy, IsActive)
                VALUES (@m, @fd, @td, @rsn, @ref, @by, 1);";
            cmd.Parameters.AddWithValue("@m", memberUid);
            cmd.Parameters.AddWithValue("@fd", fromDate);
            cmd.Parameters.AddWithValue("@td", toDate);
            cmd.Parameters.AddWithValue("@rsn", reason);
            cmd.Parameters.AddWithValue("@ref", approvalRef);
            cmd.Parameters.AddWithValue("@by", approvedBy);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        /// <summary>
        /// Reproducible, auditable interest calculation. Respects Zero-Wise exemptions.
        /// Never modifies previously posted bills.
        /// </summary>
        public decimal CalculateAndRecordInterest(int societyId, string fyCode, string memberUid, int? billId, decimal principal, decimal annualRate, int daysOverdue, string asOfDate)
        {
            using var conn = OpenFy(societyId, fyCode, "INTEREST_CALC");

            // Check Zero-Wise exemption
            using (var exCmd = conn.CreateCommand())
            {
                exCmd.CommandText = "SELECT COUNT(*) FROM SocInterestZeroOverride WHERE MemberUid = @m AND IsActive = 1 AND @dt BETWEEN FromDate AND ToDate;";
                exCmd.Parameters.AddWithValue("@m", memberUid);
                exCmd.Parameters.AddWithValue("@dt", asOfDate);
                if (Convert.ToInt32(exCmd.ExecuteScalar()) > 0)
                    return 0m;
            }

            decimal interest = decimal.Round(principal * (annualRate / 100m) * (daysOverdue / 365m), 2, MidpointRounding.AwayFromZero);
            var formula = $"{principal:F2} * ({annualRate:F2}/100) * ({daysOverdue}/365)";

            using var tx = conn.BeginTransaction();
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = @"
                    INSERT INTO SocInterestCalcHistory (CalcUid, MemberUid, BillId, PrincipalAmount, InterestRate, DaysOverdue, CalculatedInterest, CalculationFormula)
                    VALUES (@uid, @m, @bid, @p, @r, @d, @i, @f);";
                ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@m", memberUid);
                ins.Parameters.AddWithValue("@bid", (object?)billId ?? DBNull.Value);
                ins.Parameters.AddWithValue("@p", principal);
                ins.Parameters.AddWithValue("@r", annualRate);
                ins.Parameters.AddWithValue("@d", daysOverdue);
                ins.Parameters.AddWithValue("@i", interest);
                ins.Parameters.AddWithValue("@f", formula);
                ins.ExecuteNonQuery();
            }
            tx.Commit();
            return interest;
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
