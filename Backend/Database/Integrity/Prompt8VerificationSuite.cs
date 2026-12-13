using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Restore;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Integrity
{
    public sealed class Prompt8TestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class Prompt8VerificationSuite
    {
        public static List<Prompt8TestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<Prompt8TestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p8_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_R", "Restore Test CHS", "REG-R1");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                // Seed note & attachment
                var attRel = Path.Combine("Attachments", "doc1.txt").Replace('\\', '/');
                var attFull = Path.Combine(dataRoot, "Societies", soc.RelativeFolderPath, "Attachments", "doc1.txt");
                File.WriteAllText(attFull, "Important attachment");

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
                        INSERT INTO SocConfigNote (NoteKey, NoteText) VALUES ('N1', 'Original Text');
                        INSERT INTO AttachmentRef (AttachmentUid, EntityType, EntityId, RelativeFilePath) VALUES ('att1', 'Voucher', 1, @att);";
                    cmd.Parameters.AddWithValue("@att", attRel);
                    cmd.ExecuteNonQuery();
                }

                var opLogs = new OperationalLogService(dataRoot);
                var audit = new AuditLogService(manager, opLogs);
                var bkpEngine = new BackupEngine(manager, opLogs, audit);
                var rstEngine = new RestoreEngine(manager, bkpEngine, opLogs, audit);

                // Create baseline full backup
                var fullBkp = bkpEngine.CreateBackup(new BackupRequest { Type = BackupType.FullSystem, ScheduleMode = BackupScheduleMode.Manual });

                // Mutate DB after backup
                using (var fyConn = manager.OpenConnection(new DatabaseOperationContext
                {
                    Tier = DatabaseTier.FinancialYear,
                    SocietyId = soc.SocietyId,
                    FYCode = "FY_2025_26",
                    OperationType = "MUTATE"
                }))
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.CommandText = "UPDATE SocConfigNote SET NoteText = 'Modified After Backup' WHERE NoteKey = 'N1';";
                    cmd.ExecuteNonQuery();
                }

                // 1. Corrupt package detection
                var corruptZip = Path.Combine(tempBase, "corrupt_backup.zip");
                File.Copy(fullBkp.ZipPath, corruptZip);
                using (var zip = ZipFile.Open(corruptZip, ZipArchiveMode.Update))
                {
                    var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("doc1.txt", StringComparison.OrdinalIgnoreCase));
                    if (entry != null)
                    {
                        using var sw = new StreamWriter(entry.Open());
                        sw.Write("TAMPERED_BYTES_CORRUPT");
                    }
                }
                var corruptPreview = rstEngine.PrepareAndPreviewRestore(new RestoreRequest { PackagePath = corruptZip, Scope = RestoreScope.FullSystem });
                results.Add(new Prompt8TestResult
                {
                    TestName = "1. Corrupt Package Rejection",
                    Status = !corruptPreview.IsValid && !corruptPreview.CanProceed ? "PASS" : "FAIL",
                    Details = $"Rejected={(!corruptPreview.IsValid)}, Errors={corruptPreview.Errors.Count}"
                });

                // 2. Interrupted / Failed Restore must NOT damage active DB
                var previewForFail = rstEngine.PrepareAndPreviewRestore(new RestoreRequest { PackagePath = fullBkp.ZipPath, Scope = RestoreScope.FullSystem });
                var failExec = rstEngine.CommitRestore(previewForFail.SessionId, userConfirmed: true, migrationsRoot, simulateMidFailure: true);
                string textAfterFail = "";
                using (var fyConn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = soc.SocietyId, FYCode = "FY_2025_26", OperationType = "READ" }))
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT NoteText FROM SocConfigNote WHERE NoteKey = 'N1';";
                    textAfterFail = Convert.ToString(cmd.ExecuteScalar()) ?? "";
                }
                results.Add(new Prompt8TestResult
                {
                    TestName = "2. Interrupted Restore Preserves Active DB",
                    Status = !failExec.Success && textAfterFail == "Modified After Backup" ? "PASS" : "FAIL",
                    Details = $"FailedCleanly={!failExec.Success}, ActiveDataIntact={textAfterFail == "Modified After Backup"}"
                });

                // 3. Full Restore (restores 'Original Text')
                var previewOk = rstEngine.PrepareAndPreviewRestore(new RestoreRequest { PackagePath = fullBkp.ZipPath, Scope = RestoreScope.FullSystem });
                var execOk = rstEngine.CommitRestore(previewOk.SessionId, userConfirmed: true, migrationsRoot);
                string textAfterRestore = "";
                using (var fyConn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = soc.SocietyId, FYCode = "FY_2025_26", OperationType = "READ" }))
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT NoteText FROM SocConfigNote WHERE NoteKey = 'N1';";
                    textAfterRestore = Convert.ToString(cmd.ExecuteScalar()) ?? "";
                }
                results.Add(new Prompt8TestResult
                {
                    TestName = "3. Full System Restore & Pre-Restore Backup",
                    Status = execOk.Success && !string.IsNullOrEmpty(execOk.PreRestoreBackupPath) && textAfterRestore == "Original Text" ? "PASS" : "FAIL",
                    Details = $"Success={execOk.Success}, RestoredFiles={execOk.RestoredFilesCount}, VerifiedDBs={execOk.VerifiedFinalDatabases}"
                });

                // 4. Scoped JSON Export & All 4 Conflict Policies
                var jsonSvc = new ScopedJsonTransferService(manager);
                var exported = jsonSvc.ExportConfigNotes(soc.SocietyId, "FY_2025_26");
                exported.Records[0]["NoteText"] = "Incoming Updated Text";

                var rejectRes = jsonSvc.ImportConfigNotes(soc.SocietyId, "FY_2025_26", exported, ConflictPolicy.RejectConflicts);
                var skipRes = jsonSvc.ImportConfigNotes(soc.SocietyId, "FY_2025_26", exported, ConflictPolicy.SkipExisting);
                var addNewRes = jsonSvc.ImportConfigNotes(soc.SocietyId, "FY_2025_26", exported, ConflictPolicy.AddAsNew);
                var interactiveRes = jsonSvc.ImportConfigNotes(soc.SocietyId, "FY_2025_26", exported, ConflictPolicy.InteractiveResolution,
                    new() { ["N1"] = InteractiveChoice.OverwriteWithIncoming });

                results.Add(new Prompt8TestResult
                {
                    TestName = "4. JSON Export/Import & All 4 Conflict Policies",
                    Status = !rejectRes.Success && skipRes.Skipped == 1 && addNewRes.Inserted == 1 && interactiveRes.Updated == 1 ? "PASS" : "FAIL",
                    Details = $"Reject={!rejectRes.Success}, Skip={skipRes.Skipped}, AddAsNew={addNewRes.Inserted}, InteractiveOverwrite={interactiveRes.Updated}"
                });

                // 5. Cross-Computer Portability Validation
                var portVal = new PortabilityValidator();
                var copiedRoot = Path.Combine(tempBase, "TRANSFERRED_PC_DATA");
                manager.ShutdownSafely();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                CopyAll(dataRoot, copiedRoot);

                var validPort = portVal.ValidateTransferredDataRoot(copiedRoot, migrationsRoot);
                File.Delete(Path.Combine(copiedRoot, "Societies", soc.RelativeFolderPath, "Attachments", "doc1.txt"));
                var brokenPort = portVal.ValidateTransferredDataRoot(copiedRoot, migrationsRoot);

                results.Add(new Prompt8TestResult
                {
                    TestName = "5. Cross-Computer Portability Validation",
                    Status = validPort.IsPortableAndValid && validPort.VerifiedAttachments == 1 && !brokenPort.IsPortableAndValid ? "PASS" : "FAIL",
                    Details = $"ValidCopy={validPort.IsPortableAndValid} (Att={validPort.VerifiedAttachments}), MissingAttCaught={!brokenPort.IsPortableAndValid}"
                });
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (Directory.Exists(tempBase)) Directory.Delete(tempBase, recursive: true); } catch { }
            }

            return results;
        }

        private static void CopyAll(string src, string dst)
        {
            foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                if (file.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || file.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                    continue;
                var rel = Path.GetRelativePath(src, file);
                var target = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
    }
}
