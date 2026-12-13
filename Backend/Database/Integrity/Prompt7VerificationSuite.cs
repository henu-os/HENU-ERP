using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Integrity
{
    public sealed class Prompt7TestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class Prompt7VerificationSuite
    {
        public static List<Prompt7TestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<Prompt7TestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p7_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_BKP", "Backup Test CHS", "REG-BKP");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                // Seed a sample attachment & voucher
                var attPath = Path.Combine(dataRoot, "Societies", soc.RelativeFolderPath, "Attachments", "receipt_01.txt");
                File.WriteAllText(attPath, "Receipt attachment bytes");

                var opLogs = new OperationalLogService(dataRoot);
                var audit = new AuditLogService(manager, opLogs);
                var engine = new BackupEngine(manager, opLogs, audit);
                var scheduler = new BackupSchedulerService(manager);

                // 1. Dependency Analysis
                var depReq = new BackupRequest
                {
                    Type = BackupType.SelectedSubmodule,
                    SocietyIds = new() { soc.SocietyId },
                    FinancialYearCodes = new() { "FY_2025_26" },
                    Modules = new() { "Transaction" },
                    Submodules = new() { "Accounting_Vouchers" },
                    IncludeSocietyCore = false
                };
                var depRes = engine.AnalyzeDependencies(depReq);
                bool depsDetected = depRes.RequiredDependencies.Count >= 2 && depRes.EstimatedSizeBytes > 0;
                results.Add(new Prompt7TestResult
                {
                    TestName = "1. Dependency Detection & Size Estimation",
                    Status = depsDetected ? "PASS" : "FAIL",
                    Details = $"RequiredDeps={depRes.RequiredDependencies.Count}, OptionalDeps={depRes.OptionalDependencies.Count}, EstBytes={depRes.EstimatedSizeBytes}"
                });

                // 2. Full System Backup ZIP + Independent Verification
                var fullRes = engine.CreateBackup(new BackupRequest { Type = BackupType.FullSystem, ScheduleMode = BackupScheduleMode.Manual });
                bool hasDocumentedDirs = false;
                if (fullRes.Success && File.Exists(fullRes.ZipPath))
                {
                    using var zip = ZipFile.OpenRead(fullRes.ZipPath);
                    hasDocumentedDirs = zip.Entries.Any(e => e.FullName == "manifest.json") &&
                                        zip.Entries.Any(e => e.FullName == "Export_Metadata/backup_info.json") &&
                                        zip.Entries.Any(e => e.FullName == "checksums/sha256sums.txt") &&
                                        zip.Entries.Any(e => e.FullName.Contains("global.sqlite"));
                }
                results.Add(new Prompt7TestResult
                {
                    TestName = "2. Full System ZIP Backup & SHA-256 Verification",
                    Status = fullRes.Success && fullRes.VerificationStatus == "VERIFIED" && hasDocumentedDirs ? "PASS" : "FAIL",
                    Details = $"Status={fullRes.VerificationStatus}, Size={fullRes.SizeBytes}, DocumentedLayout={hasDocumentedDirs}, Err={fullRes.ErrorDetails}"
                });

                // 3. Selected Submodule Backup + Encrypted Backup
                var subRes = engine.CreateBackup(depReq);
                var encRes = engine.CreateBackup(new BackupRequest
                {
                    Type = BackupType.SelectedFinancialYear,
                    SocietyIds = new() { soc.SocietyId },
                    FinancialYearCodes = new() { "FY_2025_26" },
                    ScheduleMode = BackupScheduleMode.Manual,
                    EncryptWithPassphrase = "BackupSecret#2026"
                });

                bool encDecryptVerified = false;
                if (encRes.Success && File.Exists(encRes.ZipPath))
                {
                    var decZip = Path.Combine(tempBase, "decrypted_bkp.zip");
                    new EncryptionService(dataRoot).DecryptFileAesGcm(encRes.ZipPath, decZip, "BackupSecret#2026");
                    encDecryptVerified = engine.VerifyBackupPackage(decZip).IsValid;
                }

                results.Add(new Prompt7TestResult
                {
                    TestName = "3. Submodule Slice & Encrypted Backup Verification",
                    Status = subRes.Success && encRes.Success && encDecryptVerified ? "PASS" : "FAIL",
                    Details = $"SubmoduleOk={subRes.Success}, EncryptedOk={encRes.Success}, DecryptAndVerify={encDecryptVerified}"
                });

                // 4. Automatic Retention (NEVER deletes manual backups)
                engine.CreateBackup(new BackupRequest { Type = BackupType.ConfigAndLogs, ScheduleMode = BackupScheduleMode.Daily });
                engine.CreateBackup(new BackupRequest { Type = BackupType.ConfigAndLogs, ScheduleMode = BackupScheduleMode.Daily });
                engine.CreateBackup(new BackupRequest { Type = BackupType.ConfigAndLogs, ScheduleMode = BackupScheduleMode.Daily });

                int deletedAuto = scheduler.EnforceAutomaticRetention(keepCount: 1);
                var remaining = engine.ListHistory();
                int manualCount = remaining.Count(h => h.BackupType == "MANUAL");
                int autoCount = remaining.Count(h => h.BackupType == "AUTOMATIC");

                results.Add(new Prompt7TestResult
                {
                    TestName = "4. Unlimited Manual History & Automatic Retention",
                    Status = deletedAuto == 2 && manualCount == 3 && autoCount == 1 ? "PASS" : "FAIL",
                    Details = $"DeletedAuto={deletedAuto}, RemainingManual={manualCount}, RemainingAuto={autoCount}"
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
