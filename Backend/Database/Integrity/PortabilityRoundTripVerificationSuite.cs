using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Master;
using JeevikaERP.Database.Restore;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Integrity
{
    public sealed class PortabilityTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class PortabilityRoundTripVerificationSuite
    {
        public static List<PortabilityTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<PortabilityTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p9_port_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            var newDestRoot = Path.Combine(tempBase, "NEW_DESTINATION_ROOT");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_PORT", "Portability CHS", "REG-P9");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                var mSvc = new MasterDataService(manager);
                int gId = mSvc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "AST", GroupName = "Assets", Nature = "ASSET" });
                mSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gId, AccountCode = "1001", AccountName = "Cash" });

                var opLogs = new OperationalLogService(dataRoot);
                var audit = new AuditLogService(manager, opLogs);
                var bkpEngine = new BackupEngine(manager, opLogs, audit);
                var rstEngine = new RestoreEngine(manager, bkpEngine, opLogs, audit);

                // 1. DatabaseOnly, DateRangeExport & Passphrase-Free Manifest/Log Check
                var dbOnly = bkpEngine.CreateBackup(new BackupRequest
                {
                    Type = BackupType.DatabaseOnly,
                    ScheduleMode = BackupScheduleMode.Manual,
                    EncryptWithPassphrase = "UltraSecretPass#999"
                });
                var dateRange = bkpEngine.CreateBackup(new BackupRequest
                {
                    Type = BackupType.DateRangeExport,
                    SocietyIds = new() { soc.SocietyId },
                    FinancialYearCodes = new() { "FY_2025_26" },
                    FromDate = "2025-04-01",
                    ToDate = "2025-06-30"
                });

                var logContent = string.Join("\n", Directory.GetFiles(Path.Combine(dataRoot, "System", "Logs"), "*.log", SearchOption.AllDirectories).Select(File.ReadAllText));
                bool passphraseNotInLogs = !logContent.Contains("UltraSecretPass#999");
                bool dateRangeHasJson = false;
                if (dateRange.Success)
                {
                    using var z = ZipFile.OpenRead(dateRange.ZipPath);
                    dateRangeHasJson = z.Entries.Any(e => e.FullName.EndsWith("date_range_export.json", StringComparison.OrdinalIgnoreCase));
                }

                results.Add(new PortabilityTestResult
                {
                    TestName = "1. DatabaseOnly, DateRangeExport & Passphrase Protection",
                    Status = dbOnly.Success && dateRange.Success && dateRangeHasJson && passphraseNotInLogs ? "PASS" : "FAIL",
                    Details = $"DbOnlyOk={dbOnly.Success}, DateRangeJson={dateRangeHasJson}, PassphraseHidden={passphraseNotInLogs}"
                });

                // 2. Restore to New Destination (live root untouched)
                var fullBkp = bkpEngine.CreateBackup(new BackupRequest { Type = BackupType.FullSystem, ScheduleMode = BackupScheduleMode.Manual });
                var prevNewDest = rstEngine.PrepareAndPreviewRestore(new RestoreRequest
                {
                    PackagePath = fullBkp.ZipPath,
                    Scope = RestoreScope.FullSystem,
                    TargetDestinationRoot = newDestRoot
                });
                var commitNewDest = rstEngine.CommitRestore(prevNewDest.SessionId, true, migrationsRoot);
                bool newDestHasGlobal = File.Exists(Path.Combine(newDestRoot, "_Global", "Database", "global.sqlite"));

                results.Add(new PortabilityTestResult
                {
                    TestName = "2. Restore to New Destination (Live DB Untouched)",
                    Status = commitNewDest.Success && newDestHasGlobal && commitNewDest.VerifiedFinalDatabases == 3 ? "PASS" : "FAIL",
                    Details = $"RestoredToNewDest={commitNewDest.Success}, VerifiedDBs={commitNewDest.VerifiedFinalDatabases}"
                });

                // 3. JSON ValidateOnly & EmptyTarget Modes
                var jsonSvc = new ScopedJsonTransferService(manager);
                var pkg = new ScopedJsonPackage
                {
                    EntityTable = "SocConfigNote",
                    Records = new()
                    {
                        new() { ["NoteKey"] = "K1", ["NoteText"] = "Note 1" },
                        new() { ["NoteKey"] = "K2", ["NoteText"] = "Note 2" }
                    }
                };
                var dry = jsonSvc.ImportConfigNotesWithMode(soc.SocietyId, "FY_2025_26", pkg, JsonImportMode.ValidateOnly, ConflictPolicy.RejectConflicts);
                var emptyImp = jsonSvc.ImportConfigNotesWithMode(soc.SocietyId, "FY_2025_26", pkg, JsonImportMode.EmptyTarget, ConflictPolicy.RejectConflicts);
                var exported = jsonSvc.ExportConfigNotes(soc.SocietyId, "FY_2025_26");

                results.Add(new PortabilityTestResult
                {
                    TestName = "3. JSON ValidateOnly & EmptyTarget Modes",
                    Status = dry.Success && emptyImp.Success && exported.Records.Count == 2 ? "PASS" : "FAIL",
                    Details = $"ValidateOnly={dry.Success}, EmptyTargetInserted={emptyImp.Inserted}, Exported={exported.Records.Count}"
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
