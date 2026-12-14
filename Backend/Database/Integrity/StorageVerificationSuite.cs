using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Integrity
{
    public sealed class StorageTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class StorageVerificationSuite
    {
        public static List<StorageTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<StorageTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_storage_test_{Guid.NewGuid():N}");
            var rootA = Path.Combine(tempBase, "HENU_ERP_DATA_A");
            var rootB = Path.Combine(tempBase, "HENU_ERP_DATA_B");
            var cfgFile = Path.Combine(tempBase, "storage-config.json");
            Directory.CreateDirectory(tempBase);

            try
            {
                var cfgSvc = new DatabaseConfigurationService(cfgFile);
                cfgSvc.Save(new StorageConfiguration { DataRootPath = rootA });

                var manager = new DatabaseManager(rootA, migrationsRoot, cfgSvc);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_001", "Sunrise CHS", "REG-101");
                var fy = manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                // 1. Verify full physical folder hierarchy exists (Prompt 3 centralized layout)
                var expectedDirs = new[]
                {
                    Path.Combine(rootA, "_Global", "Database"),
                    Path.Combine(rootA, "_Global", "Users_And_Roles"),
                    Path.Combine(rootA, "_Global", "Permissions"),
                    Path.Combine(rootA, "_Global", "Security"),
                    Path.Combine(rootA, "_Global", "Audit_Logs"),
                    Path.Combine(rootA, "_Global", "Configuration"),
                    Path.Combine(rootA, "_Global", "Database_Registry"),
                    Path.Combine(rootA, "_Global", "Logs"),
                    Path.Combine(rootA, "_Global", "Backups"),
                    Path.Combine(rootA, "_Global", "Temporary"),
                    Path.Combine(rootA, "System", "Logs"),
                    Path.Combine(rootA, "System", "Backups"),
                    Path.Combine(rootA, "System", "Recovery"),
                    Path.Combine(rootA, "System", "Temporary"),
                    Path.Combine(rootA, "System", "Configuration"),
                    Path.Combine(rootA, "Packages", "Full_Backups"),
                    Path.Combine(rootA, "Packages", "Society_Backups"),
                    Path.Combine(rootA, "Packages", "Financial_Year_Backups"),
                    Path.Combine(rootA, "Packages", "Migration_Packages"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Database"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Imports", "Excel"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Imports", "CSV"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Imports", "JSON"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Exports", "Excel"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Exports", "CSV"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Exports", "JSON"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Attachments"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Documents"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Reports"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Logs"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Metadata"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Database"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Imports", "Excel"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Exports", "JSON"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Attachments"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Documents"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Reports", "PDF"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Reports", "Excel"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Reports", "CSV"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Logs"),
                    Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Metadata")
                };
                bool socMetaOk = File.Exists(Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Society_Core", "Metadata", "society-metadata.json"));
                bool fyMetaOk = File.Exists(Path.Combine(rootA, "Societies", soc.RelativeFolderPath, "Financial_Years", "FY_2025_26", "Metadata", "fy-metadata.json"));
                bool allDirsExist = expectedDirs.All(Directory.Exists) && socMetaOk && fyMetaOk;
                results.Add(new StorageTestResult
                {
                    TestName = "1. Physical Folder Hierarchy Creation",
                    Status = allDirsExist ? "PASS" : "FAIL",
                    Details = $"Verified {expectedDirs.Length} required System/Society/FY/Packages directories"
                });

                // 2. Verify NO .sqlite files exist in module/submodule artifact directories
                var allSqlite = Directory.GetFiles(rootA, "*.sqlite", SearchOption.AllDirectories);
                bool onlyCanonicalDbs = allSqlite.Length == 3 && allSqlite.All(f =>
                    f.EndsWith(Path.Combine("_Global", "Database", "global.sqlite")) ||
                    f.EndsWith(Path.Combine("Society_Core", "Database", "society-core.sqlite")) ||
                    f.EndsWith(Path.Combine("Financial_Years", "FY_2025_26", "Database", "financial-year.sqlite")));
                results.Add(new StorageTestResult
                {
                    TestName = "2. No Submodule SQLite Bloat",
                    Status = onlyCanonicalDbs ? "PASS" : "FAIL",
                    Details = $"Total .sqlite files={allSqlite.Length} (strictly System + Society + FY)"
                });

                // 3. Path verification & unavailable directory detection
                var locMgr = new StorageLocationManager(cfgSvc);
                var validCheck = locMgr.VerifyRootStorage(rootA, migrationsRoot);
                var missingCheck = locMgr.VerifyRootStorage(Path.Combine(tempBase, "NON_EXISTENT"), migrationsRoot);
                results.Add(new StorageTestResult
                {
                    TestName = "3. Path Verification & Unavailable Detection",
                    Status = validCheck.IsValid && validCheck.VerifiedDatabases == 3 && !missingCheck.IsValid ? "PASS" : "FAIL",
                    Details = $"Valid DBs={validCheck.VerifiedDatabases}, missing root rejected={!missingCheck.IsValid}"
                });

                // 4. 8-Step Safe Data Directory Move
                var moveRes = locMgr.MoveDataDirectory(manager, rootB, migrationsRoot);
                var loadedCfg = cfgSvc.LoadOrCreateDefault();
                bool movedOk = moveRes.Success &&
                               moveRes.OriginalRetained &&
                               moveRes.DatabasesVerified == 3 &&
                               File.Exists(moveRes.ManifestPath) &&
                               string.Equals(loadedCfg.DataRootPath, Path.GetFullPath(rootB), StringComparison.OrdinalIgnoreCase);
                results.Add(new StorageTestResult
                {
                    TestName = "4. 8-Step Safe Data Directory Move",
                    Status = movedOk ? "PASS" : "FAIL",
                    Details = $"Success={moveRes.Success}, FilesCopied={moveRes.FilesCopied}, VerifiedDBs={moveRes.DatabasesVerified}, OriginalRetained={moveRes.OriginalRetained}, Err={moveRes.ErrorMessage}"
                });

                // 5. Path Recovery
                cfgSvc.Save(new StorageConfiguration { DataRootPath = Path.Combine(tempBase, "BROKEN_PATH") });
                var recRes = locMgr.RecoverRootLocation(rootB, migrationsRoot);
                var recoveredCfg = cfgSvc.LoadOrCreateDefault();
                results.Add(new StorageTestResult
                {
                    TestName = "5. Path Recovery",
                    Status = recRes.IsValid && string.Equals(recoveredCfg.DataRootPath, Path.GetFullPath(rootB), StringComparison.OrdinalIgnoreCase) ? "PASS" : "FAIL",
                    Details = $"Recovered root={recoveredCfg.DataRootPath}, verifiedDBs={recRes.VerifiedDatabases}"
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
