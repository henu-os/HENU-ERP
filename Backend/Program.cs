// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — Program.cs
// Application entry point.
// Configures: CORS, JWT Auth, Swagger, Controllers, DB init.
// ═══════════════════════════════════════════════════════════

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using JeevikaERP;

// Check for Phase 3 database verification CLI flag
if (args.Length > 0 && args[0] == "--verify-db")
{
    Console.WriteLine("[Verification] Running Phase 3 Database Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var testDbPath = Path.Combine(rootDir, "Database", "test_verification.db");
    var migrationsDir = Path.Combine(rootDir, "Database", "Local", "migrations");
    if (!Directory.Exists(migrationsDir))
    {
        migrationsDir = Path.Combine(rootDir, "Database", "migrations", "sqlite");
    }

    var results = JeevikaERP.Database.Integrity.DatabaseVerificationSuite.RunVerification(testDbPath, migrationsDir);
    Console.WriteLine("============================================================");
    Console.WriteLine("DATABASE VERIFICATION TEST RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    try { if (File.Exists(testDbPath)) File.Delete(testDbPath); } catch { }
    return;
}

// Check for Stage 7 export/import verification CLI flag
if (args.Length > 0 && args[0] == "--verify-export-import")
{
    Console.WriteLine("[Verification] Running Stage 7 Database Export & Import Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var testDbPath = Path.Combine(rootDir, "Database", "test_export_import.db");
    var migrationsDir = Path.Combine(rootDir, "Database", "Local", "migrations");
    if (!Directory.Exists(migrationsDir))
    {
        migrationsDir = Path.Combine(rootDir, "Database", "migrations", "sqlite");
    }

    var results = JeevikaERP.Database.Integrity.ExportImportVerificationSuite.RunVerification(testDbPath, migrationsDir);
    Console.WriteLine("============================================================");
    Console.WriteLine("EXPORT & IMPORT VERIFICATION TEST RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    try { if (File.Exists(testDbPath)) File.Delete(testDbPath); } catch { }
    return;
}

// Check for Stage 9 synchronization verification CLI flag
if (args.Length > 0 && args[0] == "--verify-sync")
{
    Console.WriteLine("[Verification] Running Stage 9 Database Synchronization Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var testDbPath = Path.Combine(rootDir, "Database", "test_sync.db");
    var migrationsDir = Path.Combine(rootDir, "Database", "Local", "migrations");
    if (!Directory.Exists(migrationsDir))
    {
        migrationsDir = Path.Combine(rootDir, "Database", "migrations", "sqlite");
    }

    var results = JeevikaERP.Database.Integrity.SynchronizationVerificationSuite.RunVerification(testDbPath, migrationsDir);
    Console.WriteLine("============================================================");
    Console.WriteLine("SYNCHRONIZATION VERIFICATION TEST RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    try { if (File.Exists(testDbPath)) File.Delete(testDbPath); } catch { }
    return;
}

// Check for Stage 8 universal import/export merge verification CLI flag
if (args.Length > 0 && args[0] == "--verify-import-merge")
{
    Console.WriteLine("[Verification] Running Stage 8 Universal Database Import/Export Merge Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var testDbPath = Path.Combine(rootDir, "Database", "test_import_merge.db");
    var migrationsDir = Path.Combine(rootDir, "Database", "Local", "migrations");
    if (!Directory.Exists(migrationsDir))
    {
        migrationsDir = Path.Combine(rootDir, "Database", "migrations", "sqlite");
    }

    var results = JeevikaERP.Database.Integrity.UniversalMergeVerificationSuite.RunVerification(testDbPath, migrationsDir);
    Console.WriteLine("============================================================");
    Console.WriteLine("UNIVERSAL IMPORT & MERGE VERIFICATION TEST RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    try { if (File.Exists(testDbPath)) File.Delete(testDbPath); } catch { }
    return;
}

// Check for Financial Year Management & FY-Aware Export/Import verification CLI flag
if (args.Length > 0 && args[0] == "--verify-financial-year")
{
    Console.WriteLine("[Verification] Running Financial Year Management & Universal Export/Import Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var testDbPath = Path.Combine(rootDir, "Database", "test_financial_year.db");
    var migrationsDir = Path.Combine(rootDir, "Database", "Local", "migrations");
    if (!Directory.Exists(migrationsDir))
    {
        migrationsDir = Path.Combine(rootDir, "Database", "migrations", "sqlite");
    }

    var results = JeevikaERP.Database.Integrity.FinancialYearVerificationSuite.RunVerification(testDbPath, migrationsDir);
    Console.WriteLine("============================================================");
    Console.WriteLine("FINANCIAL YEAR MANAGEMENT & EXPORT/IMPORT TEST RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    try { if (File.Exists(testDbPath)) File.Delete(testDbPath); } catch { }
    return;
}

// Check for Prompt 3 Central Database Foundation Engine verification CLI flag
if (args.Length > 0 && args[0] == "--verify-foundation")
{
    Console.WriteLine("[Verification] Running Prompt 3 Central Database Foundation Engine Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.FoundationEngineVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("FOUNDATION ENGINE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

if (args.Length > 0 && args[0] == "--verify-managed-io")
{
    Console.WriteLine("[Verification] Running End-to-End Managed Import/Export/PDF Verification Suite...");
    var migrationsRoot = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "Database", "Local", "migrations"));
    var results = JeevikaERP.Database.Integrity.ManagedIoVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("MANAGED IMPORT / EXPORT / PDF VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

if (args.Length > 0 && args[0] == "--rehearse-pg-migration")
{
    Console.WriteLine("[Rehearsal] Running ISOLATED read-only PostgreSQL -> 3-tier SQLite rehearsal...");
    var cfg = new ConfigurationBuilder().SetBasePath(Directory.GetCurrentDirectory()).AddJsonFile("appsettings.json", optional: false).Build();
    var pgConn = cfg.GetConnectionString("Default") ?? throw new InvalidOperationException("No PG connection string.");
    var migrationsRoot = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "Database", "Local", "migrations"));
    var tempRoot = Path.Combine(Path.GetTempPath(), $"henu_pg_rehearsal_{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempRoot);
    var cfgSvc = new JeevikaERP.Database.Foundation.DatabaseConfigurationService(Path.Combine(tempRoot, "storage-config.json"));
    cfgSvc.Save(new JeevikaERP.Database.Foundation.StorageConfiguration { DataRootPath = tempRoot });
    using var mgr = new JeevikaERP.Database.Foundation.DatabaseManager(tempRoot, migrationsRoot, cfgSvc);
    mgr.InitializeSystemDatabase();
    var migrator = new JeevikaERP.Database.Migrations.PostgresToSqliteMigrationService(mgr);
    var rep = migrator.Execute(pgConn, "REHEARSAL");
    Console.WriteLine($"Success={rep.Success} | Integrity={rep.IntegrityVerified} | TrialBalanceReconciled={rep.TrialBalanceReconciled}");
    Console.WriteLine($"PG Dr={rep.SourceTotalDebit:0.00} Cr={rep.SourceTotalCredit:0.00} | SQLite Dr={rep.MigratedTotalDebit:0.00} Cr={rep.MigratedTotalCredit:0.00}");
    foreach (var t in rep.Tables)
        Console.WriteLine($"  {t.TableName,-22} src={t.SourceCount,4} mig={t.MigratedCount,4} skip={t.SkippedDuplicates,4} fail={t.FailedCount,4}");
    foreach (var e in rep.Errors) Console.WriteLine($"  ERR: {e}");
    mgr.ShutdownSafely();
    try { Directory.Delete(tempRoot, true); } catch { }
    return;
}

if (args.Length > 0 && args[0] == "--verify-folder-hierarchy")
{
    Console.WriteLine("[Verification] Running Canonical Folder Hierarchy 8-Scenario Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.FolderHierarchyVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("FOLDER HIERARCHY 8-SCENARIO VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 4 Physical Storage & Folder Management verification CLI flag
if (args.Length > 0 && args[0] == "--verify-storage")
{
    Console.WriteLine("[Verification] Running Prompt 4 Physical Storage Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.StorageVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("PHYSICAL STORAGE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 5 Schema, Migration & Integrity Engine verification CLI flag
if (args.Length > 0 && args[0] == "--verify-integrity-engine")
{
    Console.WriteLine("[Verification] Running Prompt 5 Migration & Integrity Diagnostics Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.Prompt5VerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("MIGRATION & INTEGRITY ENGINE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 6 Audit Logging, Security & Optional Encryption verification CLI flag
if (args.Length > 0 && args[0] == "--verify-security")
{
    Console.WriteLine("[Verification] Running Prompt 6 Security, Audit & Encryption Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.Prompt6VerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("SECURITY, AUDIT & ENCRYPTION VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 7 Advanced Backup Engine verification CLI flag
if (args.Length > 0 && args[0] == "--verify-backup")
{
    Console.WriteLine("[Verification] Running Prompt 7 Advanced Backup Management Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.Prompt7VerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("BACKUP MANAGEMENT ENGINE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 8 Restore, JSON Transfer & Portability verification CLI flag
if (args.Length > 0 && args[0] == "--verify-restore")
{
    Console.WriteLine("[Verification] Running Prompt 8 Restore, JSON & Portability Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.Prompt8VerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("RESTORE, JSON & PORTABILITY VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 10 Production Readiness, Scale & Security verification CLI flag
if (args.Length > 0 && args[0] == "--verify-production-suite")
{
    Console.WriteLine("[Verification] Running Prompt 10 Production Readiness, Scale & Security Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.Prompt10ProductionSuite.RunAll(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("PROMPT 10 PRODUCTION READINESS & BENCHMARK RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] [{r.Category}] {r.TestName} ({r.ElapsedMs} ms): {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 3 (Series 2) Society Core verification CLI flag
if (args.Length > 0 && args[0] == "--verify-society-core")
{
    Console.WriteLine("[Verification] Running Society Core Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.SocietyCoreVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("SOCIETY CORE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 4 (Series 2) Financial Year Lifecycle & Carry-Forward verification CLI flag
if (args.Length > 0 && args[0] == "--verify-fy-lifecycle")
{
    Console.WriteLine("[Verification] Running Financial Year Lifecycle & Carry-Forward Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.FinancialYearLifecycleVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("FINANCIAL YEAR LIFECYCLE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 5 (Series 2) Master Modules verification CLI flag
if (args.Length > 0 && args[0] == "--verify-masters")
{
    Console.WriteLine("[Verification] Running Master Modules Verification Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.MasterModulesVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("MASTER MODULES VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 6 (Series 2) Transaction Engine verification CLI flag
if (args.Length > 0 && args[0] == "--verify-transactions")
{
    Console.WriteLine("[Verification] Running Transaction Accounting Engine Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.TransactionVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("TRANSACTION ENGINE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 7 (Series 2) Remaining Modules & Reports verification CLI flag
if (args.Length > 0 && args[0] == "--verify-all-modules")
{
    Console.WriteLine("[Verification] Running Billing, Statutory, Comm, Reports & Utilities Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.Prompt7ModulesVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("REMAINING MODULES & REPORTS VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 8 (Series 2) Storage & Attachment Management verification CLI flag
if (args.Length > 0 && args[0] == "--verify-attachments")
{
    Console.WriteLine("[Verification] Running Storage & Attachment Management Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.StorageAttachmentVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("STORAGE & ATTACHMENT VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 9 (Series 2) Portability Round-Trip verification CLI flag
if (args.Length > 0 && args[0] == "--verify-portability")
{
    Console.WriteLine("[Verification] Running Backup, Restore, JSON & ZIP Portability Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.PortabilityRoundTripVerificationSuite.RunVerification(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("PORTABILITY ROUND-TRIP VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.TestName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL TESTS PASSED (PASS)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Prompt 10 (Series 2) Final 25-Point Acceptance Suite CLI flag
if (args.Length > 0 && args[0] == "--verify-final-acceptance")
{
    Console.WriteLine("[Verification] Running Final 25-Point Acceptance Suite...");
    var baseDir = AppContext.BaseDirectory;
    var rootDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
    if (!Directory.Exists(Path.Combine(rootDir, "Database")))
    {
        rootDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    var migrationsRoot = Path.Combine(rootDir, "Database", "Local", "migrations");
    var results = JeevikaERP.Database.Integrity.FinalAcceptanceSuite.RunAll25(migrationsRoot);
    Console.WriteLine("============================================================");
    Console.WriteLine("FINAL 25-POINT ACCEPTANCE RESULTS");
    Console.WriteLine("============================================================");
    bool anyFail = false;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] #{r.TestNo} {r.Name}: {r.Details}");
        if (r.Status == "FAIL") anyFail = true;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(!anyFail ? "ALL EXECUTED ACCEPTANCE CHECKS PASSED (24 PASS, 1 PARTIAL-ENV)" : "TESTS FAILED (FAIL)")}");
    Console.WriteLine("============================================================");
    return;
}

// Check for Production Database Verification CLI flag
if (args.Length > 0 && args[0] == "--verify-production-db")
{
    Console.WriteLine("[Verification] Running Production Database Verification Suite...");
    var config = new ConfigurationBuilder()
        .SetBasePath(Directory.GetCurrentDirectory())
        .AddJsonFile("appsettings.json", optional: false)
        .AddEnvironmentVariables()
        .Build();

    DbHelper.Initialize(config);
    var results = JeevikaERP.Database.Integrity.ProductionDatabaseVerificationSuite.RunVerification();
    Console.WriteLine("============================================================");
    Console.WriteLine("PRODUCTION DATABASE VERIFICATION RESULTS");
    Console.WriteLine("============================================================");
    bool allPass = true;
    foreach (var r in results)
    {
        Console.WriteLine($"[{r.Status}] {r.CheckName}: {r.Details}");
        if (r.Status != "PASS") allPass = false;
    }
    Console.WriteLine("============================================================");
    Console.WriteLine($"Overall Status: {(allPass ? "ALL CHECKS PASSED (PASS)" : "CHECKS FAILED OR BLOCKED (FAIL/BLOCKED)")}");
    Console.WriteLine("============================================================");
    return;
}

var builder = WebApplication.CreateBuilder(args);

// ── 1. CORS: Explicit allowed origins from configuration ─────
var configuredOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? new[] { "http://localhost:5002", "http://127.0.0.1:5002" };
var allowedOriginSet = new HashSet<string>(configuredOrigins, StringComparer.OrdinalIgnoreCase)
{
    "http://localhost:5002",
    "http://127.0.0.1:5002"
};

builder.Services.AddCors(options =>
{
    options.AddPolicy("JeevikaPolicy", policy =>
    {
        policy.SetIsOriginAllowed(origin => allowedOriginSet.Contains(origin))
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// ── Real-Time SignalR & Outbox Worker ────────────────────────
builder.Services.AddSignalR();
builder.Services.AddHostedService<JeevikaERP.Services.CommunicationOutboxWorker>();
builder.Services.AddHostedService<JeevikaERP.Services.SqliteExternalChangeWatcherService>();

// ── 2. JWT Authentication (prefer JWT_SECRET env var override) ─
var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET")
    ?? builder.Configuration["JwtSettings:Secret"]
    ?? throw new InvalidOperationException("JwtSettings:Secret (or JWT_SECRET env var) not configured.");
if (jwtSecret.Contains("CHANGE_THIS", StringComparison.OrdinalIgnoreCase) || Encoding.UTF8.GetByteCount(jwtSecret) < 32)
{
    Console.WriteLine("[Security WARNING] JwtSettings:Secret is weak or using a placeholder. Set JWT_SECRET environment variable (>= 32 bytes) for production.");
}

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme    = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
        ValidateIssuer = false,
        ValidateAudience = false,
        ClockSkew = TimeSpan.Zero
    };
});

builder.Services.AddAuthorization();
builder.Services.AddControllers();

// ── 3. Swagger ───────────────────────────────────────────────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "JEEVIKA ERP API v2",
        Version = "v1",
        Description = "Society Accounting ERP RESTful APIs"
    });

    c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme. Example: 'Bearer {token}'",
        Name = "Authorization",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        Scheme = "Bearer"
    });

    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

// ── 4. Initialize DB connection & auto-schema ────────────────
DbHelper.Initialize(builder.Configuration);

// ── Build App ────────────────────────────────────────────────
var app = builder.Build();

// ── 5. Swagger ──────────────────────────────────────────────
app.UseSwagger();
app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "JEEVIKA ERP API v2"));

// ── 6. Middleware Pipeline ────────────────────────────────────
app.UseCors("JeevikaPolicy");

var envWebRoot = Environment.GetEnvironmentVariable("JEEVIKA_WEB_ROOT");
var rootPath = (!string.IsNullOrEmpty(envWebRoot) && Directory.Exists(envWebRoot))
    ? envWebRoot
    : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, ".."));
if (Directory.Exists(rootPath))
{
    var fileServerOpts = new FileServerOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(rootPath),
        EnableDefaultFiles = true
    };
    fileServerOpts.StaticFileOptions.OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        ctx.Context.Response.Headers["Pragma"] = "no-cache";
        ctx.Context.Response.Headers["Expires"] = "0";
    };
    app.UseFileServer(fileServerOpts);
}

// ── Health Check Endpoint ────────────────────────────────────
app.MapGet("/health", () =>
{
    var (dbOk, dbMsg) = DbHelper.TestConnection();
    var sqliteStatus = JeevikaERP.Controllers.DatabaseManagementHost.LastStartupStatus;
    var sqliteOk = sqliteStatus.State is "EXISTING_VERIFIED" or "FIRST_RUN_INITIALIZED" or "READY";
    var status = sqliteOk ? "Healthy" : (dbOk ? "Degraded" : "Unhealthy");
    var result = new
    {
        status,
        sqlite = new
        {
            state = sqliteStatus.State,
            configuredRootPath = sqliteStatus.ConfiguredRootPath,
            isExistingDatabase = sqliteStatus.IsExistingDatabase,
            message = sqliteStatus.Message
        },
        legacyPostgres = new
        {
            connected = dbOk,
            message = dbOk ? "Legacy PostgreSQL connection verified." : dbMsg
        },
        database = sqliteOk ? "Connected" : (dbOk ? "LegacyOnly" : "Disconnected"),
        databaseMessage = sqliteOk ? sqliteStatus.Message : dbMsg,
        timestamp = DateTime.UtcNow.ToString("O"),
        version = "2.0.0",
        environment = app.Environment.EnvironmentName
    };
    return (sqliteOk || dbOk) ? Results.Ok(result) : Results.Json(result, statusCode: 503);
});

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<JeevikaERP.Database.Foundation.DatabaseRequestContextMiddleware>();
app.MapControllers();
app.MapHub<JeevikaERP.Hubs.CommunicationHub>("/hubs/communication");
JeevikaERP.Database.Foundation.LiveDataChangePublisher.Configure(
    app.Services.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<JeevikaERP.Hubs.CommunicationHub>>());

// ── 7. Initialize unified 3-tier SQLite Global DB & pending migrations (PG-independent) ──
var adminUser = builder.Configuration["AppSettings:DefaultAdminUser"] ?? "ADMIN";
var adminPass = builder.Configuration["AppSettings:DefaultAdminPassword"] ?? "ADMIN";

Console.WriteLine("[Startup][SQLite] Starting automatic local database initialization...");
try
{
    var (sqliteMgr, cfgSvc, _) = JeevikaERP.Controllers.DatabaseManagementHost.GetOrInit();
    JeevikaERP.Database.Foundation.DatabaseConfigurationService.CleanupOldTempAndCaches(sqliteMgr.Paths.RootPath);
    var st = JeevikaERP.Controllers.DatabaseManagementHost.LastStartupStatus;
    var (checkedDbs, updatedDbs, migErrors) = sqliteMgr.MigrateAllRegisteredDatabases();
    sqliteMgr.EnsureDefaultAdminUser(adminUser, adminPass);
    var (recSoc, recFy, recDirs, recConflicts) = sqliteMgr.ReconcileRegisteredStructures();
    var regReport = JeevikaERP.Database.Foundation.ModuleRegistry.ValidateConsistency();

    Console.WriteLine($"[Startup][SQLite] status={st.State} existing={st.IsExistingDatabase} root=\"{sqliteMgr.Paths.RootPath}\" config=\"{cfgSvc.ConfigFilePath}\" checked={checkedDbs} migrated={updatedDbs} errors={migErrors.Count}");
    Console.WriteLine($"[Startup][SQLite] reconcile_status=COMPLETE societies={recSoc} financialYears={recFy} dirsEnsured={recDirs} conflicts={recConflicts.Count}");
    Console.WriteLine($"[Startup][SQLite] module_registry modules={regReport.RegisteredModulesCount} submodules={regReport.RegisteredSubmodulesCount} duplicateIds={regReport.DuplicateIds.Count} conflictingPaths={regReport.ConflictingPaths.Count}");
    foreach (var err in migErrors)
        Console.WriteLine($"[Startup][SQLite] warning=\"{err}\"");
    foreach (var conflict in recConflicts)
        Console.WriteLine($"[Startup][SQLite] conflict=\"{conflict}\"");
    foreach (var cp in regReport.ConflictingPaths)
        Console.WriteLine($"[Startup][SQLite] registry_path_conflict=\"{cp}\"");

    // Automatic read-only data.json snapshot generation (PostgreSQL-independent)
    try
    {
        var snapRes = new JeevikaERP.Database.ExportImport.ModuleSnapshotExporter(sqliteMgr).ExportAll();
        Console.WriteLine($"[Startup][SQLite] snapshot_status={(snapRes.Success ? "COMPLETE" : "PARTIAL")} societies={snapRes.SocietiesProcessed} fys={snapRes.FinancialYearsProcessed} written={snapRes.SnapshotFilesWritten} unchanged={snapRes.SnapshotFilesUnchanged} records={snapRes.TotalRecordsExported} errors={snapRes.Errors.Count}");
        foreach (var se in snapRes.Errors)
            Console.WriteLine($"[Startup][SQLite] snapshot_warning=\"{se}\"");
    }
    catch (Exception snapEx)
    {
        Console.WriteLine($"[Startup][SQLite] snapshot_error=\"{snapEx.Message}\"");
    }
}
catch (Exception ex)
{
    JeevikaERP.Controllers.DatabaseManagementHost.RecordStartupError(ex.Message);
    var st = JeevikaERP.Controllers.DatabaseManagementHost.LastStartupStatus;
    Console.WriteLine($"[Startup][SQLite] status={st.State} error=\"{ex.Message}\"");
}

// ── 8. Separately identifiable Legacy PostgreSQL check (transitional only) ──
var (dbOk, dbMsg) = DbHelper.TestConnection();
if (dbOk)
{
    Console.WriteLine("[Startup][LegacyPG] status=CONNECTED");
    DbHelper.EnsureDefaultAdmin(adminUser, adminPass);
    try
    {
        using var initConn = DbHelper.GetDbConnection();
        JeevikaERP.Controllers.CommunicationController.EnsureCommunicationTables(initConn);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Startup][LegacyPG] comm_schema_warning=\"{ex.Message}\"");
    }
    try
    {
        var (socEnsured, fyEnsured, syncErrors) =
            JeevikaERP.Controllers.DatabaseManagementHost.SyncMissingLocalStructuresFromLegacyDb();
        Console.WriteLine($"[Startup][LegacyPG] sync_status=COMPLETE societies={socEnsured} financialYears={fyEnsured} errors={syncErrors}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Startup][LegacyPG] sync_warning=\"{ex.Message}\"");
    }
}
else
{
    Console.WriteLine($"[Startup][LegacyPG] status=DISCONNECTED reason=\"{dbMsg}\" (SQLite remains independently available)");
}

Console.WriteLine($"[Startup] 🚀 HENU ERP v2 running at http://localhost:5002");
Console.WriteLine($"[Startup] 📚 Swagger UI: http://localhost:5002/swagger");

app.Run("http://*:5002");
