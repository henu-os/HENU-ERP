using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Restore;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Integrity
{
    public sealed class Prompt10Result
    {
        public string Category { get; set; } = string.Empty;
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public long ElapsedMs { get; set; }
        public string Details { get; set; } = string.Empty;
    }

    public static class Prompt10ProductionSuite
    {
        public static List<Prompt10Result> RunAll(string migrationsRoot)
        {
            var results = new List<Prompt10Result>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p10_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                var sw = Stopwatch.StartNew();
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "Performance",
                    TestName = "System DB Initialization",
                    Status = manager.IsInitialized ? "PASS" : "FAIL",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Details = $"Initialized system.sqlite in {sw.ElapsedMilliseconds} ms"
                });

                // 1. Multi-Society Scale Test: 100 full societies
                sw.Restart();
                int firstSocId = 0;
                int hundredthSocId = 0;
                for (int i = 1; i <= 100; i++)
                {
                    var s = manager.RegisterAndInitializeSociety($"SOC_{i:D3}", $"Test Society {i}", $"REG-{i:D3}");
                    if (i == 1) firstSocId = s.SocietyId;
                    if (i == 100) hundredthSocId = s.SocietyId;
                    if (i <= 10)
                    {
                        manager.CreateFinancialYearDatabase(s.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);
                        manager.CreateFinancialYearDatabase(s.SocietyId, "2026_27", "2026-2027", "2026-04-01", "2027-03-31", false);
                    }
                }
                sw.Stop();
                var init100Ms = sw.ElapsedMilliseconds;
                results.Add(new Prompt10Result
                {
                    Category = "Scale",
                    TestName = "100 Full Societies DB Initialization",
                    Status = manager.Registry.ListSocieties().Count == 100 ? "PASS" : "FAIL",
                    ElapsedMs = init100Ms,
                    Details = $"Initialized 100 full societies in {init100Ms} ms"
                });

                // 2. Society & FY Switching Latency
                sw.Restart();
                manager.SwitchSociety(hundredthSocId);
                manager.SwitchSociety(firstSocId);
                manager.SwitchFinancialYear(firstSocId, "2025_26");
                manager.SwitchFinancialYear(firstSocId, "2026_27");
                manager.SwitchFinancialYear(firstSocId, "2025_26");
                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "Performance",
                    TestName = "Society & FY Switching (5 switches)",
                    Status = manager.ActiveSocietyId == firstSocId && manager.ActiveFYCode == "FY_2025_26" ? "PASS" : "FAIL",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Details = $"5 switches completed in {sw.ElapsedMilliseconds} ms"
                });

                // 3. Large Member (500) & Voucher (1,000 headers / 2,000 details) Throughput
                sw.Restart();
                var memberUids = new List<string>(500);
                using (var socConn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = firstSocId, OperationType = "SCALE_SEED" }))
                using (var tx = socConn.BeginTransaction())
                {
                    for (int m = 1; m <= 500; m++)
                    {
                        var uid = Guid.NewGuid().ToString("D");
                        memberUids.Add(uid);
                        using var cmd = socConn.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = "INSERT INTO SocMember (MemberUid, MemberCode, MemberName) VALUES (@u, @c, @n);";
                        cmd.Parameters.AddWithValue("@u", uid);
                        cmd.Parameters.AddWithValue("@c", $"M{m:D4}");
                        cmd.Parameters.AddWithValue("@n", $"Member {m}");
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                using (var fyConn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = firstSocId, FYCode = "FY_2025_26", OperationType = "SCALE_SEED" }))
                using (var tx = fyConn.BeginTransaction())
                {
                    using (var setup = fyConn.CreateCommand())
                    {
                        setup.Transaction = tx;
                        setup.CommandText = @"
                            INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature) VALUES ('g1', 'CASH', 'Cash', 'ASSET');
                            INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature) VALUES ('g2', 'INC', 'Income', 'INCOME');
                            INSERT INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName) VALUES ('a1', 1, '1001', 'Main Cash');
                            INSERT INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName) VALUES ('a2', 2, '4001', 'Maintenance');";
                        setup.ExecuteNonQuery();
                    }
                    for (int v = 1; v <= 1000; v++)
                    {
                        using var hCmd = fyConn.CreateCommand();
                        hCmd.Transaction = tx;
                        hCmd.CommandText = "INSERT INTO SocVoucherHeader (VoucherUid, VoucherType, VoucherNo, VoucherDate, TotalAmount) VALUES (@u, 'RECEIPT', @no, '2025-05-01', 1200.00); SELECT last_insert_rowid();";
                        hCmd.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
                        hCmd.Parameters.AddWithValue("@no", $"R-{v:D5}");
                        var vid = Convert.ToInt32(hCmd.ExecuteScalar());

                        var mUid = memberUids[(v - 1) % 500];
                        using var dCmd = fyConn.CreateCommand();
                        dCmd.Transaction = tx;
                        dCmd.CommandText = @"
                            INSERT INTO SocVoucherDetail (VoucherId, AccountId, MemberUid, DrAmount, CrAmount) VALUES (@vid, 1, @muid, 1200.00, 0);
                            INSERT INTO SocVoucherDetail (VoucherId, AccountId, MemberUid, DrAmount, CrAmount) VALUES (@vid, 2, @muid, 0, 1200.00);";
                        dCmd.Parameters.AddWithValue("@vid", vid);
                        dCmd.Parameters.AddWithValue("@muid", mUid);
                        dCmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "Performance",
                    TestName = "Throughput: 500 Members + 1,000 Vouchers (2,000 legs)",
                    Status = "PASS",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Details = $"Inserted 500 members & 1,000 balanced vouchers in {sw.ElapsedMilliseconds} ms"
                });

                // 4. Integrity Diagnostics Benchmark on 1,000 vouchers
                sw.Restart();
                var diag = new IntegrityDiagnosticsEngine().RunFullDiagnostics(manager, firstSocId, "FY_2025_26");
                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "Performance",
                    TestName = "Integrity Diagnostics (500 Members, 1,000 Vouchers)",
                    Status = diag.IsHealthy ? "PASS" : "FAIL",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Details = $"IsHealthy={diag.IsHealthy}, Checks={diag.ChecksExecuted} in {sw.ElapsedMilliseconds} ms"
                });

                // 5. Backup & Restore Benchmark
                var bkpEngine = new BackupEngine(manager);
                sw.Restart();
                var bkpRes = bkpEngine.CreateBackup(new BackupRequest
                {
                    Type = BackupType.SelectedSociety,
                    SocietyIds = new() { firstSocId },
                    ScheduleMode = BackupScheduleMode.Manual
                });
                sw.Stop();
                var bkpMs = sw.ElapsedMilliseconds;

                var rstEngine = new RestoreEngine(manager, bkpEngine);
                sw.Restart();
                var preview = rstEngine.PrepareAndPreviewRestore(new RestoreRequest { PackagePath = bkpRes.ZipPath, Scope = RestoreScope.SelectedSociety });
                var commit = rstEngine.CommitRestore(preview.SessionId, true, migrationsRoot);
                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "Performance",
                    TestName = "Society Backup & Restore Duration",
                    Status = bkpRes.Success && commit.Success ? "PASS" : "FAIL",
                    ElapsedMs = bkpMs + sw.ElapsedMilliseconds,
                    Details = $"Backup={bkpMs} ms (Size={bkpRes.SizeBytes} B), Restore={sw.ElapsedMilliseconds} ms"
                });

                // 6. Failure Scenarios: Duplicate, FK Violation, Missing FY, Wrong Encryption Key
                sw.Restart();
                bool dupBlocked = false;
                try { manager.RegisterAndInitializeSociety("SOC_001", "Duplicate", null); }
                catch { dupBlocked = true; }

                bool fkBlocked = false;
                try
                {
                    using var fyConn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = firstSocId, FYCode = "FY_2025_26", OperationType = "FK_TEST" });
                    using var cmd = fyConn.CreateCommand();
                    cmd.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount) VALUES (1, 999999, 10, 0);";
                    cmd.ExecuteNonQuery();
                }
                catch { fkBlocked = true; }

                bool missingFyBlocked = false;
                try { manager.SwitchFinancialYear(firstSocId, "FY_2099_00"); }
                catch { missingFyBlocked = true; }

                var enc = new EncryptionService(dataRoot);
                enc.ConfigureKey("CorrectKey#2026");
                bool wrongKeyRejected = !enc.VerifyPassphrase("WrongKey#0000");

                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "FailureScenarios",
                    TestName = "Duplicate, FK Violation, Missing FY, Wrong Key",
                    Status = dupBlocked && fkBlocked && missingFyBlocked && wrongKeyRejected ? "PASS" : "FAIL",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Details = $"DupBlocked={dupBlocked}, FkBlocked={fkBlocked}, MissingFyBlocked={missingFyBlocked}, WrongKeyRejected={wrongKeyRejected}"
                });

                // 7. Security: Path Traversal & ZIP-Slip Protection
                sw.Restart();
                bool pathTraversalBlocked = false;
                try { manager.Paths.ResolveFullPath(Path.Combine("..", "..", "evil.txt")); }
                catch (UnauthorizedAccessException) { pathTraversalBlocked = true; }

                bool zipSlipBlocked = false;
                var evilZip = Path.Combine(tempBase, "evil_zipslip.zip");
                using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
                {
                    var e = z.CreateEntry("../../evil_outside.txt");
                    using var writer = new StreamWriter(e.Open());
                    writer.Write("evil");
                }
                try
                {
                    RestoreEngine.SafeExtractZip(evilZip, Path.Combine(tempBase, "safe_out"));
                }
                catch (UnauthorizedAccessException)
                {
                    zipSlipBlocked = true;
                }
                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "Security",
                    TestName = "Path Traversal & ZIP-Slip Protection",
                    Status = pathTraversalBlocked && zipSlipBlocked ? "PASS" : "FAIL",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Details = $"PathTraversalBlocked={pathTraversalBlocked}, ZipSlipBlocked={zipSlipBlocked}"
                });
                // 8. 500-Society Registry Lookup Scale
                sw.Restart();
                for (int i = 101; i <= 500; i++)
                {
                    manager.Registry.RegisterSociety(Guid.NewGuid().ToString("D"), $"SOC_{i:D3}", $"Scale Society {i}", $"SOC_{i:D3}_0000");
                }
                var all500 = manager.Registry.ListSocieties();
                sw.Stop();
                results.Add(new Prompt10Result
                {
                    Category = "Scale",
                    TestName = "500 Societies Registry Scale",
                    Status = all500.Count == 500 ? "PASS" : "FAIL",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Details = $"TotalSocieties={all500.Count} registered & listed in {sw.ElapsedMilliseconds} ms"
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
