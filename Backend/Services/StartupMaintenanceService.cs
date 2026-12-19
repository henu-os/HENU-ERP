// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — StartupMaintenanceService
// Runs non-blocking DB migration sweep, structure reconciliation,
// and ModuleSnapshotExporter.ExportAll() AFTER Kestrel starts listening.
// ═══════════════════════════════════════════════════════════

using JeevikaERP.Controllers;
using JeevikaERP.Database.ExportImport;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Services
{
    public sealed class StartupMaintenanceService : IHostedService
    {
        private readonly IHostApplicationLifetime _lifetime;

        public StartupMaintenanceService(IHostApplicationLifetime lifetime)
        {
            _lifetime = lifetime;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _lifetime.ApplicationStarted.Register(() =>
            {
                _ = Task.Run(RunPostStartupMaintenanceAsync);
            });
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private static Task RunPostStartupMaintenanceAsync()
        {
            try
            {
                var (sqliteMgr, cfgSvc, _) = DatabaseManagementHost.GetOrInit();
                var st = DatabaseManagementHost.LastStartupStatus;

                var (checkedDbs, updatedDbs, migErrors) = sqliteMgr.MigrateAllRegisteredDatabases();
                var (recSoc, recFy, recDirs, recConflicts) = sqliteMgr.ReconcileRegisteredStructures();
                var regReport = ModuleRegistry.ValidateConsistency();

                Console.WriteLine($"[Startup][SQLite][BG] status={st.State} existing={st.IsExistingDatabase} root=\"{sqliteMgr.Paths.RootPath}\" config=\"{cfgSvc.ConfigFilePath}\" checked={checkedDbs} migrated={updatedDbs} errors={migErrors.Count}");
                Console.WriteLine($"[Startup][SQLite][BG] reconcile_status=COMPLETE societies={recSoc} financialYears={recFy} dirsEnsured={recDirs} conflicts={recConflicts.Count}");
                Console.WriteLine($"[Startup][SQLite][BG] module_registry modules={regReport.RegisteredModulesCount} submodules={regReport.RegisteredSubmodulesCount} duplicateIds={regReport.DuplicateIds.Count} conflictingPaths={regReport.ConflictingPaths.Count}");
                foreach (var err in migErrors)
                    Console.WriteLine($"[Startup][SQLite][BG] warning=\"{err}\"");
                foreach (var conflict in recConflicts)
                    Console.WriteLine($"[Startup][SQLite][BG] conflict=\"{conflict}\"");
                foreach (var cp in regReport.ConflictingPaths)
                    Console.WriteLine($"[Startup][SQLite][BG] registry_path_conflict=\"{cp}\"");

                try
                {
                    var snapRes = new ModuleSnapshotExporter(sqliteMgr).ExportAll();
                    Console.WriteLine($"[Startup][SQLite][BG] snapshot_status={(snapRes.Success ? "COMPLETE" : "PARTIAL")} societies={snapRes.SocietiesProcessed} fys={snapRes.FinancialYearsProcessed} written={snapRes.SnapshotFilesWritten} unchanged={snapRes.SnapshotFilesUnchanged} records={snapRes.TotalRecordsExported} errors={snapRes.Errors.Count}");
                    foreach (var se in snapRes.Errors)
                        Console.WriteLine($"[Startup][SQLite][BG] snapshot_warning=\"{se}\"");
                }
                catch (Exception snapEx)
                {
                    Console.WriteLine($"[Startup][SQLite][BG] snapshot_error=\"{snapEx.Message}\"");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Startup][SQLite][BG] maintenance_error=\"{ex.Message}\"");
            }

            return Task.CompletedTask;
        }
    }
}
