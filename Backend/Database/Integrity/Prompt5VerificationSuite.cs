using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Migrations;

namespace JeevikaERP.Database.Integrity
{
    public sealed class Prompt5TestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class Prompt5VerificationSuite
    {
        public static List<Prompt5TestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<Prompt5TestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p5_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_P5", "Integrity Test CHS", "REG-P5");
                var fy = manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                // Seed valid member, group, account, balanced voucher, and bill
                var memberUid = Guid.NewGuid().ToString("D");
                using (var socConn = manager.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.Society,
                    SocietyId = soc.SocietyId,
                    OperationType = "SEED"
                }))
                using (var cmd = socConn.CreateCommand())
                {
                    cmd.CommandText = "INSERT INTO SocMember (MemberUid, MemberCode, MemberName) VALUES (@uid, 'M001', 'Test Member');";
                    cmd.Parameters.AddWithValue("@uid", memberUid);
                    cmd.ExecuteNonQuery();
                }

                using (var fyConn = manager.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.FinancialYear,
                    SocietyId = soc.SocietyId,
                    FYCode = "FY_2025_26",
                    OperationType = "SEED"
                }))
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature) VALUES ('g1', 'CASH', 'Cash-in-Hand', 'ASSET');
                        INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature) VALUES ('g2', 'INC', 'Maintenance Income', 'INCOME');
                        INSERT INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName) VALUES ('a1', 1, '1001', 'Main Cash');
                        INSERT INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName) VALUES ('a2', 2, '4001', 'Maintenance Charges');
                        INSERT INTO SocVoucherHeader (VoucherUid, VoucherType, VoucherNo, VoucherDate, TotalAmount) VALUES ('v1', 'RECEIPT', 'R-001', '2025-04-10', 1000.00);
                        INSERT INTO SocVoucherDetail (VoucherId, AccountId, MemberUid, DrAmount, CrAmount) VALUES (1, 1, @muid, 1000.00, 0.00);
                        INSERT INTO SocVoucherDetail (VoucherId, AccountId, MemberUid, DrAmount, CrAmount) VALUES (1, 2, @muid, 0.00, 1000.00);
                        INSERT INTO SocBillType (BillTypeCode, BillTypeName) VALUES ('MAINT', 'Maintenance');
                        INSERT INTO SocMemberBill (BillUid, BillTypeId, BillNo, BillDate, MemberUid, SubTotal, InterestAmount, TaxAmount, TotalAmount, PaidAmount)
                            VALUES ('b1', 1, 'B-001', '2025-04-01', @muid, 1000.00, 0.00, 0.00, 1000.00, 1000.00);";
                    cmd.Parameters.AddWithValue("@muid", memberUid);
                    cmd.ExecuteNonQuery();
                }

                var engine = new IntegrityDiagnosticsEngine();

                // 1. Valid database passes
                var r1 = engine.RunFullDiagnostics(manager, soc.SocietyId, "FY_2025_26");
                results.Add(new Prompt5TestResult
                {
                    TestName = "1. Valid 3-Tier Database Diagnostics",
                    Status = r1.IsHealthy && r1.Issues.Any(i => i.Severity == DiagnosticSeverity.Information) ? "PASS" : "FAIL",
                    Details = $"IsHealthy={r1.IsHealthy}, Checks={r1.ChecksExecuted}"
                });

                // 2. Invalid relationship (orphan MemberUid) + Missing Attachment + Accounting discrepancy (unbalanced voucher)
                // Also verify posted voucher is NEVER auto-modified!
                using (var fyConn = manager.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.FinancialYear,
                    SocietyId = soc.SocietyId,
                    FYCode = "FY_2025_26",
                    OperationType = "INJECT_TEST_DEFECTS"
                }))
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocMemberBill (BillUid, BillTypeId, BillNo, BillDate, MemberUid, SubTotal, InterestAmount, TaxAmount, TotalAmount, PaidAmount)
                            VALUES ('b2', 1, 'B-002', '2025-04-02', 'MISSING_MEMBER_UID', 500.00, 0.00, 0.00, 500.00, 0.00);
                        INSERT INTO AttachmentRef (AttachmentUid, EntityType, EntityId, RelativeFilePath)
                            VALUES ('att1', 'Voucher', 1, 'Attachments/non_existent.pdf');
                        INSERT INTO SocVoucherHeader (VoucherUid, VoucherType, VoucherNo, VoucherDate, TotalAmount)
                            VALUES ('v2', 'JV', 'JV-001', '2025-04-15', 500.00);
                        INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount)
                            VALUES (2, 1, 500.00, 0.00);";
                    cmd.ExecuteNonQuery();
                }

                var r2 = engine.RunFullDiagnostics(manager, soc.SocietyId, "FY_2025_26");
                bool hasOrphan = r2.Issues.Any(i => i.Code == "ORPHAN_MEMBER_UID" && i.Severity == DiagnosticSeverity.Error);
                bool hasMissingAtt = r2.Issues.Any(i => i.Code == "MISSING_ATTACHMENT_FILE" && i.Severity == DiagnosticSeverity.Warning);
                bool hasUnbalanced = r2.Issues.Any(i => i.Code == "VOUCHER_UNBALANCED" && i.Severity == DiagnosticSeverity.Critical);

                // Verify posted voucher v2 was NOT auto-modified
                decimal v2Dr = 0;
                using (var fyConn = manager.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.FinancialYear,
                    SocietyId = soc.SocietyId,
                    FYCode = "FY_2025_26",
                    OperationType = "VERIFY_NO_AUTOMOD"
                }))
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SUM(CrAmount) FROM SocVoucherDetail WHERE VoucherId = 2;";
                    v2Dr = Convert.ToDecimal(cmd.ExecuteScalar());
                }

                results.Add(new Prompt5TestResult
                {
                    TestName = "2. Invalid Relationship, Attachment & Accounting Discrepancy Detection",
                    Status = hasOrphan && hasMissingAtt && hasUnbalanced && v2Dr == 0m ? "PASS" : "FAIL",
                    Details = $"Orphan={hasOrphan}, MissingAtt={hasMissingAtt}, Unbalanced={hasUnbalanced}, PostedRecordsUntouched={v2Dr == 0m}"
                });

                // 3. Migration failure handling + Pre-migration backup + Applied checksum tamper detection
                var customMigDir = Path.Combine(tempBase, "custom_migs");
                var preMigDir = Path.Combine(tempBase, "pre_mig_backups");
                Directory.CreateDirectory(customMigDir);
                var v1Path = Path.Combine(customMigDir, "V1__init.sql");
                File.WriteAllText(v1Path, "CREATE TABLE TestItem (Id INTEGER PRIMARY KEY, Name TEXT);");

                var testDbPath = Path.Combine(tempBase, "mig_test.sqlite");
                var factory = new SqliteConnectionFactory($"Data Source={testDbPath};", allowCreate: true);
                var runner1 = new MigrationRunner(factory, customMigDir, new MigrationOptions { PreMigrationBackupDirectory = preMigDir });
                var res1 = runner1.Execute();

                // Add broken V2 migration
                File.WriteAllText(Path.Combine(customMigDir, "V2__broken.sql"), "CREATE TABLE GoodOne (Id INT); INVALID SQL SYNTAX HERE;");
                var runner2 = new MigrationRunner(factory, customMigDir, new MigrationOptions { PreMigrationBackupDirectory = preMigDir });
                var res2 = runner2.Execute();
                bool failedCleanly = !res2.Success && !string.IsNullOrEmpty(res2.PreMigrationBackupPath) && File.Exists(res2.PreMigrationBackupPath);

                // Remove broken V2 and tamper with V1
                File.Delete(Path.Combine(customMigDir, "V2__broken.sql"));
                File.WriteAllText(v1Path, "CREATE TABLE TestItem (Id INTEGER PRIMARY KEY, Name TEXT, Tampered INT);");
                var runner3 = new MigrationRunner(factory, customMigDir, new MigrationOptions { VerifyAppliedChecksums = true });
                var res3 = runner3.Execute();
                bool blockedTamper = !res3.Success && (res3.ErrorMessage?.Contains("checksum mismatch", StringComparison.OrdinalIgnoreCase) ?? false);

                results.Add(new Prompt5TestResult
                {
                    TestName = "3. Migration Failure Rollback, Pre-Mig Backup & Checksum Verification",
                    Status = res1.Success && failedCleanly && blockedTamper ? "PASS" : "FAIL",
                    Details = $"V1Applied={res1.Success}, V2FailedWithBackup={failedCleanly}, TamperBlocked={blockedTamper}"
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
