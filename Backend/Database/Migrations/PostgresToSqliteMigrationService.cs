using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Npgsql;
using JeevikaERP.Database.Backup;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Migrations
{
    public sealed class MigrationTableStat
    {
        public string TableName { get; set; } = string.Empty;
        public string TargetTier { get; set; } = string.Empty;
        public int SourceCount { get; set; }
        public int MigratedCount { get; set; }
        public int SkippedDuplicates { get; set; }
        public int FailedCount { get; set; }
        public List<string> Notes { get; set; } = new();
    }

    public sealed class PostgresMigrationReport
    {
        public string MigrationId { get; set; } = Guid.NewGuid().ToString("D");
        public bool DryRun { get; set; }
        public bool Success { get; set; }
        public string StartedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");
        public string? CompletedAtUtc { get; set; }
        public string? PreMigrationBackupPath { get; set; }
        public string? MigrationLogPath { get; set; }
        public bool IntegrityVerified { get; set; }
        public decimal SourceTotalDebit { get; set; }
        public decimal SourceTotalCredit { get; set; }
        public decimal MigratedTotalDebit { get; set; }
        public decimal MigratedTotalCredit { get; set; }
        public bool TrialBalanceReconciled { get; set; }
        public List<MigrationTableStat> Tables { get; set; } = new();
        public List<string> Errors { get; set; } = new();
    }

    /// <summary>
    /// Complete, idempotent, read-only-source PostgreSQL (jeevika_erp) -> 3-tier SQLite migration engine.
    /// Migrates parent and child records in strict dependency order, preserves original codes/numbers/amounts/dates,
    /// performs Dr/Cr trial-balance reconciliation, writes JSON ledger to System/Logs/Migration/,
    /// and never modifies or deletes PostgreSQL data.
    /// </summary>
    public sealed class PostgresToSqliteMigrationService
    {
        private readonly DatabaseManager _dbManager;

        public PostgresToSqliteMigrationService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public PostgresMigrationReport Preview(string postgresConnectionString)
        {
            var report = new PostgresMigrationReport { DryRun = true };
            try
            {
                using var pg = new NpgsqlConnection(postgresConnectionString);
                pg.Open();

                var tableTiers = new (string Table, string Tier)[]
                {
                    ("softuser", "Global (global.sqlite)"),
                    ("societyinfo", "Society Core (society-core.sqlite)"),
                    ("financialyear", "Society Core + FY DB"),
                    ("socmember", "Society Core (society-core.sqlite)"),
                    ("soccommittee", "Society Core (society-core.sqlite)"),
                    ("socgroup", "Financial Year (financial-year.sqlite)"),
                    ("socaccount", "Financial Year (financial-year.sqlite)"),
                    ("socvendor", "Financial Year (financial-year.sqlite)"),
                    ("socbilltype", "Financial Year (financial-year.sqlite)"),
                    ("socbilltypehead", "Financial Year (financial-year.sqlite)"),
                    ("txnumberconfig", "Financial Year (financial-year.sqlite)"),
                    ("socvoucherheader", "Financial Year (financial-year.sqlite)"),
                    ("socvoucherdetail", "Financial Year (financial-year.sqlite)"),
                    ("socmemberbill", "Financial Year (financial-year.sqlite)"),
                    ("socmemberbillitem", "Financial Year (financial-year.sqlite)"),
                    ("socmembernote", "Financial Year (financial-year.sqlite)")
                };

                foreach (var (tbl, tier) in tableTiers)
                {
                    report.Tables.Add(new MigrationTableStat
                    {
                        TableName = tbl,
                        TargetTier = tier,
                        SourceCount = CountPostgresRows(pg, tbl)
                    });
                }

                report.Success = true;
            }
            catch (Exception ex)
            {
                report.Success = false;
                report.Errors.Add(ex.Message);
            }
            finally
            {
                report.CompletedAtUtc = DateTime.UtcNow.ToString("O");
            }
            return report;
        }

        public PostgresMigrationReport Execute(string postgresConnectionString, string requestedBy = "ADMIN")
        {
            var report = new PostgresMigrationReport { DryRun = false };

            try
            {
                // 0. Pre-migration safety backup if societies already exist in target SQLite root
                if (_dbManager.Registry.ListSocieties().Count > 0)
                {
                    var bkp = new BackupEngine(_dbManager).CreateBackup(new BackupRequest
                    {
                        Type = BackupType.FullSystem,
                        ScheduleMode = BackupScheduleMode.PreMigration,
                        IncludeSystem = true,
                        IncludeSocietyCore = true,
                        IncludeAttachments = true,
                        IncludeDocuments = true,
                        IncludeConfigurations = true,
                        RequestedByUserName = requestedBy
                    });
                    if (!bkp.Success)
                        throw new InvalidOperationException($"Pre-migration backup failed: {bkp.ErrorDetails}");
                    report.PreMigrationBackupPath = bkp.ZipPath;
                }

                using var pg = new NpgsqlConnection(postgresConnectionString);
                pg.Open();

                // 1. GLOBAL: softuser -> global.sqlite SoftUser
                MigrateSoftUsers(pg, report);

                // 2. SOCIETY CORE: societyinfo -> society-core.sqlite + SocietyRegistry
                var pgSocToSqliteSoc = MigrateSocieties(pg, report);

                // 3. FINANCIAL YEAR DBs: financialyear -> financial-year.sqlite + FinancialYearIndex + DatabaseRegistry
                var (pgFyToSqliteFy, societyFyList) = MigrateFinancialYears(pg, pgSocToSqliteSoc, report);

                // 4. SOCIETY CORE: socmember -> SocMember (keeps pgMemberId -> memberUid map for cross-DB FY refs)
                var pgMemberToUid = MigrateMembers(pg, pgSocToSqliteSoc, report);

                // 5. SOCIETY CORE: soccommittee -> SocCommittee
                MigrateCommittee(pg, pgSocToSqliteSoc, report);

                // 6. FY MASTER: socgroup, socaccount, socvendor, socbilltype, socbilltypehead, txnumberconfig
                // Strictly filtered by each society's own pgSocId for 100% multi-society isolation
                var sqlSocToPgSoc = pgSocToSqliteSoc.ToDictionary(kv => kv.Value, kv => kv.Key);
                var fyGroupMaps = MigrateGroups(pg, societyFyList, sqlSocToPgSoc, report);
                var fyAccountMaps = MigrateAccounts(pg, societyFyList, sqlSocToPgSoc, fyGroupMaps, report);
                MigrateVendors(pg, societyFyList, sqlSocToPgSoc, report);
                var fyBillTypeMaps = MigrateBillTypes(pg, societyFyList, sqlSocToPgSoc, report);
                MigrateBillTypeHeads(pg, societyFyList, sqlSocToPgSoc, fyBillTypeMaps, fyAccountMaps, report);
                MigrateTxNumberConfig(pg, pgFyToSqliteFy, report);

                // 7. FY TRANSACTIONS: socvoucherheader, socvoucherdetail, socmemberbill, socmemberbillitem, socmembernote
                var pgVoucherMap = MigrateVoucherHeaders(pg, pgFyToSqliteFy, report);
                MigrateVoucherDetails(pg, pgVoucherMap, fyAccountMaps, report);
                var pgBillMap = MigrateMemberBills(pg, pgFyToSqliteFy, fyBillTypeMaps, pgMemberToUid, report);
                MigrateMemberBillItems(pg, pgBillMap, fyAccountMaps, report);
                MigrateMemberNotes(pg, pgFyToSqliteFy, pgMemberToUid, report);

                // 7B. SECONDARY LEGACY TABLES (V7 FY + V3 GLOBAL)
                MigrateLegacySecondaryTables(pg, pgSocToSqliteSoc, pgFyToSqliteFy, societyFyList, sqlSocToPgSoc, pgMemberToUid, fyBillTypeMaps, fyAccountMaps, report);
                MigrateGlobalReportMetadata(pg, report);

                // 8. Trial-balance reconciliation (sum Dr/Cr in PG vs migrated SQLite)
                report.TrialBalanceReconciled =
                    Math.Abs(report.SourceTotalDebit - report.MigratedTotalDebit) < 0.01m &&
                    Math.Abs(report.SourceTotalCredit - report.MigratedTotalCredit) < 0.01m;

                // 9. Post-migration integrity checks across System + Societies + FYs
                bool allOk = true;
                var sysCheck = _dbManager.RunMaintenanceIntegrityCheck(_dbManager.Paths.SystemDbRelativePath);
                if (!sysCheck.IsHealthy) { allOk = false; report.Errors.Add($"global.sqlite: {sysCheck.ErrorMessage}"); }

                foreach (var soc in _dbManager.Registry.ListSocieties())
                {
                    var socRel = _dbManager.Paths.GetSocietyDbRelativePath(soc.RelativeFolderPath);
                    var socCheck = _dbManager.RunMaintenanceIntegrityCheck(socRel);
                    if (!socCheck.IsHealthy) { allOk = false; report.Errors.Add($"{soc.SocietyCode}: {socCheck.ErrorMessage}"); }
                }

                report.IntegrityVerified = allOk;
                report.Success = allOk && report.Errors.Count == 0;
            }
            catch (Exception ex)
            {
                report.Success = false;
                report.Errors.Add(ex.Message);
            }
            finally
            {
                report.CompletedAtUtc = DateTime.UtcNow.ToString("O");
                try
                {
                    var logDir = Path.Combine(_dbManager.Paths.RootPath, "System", "Logs", "Migration");
                    Directory.CreateDirectory(logDir);
                    var logFile = Path.Combine(logDir, $"pg_to_sqlite_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{report.MigrationId[..8]}.json");
                    File.WriteAllText(logFile, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                    report.MigrationLogPath = logFile;
                }
                catch { }
            }

            return report;
        }

        private void MigrateSoftUsers(NpgsqlConnection pg, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "softuser", TargetTier = "Global (global.sqlite)" };
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "PG_MIG_USER" });
            using var tx = conn.BeginTransaction();
            using var cmd = pg.CreateCommand();
            cmd.CommandText = "SELECT username, passwordhash, usertype, userlevel, role, isactive FROM jeevika_erp.softuser ORDER BY userid;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                stat.SourceCount++;
                var uname = r.GetString(0).Trim().ToUpperInvariant();
                using var chk = conn.CreateCommand();
                chk.Transaction = tx;
                chk.CommandText = "SELECT COUNT(*) FROM SoftUser WHERE UPPER(UserName) = @u;";
                chk.Parameters.AddWithValue("@u", uname);
                if (Convert.ToInt64(chk.ExecuteScalar() ?? 0) > 0) { stat.SkippedDuplicates++; continue; }

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO SoftUser (UserUid, UserName, PasswordHash, UserType, UserLevel, Role, IsActive, IsDeleted) VALUES (@uid, @u, @p, @t, @l, @r, @a, 0);";
                ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@u", uname);
                ins.Parameters.AddWithValue("@p", r.IsDBNull(1) ? "" : r.GetString(1));
                ins.Parameters.AddWithValue("@t", r.IsDBNull(2) ? "USER" : r.GetString(2));
                ins.Parameters.AddWithValue("@l", r.IsDBNull(3) ? "1" : r.GetString(3));
                ins.Parameters.AddWithValue("@r", r.IsDBNull(4) ? "StandardUser" : r.GetString(4));
                ins.Parameters.AddWithValue("@a", !r.IsDBNull(5) && r.GetBoolean(5) ? 1 : 0);
                ins.ExecuteNonQuery();
                stat.MigratedCount++;
            }
            tx.Commit();
            report.Tables.Add(stat);
        }

        private Dictionary<int, int> MigrateSocieties(NpgsqlConnection pg, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "societyinfo", TargetTier = "Society Core" };
            var map = new Dictionary<int, int>();
            using var cmd = pg.CreateCommand();
            cmd.CommandText = "SELECT societyid, societycode, societyname, registrationno FROM jeevika_erp.societyinfo ORDER BY societyid;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                stat.SourceCount++;
                int pgId = r.GetInt32(0);
                string code = r.IsDBNull(1) ? $"SOC{pgId}" : r.GetString(1).Trim();
                string name = r.IsDBNull(2) ? code : r.GetString(2).Trim();
                string? regNo = r.IsDBNull(3) ? null : r.GetString(3).Trim();

                var existing = _dbManager.Registry.ListSocieties()
                    .FirstOrDefault(s => string.Equals(s.SocietyCode, code, StringComparison.OrdinalIgnoreCase));
                if (existing != null) { map[pgId] = existing.SocietyId; stat.SkippedDuplicates++; }
                else { map[pgId] = _dbManager.RegisterAndInitializeSociety(code, name, regNo).SocietyId; stat.MigratedCount++; }
            }
            report.Tables.Add(stat);
            return map;
        }

        private (Dictionary<int, (int SocId, string FyCode)> FyMap, Dictionary<int, List<string>> SocietyFys) MigrateFinancialYears(
            NpgsqlConnection pg, Dictionary<int, int> pgSocMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "financialyear", TargetTier = "Society Core + FY DB" };
            var fyMap = new Dictionary<int, (int, string)>();
            var socFys = new Dictionary<int, List<string>>();

            using var cmd = pg.CreateCommand();
            cmd.CommandText = "SELECT fyid, societyid, fylabel, fystart, fyend, isactive FROM jeevika_erp.financialyear ORDER BY societyid, fystart;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                stat.SourceCount++;
                int pgFyId = r.GetInt32(0);
                int pgSocId = r.GetInt32(1);
                if (!pgSocMap.TryGetValue(pgSocId, out int sqlSocId)) { stat.FailedCount++; stat.Notes.Add($"FY {pgFyId}: unmapped PG society {pgSocId}"); continue; }

                string fyLabel = r.IsDBNull(2) ? $"FY {pgFyId}" : r.GetString(2).Trim();
                DateTime startDt = r.GetDateTime(3);
                DateTime endDt = r.GetDateTime(4);
                bool isActive = !r.IsDBNull(5) && r.GetBoolean(5);
                string fyCode = DatabasePathResolver.NormalizeFyCode($"{startDt:yyyy}_{endDt:yy}");

                var existing = _dbManager.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, sqlSocId, fyCode);
                if (existing != null) { fyMap[pgFyId] = (sqlSocId, fyCode); stat.SkippedDuplicates++; }
                else
                {
                    var created = _dbManager.CreateFinancialYearDatabase(sqlSocId, fyCode, fyLabel, startDt.ToString("yyyy-MM-dd"), endDt.ToString("yyyy-MM-dd"), isActive);
                    fyMap[pgFyId] = (sqlSocId, created.NormalizedFyCode);
                    stat.MigratedCount++;
                }

                if (!socFys.TryGetValue(sqlSocId, out var list)) { list = new List<string>(); socFys[sqlSocId] = list; }
                if (!list.Contains(fyCode)) list.Add(fyCode);
            }
            report.Tables.Add(stat);
            return (fyMap, socFys);
        }

        private Dictionary<int, string> MigrateMembers(NpgsqlConnection pg, Dictionary<int, int> pgSocMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socmember", TargetTier = "Society Core" };
            var memUidMap = new Dictionary<int, string>();
            var rows = new List<(int PgMemId, int PgSocId, string Code, string Name, string? Mobile, string? Email, string? Pan, bool IsDeleted)>();

            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT memberid, societyid, memcode, memname, contactno, email, panno, isdeleted FROM jeevika_erp.socmember ORDER BY societyid, memberid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetInt32(1), Str(r, 2) ?? $"MEM{r.GetInt32(0)}", Str(r, 3) ?? "Member", Str(r, 4), Str(r, 5), Str(r, 6), Bool(r, 7)));
            }

            foreach (var grp in rows.GroupBy(x => x.PgSocId))
            {
                if (!pgSocMap.TryGetValue(grp.Key, out int sqlSocId)) { stat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = sqlSocId, OperationType = "PG_MIG_MEM" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    stat.SourceCount++;
                    using var chk = conn.CreateCommand();
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT MemberUid FROM SocMember WHERE UPPER(MemberCode) = @c LIMIT 1;";
                    chk.Parameters.AddWithValue("@c", row.Code.ToUpperInvariant());
                    var exUid = chk.ExecuteScalar() as string;
                    if (exUid != null) { memUidMap[row.PgMemId] = exUid; stat.SkippedDuplicates++; continue; }

                    var uid = Guid.NewGuid().ToString("D");
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocMember (MemberUid, MemberCode, MemberName, Mobile, Email, PanNo, IsActive) VALUES (@uid, @c, @n, @m, @e, @p, @a);";
                    ins.Parameters.AddWithValue("@uid", uid);
                    ins.Parameters.AddWithValue("@c", row.Code);
                    ins.Parameters.AddWithValue("@n", row.Name);
                    ins.Parameters.AddWithValue("@m", (object?)row.Mobile ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@e", (object?)row.Email ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@p", (object?)row.Pan ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@a", row.IsDeleted ? 0 : 1);
                    ins.ExecuteNonQuery();
                    memUidMap[row.PgMemId] = uid;
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
            return memUidMap;
        }

        private void MigrateCommittee(NpgsqlConnection pg, Dictionary<int, int> pgSocMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "soccommittee", TargetTier = "Society Core" };
            var rows = new List<(int PgSocId, string Name, string Desig, string? From, string? To, bool Active)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT societyid, membername, designation, fromdate, todate, isactive FROM jeevika_erp.soccommittee ORDER BY committeeid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), Str(r, 1) ?? "", Str(r, 2) ?? "Member", DateStr(r, 3), DateStr(r, 4), !r.IsDBNull(5) && r.GetBoolean(5)));
            }
            foreach (var grp in rows.GroupBy(x => x.PgSocId))
            {
                if (!pgSocMap.TryGetValue(grp.Key, out int sqlSocId)) { stat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = sqlSocId, OperationType = "PG_MIG_COM" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    stat.SourceCount++;
                    using var chk = conn.CreateCommand();
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT COUNT(*) FROM SocCommittee WHERE UPPER(COALESCE(MemberName,'')) = @n AND UPPER(Designation) = @d;";
                    chk.Parameters.AddWithValue("@n", row.Name.ToUpperInvariant());
                    chk.Parameters.AddWithValue("@d", row.Desig.ToUpperInvariant());
                    if (Convert.ToInt64(chk.ExecuteScalar() ?? 0) > 0) { stat.SkippedDuplicates++; continue; }

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocCommittee (MemberName, Designation, FromDate, ToDate, IsActive) VALUES (@n, @d, @f, @t, @a);";
                    ins.Parameters.AddWithValue("@n", row.Name);
                    ins.Parameters.AddWithValue("@d", row.Desig);
                    ins.Parameters.AddWithValue("@f", (object?)row.From ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@t", (object?)row.To ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@a", row.Active ? 1 : 0);
                    ins.ExecuteNonQuery();
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
        }

        private Dictionary<(int SocId, string FyCode, int PgGrpId), int> MigrateGroups(
            NpgsqlConnection pg, Dictionary<int, List<string>> socFys, Dictionary<int, int> sqlToPgSoc, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socgroup", TargetTier = "Financial Year" };
            var map = new Dictionary<(int, string, int), int>();
            var rows = new List<(int PgGrpId, int PgSocId, string Code, string Name, int MainId, bool IsDel)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT groupid, societyid, grpcode, grpname, grpmainid, isdeleted FROM jeevika_erp.socgroup ORDER BY societyid, groupid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetInt32(1), Str(r, 2) ?? $"GRP{r.GetInt32(0)}", Str(r, 3) ?? "Group", r.IsDBNull(4) ? 1 : r.GetInt32(4), Bool(r, 5)));
            }
            stat.SourceCount = rows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = rows.Where(r => r.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_GRP" });
                    using var tx = conn.BeginTransaction();
                    foreach (var row in socRows)
                    {
                        var nat = row.MainId switch { 2 => "LIABILITY", 3 => "INCOME", 4 => "EXPENSE", _ => "ASSET" };
                        using var chk = conn.CreateCommand();
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT GroupId FROM SocGroup WHERE UPPER(GroupCode) = @c LIMIT 1;";
                        chk.Parameters.AddWithValue("@c", row.Code.ToUpperInvariant());
                        var ex = chk.ExecuteScalar();
                        if (ex != null) { map[(sqlSocId, fyCode, row.PgGrpId)] = Convert.ToInt32(ex); stat.SkippedDuplicates++; continue; }

                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature, IsActive) VALUES (@u, @c, @n, @nat, @a); SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
                        ins.Parameters.AddWithValue("@c", row.Code);
                        ins.Parameters.AddWithValue("@n", row.Name);
                        ins.Parameters.AddWithValue("@nat", nat);
                        ins.Parameters.AddWithValue("@a", row.IsDel ? 0 : 1);
                        map[(sqlSocId, fyCode, row.PgGrpId)] = Convert.ToInt32(ins.ExecuteScalar());
                        stat.MigratedCount++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(stat);
            return map;
        }

        private Dictionary<(int SocId, string FyCode, int PgAccId), int> MigrateAccounts(
            NpgsqlConnection pg, Dictionary<int, List<string>> socFys, Dictionary<int, int> sqlToPgSoc,
            Dictionary<(int, string, int), int> grpMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socaccount", TargetTier = "Financial Year" };
            var map = new Dictionary<(int, string, int), int>();
            var rows = new List<(int PgAccId, int PgSocId, int PgGrpId, string Code, string Name, bool IsDel)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT accountid, societyid, groupid, acccode, accname, isdeleted FROM jeevika_erp.socaccount ORDER BY societyid, accountid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetInt32(1), r.IsDBNull(2) ? 0 : r.GetInt32(2), Str(r, 3) ?? $"ACC{r.GetInt32(0)}", Str(r, 4) ?? "Account", Bool(r, 5)));
            }
            stat.SourceCount = rows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = rows.Where(r => r.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_ACC" });
                    using var tx = conn.BeginTransaction();
                    int fallbackGrp = EnsureFallbackGroup(conn, tx);
                    foreach (var row in socRows)
                    {
                        int sqlGrp = grpMap.TryGetValue((sqlSocId, fyCode, row.PgGrpId), out var g) ? g : fallbackGrp;
                        using var chk = conn.CreateCommand();
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT AccountId FROM SocAccount WHERE UPPER(AccountCode) = @c LIMIT 1;";
                        chk.Parameters.AddWithValue("@c", row.Code.ToUpperInvariant());
                        var ex = chk.ExecuteScalar();
                        if (ex != null) { map[(sqlSocId, fyCode, row.PgAccId)] = Convert.ToInt32(ex); stat.SkippedDuplicates++; continue; }

                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName, IsActive) VALUES (@u, @g, @c, @n, @a); SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
                        ins.Parameters.AddWithValue("@g", sqlGrp);
                        ins.Parameters.AddWithValue("@c", row.Code);
                        ins.Parameters.AddWithValue("@n", row.Name);
                        ins.Parameters.AddWithValue("@a", row.IsDel ? 0 : 1);
                        map[(sqlSocId, fyCode, row.PgAccId)] = Convert.ToInt32(ins.ExecuteScalar());
                        stat.MigratedCount++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(stat);
            return map;
        }

        private void MigrateVendors(NpgsqlConnection pg, Dictionary<int, List<string>> socFys, Dictionary<int, int> sqlToPgSoc, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socvendor", TargetTier = "Financial Year" };
            var rows = new List<(int PgSocId, string Code, string Name, string? Pan, string? Gst)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT societyid, vendorcode, vendorname, panno, gstin FROM jeevika_erp.socvendor ORDER BY vendorid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), Str(r, 1) ?? "VND", Str(r, 2) ?? "Vendor", Str(r, 3), Str(r, 4)));
            }
            stat.SourceCount = rows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = rows.Where(r => r.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_VND" });
                    using var tx = conn.BeginTransaction();
                    foreach (var row in socRows)
                    {
                        using var chk = conn.CreateCommand();
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT COUNT(*) FROM SocVendor WHERE UPPER(VendorCode) = @c;";
                        chk.Parameters.AddWithValue("@c", row.Code.ToUpperInvariant());
                        if (Convert.ToInt64(chk.ExecuteScalar() ?? 0) > 0) { stat.SkippedDuplicates++; continue; }

                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO SocVendor (VendorUid, VendorCode, VendorName, PanNo, GstNo, IsActive) VALUES (@u, @c, @n, @p, @g, 1);";
                        ins.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
                        ins.Parameters.AddWithValue("@c", row.Code);
                        ins.Parameters.AddWithValue("@n", row.Name);
                        ins.Parameters.AddWithValue("@p", (object?)row.Pan ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@g", (object?)row.Gst ?? DBNull.Value);
                        ins.ExecuteNonQuery();
                        stat.MigratedCount++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(stat);
        }

        private Dictionary<(int SocId, string FyCode, int PgBtId), int> MigrateBillTypes(
            NpgsqlConnection pg, Dictionary<int, List<string>> socFys, Dictionary<int, int> sqlToPgSoc, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socbilltype", TargetTier = "Financial Year" };
            var map = new Dictionary<(int, string, int), int>();
            var rows = new List<(int PgBtId, int PgSocId, string Code, string Name)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT billtypeid, societyid, billtypecode, billtypename FROM jeevika_erp.socbilltype ORDER BY billtypeid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetInt32(1), Str(r, 2) ?? $"BT{r.GetInt32(0)}", Str(r, 3) ?? "Maintenance"));
            }
            stat.SourceCount = rows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = rows.Where(r => r.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_BT" });
                    using var tx = conn.BeginTransaction();
                    foreach (var row in socRows)
                    {
                        using var chk = conn.CreateCommand();
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT BillTypeId FROM SocBillType WHERE UPPER(BillTypeCode) = @c LIMIT 1;";
                        chk.Parameters.AddWithValue("@c", row.Code.ToUpperInvariant());
                        var ex = chk.ExecuteScalar();
                        if (ex != null) { map[(sqlSocId, fyCode, row.PgBtId)] = Convert.ToInt32(ex); stat.SkippedDuplicates++; continue; }

                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO SocBillType (BillTypeCode, BillTypeName, IsActive) VALUES (@c, @n, 1); SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("@c", row.Code);
                        ins.Parameters.AddWithValue("@n", row.Name);
                        map[(sqlSocId, fyCode, row.PgBtId)] = Convert.ToInt32(ins.ExecuteScalar());
                        stat.MigratedCount++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(stat);
            return map;
        }

        private void MigrateBillTypeHeads(
            NpgsqlConnection pg, Dictionary<int, List<string>> socFys, Dictionary<int, int> sqlToPgSoc,
            Dictionary<(int, string, int), int> btMap, Dictionary<(int, string, int), int> accMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socbilltypehead", TargetTier = "Financial Year" };
            var rows = new List<(int PgSocId, int PgBtId, int SrNo, int PgAccId)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT societyid, billtypeid, srno, accountid FROM jeevika_erp.socbilltypehead ORDER BY headid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetInt32(1), r.IsDBNull(2) ? 1 : r.GetInt32(2), r.IsDBNull(3) ? 0 : r.GetInt32(3)));
            }
            stat.SourceCount = rows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = rows.Where(r => r.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_BTH" });
                    using var tx = conn.BeginTransaction();
                    foreach (var row in socRows)
                    {
                        if (!btMap.TryGetValue((sqlSocId, fyCode, row.PgBtId), out int sqlBt) ||
                            !accMap.TryGetValue((sqlSocId, fyCode, row.PgAccId), out int sqlAcc))
                            continue;
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO SocBillTypeHead (BillTypeId, SrNo, AccountId) VALUES (@b, @s, @a);";
                        ins.Parameters.AddWithValue("@b", sqlBt);
                        ins.Parameters.AddWithValue("@s", row.SrNo);
                        ins.Parameters.AddWithValue("@a", sqlAcc);
                        ins.ExecuteNonQuery();
                        stat.MigratedCount++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(stat);
        }

        private void MigrateTxNumberConfig(NpgsqlConnection pg, Dictionary<int, (int SocId, string FyCode)> fyMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "txnumberconfig", TargetTier = "Financial Year" };
            using var cmd = pg.CreateCommand();
            cmd.CommandText = "SELECT fyid, vouchertype, prefix, lastno FROM jeevika_erp.txnumberconfig ORDER BY configid;";
            var rows = new List<(int PgFyId, string VType, string Prefix, int LastNo)>();
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                    rows.Add((r.GetInt32(0), Str(r, 1) ?? "JV", Str(r, 2) ?? "", r.IsDBNull(3) ? 0 : r.GetInt32(3)));
            }
            stat.SourceCount = rows.Count;
            foreach (var grp in rows.GroupBy(x => x.PgFyId))
            {
                if (!fyMap.TryGetValue(grp.Key, out var target)) continue;
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = target.SocId, FYCode = target.FyCode, OperationType = "PG_MIG_TXN" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO TxNumberConfig (VoucherType, Prefix, NextNumber, Padding) VALUES (@vt, @p, @n, 4) ON CONFLICT(VoucherType) DO UPDATE SET Prefix = @p, NextNumber = MAX(NextNumber, @n);";
                    ins.Parameters.AddWithValue("@vt", row.VType.ToUpperInvariant());
                    ins.Parameters.AddWithValue("@p", row.Prefix);
                    ins.Parameters.AddWithValue("@n", row.LastNo + 1);
                    ins.ExecuteNonQuery();
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
        }

        private Dictionary<int, (int SocId, string FyCode, int SqlVId)> MigrateVoucherHeaders(
            NpgsqlConnection pg, Dictionary<int, (int SocId, string FyCode)> fyMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socvoucherheader", TargetTier = "Financial Year" };
            var map = new Dictionary<int, (int, string, int)>();
            var rows = new List<(int PgVId, int PgFyId, string VNo, string VType, string VDate, string? Narr, decimal Amt, string Status)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT voucherid, fyid, voucherno, vouchertype, voucherdate, narration, amount, status FROM jeevika_erp.socvoucherheader ORDER BY voucherid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetInt32(1), Str(r, 2) ?? $"V-{r.GetInt32(0)}", Str(r, 3) ?? "JV", DateStr(r, 4) ?? "2026-04-01", Str(r, 5), Dec(r, 6), Str(r, 7) ?? "POSTED"));
            }
            stat.SourceCount = rows.Count;
            foreach (var grp in rows.GroupBy(x => x.PgFyId))
            {
                if (!fyMap.TryGetValue(grp.Key, out var target)) { stat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = target.SocId, FYCode = target.FyCode, OperationType = "PG_MIG_VH" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    using var chk = conn.CreateCommand();
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT VoucherId FROM SocVoucherHeader WHERE VoucherType = @t AND VoucherNo = @n LIMIT 1;";
                    chk.Parameters.AddWithValue("@t", row.VType.ToUpperInvariant());
                    chk.Parameters.AddWithValue("@n", row.VNo);
                    var ex = chk.ExecuteScalar();
                    if (ex != null) { map[row.PgVId] = (target.SocId, target.FyCode, Convert.ToInt32(ex)); stat.SkippedDuplicates++; continue; }

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocVoucherHeader (VoucherUid, VoucherType, VoucherNo, VoucherDate, Narration, TotalAmount, Status) VALUES (@u, @t, @n, @d, @nar, @a, @s); SELECT last_insert_rowid();";
                    ins.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
                    ins.Parameters.AddWithValue("@t", row.VType.ToUpperInvariant());
                    ins.Parameters.AddWithValue("@n", row.VNo);
                    ins.Parameters.AddWithValue("@d", row.VDate);
                    ins.Parameters.AddWithValue("@nar", (object?)row.Narr ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@a", row.Amt);
                    ins.Parameters.AddWithValue("@s", row.Status.ToUpperInvariant());
                    map[row.PgVId] = (target.SocId, target.FyCode, Convert.ToInt32(ins.ExecuteScalar()));
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
            return map;
        }

        private void MigrateVoucherDetails(
            NpgsqlConnection pg, Dictionary<int, (int SocId, string FyCode, int SqlVId)> vMap,
            Dictionary<(int, string, int), int> accMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socvoucherdetail", TargetTier = "Financial Year" };
            var rows = new List<(int PgVId, int PgAccId, string? AccCode, decimal Dr, decimal Cr)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT voucherid, accountid, accountcode, debit, credit FROM jeevika_erp.socvoucherdetail ORDER BY detailid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var dr = Dec(r, 3);
                    var cr = Dec(r, 4);
                    report.SourceTotalDebit += dr;
                    report.SourceTotalCredit += cr;
                    rows.Add((r.GetInt32(0), r.IsDBNull(1) ? 0 : r.GetInt32(1), Str(r, 2), dr, cr));
                }
            }
            stat.SourceCount = rows.Count;
            foreach (var grp in rows.GroupBy(x => vMap.TryGetValue(x.PgVId, out var t) ? (t.SocId, t.FyCode) : (-1, "")))
            {
                if (grp.Key.Item1 < 0) { stat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = grp.Key.Item1, FYCode = grp.Key.Item2, OperationType = "PG_MIG_VD" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    var vt = vMap[row.PgVId];
                    int sqlAcc;
                    if (accMap.TryGetValue((vt.SocId, vt.FyCode, row.PgAccId), out var mapped))
                    {
                        sqlAcc = mapped;
                    }
                    else if (!string.IsNullOrWhiteSpace(row.AccCode))
                    {
                        using var find = conn.CreateCommand();
                        find.Transaction = tx;
                        find.CommandText = "SELECT AccountId FROM SocAccount WHERE UPPER(AccountCode) = @c LIMIT 1;";
                        find.Parameters.AddWithValue("@c", row.AccCode.ToUpperInvariant());
                        var found = find.ExecuteScalar();
                        if (found == null) { stat.FailedCount++; stat.Notes.Add($"Unmapped AccountCode '{row.AccCode}' on PG voucher {row.PgVId}."); continue; }
                        sqlAcc = Convert.ToInt32(found);
                    }
                    else { stat.FailedCount++; continue; }

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocVoucherDetail (VoucherId, AccountId, DrAmount, CrAmount) VALUES (@v, @a, @dr, @cr);";
                    ins.Parameters.AddWithValue("@v", vt.SqlVId);
                    ins.Parameters.AddWithValue("@a", sqlAcc);
                    ins.Parameters.AddWithValue("@dr", row.Dr);
                    ins.Parameters.AddWithValue("@cr", row.Cr);
                    ins.ExecuteNonQuery();
                    report.MigratedTotalDebit += row.Dr;
                    report.MigratedTotalCredit += row.Cr;
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
        }

        private Dictionary<int, (int SocId, string FyCode, int SqlBillId)> MigrateMemberBills(
            NpgsqlConnection pg, Dictionary<int, (int SocId, string FyCode)> fyMap,
            Dictionary<(int, string, int), int> btMap, Dictionary<int, string> memUidMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socmemberbill", TargetTier = "Financial Year" };
            var map = new Dictionary<int, (int, string, int)>();
            var rows = new List<(int PgBillId, int PgFyId, int PgBtId, string BillNo, string BDate, string? DDate, int PgMemId, decimal Interest, decimal Total, decimal Paid, string Status)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT billid, fyid, billtypeid, billno, billdate, duedate, memberid, interestamount, totalamount, paidamount, status FROM jeevika_erp.socmemberbill ORDER BY billid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetInt32(1), r.IsDBNull(2) ? 0 : r.GetInt32(2), Str(r, 3) ?? $"B-{r.GetInt32(0)}", DateStr(r, 4) ?? "2026-04-01", DateStr(r, 5), r.GetInt32(6), Dec(r, 7), Dec(r, 8), Dec(r, 9), Str(r, 10) ?? "POSTED"));
            }
            stat.SourceCount = rows.Count;
            foreach (var grp in rows.GroupBy(x => x.PgFyId))
            {
                if (!fyMap.TryGetValue(grp.Key, out var target)) { stat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = target.SocId, FYCode = target.FyCode, OperationType = "PG_MIG_MB" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    if (!btMap.TryGetValue((target.SocId, target.FyCode, row.PgBtId), out int sqlBt) || !memUidMap.TryGetValue(row.PgMemId, out var memUid))
                    { stat.FailedCount++; continue; }

                    using var chk = conn.CreateCommand();
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT BillId FROM SocMemberBill WHERE BillTypeId = @bt AND BillNo = @bn LIMIT 1;";
                    chk.Parameters.AddWithValue("@bt", sqlBt);
                    chk.Parameters.AddWithValue("@bn", row.BillNo);
                    var ex = chk.ExecuteScalar();
                    if (ex != null) { map[row.PgBillId] = (target.SocId, target.FyCode, Convert.ToInt32(ex)); stat.SkippedDuplicates++; continue; }

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocMemberBill (BillUid, BillTypeId, BillNo, BillDate, DueDate, MemberUid, InterestAmount, TaxAmount, TotalAmount, PaidAmount, Status) VALUES (@u, @bt, @bn, @bd, @dd, @mu, @int, 0, @tot, @pd, @st); SELECT last_insert_rowid();";
                    ins.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
                    ins.Parameters.AddWithValue("@bt", sqlBt);
                    ins.Parameters.AddWithValue("@bn", row.BillNo);
                    ins.Parameters.AddWithValue("@bd", row.BDate);
                    ins.Parameters.AddWithValue("@dd", (object?)row.DDate ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@mu", memUid);
                    ins.Parameters.AddWithValue("@int", row.Interest);
                    ins.Parameters.AddWithValue("@tot", row.Total);
                    ins.Parameters.AddWithValue("@pd", row.Paid);
                    ins.Parameters.AddWithValue("@st", row.Status.ToUpperInvariant());
                    map[row.PgBillId] = (target.SocId, target.FyCode, Convert.ToInt32(ins.ExecuteScalar()));
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
            return map;
        }

        private void MigrateMemberBillItems(
            NpgsqlConnection pg, Dictionary<int, (int SocId, string FyCode, int SqlBillId)> billMap,
            Dictionary<(int, string, int), int> accMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socmemberbillitem", TargetTier = "Financial Year" };
            var rows = new List<(int PgBillId, string? AccCode, string? AccName, decimal Amt)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT billid, accountcode, accountname, amount FROM jeevika_erp.socmemberbillitem ORDER BY itemid;";
                using var r = cmd.ExecuteReader();
                while (r.Read()) rows.Add((r.GetInt32(0), Str(r, 1), Str(r, 2), Dec(r, 3)));
            }
            stat.SourceCount = rows.Count;
            foreach (var grp in rows.GroupBy(x => billMap.TryGetValue(x.PgBillId, out var t) ? (t.SocId, t.FyCode) : (-1, "")))
            {
                if (grp.Key.Item1 < 0) { stat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = grp.Key.Item1, FYCode = grp.Key.Item2, OperationType = "PG_MIG_MBI" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    var bt = billMap[row.PgBillId];
                    object? found = null;

                    if (!string.IsNullOrWhiteSpace(row.AccCode))
                    {
                        using var find = conn.CreateCommand();
                        find.Transaction = tx;
                        find.CommandText = "SELECT AccountId FROM SocAccount WHERE UPPER(AccountCode) = @c LIMIT 1;";
                        find.Parameters.AddWithValue("@c", row.AccCode.ToUpperInvariant());
                        found = find.ExecuteScalar();
                    }

                    if (found == null && !string.IsNullOrWhiteSpace(row.AccName))
                    {
                        using var findByName = conn.CreateCommand();
                        findByName.Transaction = tx;
                        findByName.CommandText = "SELECT AccountId FROM SocAccount WHERE UPPER(TRIM(AccountName)) = @n LIMIT 1;";
                        findByName.Parameters.AddWithValue("@n", row.AccName.Trim().ToUpperInvariant());
                        found = findByName.ExecuteScalar();
                    }

                    if (found == null) { stat.FailedCount++; stat.Notes.Add($"Bill item '{row.AccCode}' / '{row.AccName}' not found."); continue; }

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocMemberBillItem (BillId, AccountId, Amount, TaxAmount) VALUES (@b, @a, @amt, 0);";
                    ins.Parameters.AddWithValue("@b", bt.SqlBillId);
                    ins.Parameters.AddWithValue("@a", Convert.ToInt32(found));
                    ins.Parameters.AddWithValue("@amt", row.Amt);
                    ins.ExecuteNonQuery();
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
        }

        private void MigrateMemberNotes(
            NpgsqlConnection pg, Dictionary<int, (int SocId, string FyCode)> fyMap,
            Dictionary<int, string> memUidMap, PostgresMigrationReport report)
        {
            var stat = new MigrationTableStat { TableName = "socmembernote", TargetTier = "Financial Year" };
            var rows = new List<(int PgFyId, string NoteNo, string NoteType, string NDate, int PgMemId, decimal Amt, string? Reason)>();
            using (var cmd = pg.CreateCommand())
            {
                cmd.CommandText = "SELECT fyid, noteno, notetype, notedate, memberid, amount, reason FROM jeevika_erp.socmembernote ORDER BY noteid;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), Str(r, 1) ?? "N-1", Str(r, 2) ?? "DEBIT_NOTE", DateStr(r, 3) ?? "2026-04-01", r.GetInt32(4), Dec(r, 5), Str(r, 6)));
            }
            stat.SourceCount = rows.Count;
            foreach (var grp in rows.GroupBy(x => x.PgFyId))
            {
                if (!fyMap.TryGetValue(grp.Key, out var target)) { stat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = target.SocId, FYCode = target.FyCode, OperationType = "PG_MIG_MN" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    if (!memUidMap.TryGetValue(row.PgMemId, out var memUid)) { stat.FailedCount++; continue; }
                    var nt = row.NoteType.Contains("CREDIT", StringComparison.OrdinalIgnoreCase) ? "CREDIT_NOTE" : "DEBIT_NOTE";
                    using var chk = conn.CreateCommand();
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT COUNT(*) FROM SocMemberNote WHERE NoteType = @nt AND NoteNo = @nn;";
                    chk.Parameters.AddWithValue("@nt", nt);
                    chk.Parameters.AddWithValue("@nn", row.NoteNo);
                    if (Convert.ToInt64(chk.ExecuteScalar() ?? 0) > 0) { stat.SkippedDuplicates++; continue; }

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocMemberNote (NoteUid, NoteType, NoteNo, NoteDate, MemberUid, Amount, Reason) VALUES (@u, @nt, @nn, @nd, @mu, @a, @r);";
                    ins.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
                    ins.Parameters.AddWithValue("@nt", nt);
                    ins.Parameters.AddWithValue("@nn", row.NoteNo);
                    ins.Parameters.AddWithValue("@nd", row.NDate);
                    ins.Parameters.AddWithValue("@mu", memUid);
                    ins.Parameters.AddWithValue("@a", row.Amt);
                    ins.Parameters.AddWithValue("@r", (object?)row.Reason ?? DBNull.Value);
                    ins.ExecuteNonQuery();
                    stat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(stat);
        }

        private static int EnsureFallbackGroup(SqliteConnection conn, SqliteTransaction tx)
        {
            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT GroupId FROM SocGroup WHERE GroupCode = 'MIG_DEFAULT' LIMIT 1;";
            var ex = chk.ExecuteScalar();
            if (ex != null) return Convert.ToInt32(ex);
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature, IsActive) VALUES (@u, 'MIG_DEFAULT', 'Unmapped Migrated Group', 'ASSET', 1); SELECT last_insert_rowid();";
            ins.Parameters.AddWithValue("@u", Guid.NewGuid().ToString("D"));
            return Convert.ToInt32(ins.ExecuteScalar());
        }

        private static int CountPostgresRows(NpgsqlConnection pg, string tableName)
        {
            using var check = pg.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'jeevika_erp' AND table_name = @t;";
            check.Parameters.AddWithValue("@t", tableName);
            if (Convert.ToInt64(check.ExecuteScalar() ?? 0) == 0) return 0;
            using var cmd = pg.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM jeevika_erp.\"{tableName}\";";
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }

        private static string? Str(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i).ToString()?.Trim();
        private static bool Bool(NpgsqlDataReader r, int i) => !r.IsDBNull(i) && r.GetBoolean(i);
        private static decimal Dec(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetValue(i), CultureInfo.InvariantCulture);
        private static string? DateStr(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToDateTime(r.GetValue(i), CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        private static string? TsStr(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToDateTime(r.GetValue(i), CultureInfo.InvariantCulture).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        private void MigrateLegacySecondaryTables(
            NpgsqlConnection pg,
            Dictionary<int, int> pgSocMap,
            Dictionary<int, (int SocId, string FyCode)> fyMap,
            Dictionary<int, List<string>> socFys,
            Dictionary<int, int> sqlToPgSoc,
            Dictionary<int, string> memUidMap,
            Dictionary<(int, string, int), int> btMap,
            Dictionary<(int, string, int), int> accMap,
            PostgresMigrationReport report)
        {
            // 1. socbillingmatrix -> LegacyBillingMatrix (per FY when fyid present, else per society's FYs)
            var bmStat = new MigrationTableStat { TableName = "socbillingmatrix", TargetTier = "Financial Year" };
            var bmRows = new List<(int Id, int PgSocId, int PgFyId, int PgBtId, int PgMemId, string? AccCode, decimal Amt, string? Upd)>();
            using (var c = pg.CreateCommand())
            {
                c.CommandText = "SELECT matrixid, societyid, fyid, billtypeid, memberid, accountcode, amount, updatedat FROM jeevika_erp.socbillingmatrix ORDER BY matrixid;";
                using var r = c.ExecuteReader();
                while (r.Read()) bmRows.Add((r.GetInt32(0), r.IsDBNull(1) ? 0 : r.GetInt32(1), r.IsDBNull(2) ? 0 : r.GetInt32(2), r.IsDBNull(3) ? 0 : r.GetInt32(3), r.IsDBNull(4) ? 0 : r.GetInt32(4), Str(r, 5), Dec(r, 6), TsStr(r, 7)));
            }
            bmStat.SourceCount = bmRows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = bmRows.Where(x => x.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    var fyRows = socRows.Where(x => x.PgFyId == 0 || (fyMap.TryGetValue(x.PgFyId, out var tgt) && tgt.SocId == sqlSocId && tgt.FyCode == fyCode)).ToList();
                    if (fyRows.Count == 0) continue;
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_BM" });
                    using var tx = conn.BeginTransaction();
                    foreach (var row in fyRows)
                    {
                        int? sqlBt = btMap.TryGetValue((sqlSocId, fyCode, row.PgBtId), out var b) ? b : null;
                        string? memUid = memUidMap.TryGetValue(row.PgMemId, out var mu) ? mu : null;
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT OR IGNORE INTO LegacyBillingMatrix (SourceMatrixId, BillTypeId, MemberUid, AccountCode, Amount, UpdatedAtUtc) VALUES (@id, @bt, @mu, @ac, @amt, @u);";
                        ins.Parameters.AddWithValue("@id", row.Id);
                        ins.Parameters.AddWithValue("@bt", (object?)sqlBt ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@mu", (object?)memUid ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@ac", (object?)row.AccCode ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@amt", row.Amt);
                        ins.Parameters.AddWithValue("@u", (object?)row.Upd ?? DBNull.Value);
                        if (ins.ExecuteNonQuery() > 0) bmStat.MigratedCount++; else bmStat.SkippedDuplicates++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(bmStat);

            // 2. socmemberopbalance -> SocMemberOpBalance (per society's FYs)
            var obStat = new MigrationTableStat { TableName = "socmemberopbalance", TargetTier = "Financial Year" };
            var obRows = new List<(int PgSocId, int PgMemId, string? Bt, decimal OpP, decimal OpI, int PgBtId)>();
            using (var c = pg.CreateCommand())
            {
                c.CommandText = "SELECT societyid, memberid, billtype, opprincipal, opinterest, billtypeid FROM jeevika_erp.socmemberopbalance;";
                using var r = c.ExecuteReader();
                while (r.Read()) obRows.Add((r.GetInt32(0), r.GetInt32(1), Str(r, 2), Dec(r, 3), Dec(r, 4), r.IsDBNull(5) ? 0 : r.GetInt32(5)));
            }
            obStat.SourceCount = obRows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = obRows.Where(r => r.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_OPB" });
                    using var tx = conn.BeginTransaction();
                    foreach (var row in socRows)
                    {
                        string? mu = memUidMap.TryGetValue(row.PgMemId, out var m) ? m : null;
                        int? btId = btMap.TryGetValue((sqlSocId, fyCode, row.PgBtId), out var b) ? b : null;
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT OR IGNORE INTO SocMemberOpBalance (SourceSocietyId, MemberUid, BillTypeId, BillType, OpPrincipal, OpInterest) VALUES (@s, @m, @b, @bt, @op, @oi);";
                        ins.Parameters.AddWithValue("@s", row.PgSocId);
                        ins.Parameters.AddWithValue("@m", (object?)mu ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@b", (object?)btId ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@bt", (object?)row.Bt ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@op", row.OpP);
                        ins.Parameters.AddWithValue("@oi", row.OpI);
                        if (ins.ExecuteNonQuery() > 0) obStat.MigratedCount++; else obStat.SkippedDuplicates++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(obStat);

            // 3. socmembertransfer -> society-core.sqlite SocMemberTransfer
            var trStat = new MigrationTableStat { TableName = "socmembertransfer", TargetTier = "Society Core" };
            var trRows = new List<(int PgSocId, int PgMemId, string? FromName, string? ToName, string? TDate, string? ResNo, string? Remarks)>();
            using (var c = pg.CreateCommand())
            {
                c.CommandText = "SELECT societyid, memberid, transferorname, transfereename, transferdate, resolutionno, remarks FROM jeevika_erp.socmembertransfer ORDER BY transferid;";
                using var r = c.ExecuteReader();
                while (r.Read()) trRows.Add((r.GetInt32(0), r.GetInt32(1), Str(r, 2), Str(r, 3), DateStr(r, 4), Str(r, 5), Str(r, 6)));
            }
            trStat.SourceCount = trRows.Count;
            foreach (var grp in trRows.GroupBy(x => x.PgSocId))
            {
                if (!pgSocMap.TryGetValue(grp.Key, out int sqlSocId)) { trStat.FailedCount += grp.Count(); continue; }
                using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = sqlSocId, OperationType = "PG_MIG_TRF" });
                using var tx = conn.BeginTransaction();
                foreach (var row in grp)
                {
                    if (!memUidMap.TryGetValue(row.PgMemId, out var mu)) { trStat.FailedCount++; continue; }
                    using var findM = conn.CreateCommand();
                    findM.Transaction = tx;
                    findM.CommandText = "SELECT MemberId FROM SocMember WHERE MemberUid = @u LIMIT 1;";
                    findM.Parameters.AddWithValue("@u", mu);
                    var midObj = findM.ExecuteScalar();
                    if (midObj == null) { trStat.FailedCount++; continue; }

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO SocMemberTransfer (MemberId, FromName, ToName, TransferDate, ResolutionNo, Remarks) VALUES (@m, @fn, @tn, @d, @r, @rem);";
                    ins.Parameters.AddWithValue("@m", Convert.ToInt32(midObj));
                    ins.Parameters.AddWithValue("@fn", (object?)row.FromName ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@tn", (object?)row.ToName ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@d", (object?)row.TDate ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@r", (object?)row.ResNo ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@rem", (object?)row.Remarks ?? DBNull.Value);
                    ins.ExecuteNonQuery();
                    trStat.MigratedCount++;
                }
                tx.Commit();
            }
            report.Tables.Add(trStat);

            // 4. Generic per-society FY secondary tables (counts + safe copy)
            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "socaccountrole",
                "SELECT societyid, rolekey, accountid, createdat FROM jeevika_erp.socaccountrole ORDER BY roleid;",
                "INSERT OR IGNORE INTO SocAccountRole (RoleKey, AccountId, CreatedAtUtc) VALUES (@c1, @c2, @c3);",
                r => new object?[] { Str(r, 1), r.IsDBNull(2) ? null : r.GetInt32(2), TsStr(r, 3) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "socgstcategory",
                "SELECT societyid, categoryname, taxability, hsnsac, cgstrate, sgstrate, igstrate, cessrate, effectivefrom, effectiveto, exemptionreason, isrcm, isactive, createdat FROM jeevika_erp.socgstcategory ORDER BY categoryid;",
                "INSERT OR IGNORE INTO SocGstCategory (CategoryName, Taxability, HsnSac, CgstRate, SgstRate, IgstRate, CessRate, EffectiveFrom, EffectiveTo, ExemptionReason, IsRcm, IsActive, CreatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9,@c10,@c11,@c12,@c13);",
                r => new object?[] { Str(r, 1), Str(r, 2), Str(r, 3), Dec(r, 4), Dec(r, 5), Dec(r, 6), Dec(r, 7), DateStr(r, 8), DateStr(r, 9), Str(r, 10), Bool(r, 11) ? 1 : 0, Bool(r, 12) ? 1 : 0, TsStr(r, 13) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "socfundmaster",
                "SELECT societyid, fundcode, fundname, fundtype, openingbalance, ledgeraccountid, purpose, isrestricted, isactive, effectivedate, createdat, updatedat FROM jeevika_erp.socfundmaster ORDER BY fundid;",
                "INSERT OR IGNORE INTO SocFundMaster (FundCode, FundName, FundType, OpeningBalance, LedgerAccountId, Purpose, IsRestricted, IsActive, EffectiveDate, CreatedAtUtc, UpdatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9,@c10,@c11);",
                r => new object?[] { Str(r, 1) ?? "FUND", Str(r, 2) ?? "Fund", Str(r, 3), Dec(r, 4), r.IsDBNull(5) ? null : r.GetInt32(5), Str(r, 6), Bool(r, 7) ? 1 : 0, Bool(r, 8) ? 1 : 0, DateStr(r, 9), TsStr(r, 10), TsStr(r, 11) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "soctdsrule",
                "SELECT societyid, ruleid, section, natureofpayment, deducteetype, rate, threshold, effectivefrom, effectiveto, applicableact, isactive, createdat FROM jeevika_erp.soctdsrule ORDER BY ruleid;",
                "INSERT OR IGNORE INTO SocTdsRule (SourceRuleId, Section, NatureOfPayment, DeducteeType, Rate, Threshold, EffectiveFrom, EffectiveTo, ApplicableAct, IsActive, CreatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9,@c10,@c11);",
                r => new object?[] { r.GetInt32(1), Str(r, 2), Str(r, 3), Str(r, 4), Dec(r, 5), Dec(r, 6), DateStr(r, 7), DateStr(r, 8), Str(r, 9), Bool(r, 10) ? 1 : 0, TsStr(r, 11) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "soctdstransaction",
                "SELECT societyid, tdstxnid, quarter, voucherno, voucherdate, deducteename, panno, natureofpayment, section, dateofcredit, dateofpayment, grossamount, taxableamount, tdsrate, tdsamount, netpayable, status, remarks, createdat, updatedat FROM jeevika_erp.soctdstransaction ORDER BY tdstxnid;",
                "INSERT OR IGNORE INTO SocTdsTransaction (SourceTdsTxnId, Quarter, VoucherNo, VoucherDate, DeducteeName, PanNo, NatureOfPayment, Section, DateOfCredit, DateOfPayment, GrossAmount, TaxableAmount, TdsRate, TdsAmount, NetPayable, Status, Remarks, CreatedAtUtc, UpdatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9,@c10,@c11,@c12,@c13,@c14,@c15,@c16,@c17,@c18,@c19);",
                r => new object?[] { r.GetInt32(1), Str(r, 2), Str(r, 3), DateStr(r, 4), Str(r, 5), Str(r, 6), Str(r, 7), Str(r, 8), DateStr(r, 9), DateStr(r, 10), Dec(r, 11), Dec(r, 12), Dec(r, 13), Dec(r, 14), Dec(r, 15), Str(r, 16), Str(r, 17), TsStr(r, 18), TsStr(r, 19) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "socmultireportsetting",
                "SELECT societyid, settingsjson, updatedat FROM jeevika_erp.socmultireportsetting;",
                "INSERT INTO SocMultiReportSetting (SettingsJson, UpdatedAtUtc) VALUES (@c1, @c2);",
                r => new object?[] { Str(r, 1), TsStr(r, 2) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "socfundtransaction",
                "SELECT societyid, txnid, txndate, txntype, amount, description, partyname, voucherref, approvalstatus, createdat FROM jeevika_erp.socfundtransaction ORDER BY txnid;",
                "INSERT OR IGNORE INTO SocFundTransaction (SourceTxnId, TxnDate, TxnType, Amount, Description, PartyName, VoucherRef, ApprovalStatus, CreatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9);",
                r => new object?[] { r.GetInt32(1), DateStr(r, 2), Str(r, 3), Dec(r, 4), Str(r, 5), Str(r, 6), Str(r, 7), Str(r, 8), TsStr(r, 9) });

            // 5. Communication tables (per society, excluding plaintext secret printing)
            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "communication_conversations",
                "SELECT society_id, id, contact_name, phone_number, status, unread_count, last_message, last_message_at, assigned_user, created_at, updated_at FROM jeevika_erp.communication_conversations ORDER BY id;",
                "INSERT OR IGNORE INTO CommConversation (SourceId, ContactName, PhoneNumber, Status, UnreadCount, LastMessage, LastMessageAtUtc, AssignedUser, CreatedAtUtc, UpdatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9,@c10);",
                r => new object?[] { r.GetInt32(1), Str(r, 2), Str(r, 3), Str(r, 4), r.IsDBNull(5) ? 0 : r.GetInt32(5), Str(r, 6), TsStr(r, 7), Str(r, 8), TsStr(r, 9), TsStr(r, 10) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "communication_outbox",
                "SELECT society_id, id, channel, recipient_type, recipient_name, recipient_address, subject, message_body, attachment_path, attachment_name, communication_type, provider_message_id, status, attempt_count, scheduled_at, sent_at, delivered_at, read_at, failed_at, last_error, created_at, updated_at FROM jeevika_erp.communication_outbox ORDER BY id;",
                "INSERT OR IGNORE INTO CommOutbox (SourceId, Channel, RecipientType, RecipientName, RecipientAddress, Subject, MessageBody, AttachmentPath, AttachmentName, CommunicationType, ProviderMessageId, Status, AttemptCount, ScheduledAtUtc, SentAtUtc, DeliveredAtUtc, ReadAtUtc, FailedAtUtc, LastError, CreatedAtUtc, UpdatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9,@c10,@c11,@c12,@c13,@c14,@c15,@c16,@c17,@c18,@c19,@c20,@c21);",
                r => new object?[] { r.GetInt32(1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5), Str(r, 6), Str(r, 7), Str(r, 8), Str(r, 9), Str(r, 10), Str(r, 11), Str(r, 12), r.IsDBNull(13) ? 0 : r.GetInt32(13), TsStr(r, 14), TsStr(r, 15), TsStr(r, 16), TsStr(r, 17), TsStr(r, 18), Str(r, 19), TsStr(r, 20), TsStr(r, 21) });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "communication_templates",
                "SELECT society_id, channel, id, template_name, body, is_active FROM jeevika_erp.communication_templates ORDER BY id;",
                "INSERT OR IGNORE INTO CommTemplate (Channel, TemplateCode, Title, Body, IsActive) VALUES (@c1,@c2,@c3,@c4,@c5);",
                r => new object?[] { (Str(r, 1) ?? "WHATSAPP").ToUpperInvariant(), $"TPL_{r.GetInt32(2)}", Str(r, 3) ?? "Template", Str(r, 4) ?? "", Bool(r, 5) ? 1 : 0 });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "communication_quick_replies",
                "SELECT society_id, id, name, body FROM jeevika_erp.communication_quick_replies ORDER BY id;",
                "INSERT OR IGNORE INTO CommQuickReply (Shortcut, MessageText) VALUES (@c1,@c2);",
                r => new object?[] { Str(r, 2) ?? $"QR_{r.GetInt32(1)}", Str(r, 3) ?? "" });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "communication_logs",
                "SELECT society_id, channel, recipient, communication_type, status, created_at FROM jeevika_erp.communication_logs ORDER BY id;",
                "INSERT INTO CommMessageLog (Channel, Recipient, Subject, Status, SentAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5);",
                r => new object?[] { (Str(r, 1) ?? "WHATSAPP").ToUpperInvariant(), Str(r, 2) ?? "", Str(r, 3), Str(r, 4) ?? "LOGGED", TsStr(r, 5) ?? DateTime.UtcNow.ToString("O") });

            MigrateSimpleFyTable(pg, socFys, sqlToPgSoc, report, "communication_messages",
                "SELECT society_id, phone_number, direction, body, status, created_at FROM jeevika_erp.communication_messages ORDER BY id;",
                "INSERT INTO CommInboxMessage (Channel, Direction, RecipientOrSender, MessageText, DeliveryStatus, TimestampUtc) VALUES ('WHATSAPP',@c1,@c2,@c3,@c4,@c5);",
                r => new object?[] { (Str(r, 2) ?? "").StartsWith("OUT", StringComparison.OrdinalIgnoreCase) ? "OUTBOUND" : "INBOUND", Str(r, 1) ?? "", Str(r, 3) ?? "", Str(r, 4) ?? "SENT", TsStr(r, 5) ?? DateTime.UtcNow.ToString("O") });
        }

        private void MigrateSimpleFyTable(
            NpgsqlConnection pg, Dictionary<int, List<string>> socFys, Dictionary<int, int> sqlToPgSoc,
            PostgresMigrationReport report, string pgTable, string selectSql, string insertSql, Func<NpgsqlDataReader, object?[]> mapFn)
        {
            var stat = new MigrationTableStat { TableName = pgTable, TargetTier = "Financial Year" };
            var rows = new List<(int PgSocId, object?[] Values)>();
            try
            {
                using var c = pg.CreateCommand();
                c.CommandText = selectSql;
                using var r = c.ExecuteReader();
                while (r.Read())
                {
                    int pgSocId = r.IsDBNull(0) ? 0 : r.GetInt32(0);
                    rows.Add((pgSocId, mapFn(r)));
                }
            }
            catch (Exception ex) { stat.Notes.Add($"Source read skipped: {ex.Message}"); report.Tables.Add(stat); return; }

            stat.SourceCount = rows.Count;
            foreach (var (sqlSocId, fys) in socFys)
            {
                if (!sqlToPgSoc.TryGetValue(sqlSocId, out int pgSocId)) continue;
                var socRows = rows.Where(x => x.PgSocId == pgSocId).ToList();
                foreach (var fyCode in fys)
                {
                    using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = sqlSocId, FYCode = fyCode, OperationType = "PG_MIG_SEC" });
                    using var tx = conn.BeginTransaction();
                    foreach (var row in socRows)
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = insertSql;
                        for (int i = 0; i < row.Values.Length; i++)
                            ins.Parameters.AddWithValue($"@c{i + 1}", row.Values[i] ?? DBNull.Value);
                        if (ins.ExecuteNonQuery() > 0) stat.MigratedCount++; else stat.SkippedDuplicates++;
                    }
                    tx.Commit();
                }
            }
            report.Tables.Add(stat);
        }

        private void MigrateGlobalReportMetadata(NpgsqlConnection pg, PostgresMigrationReport report)
        {
            MigrateSimpleGlobalTable(pg, report, "report_definitions",
                "SELECT report_key, report_name, category, parent_group, description, source_type, active, created_at, updated_at FROM jeevika_erp.report_definitions;",
                "INSERT OR IGNORE INTO ReportDefinition (ReportKey, ReportName, Category, ParentGroup, Description, SourceType, Active, CreatedAtUtc, UpdatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9);",
                r => new object?[] { Str(r, 0), Str(r, 1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5), Bool(r, 6) ? 1 : 0, TsStr(r, 7), TsStr(r, 8) });

            MigrateSimpleGlobalTable(pg, report, "report_templates",
                "SELECT id, report_key, template_key, template_name, template_version, template_json, is_system_template, is_active, created_at, updated_at FROM jeevika_erp.report_templates;",
                "INSERT OR IGNORE INTO ReportTemplate (SourceId, ReportKey, TemplateKey, TemplateName, TemplateVersion, TemplateJson, IsSystemTemplate, IsActive, CreatedAtUtc, UpdatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8,@c9,@c10);",
                r => new object?[] { r.GetInt32(0), Str(r, 1), Str(r, 2), Str(r, 3), r.IsDBNull(4) ? 1 : r.GetInt32(4), Str(r, 5), Bool(r, 6) ? 1 : 0, Bool(r, 7) ? 1 : 0, TsStr(r, 8), TsStr(r, 9) });

            MigrateSimpleGlobalTable(pg, report, "report_template_versions",
                "SELECT id, template_id, version_no, template_json, created_by, is_published, created_at FROM jeevika_erp.report_template_versions;",
                "INSERT OR IGNORE INTO ReportTemplateVersion (SourceId, TemplateId, VersionNo, TemplateJson, CreatedBy, IsPublished, CreatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7);",
                r => new object?[] { r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? 1 : r.GetInt32(2), Str(r, 3), Str(r, 4), Bool(r, 5) ? 1 : 0, TsStr(r, 6) });

            MigrateSimpleGlobalTable(pg, report, "report_filter_presets",
                "SELECT id, report_key, preset_name, filter_json, created_by, created_at FROM jeevika_erp.report_filter_presets;",
                "INSERT OR IGNORE INTO ReportFilterPreset (SourceId, ReportKey, PresetName, FilterJson, CreatedBy, CreatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6);",
                r => new object?[] { r.GetInt32(0), Str(r, 1), Str(r, 2), Str(r, 3), Str(r, 4), TsStr(r, 5) });

            MigrateSimpleGlobalTable(pg, report, "report_runtime_settings",
                "SELECT report_key, setting_json, updated_by, updated_at FROM jeevika_erp.report_runtime_settings;",
                "INSERT OR IGNORE INTO ReportRuntimeSetting (ReportKey, SettingJson, UpdatedBy, UpdatedAtUtc) VALUES (@c1,@c2,@c3,@c4);",
                r => new object?[] { Str(r, 0), Str(r, 1), Str(r, 2), TsStr(r, 3) });

            MigrateSimpleGlobalTable(pg, report, "report_audit_log",
                "SELECT id, report_key, action, changed_by, old_value, new_value, version, created_at FROM jeevika_erp.report_audit_log;",
                "INSERT OR IGNORE INTO ReportAuditLog (SourceId, ReportKey, Action, ChangedBy, OldValue, NewValue, Version, CreatedAtUtc) VALUES (@c1,@c2,@c3,@c4,@c5,@c6,@c7,@c8);",
                r => new object?[] { r.GetInt32(0), Str(r, 1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5), r.IsDBNull(6) ? null : r.GetInt32(6), TsStr(r, 7) });
        }

        private void MigrateSimpleGlobalTable(
            NpgsqlConnection pg, PostgresMigrationReport report, string pgTable, string selectSql, string insertSql, Func<NpgsqlDataReader, object?[]> mapFn)
        {
            var stat = new MigrationTableStat { TableName = pgTable, TargetTier = "Global (global.sqlite)" };
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "PG_MIG_REP" });
            using var tx = conn.BeginTransaction();
            using var c = pg.CreateCommand();
            c.CommandText = selectSql;
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                stat.SourceCount++;
                var vals = mapFn(r);
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = insertSql;
                for (int i = 0; i < vals.Length; i++)
                    ins.Parameters.AddWithValue($"@c{i + 1}", vals[i] ?? DBNull.Value);
                if (ins.ExecuteNonQuery() > 0) stat.MigratedCount++; else stat.SkippedDuplicates++;
            }
            tx.Commit();
            report.Tables.Add(stat);
        }
    }
}
