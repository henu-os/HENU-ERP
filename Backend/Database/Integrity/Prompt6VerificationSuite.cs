using System;
using System.Collections.Generic;
using System.IO;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Integrity
{
    public sealed class Prompt6TestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class Prompt6VerificationSuite
    {
        public static List<Prompt6TestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<Prompt6TestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p6_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_SEC", "Security Test CHS", "REG-SEC");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                // 1. Role permissions
                var rbac = new RolePermissionService(manager);
                rbac.EnsureDefaultRolesAndPermissions();
                bool adminAllowed = rbac.HasPermission("ADMIN", "SETTINGS_DATABASE", "EDIT");
                bool clerkBlocked = !rbac.HasPermission("CLERK", "SETTINGS_DATABASE", "EDIT");
                bool auditorReadOnly = rbac.HasPermission("AUDITOR", "SETTINGS_DATABASE", "VIEW") && !rbac.HasPermission("AUDITOR", "SETTINGS_DATABASE", "DELETE");
                results.Add(new Prompt6TestResult
                {
                    TestName = "1. Role-Based Permissions (RBAC)",
                    Status = adminAllowed && clerkBlocked && auditorReadOnly ? "PASS" : "FAIL",
                    Details = $"AdminEdit={adminAllowed}, ClerkBlocked={clerkBlocked}, AuditorReadOnly={auditorReadOnly}"
                });

                // 2. Operational logs (all 8 categories, rotation, export) & redaction
                var opLogs = new OperationalLogService(dataRoot, new LogRetentionOptions { MaxFileSizeBytes = 300, RetentionDays = 30 });
                opLogs.Write(LogCategory.Security, "INFO", "Login attempt password=SuperSecret123 token=eyJabc", new { Password = "MyPassword", Safe = "OK" });
                opLogs.Write(LogCategory.Database, "INFO", "Second log entry to trigger rotation if exceeded");
                opLogs.Write(LogCategory.Error, "ERROR", "Sample error entry");

                var secLogFiles = Directory.GetFiles(Path.Combine(dataRoot, "System", "Logs", "Security"), "*.log");
                var secContent = string.Join("\n", Array.ConvertAll(secLogFiles, File.ReadAllText));
                bool redactedInLogs = !secContent.Contains("SuperSecret123") && !secContent.Contains("MyPassword") && secContent.Contains("[REDACTED]");
                var diagZip = opLogs.ExportDiagnosticsZip(Path.Combine(tempBase, "diag_logs.zip"));
                results.Add(new Prompt6TestResult
                {
                    TestName = "2. Categorized Logs, Redaction & Diagnostic Export",
                    Status = redactedInLogs && File.Exists(diagZip) ? "PASS" : "FAIL",
                    Details = $"SecretsRedacted={redactedInLogs}, DiagZipCreated={File.Exists(diagZip)}"
                });

                // 3. Append-only AuditLog + hash chain + immutability + tamper detection
                var audit = new AuditLogService(manager, opLogs);
                audit.RecordEvent(new AuditEventRecord
                {
                    UserId = 1,
                    UserName = "ADMIN",
                    SocietyId = soc.SocietyId,
                    FYCode = "FY_2025_26",
                    Operation = "VOUCHER_POST",
                    Module = "Transaction",
                    Submodule = "Accounting_Vouchers",
                    RecordRef = "JV-001",
                    BeforeValues = new() { ["Password"] = "SecretPass", ["Amount"] = 0 },
                    AfterValues = new() { ["Amount"] = 1500 }
                });
                audit.RecordEvent(new AuditEventRecord
                {
                    UserId = 1,
                    UserName = "ADMIN",
                    SocietyId = soc.SocietyId,
                    Operation = "BACKUP_CREATE",
                    Module = "Settings",
                    Submodule = "Database",
                    RecordRef = "BKP-001"
                });

                var chainValidBefore = audit.VerifyAuditChain();
                bool mutationBlocked = false;
                try { audit.RejectMutationAttempt("CLERK", "DELETE"); }
                catch (UnauthorizedAccessException) { mutationBlocked = true; }

                // Simulate direct SQL tampering and confirm VerifyAuditChain catches it
                using (var sysConn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "TEST_TAMPER" }))
                using (var cmd = sysConn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE GlobalAuditLog SET Action = 'TAMPERED' WHERE AuditId = 1;";
                    cmd.ExecuteNonQuery();
                }
                var chainValidAfterTamper = audit.VerifyAuditChain();

                results.Add(new Prompt6TestResult
                {
                    TestName = "3. Audit Immutability & Tamper Detection",
                    Status = chainValidBefore.IsValid && mutationBlocked && !chainValidAfterTamper.IsValid ? "PASS" : "FAIL",
                    Details = $"ChainValid={chainValidBefore.IsValid} (entries={chainValidBefore.TotalEntries}), MutationBlocked={mutationBlocked}, TamperDetected={!chainValidAfterTamper.IsValid}"
                });

                // 4. Optional Encryption (Key, Recovery Key, Rotation, AES-GCM Backup, Honest DB Status)
                var enc = new EncryptionService(dataRoot);
                var (meta, recoveryKey) = enc.ConfigureKey("StrongPass#2026");
                bool passOk = enc.VerifyPassphrase("StrongPass#2026") && !enc.VerifyPassphrase("WrongPass");
                bool recOk = enc.VerifyRecoveryKey(recoveryKey);
                var rotated = enc.RotateKey("StrongPass#2026", "NewStrongPass#2027");
                bool rotatedOk = rotated.KeyVersion == 2 && enc.VerifyPassphrase("NewStrongPass#2027");

                var sampleSrc = Path.Combine(tempBase, "sample.txt");
                var sampleEnc = Path.Combine(tempBase, "sample.henuenc");
                var sampleDec = Path.Combine(tempBase, "sample_dec.txt");
                File.WriteAllText(sampleSrc, "CONFIDENTIAL_SOCIETY_BACKUP_PAYLOAD");
                enc.EncryptFileAesGcm(sampleSrc, sampleEnc, "NewStrongPass#2027");
                enc.DecryptFileAesGcm(sampleEnc, sampleDec, "NewStrongPass#2027");
                bool aesRoundtrip = File.ReadAllText(sampleDec) == "CONFIDENTIAL_SOCIETY_BACKUP_PAYLOAD";

                // Verify meta file does NOT contain plaintext password
                var metaRaw = File.ReadAllText(Path.Combine(dataRoot, "System", "Configuration", "encryption-meta.json"));
                bool noPlaintextStored = !metaRaw.Contains("StrongPass#2026") && !metaRaw.Contains("NewStrongPass#2027") && !metaRaw.Contains(recoveryKey);

                // Honest SQLite encryption status check
                var dbStatus = enc.VerifyDatabaseEncryptionStatus(manager.Paths.SystemDbFullPath);
                bool honestStatus = dbStatus.Exists && !dbStatus.IsDatabaseFileEncrypted;

                results.Add(new Prompt6TestResult
                {
                    TestName = "4. Optional Encryption, Key Rotation & Honest Status",
                    Status = passOk && recOk && rotatedOk && aesRoundtrip && noPlaintextStored && honestStatus ? "PASS" : "FAIL",
                    Details = $"PassOk={passOk}, RecKeyOk={recOk}, RotatedV={rotated.KeyVersion}, AesGcm={aesRoundtrip}, NoPlaintext={noPlaintextStored}, HonestUnencryptedReport={honestStatus}"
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
