using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Integrity
{
    public sealed class FoundationVerificationResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class FoundationEngineVerificationSuite
    {
        public static List<FoundationVerificationResult> RunVerification(string migrationsRoot)
        {
            var results = new List<FoundationVerificationResult>();
            var tempRoot = Path.Combine(Path.GetTempPath(), $"henu_foundation_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);

            try
            {
                using var manager = new DatabaseManager(tempRoot, migrationsRoot);

                // 1. Database initialization (System DB)
                try
                {
                    manager.InitializeSystemDatabase();
                    var sysExists = File.Exists(manager.Paths.SystemDbFullPath);
                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "1. System Database Initialization",
                        Status = sysExists && manager.IsInitialized ? "PASS" : "FAIL",
                        Details = $"system.sqlite created={sysExists}, initialized={manager.IsInitialized}"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "1. System Database Initialization", Status = "FAIL", Details = ex.Message });
                }

                // 2. Society registration & initialization
                int soc1Id = 0;
                int soc2Id = 0;
                string soc1Folder = string.Empty;
                try
                {
                    var s1 = manager.RegisterAndInitializeSociety("SOC_ALPHA", "Alpha Heights CHS", "REG-001");
                    var s2 = manager.RegisterAndInitializeSociety("SOC_BETA", "Beta Enclave CHS", "REG-002");
                    soc1Id = s1.SocietyId;
                    soc2Id = s2.SocietyId;
                    soc1Folder = s1.RelativeFolderPath;
                    var list = manager.Registry.ListSocieties();
                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "2. Society Registration & DB Init",
                        Status = list.Count == 2 ? "PASS" : "FAIL",
                        Details = $"Registered {list.Count} societies (IDs: {soc1Id}, {soc2Id})"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "2. Society Registration & DB Init", Status = "FAIL", Details = ex.Message });
                }

                // 3. Financial-year creation
                string fy1Path = string.Empty;
                try
                {
                    var fy1 = manager.CreateFinancialYearDatabase(soc1Id, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);
                    var fy2 = manager.CreateFinancialYearDatabase(soc1Id, "2026_27", "2026-2027", "2026-04-01", "2027-03-31", false);
                    fy1Path = manager.Paths.ResolveFullPath(fy1.RelativeDbPath);
                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "3. Financial-Year Database Creation",
                        Status = File.Exists(fy1Path) && File.Exists(manager.Paths.ResolveFullPath(fy2.RelativeDbPath)) ? "PASS" : "FAIL",
                        Details = $"Created {fy1.NormalizedFyCode} and {fy2.NormalizedFyCode} under Society {soc1Id}"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "3. Financial-Year Database Creation", Status = "FAIL", Details = ex.Message });
                }

                // 4. Database switching & context enforcement
                try
                {
                    manager.SwitchSociety(soc1Id);
                    manager.SwitchFinancialYear(soc1Id, "2025_26");
                    bool switched1 = manager.ActiveSocietyId == soc1Id && manager.ActiveFYCode == "FY_2025_26";
                    manager.SwitchFinancialYear(soc1Id, "2026_27");
                    bool switched2 = manager.ActiveFYCode == "FY_2026_27";

                    bool rejectedBadContext = false;
                    try
                    {
                        new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = soc1Id, FYCode = null }.Validate();
                    }
                    catch (DatabaseContextException)
                    {
                        rejectedBadContext = true;
                    }

                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "4. Database Switching & Context Validation",
                        Status = switched1 && switched2 && rejectedBadContext ? "PASS" : "FAIL",
                        Details = $"Switched FYs cleanly; invalid context rejected={rejectedBadContext}"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "4. Database Switching & Context Validation", Status = "FAIL", Details = ex.Message });
                }

                // 5. Missing database detection (must NOT accidentally create empty file)
                try
                {
                    var soc2Entry = manager.Registry.GetSociety(soc2Id)!;
                    var soc2DbPath = manager.Paths.GetSocietyDbFullPath(soc2Entry.RelativeFolderPath);
                    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                    File.Delete(soc2DbPath);

                    bool threwMissing = false;
                    try
                    {
                        manager.SwitchSociety(soc2Id);
                    }
                    catch (FileNotFoundException)
                    {
                        threwMissing = true;
                    }
                    bool didNotRecreate = !File.Exists(soc2DbPath);

                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "5. Missing Database Detection",
                        Status = threwMissing && didNotRecreate ? "PASS" : "FAIL",
                        Details = $"Detected missing DB={threwMissing}, prevented accidental creation={didNotRecreate}"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "5. Missing Database Detection", Status = "FAIL", Details = ex.Message });
                }

                // 6. Invalid database detection
                try
                {
                    var badFile = Path.Combine(tempRoot, "corrupt_test.sqlite");
                    File.WriteAllText(badFile, "THIS IS NOT A VALID SQLITE DATABASE FILE 1234567890");
                    var health = manager.Health.ValidateRegisteredDatabaseFile(badFile);
                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "6. Invalid Database Detection",
                        Status = !health.IsHealthy && !health.IsValidSqliteFormat ? "PASS" : "FAIL",
                        Details = $"Rejected invalid file: {health.ErrorMessage}"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "6. Invalid Database Detection", Status = "FAIL", Details = ex.Message });
                }

                // 7. Concurrent writes
                try
                {
                    var tasks = Enumerable.Range(1, 8).Select(i => Task.Run(() =>
                    {
                        var ctx = new DatabaseOperationContext
                        {
                            Tier = DatabaseTier.FinancialYear,
                            SocietyId = soc1Id,
                            FYCode = "FY_2025_26",
                            UserName = $"USER_{i}",
                            OperationType = "WRITE"
                        };
                        using var conn = manager.OpenConnection(ctx);
                        manager.Transactions.ExecuteInTransaction(conn, ctx, (c, tx) =>
                        {
                            using var cmd = c.CreateCommand();
                            cmd.Transaction = tx;
                            cmd.CommandText = "INSERT INTO SocConfigNote (NoteKey, NoteText) VALUES (@k, @v);";
                            cmd.Parameters.AddWithValue("@k", $"NOTE_{i}");
                            cmd.Parameters.AddWithValue("@v", $"Concurrent value {i}");
                            cmd.ExecuteNonQuery();
                        });
                    })).ToArray();

                    Task.WaitAll(tasks);

                    using var verifyConn = manager.OpenConnection(new DatabaseOperationContext
                    {
                        Tier = DatabaseTier.FinancialYear,
                        SocietyId = soc1Id,
                        FYCode = "FY_2025_26",
                        OperationType = "READ"
                    });
                    using var countCmd = verifyConn.CreateCommand();
                    countCmd.CommandText = "SELECT COUNT(*) FROM SocConfigNote;";
                    var count = Convert.ToInt32(countCmd.ExecuteScalar());

                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "7. Concurrent Writes (WAL + busy_timeout)",
                        Status = count == 8 ? "PASS" : "FAIL",
                        Details = $"8/8 parallel transactional writes committed (rows={count})"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "7. Concurrent Writes (WAL + busy_timeout)", Status = "FAIL", Details = ex.Message });
                }

                // 8. Safe shutdown & 9. Reconnection
                try
                {
                    manager.ShutdownSafely();
                    bool shutDownOk = manager.IsShutDown && !manager.IsInitialized;

                    using var reopened = new DatabaseManager(tempRoot, migrationsRoot);
                    reopened.InitializeSystemDatabase();
                    reopened.SwitchSociety(soc1Id);
                    reopened.SwitchFinancialYear(soc1Id, "FY_2025_26");
                    var societies = reopened.Registry.ListSocieties();
                    var sysEntry = reopened.Registry.GetDatabaseEntry(DatabaseTier.System, null, null);
                    var socEntry = reopened.Registry.GetDatabaseEntry(DatabaseTier.Society, soc1Id, null);
                    var fyEntry = reopened.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, soc1Id, "FY_2025_26");
                    bool allReady = sysEntry?.Status == "READY" && socEntry?.Status == "READY" && fyEntry?.Status == "READY";

                    reopened.ContextService.SetContext(new DatabaseOperationContext
                    {
                        Tier = DatabaseTier.FinancialYear,
                        SocietyId = soc1Id,
                        FYCode = "FY_2025_26",
                        OperationType = "LOCK_TEST"
                    });
                    var ctxOk = reopened.ContextService.RequireContext(DatabaseTier.FinancialYear).SocietyId == soc1Id;
                    var lockVal = reopened.Locks.ExecuteLocked(reopened.Paths.SystemDbFullPath, () => 42);

                    results.Add(new FoundationVerificationResult
                    {
                        TestName = "8. Safe Shutdown, Reconnection, READY Gate & Lock/Context",
                        Status = shutDownOk && societies.Count == 2 && reopened.ActiveFYCode == "FY_2025_26" && allReady && ctxOk && lockVal == 42 ? "PASS" : "FAIL",
                        Details = $"Shutdown={shutDownOk}, ReadyGate={allReady}, ContextOk={ctxOk}, LockOk={lockVal == 42}, ActiveFY={reopened.ActiveFYCode}"
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new FoundationVerificationResult { TestName = "8. Safe Shutdown & Reconnection", Status = "FAIL", Details = ex.Message });
                }
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
            }

            return results;
        }
    }
}
