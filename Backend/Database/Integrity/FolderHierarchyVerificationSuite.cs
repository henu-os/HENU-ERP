using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Integrity
{
    public sealed class FolderHierarchyTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    /// <summary>
    /// Isolated 8-scenario verification suite for the canonical ERP folder hierarchy,
    /// automatic Society/FY creation, idempotency, interruption recovery, invalid names,
    /// and existing data preservation. Never touches live data or PostgreSQL.
    /// </summary>
    public static class FolderHierarchyVerificationSuite
    {
        public static List<FolderHierarchyTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<FolderHierarchyTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_hierarchy_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            var cfgPath = Path.Combine(tempBase, "storage-config.json");
            Directory.CreateDirectory(tempBase);

            try
            {
                var cfgSvc = new DatabaseConfigurationService(cfgPath);
                cfgSvc.Save(new StorageConfiguration { DataRootPath = dataRoot });
                var mgr = new DatabaseManager(dataRoot, migrationsRoot, cfgSvc);
                mgr.InitializeSystemDatabase();

                // 1. Creating a new society
                var soc = mgr.RegisterAndInitializeSociety("SUNRISE_01", "Sunrise Co-op Society", "REG-001");
                var socCoreDir = Path.Combine(dataRoot, "Societies", soc.RelativeFolderPath, "Society_Core");
                var socMeta = Path.Combine(socCoreDir, "Metadata", "society-metadata.json");
                bool socOk = Directory.Exists(Path.Combine(socCoreDir, "Database")) &&
                             Directory.Exists(Path.Combine(socCoreDir, "SOCIETY_PROFILE")) &&
                             Directory.Exists(Path.Combine(socCoreDir, "STATUTORY_REGISTERS")) &&
                             File.Exists(socMeta) &&
                             File.ReadAllText(socMeta).Contains("\"schemaVersion\"");
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "1. New Society Automatic Folder & Metadata Creation",
                    Status = socOk ? "PASS" : "FAIL",
                    Details = $"Folder={soc.RelativeFolderPath}, MetaWithSchema={socOk}"
                });

                // 2. Creating a new financial year (full canonical ERP hierarchy + DB + metadata)
                var fy1 = mgr.CreateFinancialYearDatabase(soc.SocietyId, "2026_27", "FY 2026-27", "2026-04-01", "2027-03-31", true);
                var fy1Root = Path.Combine(dataRoot, "Societies", soc.RelativeFolderPath, "Financial_Years", fy1.NormalizedFyCode);
                var requiredTop = new[]
                {
                    "DASHBOARD", "MASTERS", "TRANSACTIONS", "MEMBER_REPORTS", "ACCOUNT_REPORTS",
                    "ADDITIONAL_REPORTS", "UTILITIES", "COMMUNICATION", "BILLING_UTILITIES",
                    "STATUTORY", "ADMIN", "IMPORTS", "EXPORTS", "ATTACHMENTS", "DOCUMENTS",
                    "REPORTS", "LOGS", "METADATA", "Database"
                };
                var sampleSubs = new[]
                {
                    Path.Combine("MASTERS", "MEMBER MASTER"),
                    Path.Combine("MASTERS", "BILL TYPE & NOTES MASTER"),
                    Path.Combine("TRANSACTIONS", "MEMBER NOTES", "MEMBER DEBIT NOTE"),
                    Path.Combine("TRANSACTIONS", "MEMBER NOTES", "MEMBER CREDIT NOTE"),
                    Path.Combine("TRANSACTIONS", "FIXED DEPOSIT", "FD ACCRUED INTEREST"),
                    Path.Combine("MEMBER_REPORTS", "MEMBER LEDGER", "MEMBER REGISTER [DR-CR]"),
                    Path.Combine("MEMBER_REPORTS", "BILL & RECEIPTS REGISTER", "DATA SHEET"),
                    Path.Combine("MEMBER_REPORTS", "NOTE REGISTER", "DEBIT NOTE REGISTER"),
                    Path.Combine("ACCOUNT_REPORTS", "INCOME & EXPENDITURE"),
                    Path.Combine("ADDITIONAL_REPORTS", "VOUCHER CHECK"),
                    Path.Combine("ADDITIONAL_REPORTS", "TRANSFER"),
                    Path.Combine("UTILITIES", "LAST YEAR B-F"),
                    Path.Combine("COMMUNICATION", "MAIL TO MEMBER", "MESSAGE WITH PDF"),
                    Path.Combine("COMMUNICATION", "MAIL TO COMMITTEE", "INCOME & EXPENDITURE"),
                    Path.Combine("COMMUNICATION", "WHATSAPP", "WHATSAPP INBOX"),
                    Path.Combine("COMMUNICATION", "WHATSAPP TO MEMBER", "OUTSTANDING REMINDER"),
                    Path.Combine("COMMUNICATION", "WHATSAPP TO COMMITTEE", "TRIAL BALANCE"),
                    Path.Combine("BILLING_UTILITIES", "OVERDUE INTEREST CALC"),
                    Path.Combine("STATUTORY", "FORM I REGISTER"),
                    Path.Combine("ADMIN", "USER & PASSWORD SETUP"),
                    Path.Combine("ADMIN", "ROLE ACCESS PERMISSIONS")
                };
                var fy1Meta = Path.Combine(fy1Root, "Metadata", "fy-metadata.json");
                bool fy1Ok = requiredTop.All(d => Directory.Exists(Path.Combine(fy1Root, d))) &&
                             sampleSubs.All(s => Directory.Exists(Path.Combine(fy1Root, s))) &&
                             File.Exists(fy1Meta) && File.ReadAllText(fy1Meta).Contains("\"schemaVersion\"");
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "2. New FY Canonical Hierarchy (All 18+ Categories & Readable Submodules)",
                    Status = fy1Ok ? "PASS" : "FAIL",
                    Details = $"FY={fy1.NormalizedFyCode}, AllTopDirsAndReadableSubmodules={fy1Ok}"
                });

                // 3. Creating multiple financial years (zero per-module DB bloat)
                var fy2 = mgr.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "FY 2025-26", "2025-04-01", "2026-03-31", false);
                var sqliteCount = Directory.GetFiles(dataRoot, "*.sqlite", SearchOption.AllDirectories).Length;
                bool multiOk = Directory.Exists(Path.Combine(dataRoot, "Societies", soc.RelativeFolderPath, "Financial_Years", fy2.NormalizedFyCode, "MASTERS")) &&
                               sqliteCount == 4; // 1 global + 1 society-core + 2 FY DBs
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "3. Multiple Financial Years & Strictly 3-Tier SQLite DBs",
                    Status = multiOk ? "PASS" : "FAIL",
                    Details = $"FYs={fy1.NormalizedFyCode},{fy2.NormalizedFyCode}; TotalSqliteFiles={sqliteCount} (expected 4)"
                });

                // Drop a marker file to test data preservation (scenarios 5, 6, 8)
                var markerFile = Path.Combine(fy1Root, "MASTERS", "MEMBER MASTER", "keep_me.txt");
                File.WriteAllText(markerFile, "PRESERVE_ME");

                // 4. Restarting the application
                mgr.ShutdownSafely();
                var mgr2 = new DatabaseManager(dataRoot, migrationsRoot, cfgSvc);
                mgr2.InitializeSystemDatabase();
                var listed = mgr2.Registry.ListSocieties();
                bool restartOk = listed.Count == 1 && listed[0].SocietyCode == "SUNRISE_01";
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "4. Application Restart & Registry Persistence",
                    Status = restartOk ? "PASS" : "FAIL",
                    Details = $"RegisteredSocietiesAfterRestart={listed.Count}"
                });

                // 5. Re-running initialization idempotently (no duplicates, no deletions)
                int beforeDirs = Directory.GetDirectories(fy1Root, "*", SearchOption.AllDirectories).Length;
                mgr2.EnsureExistingSocietyStructure(soc.SocietyId);
                mgr2.EnsureExistingFinancialYearStructure(soc.SocietyId, fy1.NormalizedFyCode);
                int afterDirs = Directory.GetDirectories(fy1Root, "*", SearchOption.AllDirectories).Length;
                bool idemOk = beforeDirs == afterDirs && File.Exists(markerFile) && File.ReadAllText(markerFile) == "PRESERVE_ME";
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "5. Idempotent Re-Initialization (Zero Duplicates)",
                    Status = idemOk ? "PASS" : "FAIL",
                    Details = $"BeforeDirs={beforeDirs}, AfterDirs={afterDirs}, MarkerPreserved={File.Exists(markerFile)}"
                });

                // 6. Recovering from interrupted folder creation
                var deletedSub = Path.Combine(fy1Root, "ACCOUNT_REPORTS", "TRIAL BALANCE");
                Directory.Delete(deletedSub, recursive: true);
                mgr2.EnsureExistingFinancialYearStructure(soc.SocietyId, fy1.NormalizedFyCode);
                bool recoverOk = Directory.Exists(deletedSub) && File.Exists(markerFile);
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "6. Recovery From Interrupted Folder Creation",
                    Status = recoverOk ? "PASS" : "FAIL",
                    Details = $"RecreatedDeletedFolder={Directory.Exists(deletedSub)}, SiblingDataIntact={File.Exists(markerFile)}"
                });

                // 7. Invalid society/FY names & path traversal protection
                bool traversalBlocked = false;
                try { DatabasePathResolver.SanitizeReadableSegment("../evil"); }
                catch (UnauthorizedAccessException) { traversalBlocked = true; }
                var sanitized = DatabasePathResolver.SanitizeReadableSegment("Bad:Name*? (Test)");
                bool badNameOk = traversalBlocked && sanitized == "Bad_Name__ (Test)";
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "7. Invalid Folder Names & Path Traversal Guard",
                    Status = badNameOk ? "PASS" : "FAIL",
                    Details = $"TraversalBlocked={traversalBlocked}, Sanitized='{sanitized}'"
                });

                // 8. Existing society data preservation
                bool preserved = File.Exists(markerFile) && File.ReadAllText(markerFile) == "PRESERVE_ME" &&
                                 File.Exists(socMeta) && File.Exists(fy1Meta);
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "8. Existing Society Data & Metadata Preservation",
                    Status = preserved ? "PASS" : "FAIL",
                    Details = $"MarkerIntact={preserved}, MetadataIntact={File.Exists(socMeta) && File.Exists(fy1Meta)}"
                });

                // 9. Registry completeness & disk consistency check
                var consistency = ModuleRegistry.ValidateConsistency(mgr2.Paths, soc.RelativeFolderPath, fy1.NormalizedFyCode);
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "9. Registry Completeness & Disk Consistency",
                    Status = consistency.IsConsistent ? "PASS" : "FAIL",
                    Details = $"Entries={consistency.TotalEntries}, Expected={consistency.ExpectedFolders.Count}, Actual={consistency.ActualFolders.Count}, Missing={consistency.MissingFolders.Count}, DupIds={consistency.DuplicateIds.Count}, MissingParents={consistency.MissingParents.Count}"
                });

                // 10. Table ownership matrix completeness & dependency order
                var ownership = TableOwnershipMatrix.Validate();
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "10. Table Ownership Matrix Completeness",
                    Status = ownership.IsValid ? "PASS" : "FAIL",
                    Details = $"Total={ownership.TotalTables} (Global={ownership.GlobalCount}, SocietyCore={ownership.SocietyCoreCount}, FY={ownership.FinancialYearCount}), Duplicates={ownership.Duplicates.Count}, Missing={ownership.MissingFields.Count}, OrderViolations={ownership.OrderViolations.Count}, Ambiguous={ownership.AmbiguousOwnership.Count}"
                });

                mgr2.ShutdownSafely();
            }
            catch (Exception ex)
            {
                results.Add(new FolderHierarchyTestResult
                {
                    TestName = "Unhandled Suite Exception",
                    Status = "FAIL",
                    Details = ex.Message
                });
            }
            finally
            {
                try { if (Directory.Exists(tempBase)) Directory.Delete(tempBase, recursive: true); } catch { }
            }

            return results;
        }
    }
}
