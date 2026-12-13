using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Storage;

namespace JeevikaERP.Database.Integrity
{
    public sealed class AttachmentTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class StorageAttachmentVerificationSuite
    {
        public static List<AttachmentTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<AttachmentTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p8_att_test_{Guid.NewGuid():N}");
            var rootA = Path.Combine(tempBase, "HENU_DATA_A");
            var rootB = Path.Combine(tempBase, "HENU_DATA_B");
            var rootC = Path.Combine(tempBase, "HENU_DATA_C");
            var cfgPath = Path.Combine(tempBase, "storage-config.json");
            Directory.CreateDirectory(tempBase);

            try
            {
                var cfgSvc = new DatabaseConfigurationService(cfgPath);
                cfgSvc.Save(new StorageConfiguration { DataRootPath = rootA });

                using var manager = new DatabaseManager(rootA, migrationsRoot, cfgSvc);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_ATT", "Attachment CHS", "REG-ATT");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                var attSvc = new AttachmentManagerService(manager);

                // 1. Upload, Duplicate Filename Collision, Duplicate Content Detection, Download, Disallowed Type
                var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.4 sample receipt pdf content");
                var a1 = attSvc.UploadAttachment(new AttachmentUploadRequest
                {
                    SocietyId = soc.SocietyId,
                    FYCode = "FY_2025_26",
                    OriginalFileName = "receipt.pdf",
                    Content = pdfBytes
                });
                var a2 = attSvc.UploadAttachment(new AttachmentUploadRequest
                {
                    SocietyId = soc.SocietyId,
                    FYCode = "FY_2025_26",
                    OriginalFileName = "receipt.pdf", // duplicate filename!
                    Content = pdfBytes                // duplicate content!
                });

                bool disallowedBlocked = false;
                try
                {
                    attSvc.UploadAttachment(new AttachmentUploadRequest
                    {
                        SocietyId = soc.SocietyId,
                        OriginalFileName = "malware.exe",
                        Content = new byte[] { 1, 2, 3 }
                    });
                }
                catch (InvalidOperationException) { disallowedBlocked = true; }

                var downloaded = attSvc.DownloadAttachment(soc.SocietyId, "FY_2025_26", a1.AttachmentUid);
                results.Add(new AttachmentTestResult
                {
                    TestName = "1. Upload, Duplicate Filename/Content, Download & Extension Guard",
                    Status = a1.StoredFileName != a2.StoredFileName && a2.IsDuplicateContent && disallowedBlocked && downloaded.Length == pdfBytes.Length ? "PASS" : "FAIL",
                    Details = $"UniqueStored={a1.StoredFileName != a2.StoredFileName}, DupDetected={a2.IsDuplicateContent}, ExeBlocked={disallowedBlocked}"
                });

                // 2. Replace with version history, Archive, Controlled Delete
                int newVer = attSvc.ReplaceAttachmentWithHistory(soc.SocietyId, "FY_2025_26", a1.AttachmentUid, "receipt_v2.csv", Encoding.UTF8.GetBytes("col1,col2\n1,2"));
                attSvc.SetAttachmentStatus(soc.SocietyId, "FY_2025_26", a2.AttachmentUid, "ARCHIVED");

                // 3. Large dataset (50 attachments) + Missing File Detection
                for (int i = 1; i <= 50; i++)
                {
                    attSvc.UploadAttachment(new AttachmentUploadRequest
                    {
                        SocietyId = soc.SocietyId,
                        FYCode = "FY_2025_26",
                        EntityId = i,
                        OriginalFileName = $"bill_{i:D3}.pdf",
                        Content = Encoding.UTF8.GetBytes($"Bill PDF payload #{i}")
                    });
                }
                var verifyBefore = attSvc.VerifyAllAttachments(soc.SocietyId, "FY_2025_26");

                // Delete one physical file to verify missing detection
                var missingTarget = Path.Combine(rootA, "Societies", soc.RelativeFolderPath, a1.RelativeFilePath.Replace('/', Path.DirectorySeparatorChar));
                // Note: a1 was replaced so check its new path by downloading or deleting one of the 50
                var filesOnDisk = Directory.GetFiles(Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Attachments"), "*bill_001*");
                File.Delete(filesOnDisk[0]);
                var verifyMissing = attSvc.VerifyAllAttachments(soc.SocietyId, "FY_2025_26");

                // Restore deleted file before move test
                File.WriteAllBytes(filesOnDisk[0], Encoding.UTF8.GetBytes("Bill PDF payload #1"));

                results.Add(new AttachmentTestResult
                {
                    TestName = "2. Version History, 50-File Scale & Missing File Detection",
                    Status = newVer == 2 && verifyBefore.MissingFiles == 0 && verifyMissing.MissingFiles == 1 ? "PASS" : "FAIL",
                    Details = $"ReplacedVer={newVer}, ActiveBefore={verifyBefore.TotalActive}, MissingCaught={verifyMissing.MissingFiles}"
                });

                // 4. 11-Step Safe Move, CopyDataRoot & Interrupted Move Preservation
                var locMgr = new StorageLocationManager(cfgSvc);
                long estBytes = locMgr.EstimateRequiredStorage(rootA);
                var copyRes = locMgr.CopyDataRoot(manager, rootB, migrationsRoot);
                var interruptRes = locMgr.MoveDataDirectory(manager, rootC, migrationsRoot, updateConfig: true, simulateInterruption: true);
                bool cfgStillA = string.Equals(cfgSvc.LoadOrCreateDefault().DataRootPath, Path.GetFullPath(rootA), StringComparison.OrdinalIgnoreCase);

                var moveRes = locMgr.MoveDataDirectory(manager, rootC, migrationsRoot);
                bool cfgNowC = string.Equals(cfgSvc.LoadOrCreateDefault().DataRootPath, Path.GetFullPath(rootC), StringComparison.OrdinalIgnoreCase);

                results.Add(new AttachmentTestResult
                {
                    TestName = "3. 11-Step Safe Move, Copy & Interrupted Move Safety",
                    Status = estBytes > 0 && copyRes.Success && !interruptRes.Success && cfgStillA && moveRes.Success && cfgNowC && moveRes.OriginalRetained ? "PASS" : "FAIL",
                    Details = $"EstBytes={estBytes}, CopyOk={copyRes.Success}, InterruptSafe={!interruptRes.Success && cfgStillA}, MoveOk={moveRes.Success}, VerifiedDBs={moveRes.DatabasesVerified}, Err={moveRes.ErrorMessage}"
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
