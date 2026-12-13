using System;
using System.Collections.Generic;
using System.IO;
using JeevikaERP.Database.FinancialYear;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.SocietyCore;

namespace JeevikaERP.Database.Integrity
{
    public sealed class FyLifecycleTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class FinancialYearLifecycleVerificationSuite
    {
        public static List<FyLifecycleTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<FyLifecycleTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p4_fy_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var socSvc = new SocietyCoreService(manager);
                var fySvc = new FinancialYearLifecycleService(manager);

                var s1 = manager.RegisterAndInitializeSociety("SOC_1", "Alpha CHS", "REG-1");
                var s2 = manager.RegisterAndInitializeSociety("SOC_2", "Beta CHS", "REG-2");

                // 1. Create multiple FYs, verify date validation & duplicate rejection
                var fy1 = manager.CreateFinancialYearDatabase(s1.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);
                var fy2 = manager.CreateFinancialYearDatabase(s1.SocietyId, "2026_27", "2026-2027", "2026-04-01", "2027-03-31", false);
                var s2Fy1 = manager.CreateFinancialYearDatabase(s2.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                bool dupRejected = false;
                try { manager.CreateFinancialYearDatabase(s1.SocietyId, "2025_26", "dup", "2025-04-01", "2026-03-31", false); }
                catch { dupRejected = true; }

                bool badDatesRejected = false;
                try { manager.CreateFinancialYearDatabase(s1.SocietyId, "2027_28", "bad", "2027-04-01", "2026-03-31", false); }
                catch (ArgumentException) { badDatesRejected = true; }

                var st1 = fySvc.GetStatus(s1.SocietyId, "FY_2025_26");
                results.Add(new FyLifecycleTestResult
                {
                    TestName = "1. Multi-Society Multi-FY Creation, Metadata & Guards",
                    Status = !string.IsNullOrEmpty(st1.DatabaseUid) && st1.SchemaVersion >= 2 && dupRejected && badDatesRejected ? "PASS" : "FAIL",
                    Details = $"DbUid={st1.DatabaseUid[..8]}, SchemaV={st1.SchemaVersion}, DupBlocked={dupRejected}, BadDatesBlocked={badDatesRejected}"
                });

                // Seed accounting data in s1/FY_2025_26
                var (_, mUid) = socSvc.CreateMember(s1.SocietyId, new MemberDto { MemberCode = "M001", MemberName = "A. Patel" });
                using (var conn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = s1.SocietyId, FYCode = "FY_2025_26", OperationType = "SEED" }))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature) VALUES ('g1', 'BANK', 'Bank Accounts', 'ASSET');
                        INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature) VALUES ('g2', 'INC', 'Maintenance Income', 'INCOME');
                        INSERT INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName, IsBankOrCash) VALUES ('a1', 1, '1002', 'HDFC Bank', 1);
                        INSERT INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName, IsBankOrCash) VALUES ('a2', 2, '4001', 'Maintenance', 0);
                        INSERT INTO SocVoucherHeader (VoucherUid, VoucherType, VoucherNo, VoucherDate, TotalAmount) VALUES ('v1', 'RECEIPT', 'RCP/0001', '2025-05-01', 5000.00);
                        INSERT INTO SocVoucherDetail (VoucherId, AccountId, MemberUid, DrAmount, CrAmount) VALUES (1, 1, @muid, 5000.00, 0);
                        INSERT INTO SocVoucherDetail (VoucherId, AccountId, MemberUid, DrAmount, CrAmount) VALUES (1, 2, @muid, 0, 5000.00);
                        INSERT INTO SocBillType (BillTypeCode, BillTypeName) VALUES ('MAINT', 'Maintenance');
                        INSERT INTO SocMemberBill (BillUid, BillTypeId, BillNo, BillDate, MemberUid, SubTotal, InterestAmount, TaxAmount, TotalAmount, PaidAmount)
                            VALUES ('b1', 1, 'BIL/0001', '2025-05-01', @muid, 2000.00, 150.00, 0.00, 2150.00, 500.00);
                        INSERT INTO SocOpeningBankReco (AccountId, ChequeNo, ChequeDate, Amount, DrCr, IsCleared)
                            VALUES (1, 'CHQ-888', '2026-03-30', 1200.00, 'DR', 0);";
                    cmd.Parameters.AddWithValue("@muid", mUid);
                    cmd.ExecuteNonQuery();
                }

                // 2. Close, Lock, Write-Protection, Historical Read, Authorized Reopen, Archive
                fySvc.CloseFinancialYear(s1.SocietyId, "FY_2025_26");
                bool closedBlockedWrite = false;
                try { fySvc.EnsureWritableForTransactions(s1.SocietyId, "FY_2025_26"); }
                catch (InvalidOperationException) { closedBlockedWrite = true; }

                // Historical read still works
                var closedStatus = fySvc.GetStatus(s1.SocietyId, "FY_2025_26");

                // Unauthorized reopen blocked
                bool clerkBlocked = false;
                try { fySvc.ReopenFinancialYear(s1.SocietyId, "FY_2025_26", "CLERK"); }
                catch (UnauthorizedAccessException) { clerkBlocked = true; }

                // Admin reopen succeeds, then Lock & Archive
                fySvc.ReopenFinancialYear(s1.SocietyId, "FY_2025_26", "ADMIN");
                bool reopenedWritable = true;
                try { fySvc.EnsureWritableForTransactions(s1.SocietyId, "FY_2025_26"); }
                catch { reopenedWritable = false; }

                fySvc.LockFinancialYear(s1.SocietyId, "FY_2025_26");
                var lockedStatus = fySvc.GetStatus(s1.SocietyId, "FY_2025_26");

                results.Add(new FyLifecycleTestResult
                {
                    TestName = "2. Close, Lock, Historical Read & Authorized Reopen",
                    Status = closedBlockedWrite && closedStatus.IsClosed && clerkBlocked && reopenedWritable && lockedStatus.IsLocked ? "PASS" : "FAIL",
                    Details = $"ClosedWriteBlocked={closedBlockedWrite}, ClerkBlocked={clerkBlocked}, Reopened={reopenedWritable}, Locked={lockedStatus.IsLocked}"
                });

                // 3. Year-End Carry-Forward (No vouchers copied, duplicate blocked, snapshots recorded)
                var cfRes = fySvc.CarryForwardBalances(s1.SocietyId, "FY_2025_26", "FY_2026_27", "ADMIN");
                bool dupCfBlocked = false;
                try { fySvc.CarryForwardBalances(s1.SocietyId, "FY_2025_26", "FY_2026_27", "ADMIN"); }
                catch (InvalidOperationException) { dupCfBlocked = true; }

                int copiedVouchers = -1;
                int batchCount = 0;
                using (var dstConn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = s1.SocietyId, FYCode = "FY_2026_27", OperationType = "VERIFY_CF" }))
                using (var cmd = dstConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT (SELECT COUNT(*) FROM SocVoucherHeader), (SELECT COUNT(*) FROM CarryForwardBatch);";
                    using var r = cmd.ExecuteReader();
                    if (r.Read()) { copiedVouchers = r.GetInt32(0); batchCount = r.GetInt32(1); }
                }

                results.Add(new FyLifecycleTestResult
                {
                    TestName = "3. Year-End Carry-Forward & Duplicate Guard",
                    Status = cfRes.Success && cfRes.LedgersTransferred == 2 && cfRes.MembersTransferred == 1 && cfRes.BankRecoTransferred == 1 && copiedVouchers == 0 && batchCount == 1 && dupCfBlocked ? "PASS" : "FAIL",
                    Details = $"Ledgers={cfRes.LedgersTransferred}, Members={cfRes.MembersTransferred}, Reco={cfRes.BankRecoTransferred}, VouchersCopied={copiedVouchers}, DupBlocked={dupCfBlocked}"
                });

                // 4. Society 2 isolation (zero records from Society 1)
                int s2Accounts = 0;
                using (var s2Conn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = s2.SocietyId, FYCode = "FY_2025_26", OperationType = "ISO_CHECK" }))
                using (var cmd = s2Conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM SocAccount;";
                    s2Accounts = Convert.ToInt32(cmd.ExecuteScalar());
                }
                results.Add(new FyLifecycleTestResult
                {
                    TestName = "4. Multi-Society FY Isolation",
                    Status = s2Accounts == 0 ? "PASS" : "FAIL",
                    Details = $"Society 2 FY_2025_26 account count={s2Accounts}"
                });
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (Directory.Exists(tempBase)) Directory.Delete(tempBase, recursive: true); } catch { }
            }

            return results;
        }
    }
}
