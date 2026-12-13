using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Integrity
{
    public enum DiagnosticSeverity
    {
        Information,
        Warning,
        Error,
        Critical
    }

    public sealed class DiagnosticIssue
    {
        public DiagnosticSeverity Severity { get; set; }
        public string Category { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? SuggestedCorrectionWorkflow { get; set; }
    }

    public sealed class DiagnosticsReport
    {
        public List<DiagnosticIssue> Issues { get; set; } = new();
        public int ChecksExecuted { get; set; }
        public bool HasCriticalOrError => Issues.Any(i => i.Severity == DiagnosticSeverity.Critical || i.Severity == DiagnosticSeverity.Error);
        public bool IsHealthy => !HasCriticalOrError;
    }

    /// <summary>
    /// Comprehensive read-only diagnostics for SQLite integrity, cross-DB references,
    /// attachment verification, and accounting reconciliation.
    /// NEVER modifies posted accounting records.
    /// </summary>
    public sealed class IntegrityDiagnosticsEngine
    {
        public DiagnosticsReport RunFullDiagnostics(DatabaseManager manager, int societyId, string fyCode)
        {
            var report = new DiagnosticsReport();
            var normFy = DatabasePathResolver.NormalizeFyCode(fyCode);

            var socEntry = manager.Registry.GetSociety(societyId);
            if (socEntry == null)
            {
                report.Issues.Add(new DiagnosticIssue
                {
                    Severity = DiagnosticSeverity.Critical,
                    Category = "Registry",
                    Code = "SOC_NOT_REGISTERED",
                    Message = $"Society {societyId} is not registered in system.sqlite.",
                    SuggestedCorrectionWorkflow = "Re-register or recover society via Settings -> Database."
                });
                return report;
            }

            var socDbPath = manager.Paths.GetSocietyDbFullPath(socEntry.RelativeFolderPath);
            var dbEntry = manager.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, societyId, normFy);
            if (dbEntry == null)
            {
                report.Issues.Add(new DiagnosticIssue
                {
                    Severity = DiagnosticSeverity.Critical,
                    Category = "Registry",
                    Code = "FY_NOT_REGISTERED",
                    Message = $"Financial year {normFy} is not registered for society {societyId}.",
                    SuggestedCorrectionWorkflow = "Create or re-link the financial year database."
                });
                return report;
            }
            var fyDbPath = manager.Paths.ResolveFullPath(dbEntry.RelativeDbPath);

            // 1. SQLite & Foreign Key Checks
            CheckSqlitePragmas(socDbPath, "Society DB", report);
            CheckSqlitePragmas(fyDbPath, $"FY DB ({normFy})", report);

            using var socConn = manager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                OperationType = "DIAGNOSTIC_READ"
            });

            using var fyConn = manager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = normFy,
                OperationType = "DIAGNOSTIC_READ"
            });

            // 2. Schema compatibility
            CheckSchemaVersion(socConn, "Society DB", 1, report);
            CheckSchemaVersion(fyConn, $"FY DB ({normFy})", 1, report);

            // 3. Cross-DB Reference Checks (MemberUid in FY -> society.sqlite)
            CheckCrossDbMemberReferences(socConn, fyConn, report);

            // 4. Attachment-Reference Validation
            var socFolder = Path.Combine(manager.Paths.RootPath, "Societies", socEntry.RelativeFolderPath);
            CheckAttachmentReferences(fyConn, socFolder, report);

            // 5. Accounting Integrity (strictly read-only!)
            CheckAccountingIntegrity(fyConn, report);

            // 6. Carry-forward consistency check (if CarryForwardBatch exists)
            CheckCarryForwardConsistency(fyConn, report);

            if (report.IsHealthy)
            {
                report.Issues.Add(new DiagnosticIssue
                {
                    Severity = DiagnosticSeverity.Information,
                    Category = "Summary",
                    Code = "ALL_CHECKS_PASSED",
                    Message = $"Executed {report.ChecksExecuted} integrity & accounting checks with 0 errors."
                });
            }

            return report;
        }

        private static void CheckSqlitePragmas(string dbPath, string label, DiagnosticsReport report)
        {
            report.ChecksExecuted++;
            var factory = new SqliteConnectionFactory($"Data Source={dbPath};", allowCreate: false);
            using var conn = factory.CreateOpenSqliteConnection();

            using (var intCmd = conn.CreateCommand())
            {
                intCmd.CommandText = "PRAGMA integrity_check;";
                var res = Convert.ToString(intCmd.ExecuteScalar());
                if (!string.Equals(res, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    report.Issues.Add(new DiagnosticIssue
                    {
                        Severity = DiagnosticSeverity.Critical,
                        Category = "SQLite",
                        Code = "INTEGRITY_CHECK_FAILED",
                        Message = $"{label} failed PRAGMA integrity_check: {res}",
                        SuggestedCorrectionWorkflow = "Restore from latest verified backup in Settings -> Database."
                    });
                }
            }

            report.ChecksExecuted++;
            using (var fkCmd = conn.CreateCommand())
            {
                fkCmd.CommandText = "PRAGMA foreign_key_check;";
                using var r = fkCmd.ExecuteReader();
                if (r.Read())
                {
                    report.Issues.Add(new DiagnosticIssue
                    {
                        Severity = DiagnosticSeverity.Critical,
                        Category = "Relational",
                        Code = "FOREIGN_KEY_VIOLATION",
                        Message = $"{label} contains foreign-key violations.",
                        SuggestedCorrectionWorkflow = "Inspect orphan child rows and repair via controlled utility."
                    });
                }
            }
        }

        private static void CheckSchemaVersion(SqliteConnection conn, string label, int minVer, DiagnosticsReport report)
        {
            report.ChecksExecuted++;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
            var ver = Convert.ToInt32(cmd.ExecuteScalar());
            if (ver < minVer)
            {
                report.Issues.Add(new DiagnosticIssue
                {
                    Severity = DiagnosticSeverity.Error,
                    Category = "Schema",
                    Code = "SCHEMA_INCOMPATIBLE",
                    Message = $"{label} schema version {ver} is below required minimum {minVer}.",
                    SuggestedCorrectionWorkflow = "Run pending migrations via DatabaseVersionManager."
                });
            }
        }

        private static void CheckCrossDbMemberReferences(SqliteConnection socConn, SqliteConnection fyConn, DiagnosticsReport report)
        {
            report.ChecksExecuted++;
            var validMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var mCmd = socConn.CreateCommand())
            {
                mCmd.CommandText = "SELECT MemberUid FROM SocMember WHERE IsDeleted = 0;";
                using var mr = mCmd.ExecuteReader();
                while (mr.Read()) validMembers.Add(mr.GetString(0));
            }

            var tablesToCheck = new[]
            {
                ("SocMemberBill", "MemberUid"),
                ("SocMemberNote", "MemberUid"),
                ("SocOpeningBalance", "MemberUid"),
                ("SocVoucherDetail", "MemberUid")
            };

            foreach (var (table, col) in tablesToCheck)
            {
                using var cmd = fyConn.CreateCommand();
                cmd.CommandText = $"SELECT DISTINCT {col} FROM {table} WHERE {col} IS NOT NULL AND {col} != '';";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var uid = r.GetString(0);
                    if (!validMembers.Contains(uid))
                    {
                        report.Issues.Add(new DiagnosticIssue
                        {
                            Severity = DiagnosticSeverity.Error,
                            Category = "CrossDBReference",
                            Code = "ORPHAN_MEMBER_UID",
                            Message = $"Table {table} references missing/deleted MemberUid '{uid}' not found in society.sqlite.",
                            SuggestedCorrectionWorkflow = "Restore the missing member record or map to a valid member via controlled admin workflow."
                        });
                    }
                }
            }
        }

        private static void CheckAttachmentReferences(SqliteConnection fyConn, string societyRootFolder, DiagnosticsReport report)
        {
            report.ChecksExecuted++;
            using var cmd = fyConn.CreateCommand();
            cmd.CommandText = "SELECT AttachmentUid, RelativeFilePath, Sha256 FROM AttachmentRef;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var uid = r.GetString(0);
                var relPath = r.GetString(1);
                var expectedHash = r.IsDBNull(2) ? null : r.GetString(2);
                var fullPath = Path.GetFullPath(Path.Combine(societyRootFolder, relPath));

                if (!File.Exists(fullPath))
                {
                    report.Issues.Add(new DiagnosticIssue
                    {
                        Severity = DiagnosticSeverity.Warning,
                        Category = "Attachments",
                        Code = "MISSING_ATTACHMENT_FILE",
                        Message = $"Attachment '{uid}' missing on disk at '{relPath}'.",
                        SuggestedCorrectionWorkflow = "Restore missing attachment from backup or re-upload document."
                    });
                }
                else if (!string.IsNullOrEmpty(expectedHash))
                {
                    using var sha = SHA256.Create();
                    using var fs = File.OpenRead(fullPath);
                    var actualHash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        report.Issues.Add(new DiagnosticIssue
                        {
                            Severity = DiagnosticSeverity.Error,
                            Category = "Attachments",
                            Code = "ATTACHMENT_CHECKSUM_MISMATCH",
                            Message = $"Attachment '{uid}' at '{relPath}' failed SHA-256 verification.",
                            SuggestedCorrectionWorkflow = "Replace corrupted file from verified backup."
                        });
                    }
                }
            }
        }

        private static void CheckAccountingIntegrity(SqliteConnection fyConn, DiagnosticsReport report)
        {
            // 1. Double-entry Debit == Credit per voucher
            report.ChecksExecuted++;
            using (var vCmd = fyConn.CreateCommand())
            {
                vCmd.CommandText = @"
                    SELECT h.VoucherId, h.VoucherType, h.VoucherNo, h.TotalAmount,
                           COALESCE(SUM(d.DrAmount), 0) AS SumDr,
                           COALESCE(SUM(d.CrAmount), 0) AS SumCr
                    FROM SocVoucherHeader h
                    LEFT JOIN SocVoucherDetail d ON d.VoucherId = h.VoucherId
                    GROUP BY h.VoucherId, h.VoucherType, h.VoucherNo, h.TotalAmount
                    HAVING ABS(COALESCE(SUM(d.DrAmount), 0) - COALESCE(SUM(d.CrAmount), 0)) > 0.009
                        OR ABS(h.TotalAmount - COALESCE(SUM(d.DrAmount), 0)) > 0.009;";
                using var r = vCmd.ExecuteReader();
                while (r.Read())
                {
                    var vType = r.GetString(1);
                    var vNo = r.GetString(2);
                    var hdrTotal = r.GetDecimal(3);
                    var dr = r.GetDecimal(4);
                    var cr = r.GetDecimal(5);
                    report.Issues.Add(new DiagnosticIssue
                    {
                        Severity = DiagnosticSeverity.Critical,
                        Category = "Accounting",
                        Code = "VOUCHER_UNBALANCED",
                        Message = $"Voucher {vType} #{vNo} is unbalanced (Header={hdrTotal:F2}, Dr={dr:F2}, Cr={cr:F2}).",
                        SuggestedCorrectionWorkflow = "Post a corrective Journal Voucher or reverse and re-enter via controlled workflow; do not alter posted rows directly."
                    });
                }
            }

            // 2. Member Bill header vs items & paid amount bounds
            report.ChecksExecuted++;
            using (var bCmd = fyConn.CreateCommand())
            {
                bCmd.CommandText = @"
                    SELECT BillId, BillNo, SubTotal, InterestAmount, TaxAmount, TotalAmount, PaidAmount
                    FROM SocMemberBill
                    WHERE ABS((SubTotal + InterestAmount + TaxAmount) - TotalAmount) > 0.009
                       OR PaidAmount < -0.001
                       OR PaidAmount > TotalAmount + 0.009;";
                using var r = bCmd.ExecuteReader();
                while (r.Read())
                {
                    var billNo = r.GetString(1);
                    var total = r.GetDecimal(5);
                    var paid = r.GetDecimal(6);
                    report.Issues.Add(new DiagnosticIssue
                    {
                        Severity = DiagnosticSeverity.Error,
                        Category = "Accounting",
                        Code = "BILL_TOTAL_OR_ALLOCATION_MISMATCH",
                        Message = $"Member Bill #{billNo} has inconsistent total or receipt allocation (Total={total:F2}, Paid={paid:F2}).",
                        SuggestedCorrectionWorkflow = "Issue a Member Credit/Debit Note or Receipt Reversal to reconcile."
                    });
                }
            }

            // 3. Opening Balance Trial Balance check
            report.ChecksExecuted++;
            using (var obCmd = fyConn.CreateCommand())
            {
                obCmd.CommandText = "SELECT COALESCE(SUM(DrAmount), 0), COALESCE(SUM(CrAmount), 0) FROM SocOpeningBalance;";
                using var r = obCmd.ExecuteReader();
                if (r.Read())
                {
                    var dr = r.GetDecimal(0);
                    var cr = r.GetDecimal(1);
                    if (Math.Abs(dr - cr) > 0.009m)
                    {
                        report.Issues.Add(new DiagnosticIssue
                        {
                            Severity = DiagnosticSeverity.Warning,
                            Category = "Accounting",
                            Code = "OPENING_BALANCE_DIFFERENCE",
                            Message = $"Opening balances do not match (Dr={dr:F2}, Cr={cr:F2}, Diff={Math.Abs(dr - cr):F2}).",
                            SuggestedCorrectionWorkflow = "Run Utilities -> Check Difference and adjust Opening Balances."
                        });
                    }
                }
            }
        }

        private static void CheckCarryForwardConsistency(SqliteConnection fyConn, DiagnosticsReport report)
        {
            report.ChecksExecuted++;
            try
            {
                using var cmd = fyConn.CreateCommand();
                cmd.CommandText = "SELECT BatchUid, SourceFYCode, DestinationFYCode, ReconciliationStatus FROM CarryForwardBatch WHERE ReconciliationStatus != 'BALANCED';";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    report.Issues.Add(new DiagnosticIssue
                    {
                        Severity = DiagnosticSeverity.Error,
                        Category = "CarryForward",
                        Code = "CARRY_FORWARD_VARIANCE",
                        Message = $"CarryForwardBatch {r.GetString(0)} ({r.GetString(1)} -> {r.GetString(2)}) status is {r.GetString(3)}.",
                        SuggestedCorrectionWorkflow = "Inspect source FY closing balances and opening entries."
                    });
                }
            }
            catch
            {
                // Table only exists on V2+ FY DBs
            }
        }
    }
}
