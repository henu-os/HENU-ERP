using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using JeevikaERP.Database.ExportImport;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Storage;

namespace JeevikaERP.Database.Integrity
{
    public sealed class ManagedIoTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    /// <summary>
    /// End-to-end isolated verification of ManagedImportService (CSV/JSON/XLSX),
    /// ManagedExportService (CSV/JSON/XLSX + cross-society guard),
    /// ManagedDocumentArchiveService (PDF + checksum + cross-society guard),
    /// and ModuleRegistry disk consistency. Never touches live data or PostgreSQL.
    /// </summary>
    public static class ManagedIoVerificationSuite
    {
        public static List<ManagedIoTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<ManagedIoTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_io_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            var cfgPath = Path.Combine(tempBase, "storage-config.json");
            Directory.CreateDirectory(tempBase);

            try
            {
                var cfgSvc = new DatabaseConfigurationService(cfgPath);
                cfgSvc.Save(new StorageConfiguration { DataRootPath = dataRoot });
                using var mgr = new DatabaseManager(dataRoot, migrationsRoot, cfgSvc);
                mgr.InitializeSystemDatabase();

                var soc1 = mgr.RegisterAndInitializeSociety("SOC_A", "Alpha CHS", "REG-A");
                var soc2 = mgr.RegisterAndInitializeSociety("SOC_B", "Beta CHS", "REG-B");
                var fy = mgr.CreateFinancialYearDatabase(soc1.SocietyId, "2026_27", "FY 2026-27", "2026-04-01", "2027-03-31", true);

                // 1. ManagedImportService — CSV preview, confirmed import, archive & duplicate ERROR rollback
                var impSvc = new ManagedImportService(mgr);
                var items = new List<Dictionary<string, JsonElement>>
                {
                    JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"FlatNo\":\"A-101\",\"MemName\":\"Rajesh Sharma\",\"ContactNo\":\"9999999999\"}")!,
                    JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"FlatNo\":\"A-102\",\"MemName\":\"Priya Patil\",\"ContactNo\":\"8888888888\"}")!
                };
                var csvB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("FlatNo,MemName,ContactNo\nA-101,Rajesh Sharma,9999999999\nA-102,Priya Patil,8888888888\n"));

                var preview = impSvc.Preview(new ManagedImportRequest
                {
                    SocietyId = soc1.SocietyId, ImportType = "MemberMaster", FileName = "members.csv", Items = items
                });
                var execOk = impSvc.Execute(new ManagedImportRequest
                {
                    SocietyId = soc1.SocietyId, ImportType = "MemberMaster", DuplicateMode = "SKIP",
                    FileName = "members.csv", FileBase64 = csvB64, Confirmed = true, Items = items, RequestedByUserName = "TESTER"
                });
                var dupRollback = impSvc.Execute(new ManagedImportRequest
                {
                    SocietyId = soc1.SocietyId, ImportType = "MemberMaster", DuplicateMode = "ERROR",
                    FileName = "members_dup.csv", FileBase64 = csvB64, Confirmed = true, Items = items, RequestedByUserName = "TESTER"
                });
                var impHist = impSvc.ListHistory(soc1.SocietyId);
                bool impPassed = preview.Success && preview.ValidRows == 2 &&
                                 execOk.Success && execOk.ImportedCount == 2 &&
                                 !string.IsNullOrEmpty(execOk.ArchivedFilePath) && File.Exists(execOk.ArchivedFilePath) &&
                                 !dupRollback.Success && dupRollback.Status == "FAILED" &&
                                 impHist.Count >= 2;
                results.Add(new ManagedIoTestResult
                {
                    TestName = "1. ManagedImportService (Preview, Archive, Dup Rollback & History)",
                    Status = impPassed ? "PASS" : "FAIL",
                    Details = $"PreviewValid={preview.ValidRows}, Imported={execOk.ImportedCount}, Archived={File.Exists(execOk.ArchivedFilePath ?? "")}, DupRolledBack={!dupRollback.Success}, History={impHist.Count}"
                });

                // 2. ManagedExportService — CSV, JSON & real XLSX + non-overwrite + cross-society guard
                var expSvc = new ManagedExportService(mgr);
                var rows = new List<Dictionary<string, object?>>
                {
                    new() { ["Code"] = "A-101", ["Name"] = "Rajesh Sharma", ["Amount"] = 1250.50m },
                    new() { ["Code"] = "A-102", ["Name"] = "Priya Patil", ["Amount"] = 900.00m }
                };
                var expCsv = expSvc.Execute(new ManagedExportRequest { SocietyId = soc1.SocietyId, FYCode = fy.NormalizedFyCode, Module = "MASTERS", Submodule = "Members", Format = "csv", Rows = rows });
                var expJson = expSvc.Execute(new ManagedExportRequest { SocietyId = soc1.SocietyId, FYCode = fy.NormalizedFyCode, Module = "MASTERS", Submodule = "Members", Format = "json", Rows = rows });
                var expXlsx = expSvc.Execute(new ManagedExportRequest { SocietyId = soc1.SocietyId, FYCode = fy.NormalizedFyCode, Module = "MASTERS", Submodule = "Members", Format = "xlsx", Rows = rows });
                var crossSocDownload = expSvc.ReadExportForDownload(soc2.SocietyId, fy.NormalizedFyCode, expCsv.ExportId);
                var sameSocDownload = expSvc.ReadExportForDownload(soc1.SocietyId, fy.NormalizedFyCode, expCsv.ExportId);
                var expHist = expSvc.ListHistory(soc1.SocietyId, fy.NormalizedFyCode);
                bool expPassed = expCsv.Success && expJson.Success && expXlsx.Success &&
                                 File.Exists(expCsv.StoragePath) && File.Exists(expJson.StoragePath) && File.Exists(expXlsx.StoragePath) &&
                                 crossSocDownload == null && sameSocDownload != null && expHist.Count >= 3;
                results.Add(new ManagedIoTestResult
                {
                    TestName = "2. ManagedExportService (CSV/JSON/XLSX, Archive, History & Isolation)",
                    Status = expPassed ? "PASS" : "FAIL",
                    Details = $"CSV={expCsv.Success}, JSON={expJson.Success}, XLSX={expXlsx.Success}, CrossSocBlocked={crossSocDownload == null}, SameSocOk={sameSocDownload != null}, History={expHist.Count}"
                });

                // 3. ManagedDocumentArchiveService — valid PDF, reject non-PDF, checksum & cross-society guard
                var docSvc = new ManagedDocumentArchiveService(mgr);
                var validPdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n%%EOF\n");
                var docOk = docSvc.ArchivePdf(new ArchivePdfRequest
                {
                    SocietyId = soc1.SocietyId, FYCode = fy.NormalizedFyCode,
                    Module = "ACCOUNT_REPORTS", Submodule = "Trial Balance",
                    PdfBase64 = Convert.ToBase64String(validPdfBytes), GeneratedByUserName = "TESTER"
                });
                var docBad = docSvc.ArchivePdf(new ArchivePdfRequest
                {
                    SocietyId = soc1.SocietyId, FYCode = fy.NormalizedFyCode,
                    Module = "ACCOUNT_REPORTS", Submodule = "Trial Balance",
                    PdfBase64 = Convert.ToBase64String(Encoding.ASCII.GetBytes("NOT_A_PDF")), GeneratedByUserName = "TESTER"
                });
                var crossSocDoc = docSvc.ReadDocumentForDownload(soc2.SocietyId, fy.NormalizedFyCode, docOk.DocumentId);
                var sameSocDoc = docSvc.ReadDocumentForDownload(soc1.SocietyId, fy.NormalizedFyCode, docOk.DocumentId);
                var docHist = docSvc.ListHistory(soc1.SocietyId, fy.NormalizedFyCode);
                bool docPassed = docOk.Success && File.Exists(docOk.StoragePath) &&
                                 docOk.StoragePath.Contains(Path.Combine("Reports", "PDF")) &&
                                 !docBad.Success && crossSocDoc == null &&
                                 sameSocDoc != null && sameSocDoc.Value.Bytes.SequenceEqual(validPdfBytes) &&
                                 docHist.Count >= 2;
                results.Add(new ManagedIoTestResult
                {
                    TestName = "3. ManagedDocumentArchiveService (PDF, Reject Bad, Checksum & Isolation)",
                    Status = docPassed ? "PASS" : "FAIL",
                    Details = $"PdfArchived={docOk.Success}, BadRejected={!docBad.Success}, CrossSocBlocked={crossSocDoc == null}, ByteExact={sameSocDoc?.Bytes.SequenceEqual(validPdfBytes) == true}, History={docHist.Count}"
                });

                // 4. Strictly 3-tier SQLite + ModuleRegistry consistency after all I/O
                var consistency = ModuleRegistry.ValidateConsistency(mgr.Paths, soc1.RelativeFolderPath, fy.NormalizedFyCode);
                var sqliteCount = Directory.GetFiles(dataRoot, "*.sqlite", SearchOption.AllDirectories).Length;
                bool archOk = consistency.IsConsistent && sqliteCount == 4; // 1 global + 2 society cores + 1 FY
                results.Add(new ManagedIoTestResult
                {
                    TestName = "4. Registry Consistency & Zero Per-Module SQLite Bloat",
                    Status = archOk ? "PASS" : "FAIL",
                    Details = $"Consistent={consistency.IsConsistent}, Missing={consistency.MissingFolders.Count}, TotalSqliteFiles={sqliteCount} (expected 4)"
                });

                mgr.ShutdownSafely();
            }
            catch (Exception ex)
            {
                results.Add(new ManagedIoTestResult { TestName = "Unhandled Suite Exception", Status = "FAIL", Details = ex.Message });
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
