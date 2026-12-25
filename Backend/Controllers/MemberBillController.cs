// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — MemberBillController (3-Tier SQLite)
// Maintenance Bill Generation & Management
// Society Core DB: SocietyInfo, FinancialYearIndex, SocMember
// Financial Year DB: SocMemberBill, SocMemberBillItem, SocBillingMatrix, SocBillType, SocBillTypeHead, SocBillTypeNote, SocAccount
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/member-bills")]
    [AllowAnonymous]
    public class MemberBillController : ControllerBase
    {
        private sealed record MemberSnap(int Id, string Code, string Name, string Wing, string FlatNo, decimal OpPrin, decimal OpInt);
        private sealed record FyBounds(DateTime? Start, DateTime? End, string Label, string Code);

        private static int ResolveSocietyId(DatabaseManager mgr, int societyId)
        {
            if (societyId > 0) return societyId;
            using var gConn = SqliteScopeHelper.OpenGlobal(mgr, "BILL_SOC_RESOLVE");
            using var cmd = gConn.CreateCommand();
            cmd.CommandText = "SELECT SocietyId FROM SocietyRegistry WHERE COALESCE(Status,'Active') = 'Active' ORDER BY SocietyId ASC LIMIT 1;";
            var val = cmd.ExecuteScalar();
            if (val != null && val != DBNull.Value) return Convert.ToInt32(val);
            throw new InvalidOperationException("No active society found. Pass societyId explicitly.");
        }

        private static FyBounds LoadFyBounds(SqliteConnection sConn, int fyId, string resolvedFyCode)
        {
            using var cmd = sConn.CreateCommand();
            cmd.CommandText = fyId > 0
                ? "SELECT FYStart, FYEnd, FYLabel, FYCode FROM FinancialYearIndex WHERE FYId = @fyid OR FYCode = @fyc LIMIT 1;"
                : "SELECT FYStart, FYEnd, FYLabel, FYCode FROM FinancialYearIndex WHERE FYCode = @fyc LIMIT 1;";
            cmd.Parameters.AddWithValue("@fyid", fyId);
            cmd.Parameters.AddWithValue("@fyc", resolvedFyCode);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                DateTime? st = DateTime.TryParse(r["FYStart"]?.ToString(), out var d1) ? d1.Date : null;
                DateTime? en = DateTime.TryParse(r["FYEnd"]?.ToString(), out var d2) ? d2.Date : null;
                return new FyBounds(st, en, r["FYLabel"]?.ToString() ?? resolvedFyCode, r["FYCode"]?.ToString() ?? resolvedFyCode);
            }
            return new FyBounds(null, null, resolvedFyCode, resolvedFyCode);
        }

        private static Dictionary<int, MemberSnap> LoadMembers(SqliteConnection sConn, int societyId)
        {
            return LoadMembersWithUid(sConn).ById;
        }

        private static (Dictionary<int, MemberSnap> ById, Dictionary<string, MemberSnap> ByUid) LoadMembersWithUid(SqliteConnection sConn)
        {
            var byId = new Dictionary<int, MemberSnap>();
            var byUid = new Dictionary<string, MemberSnap>(StringComparer.OrdinalIgnoreCase);

            var memCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pCmd = sConn.CreateCommand())
            {
                pCmd.CommandText = "PRAGMA table_info(SocMember);";
                using var pr = pCmd.ExecuteReader();
                while (pr.Read()) memCols.Add(pr.GetString(1));
            }

            string uidExpr = memCols.Contains("MemberUid") ? "COALESCE(m.MemberUid, '')" : "''";
            string codeExpr = memCols.Contains("MemCode") && memCols.Contains("MemberCode")
                ? "COALESCE(NULLIF(m.MemCode, ''), m.MemberCode, '')"
                : (memCols.Contains("MemCode") ? "COALESCE(m.MemCode, '')" : (memCols.Contains("MemberCode") ? "COALESCE(m.MemberCode, '')" : "''"));
            string nameExpr = memCols.Contains("MemName") && memCols.Contains("MemberName")
                ? "COALESCE(NULLIF(m.MemName, ''), m.MemberName, '')"
                : (memCols.Contains("MemName") ? "COALESCE(m.MemName, '')" : (memCols.Contains("MemberName") ? "COALESCE(m.MemberName, '')" : "''"));
            string wingExpr = memCols.Contains("Wing") ? "COALESCE(NULLIF(m.Wing, ''), u.Wing, '')" : "COALESCE(u.Wing, '')";
            string flatExpr = memCols.Contains("FlatNo") ? "COALESCE(NULLIF(m.FlatNo, ''), u.UnitNo, '')" : "COALESCE(u.UnitNo, '')";
            string opPrinExpr = memCols.Contains("OpPrincipal") ? "COALESCE(m.OpPrincipal, 0)" : "0";
            string opIntExpr = memCols.Contains("OpInterest") ? "COALESCE(m.OpInterest, 0)" : "0";
            string delFilter = memCols.Contains("IsDeleted") ? "WHERE COALESCE(m.IsDeleted, 0) = 0" : "";

            using var cmd = sConn.CreateCommand();
            cmd.CommandText = $@"
                SELECT m.MemberId, {uidExpr}, {codeExpr}, {nameExpr}, {wingExpr}, {flatExpr}, {opPrinExpr}, {opIntExpr}
                FROM SocMember m
                LEFT JOIN SocPropertyUnit u ON m.UnitId = u.UnitId
                {delFilter}
                ORDER BY 5, 6;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int id = Convert.ToInt32(r.GetValue(0));
                string uid = r.GetString(1);
                var snap = new MemberSnap(
                    id, r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                    Convert.ToDecimal(r.GetValue(6)), Convert.ToDecimal(r.GetValue(7)));
                byId[id] = snap;
                if (!string.IsNullOrEmpty(uid)) byUid[uid] = snap;
            }
            return (byId, byUid);
        }

        private static void EnsureMemberBillSchema(SqliteConnection conn)
        {
            var billCols = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            using (var info = conn.CreateCommand())
            {
                info.CommandText = "PRAGMA table_info(SocMemberBill);";
                using var r = info.ExecuteReader();
                while (r.Read())
                {
                    var name = r.GetString(1);
                    bool notNull = !r.IsDBNull(3) && r.GetInt32(3) != 0;
                    billCols[name] = notNull;
                }
            }

            bool needsBillRebuild = !billCols.ContainsKey("SocietyId")
                || !billCols.ContainsKey("MemberId")
                || (billCols.TryGetValue("BillUid", out bool billUidNotNull) && billUidNotNull);

            if (needsBillRebuild)
            {
                long existingCount = 0;
                if (billCols.Count > 0)
                {
                    using var cnt = conn.CreateCommand();
                    cnt.CommandText = "SELECT COUNT(*) FROM SocMemberBill;";
                    existingCount = Convert.ToInt64(cnt.ExecuteScalar() ?? 0);
                }

                using (var fkOff = conn.CreateCommand())
                {
                    fkOff.CommandText = "PRAGMA foreign_keys = OFF;";
                    fkOff.ExecuteNonQuery();
                }

                using (var create = conn.CreateCommand())
                {
                    create.CommandText = @"
                        DROP TABLE IF EXISTS SocMemberBill_new;
                        CREATE TABLE SocMemberBill_new (
                            BillId          INTEGER PRIMARY KEY AUTOINCREMENT,
                            BillUid         TEXT,
                            SocietyId       INTEGER NOT NULL DEFAULT 0,
                            FYId            INTEGER NOT NULL DEFAULT 0,
                            BillNo          TEXT NOT NULL,
                            MemberId        INTEGER NOT NULL DEFAULT 0,
                            MemberUid       TEXT DEFAULT '',
                            BillTypeId      INTEGER,
                            BillType        TEXT DEFAULT 'Maintenance',
                            Period          TEXT DEFAULT '',
                            BillDate        TEXT NOT NULL,
                            DueDate         TEXT,
                            PrincipalAmount NUMERIC DEFAULT 0.00,
                            SubTotal        NUMERIC DEFAULT 0.00,
                            InterestAmount  NUMERIC DEFAULT 0.00,
                            TaxAmount       NUMERIC DEFAULT 0.00,
                            TotalAmount     NUMERIC DEFAULT 0.00,
                            PaidAmount      NUMERIC DEFAULT 0.00,
                            BalanceAmount   NUMERIC DEFAULT 0.00,
                            Particular1     TEXT DEFAULT '',
                            Particular2     TEXT DEFAULT '',
                            Status          TEXT DEFAULT 'Unpaid',
                            VoucherId       INTEGER,
                            IsDeleted       INTEGER DEFAULT 0,
                            CreatedAt       TEXT DEFAULT (datetime('now')),
                            UNIQUE(SocietyId, FYId, BillNo)
                        );";
                    create.ExecuteNonQuery();
                }

                if (existingCount > 0)
                {
                    string prinExpr = billCols.ContainsKey("PrincipalAmount")
                        ? "COALESCE(PrincipalAmount, 0)"
                        : (billCols.ContainsKey("SubTotal") ? "COALESCE(SubTotal, 0)" : "0");
                    string socExpr = billCols.ContainsKey("SocietyId") ? "COALESCE(SocietyId, 0)" : "0";
                    string fyExpr = billCols.ContainsKey("FYId") ? "COALESCE(FYId, 0)" : "0";
                    string midExpr = billCols.ContainsKey("MemberId") ? "COALESCE(MemberId, 0)" : "0";
                    string muidExpr = billCols.ContainsKey("MemberUid") ? "COALESCE(MemberUid, '')" : "''";
                    string buidExpr = billCols.ContainsKey("BillUid") ? "BillUid" : "NULL";
                    string btExpr = billCols.ContainsKey("BillType") ? "COALESCE(BillType, 'Maintenance')" : "'Maintenance'";
                    string perExpr = billCols.ContainsKey("Period") ? "COALESCE(Period, '')" : "''";
                    string p1Expr = billCols.ContainsKey("Particular1") ? "COALESCE(Particular1, '')" : "''";
                    string p2Expr = billCols.ContainsKey("Particular2") ? "COALESCE(Particular2, '')" : "''";
                    string delExpr = billCols.ContainsKey("IsDeleted") ? "COALESCE(IsDeleted, 0)" : "0";

                    using var copy = conn.CreateCommand();
                    copy.CommandText = $@"
                        INSERT INTO SocMemberBill_new
                            (BillId, BillUid, SocietyId, FYId, BillNo, MemberId, MemberUid, BillTypeId, BillType, Period,
                             BillDate, DueDate, PrincipalAmount, SubTotal, InterestAmount, TaxAmount, TotalAmount, PaidAmount,
                             BalanceAmount, Particular1, Particular2, Status, IsDeleted, CreatedAt)
                        SELECT BillId, {buidExpr}, {socExpr}, {fyExpr}, BillNo, {midExpr}, {muidExpr}, BillTypeId, {btExpr}, {perExpr},
                               BillDate, DueDate, {prinExpr}, {prinExpr}, COALESCE(InterestAmount, 0), 0, COALESCE(TotalAmount, 0),
                               COALESCE(PaidAmount, 0), COALESCE(TotalAmount, 0) - COALESCE(PaidAmount, 0), {p1Expr}, {p2Expr},
                               COALESCE(Status, 'Unpaid'), {delExpr}, datetime('now')
                        FROM SocMemberBill;";
                    copy.ExecuteNonQuery();
                }

                using (var swap = conn.CreateCommand())
                {
                    swap.CommandText = @"
                        DROP TABLE IF EXISTS SocMemberBill;
                        ALTER TABLE SocMemberBill_new RENAME TO SocMemberBill;";
                    swap.ExecuteNonQuery();
                }

                using (var fkOn = conn.CreateCommand())
                {
                    fkOn.CommandText = "PRAGMA foreign_keys = ON;";
                    fkOn.ExecuteNonQuery();
                }
            }
            else
            {
                var requiredCols = new (string col, string def)[]
                {
                    ("MemberUid", "TEXT DEFAULT ''"),
                    ("BillType", "TEXT DEFAULT 'Maintenance'"),
                    ("Period", "TEXT DEFAULT ''"),
                    ("Particular1", "TEXT DEFAULT ''"),
                    ("Particular2", "TEXT DEFAULT ''"),
                    ("PrincipalAmount", "NUMERIC DEFAULT 0.00"),
                    ("BalanceAmount", "NUMERIC DEFAULT 0.00"),
                    ("IsDeleted", "INTEGER DEFAULT 0"),
                    ("CreatedAt", "TEXT DEFAULT ''")
                };
                foreach (var (col, def) in requiredCols)
                {
                    if (!billCols.ContainsKey(col))
                    {
                        using var alt = conn.CreateCommand();
                        alt.CommandText = $"ALTER TABLE SocMemberBill ADD COLUMN {col} {def};";
                        alt.ExecuteNonQuery();
                    }
                }
                using var idx = conn.CreateCommand();
                idx.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS ux_socmemberbill_soc_fy_billno ON SocMemberBill(SocietyId, FYId, BillNo);";
                idx.ExecuteNonQuery();
            }

            var itemCols = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            using (var info = conn.CreateCommand())
            {
                info.CommandText = "PRAGMA table_info(SocMemberBillItem);";
                using var r = info.ExecuteReader();
                while (r.Read())
                {
                    var name = r.GetString(1);
                    bool notNull = !r.IsDBNull(3) && r.GetInt32(3) != 0;
                    itemCols[name] = notNull;
                }
            }

            bool needsItemRebuild = !itemCols.ContainsKey("AccountCode")
                || !itemCols.ContainsKey("AccountName")
                || (itemCols.TryGetValue("AccountId", out bool accIdNotNull) && accIdNotNull);

            if (needsItemRebuild)
            {
                long existingItems = 0;
                if (itemCols.Count > 0)
                {
                    using var cnt = conn.CreateCommand();
                    cnt.CommandText = "SELECT COUNT(*) FROM SocMemberBillItem;";
                    existingItems = Convert.ToInt64(cnt.ExecuteScalar() ?? 0);
                }

                using (var fkOff = conn.CreateCommand())
                {
                    fkOff.CommandText = "PRAGMA foreign_keys = OFF;";
                    fkOff.ExecuteNonQuery();
                }

                using (var create = conn.CreateCommand())
                {
                    create.CommandText = @"
                        DROP TABLE IF EXISTS SocMemberBillItem_new;
                        CREATE TABLE SocMemberBillItem_new (
                            ItemId      INTEGER PRIMARY KEY AUTOINCREMENT,
                            BillId      INTEGER NOT NULL REFERENCES SocMemberBill(BillId) ON DELETE CASCADE,
                            AccountId   INTEGER,
                            AccountCode TEXT DEFAULT '',
                            AccountName TEXT DEFAULT '',
                            Amount      NUMERIC DEFAULT 0.00,
                            TaxAmount   NUMERIC DEFAULT 0.00
                        );";
                    create.ExecuteNonQuery();
                }

                if (existingItems > 0)
                {
                    using var copy = conn.CreateCommand();
                    copy.CommandText = @"
                        INSERT INTO SocMemberBillItem_new (ItemId, BillId, AccountId, AccountCode, AccountName, Amount, TaxAmount)
                        SELECT i.ItemId, i.BillId, i.AccountId, COALESCE(a.AccountCode, ''), COALESCE(a.AccountName, ''), COALESCE(i.Amount, 0), COALESCE(i.TaxAmount, 0)
                        FROM SocMemberBillItem i
                        LEFT JOIN SocAccount a ON i.AccountId = a.AccountId;";
                    copy.ExecuteNonQuery();
                }

                using (var swap = conn.CreateCommand())
                {
                    swap.CommandText = @"
                        DROP TABLE IF EXISTS SocMemberBillItem;
                        ALTER TABLE SocMemberBillItem_new RENAME TO SocMemberBillItem;";
                    swap.ExecuteNonQuery();
                }

                using (var fkOn = conn.CreateCommand())
                {
                    fkOn.CommandText = "PRAGMA foreign_keys = ON;";
                    fkOn.ExecuteNonQuery();
                }
            }

            using (var lm = conn.CreateCommand())
            {
                lm.CommandText = @"
                    CREATE TABLE IF NOT EXISTS LegacyBillingMatrix (
                        MatrixId     INTEGER PRIMARY KEY AUTOINCREMENT,
                        BillTypeId   INTEGER NOT NULL,
                        MemberUid    TEXT NOT NULL,
                        AccountCode  TEXT NOT NULL,
                        Amount       NUMERIC DEFAULT 0.00,
                        UpdatedAtUtc TEXT DEFAULT (datetime('now'))
                    );";
                lm.ExecuteNonQuery();
            }
        }

        private static string FormatDate(object? raw)
        {
            if (raw == null || raw == DBNull.Value) return "";
            var s = raw.ToString();
            return DateTime.TryParse(s, out var dt) ? dt.ToString("yyyy-MM-dd") : (s ?? "");
        }

        private static decimal ToDec(object? raw) => raw == null || raw == DBNull.Value ? 0m : Convert.ToDecimal(raw);
        private static int ToInt(object? raw) => raw == null || raw == DBNull.Value ? 0 : Convert.ToInt32(raw);

        private static int ResolveOrCreateBillTypeId(SqliteConnection conn, string billType, int societyId, int explicitId = 0, SqliteTransaction? tx = null)
        {
            if (explicitId > 0) return explicitId;
            if (string.IsNullOrWhiteSpace(billType)) billType = "Maintenance";

            string cleanType = Regex.Replace(billType.Trim(), @"\s+", " ");
            string cleanLower = cleanType.ToLowerInvariant();
            bool isMajor = cleanLower.Contains("major");
            bool isMaint = cleanLower.Contains("maint");

            int bestId = 0;
            int bestRank = 999;

            using (var btCmd = conn.CreateCommand())
            {
                if (tx != null) btCmd.Transaction = tx;
                btCmd.CommandText = "SELECT BillTypeId, COALESCE(BillTypeCode,''), COALESCE(BillTypeName,'') FROM SocBillType ORDER BY BillTypeId ASC;";
                using var r = btCmd.ExecuteReader();
                while (r.Read())
                {
                    int id = ToInt(r.GetValue(0));
                    string code = r.GetString(1).Trim().ToLowerInvariant();
                    string name = Regex.Replace(r.GetString(2).Trim(), @"\s+", " ").ToLowerInvariant();
                    int rank = 999;
                    if (name == cleanLower) rank = 0;
                    else if (code == cleanLower) rank = 1;
                    else if (!string.IsNullOrEmpty(name) && (name.Contains(cleanLower) || cleanLower.Contains(name))) rank = 2;
                    else if (isMajor && (name.Contains("major") || code.Contains("major"))) rank = 3;
                    else if (isMaint && (name.Contains("maint") || code.Contains("maint"))) rank = 3;

                    if (rank < bestRank) { bestRank = rank; bestId = id; }
                }
            }

            if (bestId == 0)
            {
                string codeRaw = Regex.Replace(cleanType, @"\s+", "").ToUpperInvariant();
                string code = codeRaw.Length > 5 ? codeRaw.Substring(0, 5) : codeRaw;
                if (string.IsNullOrWhiteSpace(code)) code = "BILL";

                try
                {
                    using var ins = conn.CreateCommand();
                    if (tx != null) ins.Transaction = tx;
                    ins.CommandText = @"
                        INSERT INTO SocBillType (BillTypeCode, BillTypeName, Description, IsActive)
                        VALUES (@code, @name, @desc, 1)
                        ON CONFLICT (BillTypeCode) DO UPDATE SET BillTypeName = excluded.BillTypeName, IsActive = 1;
                        SELECT BillTypeId FROM SocBillType WHERE BillTypeCode = @code LIMIT 1;";
                    ins.Parameters.AddWithValue("@code", code);
                    ins.Parameters.AddWithValue("@name", cleanType);
                    ins.Parameters.AddWithValue("@desc", $"{cleanType} Bill");
                    var obj = ins.ExecuteScalar();
                    if (obj != null && obj != DBNull.Value) bestId = Convert.ToInt32(obj);
                }
                catch { }
            }

            return bestId;
        }

        private static (string method, decimal ratePct) GetBillTypeInterestConfig(SqliteConnection conn, int societyId, int billTypeId)
        {
            string method = "M-CM";
            decimal ratePct = 0m;
            if (billTypeId <= 0) return (method, ratePct);

            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Note4 FROM SocBillTypeNote WHERE BillTypeId = @btId ORDER BY NoteId DESC LIMIT 1;";
                cmd.Parameters.AddWithValue("@btId", billTypeId);
                var note4 = cmd.ExecuteScalar()?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(note4) && note4.StartsWith("{"))
                {
                    var cfg = System.Text.Json.JsonSerializer.Deserialize<SaveBillTypeConfigModel>(note4);
                    if (cfg != null)
                    {
                        if (!string.IsNullOrWhiteSpace(cfg.InterestMethod)) method = cfg.InterestMethod.Trim();
                        var rateRaw = (cfg.InterestRate ?? "0").Replace("%", "").Trim();
                        decimal.TryParse(rateRaw, out ratePct);
                        return (method, ratePct);
                    }
                }
            }
            catch { }

            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT COALESCE(InterestMethod, 'M-CM') AS InterestMethod,
                           COALESCE(InterestRate, '21%') AS InterestRate
                    FROM SocBillTypeNote
                    WHERE BillTypeId = @btId AND SocietyId = @sid
                    ORDER BY NoteId DESC LIMIT 1;";
                cmd.Parameters.AddWithValue("@btId", billTypeId);
                cmd.Parameters.AddWithValue("@sid", societyId);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    method = r["InterestMethod"]?.ToString()?.Trim() ?? "M-CM";
                    var rateRaw = (r["InterestRate"]?.ToString() ?? "0").Replace("%", "").Trim();
                    decimal.TryParse(rateRaw, out ratePct);
                }
            }
            catch { }
            return (method, ratePct);
        }

        private static HashSet<int> GetPriorBillMemberIds(SqliteConnection conn, int societyId, int billTypeId, string billTypeName)
        {
            var priorIds = new HashSet<int>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT DISTINCT MemberId
                FROM SocMemberBill
                WHERE SocietyId = @sid
                  AND COALESCE(IsDeleted, 0) = 0
                  AND (
                    (@btId > 0 AND BillTypeId = @btId)
                    OR LOWER(TRIM(COALESCE(BillType, ''))) = LOWER(TRIM(@btype))
                  );";
            cmd.Parameters.AddWithValue("@sid", societyId);
            cmd.Parameters.AddWithValue("@btId", billTypeId);
            cmd.Parameters.AddWithValue("@btype", billTypeName ?? "");
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r["MemberId"] != DBNull.Value)
                    priorIds.Add(ToInt(r["MemberId"]));
            }
            return priorIds;
        }

        // ── GET /api/member-bills?societyId=X&fyId=Y ────────────
        [HttpGet]
        public IActionResult GetAll([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? fyCode = null, [FromQuery] int? memberId = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode, fyId);

                FyBounds bounds;
                Dictionary<int, MemberSnap> members;
                Dictionary<string, MemberSnap> membersByUid;
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "BILLS_MEMBERS_READ"))
                {
                    bounds = LoadFyBounds(sConn, fyId, resolvedFy);
                    (members, membersByUid) = LoadMembersWithUid(sConn);
                }

                using var fConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "BILLS_READ");
                EnsureMemberBillSchema(fConn);
                using var cmd = fConn.CreateCommand();

                var sql = @"
                    SELECT BillId, SocietyId, FYId, BillNo, MemberId, COALESCE(MemberUid, '') AS MemberUid,
                           COALESCE(BillType, 'Maintenance') AS BillType,
                           COALESCE(Period, '') AS Period,
                           COALESCE(Particular1, '') AS Particular1,
                           COALESCE(Particular2, '') AS Particular2,
                           BillDate, DueDate, PrincipalAmount, InterestAmount,
                           TotalAmount, PaidAmount, BalanceAmount, Status, CreatedAt
                    FROM SocMemberBill
                    WHERE COALESCE(IsDeleted, 0) = 0
                      AND UPPER(COALESCE(Status, '')) != 'DELETED'";

                if (memberId.HasValue && memberId.Value > 0)
                {
                    sql += " AND MemberId = @mid";
                    cmd.Parameters.AddWithValue("@mid", memberId.Value);
                }

                sql += " ORDER BY BillId DESC;";
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@sid", societyId);
                cmd.Parameters.AddWithValue("@fyid", fyId);
                cmd.Parameters.AddWithValue("@hasRange", bounds.Start.HasValue && bounds.End.HasValue ? 1 : 0);
                cmd.Parameters.AddWithValue("@sdate", bounds.Start.HasValue ? bounds.Start.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@edate", bounds.End.HasValue ? bounds.End.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);

                var list = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    int mid = ToInt(r["MemberId"]);
                    string muid = r["MemberUid"]?.ToString() ?? "";
                    MemberSnap? mem = null;
                    if (!members.TryGetValue(mid, out mem) && !string.IsNullOrEmpty(muid))
                        membersByUid.TryGetValue(muid, out mem);
                    decimal intr = ToDec(r["InterestAmount"]);
                    decimal tot = ToDec(r["TotalAmount"]);
                    decimal prin = ToDec(r["PrincipalAmount"]);
                    if (prin == 0m && tot > intr) prin = tot - intr;
                    list.Add(new
                    {
                        billId = ToInt(r["BillId"]),
                        societyId = ToInt(r["SocietyId"]),
                        fyId = ToInt(r["FYId"]),
                        billNo = r["BillNo"]?.ToString() ?? "",
                        billType = r["BillType"]?.ToString() ?? "Maintenance",
                        period = r["Period"]?.ToString() ?? "",
                        particular1 = r["Particular1"]?.ToString() ?? "",
                        particular2 = r["Particular2"]?.ToString() ?? "",
                        memberId = mem?.Id ?? mid,
                        memberCode = mem?.Code ?? "",
                        memberName = mem?.Name ?? "",
                        wing = mem?.Wing ?? "",
                        flatNo = mem?.FlatNo ?? "",
                        billDate = FormatDate(r["BillDate"]),
                        dueDate = r["DueDate"] == DBNull.Value ? null : FormatDate(r["DueDate"]),
                        principalAmount = prin,
                        interestAmount = intr,
                        totalAmount = tot,
                        paidAmount = ToDec(r["PaidAmount"]),
                        balanceAmount = ToDec(r["BalanceAmount"]),
                        status = r["Status"]?.ToString() ?? "Unpaid"
                    });
                }

                return Ok(new { success = true, data = list, count = list.Count });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── GET /api/member-bills/{id} ───────────────────────────
        [HttpGet("{id:int}")]
        public IActionResult GetById(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var sid = ResolveSocietyId(mgr, societyId);
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);

                Dictionary<int, MemberSnap> members;
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, sid, "BILL_MEMBER_READ"))
                    members = LoadMembers(sConn, sid);

                using var fConn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "BILL_GET_BY_ID");
                EnsureMemberBillSchema(fConn);
                using var cmd = fConn.CreateCommand();
                cmd.CommandText = @"
                    SELECT BillId, SocietyId, FYId, BillNo, MemberId,
                           COALESCE(BillType, 'Maintenance') AS BillType,
                           COALESCE(Period, '') AS Period,
                           COALESCE(Particular1, '') AS Particular1,
                           COALESCE(Particular2, '') AS Particular2,
                           BillDate, DueDate, PrincipalAmount, InterestAmount,
                           TotalAmount, PaidAmount, BalanceAmount, Status
                    FROM SocMemberBill
                    WHERE BillId = @id AND COALESCE(IsDeleted, 0) = 0 AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                cmd.Parameters.AddWithValue("@id", id);

                object bill;
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read()) return NotFound(new { success = false, message = "Bill not found." });
                    int mid = ToInt(r["MemberId"]);
                    members.TryGetValue(mid, out var mem);
                    bill = new
                    {
                        billId = ToInt(r["BillId"]),
                        societyId = ToInt(r["SocietyId"]),
                        fyId = ToInt(r["FYId"]),
                        billNo = r["BillNo"]?.ToString() ?? "",
                        billType = r["BillType"]?.ToString() ?? "Maintenance",
                        period = r["Period"]?.ToString() ?? "",
                        particular1 = r["Particular1"]?.ToString() ?? "",
                        particular2 = r["Particular2"]?.ToString() ?? "",
                        memberId = mid,
                        memberCode = mem?.Code ?? "",
                        memberName = mem?.Name ?? "",
                        wing = mem?.Wing ?? "",
                        flatNo = mem?.FlatNo ?? "",
                        billDate = FormatDate(r["BillDate"]),
                        dueDate = r["DueDate"] == DBNull.Value ? null : FormatDate(r["DueDate"]),
                        principalAmount = ToDec(r["PrincipalAmount"]),
                        interestAmount = ToDec(r["InterestAmount"]),
                        totalAmount = ToDec(r["TotalAmount"]),
                        paidAmount = ToDec(r["PaidAmount"]),
                        balanceAmount = ToDec(r["BalanceAmount"]),
                        status = r["Status"]?.ToString() ?? "Unpaid"
                    };
                }

                var items = new List<object>();
                using var itemCmd = fConn.CreateCommand();
                itemCmd.CommandText = "SELECT AccountCode, AccountName, Amount FROM SocMemberBillItem WHERE BillId = @id ORDER BY ItemId ASC;";
                itemCmd.Parameters.AddWithValue("@id", id);
                using var rItem = itemCmd.ExecuteReader();
                while (rItem.Read())
                {
                    items.Add(new
                    {
                        accountCode = rItem["AccountCode"]?.ToString() ?? "",
                        accountName = rItem["AccountName"]?.ToString() ?? "",
                        amount = ToDec(rItem["Amount"])
                    });
                }

                return Ok(new { success = true, data = bill, items });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-bills (Single Bill Save) ────────────
        [HttpPost]
        public IActionResult CreateBill([FromBody] CreateMemberBillModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0 || model.FYId <= 0 || model.MemberId <= 0)
                return BadRequest(new { success = false, message = "SocietyId, FYId, and MemberId are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode, model.FYId);

                FyBounds bounds;
                string memberUid = "";
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "BILL_FY_CHECK"))
                {
                    bounds = LoadFyBounds(sConn, model.FYId, resolvedFy);
                    using var mCmd = sConn.CreateCommand();
                    mCmd.CommandText = "SELECT COALESCE(MemberUid, '') FROM SocMember WHERE MemberId = @mid LIMIT 1;";
                    mCmd.Parameters.AddWithValue("@mid", model.MemberId);
                    memberUid = mCmd.ExecuteScalar()?.ToString() ?? "";
                }

                if (bounds.Start.HasValue && bounds.End.HasValue)
                {
                    var bDate = model.BillDate.Date;
                    if (bDate < bounds.Start.Value || bDate > bounds.End.Value)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = $"Bill Date ({bDate:dd/MM/yyyy}) must fall within Financial Year {bounds.Label} ({bounds.Start.Value:dd/MM/yyyy} to {bounds.End.Value:dd/MM/yyyy})."
                        });
                    }
                }

                using var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "BILL_CREATE");
                EnsureMemberBillSchema(conn);
                int billTypeId = ResolveOrCreateBillTypeId(conn, model.BillType ?? "Maintenance", model.SocietyId, model.BillTypeId);

                using var tx = conn.BeginTransaction();

                decimal roundedPrin = Math.Round(model.PrincipalAmount, 0, MidpointRounding.AwayFromZero);
                decimal roundedInt = Math.Round(model.InterestAmount, 0, MidpointRounding.AwayFromZero);
                decimal roundedTot = Math.Round(model.TotalAmount > 0 ? model.TotalAmount : (roundedPrin + roundedInt), 0, MidpointRounding.AwayFromZero);
                string billNo = model.BillNo ?? "MBIL-" + DateTime.Now.Ticks.ToString().Substring(10);

                int billId;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT INTO SocMemberBill
                            (BillUid, SocietyId, FYId, BillNo, MemberId, MemberUid, BillTypeId, BillType, Period, Particular1, Particular2,
                             BillDate, DueDate, PrincipalAmount, SubTotal, InterestAmount, TotalAmount, PaidAmount, BalanceAmount, Status, IsDeleted, CreatedAt)
                        VALUES
                            (@buid, @sid, @fyid, @bno, @mid, @muid, @btid, @btype, @period, @p1, @p2,
                             @bdate, @ddate, @prin, @prin, @interest, @total, 0, @total, 'Unpaid', 0, datetime('now'))
                        ON CONFLICT (SocietyId, FYId, BillNo)
                        DO UPDATE SET
                            MemberId        = excluded.MemberId,
                            MemberUid       = excluded.MemberUid,
                            BillTypeId      = excluded.BillTypeId,
                            BillType        = excluded.BillType,
                            Period          = excluded.Period,
                            Particular1     = excluded.Particular1,
                            Particular2     = excluded.Particular2,
                            BillDate        = excluded.BillDate,
                            DueDate         = excluded.DueDate,
                            PrincipalAmount = excluded.PrincipalAmount,
                            SubTotal        = excluded.SubTotal,
                            InterestAmount  = excluded.InterestAmount,
                            TotalAmount     = excluded.TotalAmount,
                            BalanceAmount   = CASE WHEN UPPER(COALESCE(SocMemberBill.Status, '')) = 'DELETED' THEN excluded.TotalAmount ELSE excluded.TotalAmount - SocMemberBill.PaidAmount END,
                            PaidAmount      = CASE WHEN UPPER(COALESCE(SocMemberBill.Status, '')) = 'DELETED' THEN 0 ELSE SocMemberBill.PaidAmount END,
                            Status          = CASE WHEN UPPER(COALESCE(SocMemberBill.Status, '')) = 'DELETED' THEN 'Unpaid' WHEN SocMemberBill.PaidAmount >= excluded.TotalAmount AND excluded.TotalAmount > 0 THEN 'Paid' ELSE 'Unpaid' END,
                            IsDeleted       = 0;
                        SELECT BillId FROM SocMemberBill WHERE SocietyId = @sid AND FYId = @fyid AND BillNo = @bno LIMIT 1;";
                    cmd.Parameters.AddWithValue("@buid", Guid.NewGuid().ToString("N"));
                    cmd.Parameters.AddWithValue("@sid", model.SocietyId);
                    cmd.Parameters.AddWithValue("@fyid", model.FYId);
                    cmd.Parameters.AddWithValue("@bno", billNo);
                    cmd.Parameters.AddWithValue("@mid", model.MemberId);
                    cmd.Parameters.AddWithValue("@muid", memberUid);
                    cmd.Parameters.AddWithValue("@btid", billTypeId > 0 ? (object)billTypeId : DBNull.Value);
                    cmd.Parameters.AddWithValue("@btype", model.BillType ?? "Maintenance");
                    cmd.Parameters.AddWithValue("@period", model.Period ?? "");
                    cmd.Parameters.AddWithValue("@p1", model.Particular1 ?? "");
                    cmd.Parameters.AddWithValue("@p2", model.Particular2 ?? "");
                    cmd.Parameters.AddWithValue("@bdate", model.BillDate.ToString("yyyy-MM-dd"));
                    cmd.Parameters.AddWithValue("@ddate", model.DueDate.HasValue ? model.DueDate.Value.ToString("yyyy-MM-dd") : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@prin", (double)roundedPrin);
                    cmd.Parameters.AddWithValue("@interest", (double)roundedInt);
                    cmd.Parameters.AddWithValue("@total", (double)roundedTot);
                    billId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                if (model.Items != null && model.Items.Count > 0)
                {
                    using (var delCmd = conn.CreateCommand())
                    {
                        delCmd.Transaction = tx;
                        delCmd.CommandText = "DELETE FROM SocMemberBillItem WHERE BillId = @bid;";
                        delCmd.Parameters.AddWithValue("@bid", billId);
                        delCmd.ExecuteNonQuery();
                    }

                    foreach (var item in model.Items)
                    {
                        var amt = Math.Round(item.Amount, 0, MidpointRounding.AwayFromZero);
                        using (var itemCmd = conn.CreateCommand())
                        {
                            itemCmd.Transaction = tx;
                            itemCmd.CommandText = "INSERT INTO SocMemberBillItem (BillId, AccountCode, AccountName, Amount) VALUES (@bid, @code, @name, @amt);";
                            itemCmd.Parameters.AddWithValue("@bid", billId);
                            itemCmd.Parameters.AddWithValue("@code", (object?)item.AccountCode ?? "");
                            itemCmd.Parameters.AddWithValue("@name", (object?)item.AccountName ?? "");
                            itemCmd.Parameters.AddWithValue("@amt", (double)amt);
                            itemCmd.ExecuteNonQuery();
                        }

                        if (billTypeId > 0 && !string.IsNullOrEmpty(memberUid))
                        {
                            string code = (item.AccountCode ?? "").Trim();
                            if (!string.IsNullOrEmpty(code) &&
                                !code.Equals("LIA-1032", StringComparison.OrdinalIgnoreCase) &&
                                !code.Equals("LIA-1033", StringComparison.OrdinalIgnoreCase) &&
                                !code.StartsWith("CGST", StringComparison.OrdinalIgnoreCase) &&
                                !code.StartsWith("SGST", StringComparison.OrdinalIgnoreCase))
                            {
                                using (var delSync = conn.CreateCommand())
                                {
                                    delSync.Transaction = tx;
                                    delSync.CommandText = "DELETE FROM LegacyBillingMatrix WHERE BillTypeId = @btId AND MemberUid = @uid AND AccountCode = @code;";
                                    delSync.Parameters.AddWithValue("@btId", billTypeId);
                                    delSync.Parameters.AddWithValue("@uid", memberUid);
                                    delSync.Parameters.AddWithValue("@code", code);
                                    delSync.ExecuteNonQuery();
                                }

                                using var syncCmd = conn.CreateCommand();
                                syncCmd.Transaction = tx;
                                syncCmd.CommandText = @"
                                    INSERT INTO LegacyBillingMatrix (BillTypeId, MemberUid, AccountCode, Amount, UpdatedAtUtc)
                                    VALUES (@btId, @uid, @code, @amt, datetime('now'));";
                                syncCmd.Parameters.AddWithValue("@btId", billTypeId);
                                syncCmd.Parameters.AddWithValue("@uid", memberUid);
                                syncCmd.Parameters.AddWithValue("@code", code);
                                syncCmd.Parameters.AddWithValue("@amt", (double)amt);
                                syncCmd.ExecuteNonQuery();
                            }
                        }
                    }
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "BILLING", "SocMemberBill", billId.ToString(), "UPSERT");
                return Ok(new { success = true, message = "Bill saved successfully.", billId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-bills/check-first-bill ─────────────
        [HttpPost("check-first-bill")]
        public IActionResult CheckFirstBill([FromBody] CheckFirstBillModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode);

                using var fConn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "BILL_CHECK_FIRST");
                EnsureMemberBillSchema(fConn);
                string targetType = string.IsNullOrWhiteSpace(model.BillType) ? "Maintenance" : model.BillType.Trim();
                int billTypeId = ResolveOrCreateBillTypeId(fConn, targetType, model.SocietyId, model.BillTypeId ?? 0);

                var (intMethod, intRate) = GetBillTypeInterestConfig(fConn, model.SocietyId, billTypeId);
                bool isTargetMethod = string.Equals(intMethod, "M-DDME", StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(intMethod, "D-DD", StringComparison.OrdinalIgnoreCase);

                if (!isTargetMethod)
                {
                    return Ok(new
                    {
                        success = true,
                        requiresConfirmation = false,
                        interestMethod = intMethod,
                        interestRate = intRate,
                        totalTargetMembers = 0,
                        firstBillCount = 0,
                        firstBillMembers = Array.Empty<object>()
                    });
                }

                List<MemberSnap> members;
                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "BILL_CHECK_FIRST_MEMBERS"))
                    members = LoadMembers(sConn, model.SocietyId).Values.OrderBy(m => m.Wing).ThenBy(m => m.FlatNo).ToList();

                if (model.MemberIds != null && model.MemberIds.Count > 0)
                {
                    var idSet = new HashSet<int>(model.MemberIds);
                    members = members.Where(m => idSet.Contains(m.Id)).ToList();
                }
                else if (model.MemberFrom.HasValue || model.MemberTo.HasValue)
                {
                    int fromIdx = 0, toIdx = members.Count - 1;
                    if (model.MemberFrom.HasValue && model.MemberFrom.Value > 0)
                    {
                        int fIdx = members.FindIndex(m => m.Id == model.MemberFrom.Value);
                        if (fIdx >= 0) fromIdx = fIdx;
                    }
                    if (model.MemberTo.HasValue && model.MemberTo.Value > 0)
                    {
                        int tIdx = members.FindIndex(m => m.Id == model.MemberTo.Value);
                        if (tIdx >= 0) toIdx = tIdx;
                    }
                    if (fromIdx > toIdx) (fromIdx, toIdx) = (toIdx, fromIdx);
                    if (members.Count > 0)
                        members = members.Skip(fromIdx).Take(toIdx - fromIdx + 1).ToList();
                }

                var priorIds = GetPriorBillMemberIds(fConn, model.SocietyId, billTypeId, targetType);
                var firstBillMembers = members
                    .Where(m => !priorIds.Contains(m.Id))
                    .Select(m => new { memberId = m.Id, memCode = m.Code, memName = m.Name, wing = m.Wing, flatNo = m.FlatNo, opPrincipal = m.OpPrin })
                    .ToList();

                return Ok(new
                {
                    success = true,
                    requiresConfirmation = firstBillMembers.Count > 0,
                    interestMethod = intMethod,
                    interestRate = intRate,
                    totalTargetMembers = members.Count,
                    firstBillCount = firstBillMembers.Count,
                    firstBillMembers
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-bills/generate-batch ────────────────
        [HttpPost("generate-batch")]
        public IActionResult GenerateBatch([FromBody] GenerateBatchBillModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0 || model.FYId <= 0)
                return BadRequest(new { success = false, message = "SocietyId and FYId are required." });

            SqliteTransaction? tx = null;
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode, model.FYId);
                int targetSocietyId = model.SocietyId;

                DateTime fyStartDate = new DateTime(model.BillDate.Month >= 4 ? model.BillDate.Year : model.BillDate.Year - 1, 4, 1);
                bool isGstApp = false;
                decimal cgstPct = 9m, sgstPct = 9m, exemptLimit = 7500m;
                string intDuesGST = "No";
                List<MemberSnap> members;
                Dictionary<string, MemberSnap> membersByUid;
                var idToUid = new Dictionary<int, string>();

                using (var sConn = SqliteScopeHelper.OpenSociety(mgr, targetSocietyId, "BILL_BATCH_META"))
                {
                    var bounds = LoadFyBounds(sConn, model.FYId, resolvedFy);
                    if (bounds.Start.HasValue && bounds.End.HasValue)
                    {
                        fyStartDate = bounds.Start.Value;
                        var bDate = model.BillDate.Date;
                        if (bDate < bounds.Start.Value || bDate > bounds.End.Value)
                        {
                            return BadRequest(new
                            {
                                success = false,
                                message = $"Batch Bill Date ({bDate:dd/MM/yyyy}) must fall within Financial Year {bounds.Label} ({bounds.Start.Value:dd/MM/yyyy} to {bounds.End.Value:dd/MM/yyyy})."
                            });
                        }
                    }

                    (var byId, var byUid) = LoadMembersWithUid(sConn);
                    membersByUid = byUid;
                    foreach (var kv in byUid)
                    {
                        idToUid[kv.Value.Id] = kv.Key;
                    }
                    members = byId.Values.OrderBy(m => m.Wing).ThenBy(m => m.FlatNo).ToList();

                    string gstNo = "";
                    try
                    {
                        using var gCmd = sConn.CreateCommand();
                        gCmd.CommandText = "SELECT COALESCE(GstNo, '') FROM SocietyInfo LIMIT 1;";
                        gstNo = gCmd.ExecuteScalar()?.ToString() ?? "";
                    }
                    catch { }

                    var cfgMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        using var cfgCmd = sConn.CreateCommand();
                        cfgCmd.CommandText = "SELECT ConfigKey, COALESCE(ConfigValue, '') FROM SocConfig WHERE ConfigKey LIKE 'GST.%';";
                        using var rCfg = cfgCmd.ExecuteReader();
                        while (rCfg.Read())
                            cfgMap[rCfg.GetString(0)] = rCfg.GetString(1);
                    }
                    catch { }

                    if (cfgMap.Count > 0)
                    {
                        var gstAppStr = cfgMap.TryGetValue("GST.Applicable", out var ga) ? ga : (!string.IsNullOrWhiteSpace(gstNo) ? "true" : "false");
                        isGstApp = gstAppStr.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                                   gstAppStr.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                   gstAppStr.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                                   gstAppStr.Equals("y", StringComparison.OrdinalIgnoreCase);
                        if (cfgMap.TryGetValue("GST.CGSTPct", out var cStr) && decimal.TryParse(cStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var cVal)) cgstPct = cVal;
                        if (cfgMap.TryGetValue("GST.SGSTPct", out var sStr) && decimal.TryParse(sStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var sVal)) sgstPct = sVal;
                        if (cfgMap.TryGetValue("GST.ExemptLimit", out var eStr) && decimal.TryParse(eStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var eVal)) exemptLimit = eVal;
                        if (cfgMap.TryGetValue("GST.IntDuesGST", out var iStr) && !string.IsNullOrWhiteSpace(iStr)) intDuesGST = iStr;
                    }
                    else
                    {
                        var socCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        using (var pCmd = sConn.CreateCommand())
                        {
                            pCmd.CommandText = "PRAGMA table_info(SocietyInfo);";
                            using var pr = pCmd.ExecuteReader();
                            while (pr.Read()) socCols.Add(pr.GetString(1));
                        }
                        if (socCols.Contains("GSTApplicable"))
                        {
                            using var socCmd = sConn.CreateCommand();
                            socCmd.CommandText = "SELECT GSTApplicable, CGSTPct, SGSTPct, ExemptLimit, IntDuesGST FROM SocietyInfo WHERE SocietyId = @sid LIMIT 1;";
                            socCmd.Parameters.AddWithValue("@sid", targetSocietyId);
                            using var rSoc = socCmd.ExecuteReader();
                            if (rSoc.Read())
                            {
                                var gObj = rSoc["GSTApplicable"];
                                if (gObj != null && gObj != DBNull.Value)
                                    isGstApp = gObj is bool b ? b : (int.TryParse(gObj.ToString(), out var gi) ? gi != 0 : bool.TryParse(gObj.ToString(), out var pb) && pb);
                                if (rSoc["CGSTPct"] != DBNull.Value) cgstPct = ToDec(rSoc["CGSTPct"]);
                                if (rSoc["SGSTPct"] != DBNull.Value) sgstPct = ToDec(rSoc["SGSTPct"]);
                                if (rSoc["ExemptLimit"] != DBNull.Value) exemptLimit = ToDec(rSoc["ExemptLimit"]);
                                intDuesGST = rSoc["IntDuesGST"]?.ToString() ?? "No";
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(gstNo))
                        {
                            isGstApp = true;
                        }
                    }
                }

                if (model.MemberFrom.HasValue || model.MemberTo.HasValue)
                {
                    int fromIdx = 0, toIdx = members.Count - 1;
                    if (model.MemberFrom.HasValue && model.MemberFrom.Value > 0)
                    {
                        int fIdx = members.FindIndex(m => m.Id == model.MemberFrom.Value);
                        if (fIdx >= 0) fromIdx = fIdx;
                    }
                    if (model.MemberTo.HasValue && model.MemberTo.Value > 0)
                    {
                        int tIdx = members.FindIndex(m => m.Id == model.MemberTo.Value);
                        if (tIdx >= 0) toIdx = tIdx;
                    }
                    if (fromIdx > toIdx) (fromIdx, toIdx) = (toIdx, fromIdx);
                    members = members.Skip(fromIdx).Take(toIdx - fromIdx + 1).ToList();
                }

                if (members.Count == 0)
                    return BadRequest(new { success = false, message = "No active members found in selected range." });

                using var conn = SqliteScopeHelper.OpenFy(mgr, targetSocietyId, resolvedFy, "BILL_BATCH_GENERATE");
                EnsureMemberBillSchema(conn);
                string targetType = string.IsNullOrWhiteSpace(model.BillType) ? "Maintenance" : model.BillType.Trim();
                int billTypeId = ResolveOrCreateBillTypeId(conn, targetType, targetSocietyId, model.BillTypeId ?? 0);
                var (intMethod, intRatePct) = GetBillTypeInterestConfig(conn, targetSocietyId, billTypeId);
                bool isOpeningBalanceIntMethod = string.Equals(intMethod, "M-DDME", StringComparison.OrdinalIgnoreCase)
                                              || string.Equals(intMethod, "D-DD", StringComparison.OrdinalIgnoreCase);
                var priorBillMemberIds = isOpeningBalanceIntMethod
                    ? GetPriorBillMemberIds(conn, targetSocietyId, billTypeId, targetType)
                    : new HashSet<int>();

                var configuredHeads = new List<(string code, string name, bool gstApp, bool gstEx)>();
                if (billTypeId > 0)
                {
                    var headCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var pCmd = conn.CreateCommand())
                    {
                        pCmd.CommandText = "PRAGMA table_info(SocBillTypeHead);";
                        using var pr = pCmd.ExecuteReader();
                        while (pr.Read()) headCols.Add(pr.GetString(1));
                    }
                    string exExpr = headCols.Contains("GSTExempted") ? "COALESCE(h.GSTExempted, 0)" : "0";

                    using var headCmd = conn.CreateCommand();
                    headCmd.CommandText = $@"
                        SELECT COALESCE(a.AccountCode, '') AS AccountCode,
                               COALESCE(NULLIF(h.DisplayName, ''), a.AccountName, '') AS AccountName,
                               COALESCE(h.GSTApplicable, 0) AS GSTApplicable,
                               {exExpr} AS GSTExempted
                        FROM SocBillTypeHead h
                        LEFT JOIN SocAccount a ON h.AccountId = a.AccountId
                        WHERE h.BillTypeId = @btId
                        ORDER BY h.SrNo ASC, h.HeadId ASC;";
                    headCmd.Parameters.AddWithValue("@btId", billTypeId);
                    using var rH = headCmd.ExecuteReader();
                    while (rH.Read())
                    {
                        var c = rH["AccountCode"]?.ToString()?.Trim() ?? "";
                        var n = rH["AccountName"]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrWhiteSpace(n))
                        {
                            configuredHeads.Add((c, n,
                                rH["GSTApplicable"] != DBNull.Value && Convert.ToInt32(rH["GSTApplicable"]) != 0,
                                rH["GSTExempted"] != DBNull.Value && Convert.ToInt32(rH["GSTExempted"]) != 0));
                        }
                    }
                }

                if (configuredHeads.Count == 0)
                {
                    using var accCmd = conn.CreateCommand();
                    accCmd.CommandText = @"
                        SELECT a.AccountCode AS AccCode, a.AccountName AS AccName
                        FROM SocAccount a
                        LEFT JOIN SocGroup g ON a.GroupId = g.GroupId
                        WHERE COALESCE(a.IsDeleted, 0) = 0
                          AND UPPER(COALESCE(g.Nature, '')) = 'INCOME'
                        ORDER BY a.AccountName ASC;";
                    using var rA = accCmd.ExecuteReader();
                    while (rA.Read())
                    {
                        var c = rA["AccCode"]?.ToString()?.Trim() ?? "";
                        var n = rA["AccName"]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrWhiteSpace(n))
                            configuredHeads.Add((c, n, false, false));
                    }
                }

                var matrixMap = new Dictionary<int, Dictionary<string, decimal>>();
                if (billTypeId > 0)
                {
                    using var matCmd = conn.CreateCommand();
                    matCmd.CommandText = "SELECT MemberUid, AccountCode, Amount FROM LegacyBillingMatrix WHERE BillTypeId = @btId;";
                    matCmd.Parameters.AddWithValue("@btId", billTypeId);
                    using var rMat = matCmd.ExecuteReader();
                    while (rMat.Read())
                    {
                        string uid = rMat["MemberUid"]?.ToString()?.Trim() ?? "";
                        if (string.IsNullOrEmpty(uid) || !membersByUid.TryGetValue(uid, out var memSnap)) continue;
                        string code = rMat["AccountCode"]?.ToString()?.Trim() ?? "";
                        decimal amt = ToDec(rMat["Amount"]);
                        if (!matrixMap.ContainsKey(memSnap.Id)) matrixMap[memSnap.Id] = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                        matrixMap[memSnap.Id][code] = amt;
                    }
                }

                string startNoStr = !string.IsNullOrWhiteSpace(model.StartNo) ? model.StartNo.Trim() : "";
                string prefix = $"MBIL/{resolvedFy}/";
                int startNum = 1, padLen = 2;

                if (!string.IsNullOrWhiteSpace(startNoStr))
                {
                    var match = Regex.Match(startNoStr, @"^(.*?)(\d+)$");
                    if (match.Success)
                    {
                        prefix = match.Groups[1].Value;
                        padLen = match.Groups[2].Value.Length;
                        startNum = int.Parse(match.Groups[2].Value);
                    }
                    else prefix = startNoStr;
                }
                else
                {
                    using var countCmd = conn.CreateCommand();
                    countCmd.CommandText = "SELECT COUNT(*) FROM SocMemberBill WHERE SocietyId = @sid AND FYId = @fyid;";
                    countCmd.Parameters.AddWithValue("@sid", targetSocietyId);
                    countCmd.Parameters.AddWithValue("@fyid", model.FYId);
                    startNum = Convert.ToInt32(countCmd.ExecuteScalar() ?? 0) + 1;
                }

                int currentBillNum = startNum - 1;
                int generatedCount = 0;
                var billDate = model.BillDate.Date;
                var dueDate = model.DueDate.HasValue ? model.DueDate.Value.Date : billDate.AddDays(15);
                string periodStr = !string.IsNullOrWhiteSpace(model.Period) ? model.Period : billDate.ToString("MMMM yyyy");
                string part1Str = !string.IsNullOrWhiteSpace(model.Particular1) ? model.Particular1 : $"{targetType} Charges for {periodStr}";

                tx = conn.BeginTransaction();

                foreach (var m in members)
                {
                    decimal principal = 0m, gstAppTotal = 0m, gstExmTotal = 0m, interest = 0m;
                    var memberItems = new List<(string code, string name, decimal amount)>();

                    if (matrixMap.TryGetValue(m.Id, out var userAmounts))
                    {
                        var intKey = userAmounts.Keys.FirstOrDefault(k =>
                            k.Equals("INC-1008", StringComparison.OrdinalIgnoreCase) ||
                            k.Equals("Interest", StringComparison.OrdinalIgnoreCase) ||
                            k.Equals("Int", StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrEmpty(intKey)) interest = userAmounts[intKey];
                    }

                    if (isOpeningBalanceIntMethod && !priorBillMemberIds.Contains(m.Id) && interest == 0m && m.OpPrin > 0m && intRatePct > 0m)
                    {
                        if (string.Equals(intMethod, "M-DDME", StringComparison.OrdinalIgnoreCase))
                            interest = Math.Round(m.OpPrin * (intRatePct / 100m / 12m), 0, MidpointRounding.AwayFromZero);
                        else if (string.Equals(intMethod, "D-DD", StringComparison.OrdinalIgnoreCase))
                            interest = Math.Round(m.OpPrin * (intRatePct / 100m / 365m) * Math.Max(1, (billDate - fyStartDate).Days), 0, MidpointRounding.AwayFromZero);
                    }

                    if (userAmounts != null)
                    {
                        if (configuredHeads.Count > 0)
                        {
                            foreach (var head in configuredHeads)
                            {
                                var hName = head.name;
                                var hCode = head.code;
                                if (hName.Equals("Interest", StringComparison.OrdinalIgnoreCase) ||
                                    hName.Equals("Interest From Member", StringComparison.OrdinalIgnoreCase) ||
                                    hCode.Equals("INC-1008", StringComparison.OrdinalIgnoreCase))
                                {
                                    decimal intVal = userAmounts.TryGetValue(hCode, out var ic) ? ic : (userAmounts.TryGetValue(hName, out var iname) ? iname : 0m);
                                    if (intVal > 0) interest = intVal;
                                    continue;
                                }
                                if (hName.Equals("CGST", StringComparison.OrdinalIgnoreCase) || hName.Equals("SGST", StringComparison.OrdinalIgnoreCase) ||
                                    hName.Equals("Principal", StringComparison.OrdinalIgnoreCase) || hName.Equals("Total Heads", StringComparison.OrdinalIgnoreCase)) continue;

                                decimal headAmt = userAmounts.TryGetValue(hCode, out var byCode) ? byCode : (userAmounts.TryGetValue(hName, out var byName) ? byName : 0m);
                                if (headAmt > 0)
                                {
                                    principal += headAmt;
                                    memberItems.Add((string.IsNullOrEmpty(hCode) ? hName : hCode, hName, headAmt));
                                    if (isGstApp)
                                    {
                                        if (head.gstApp) gstAppTotal += headAmt;
                                        else if (head.gstEx) gstExmTotal += headAmt;
                                    }
                                }
                            }
                        }
                        else
                        {
                            var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var kv in userAmounts)
                            {
                                if (kv.Value <= 0 || seenCodes.Contains(kv.Key)) continue;
                                if (kv.Key.Equals("Interest", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals("INC-1008", StringComparison.OrdinalIgnoreCase))
                                    interest = kv.Value;
                                else if (!kv.Key.Equals("CGST", StringComparison.OrdinalIgnoreCase) && !kv.Key.Equals("SGST", StringComparison.OrdinalIgnoreCase) &&
                                         !kv.Key.Equals("Principal", StringComparison.OrdinalIgnoreCase) && !kv.Key.Equals("Total Heads", StringComparison.OrdinalIgnoreCase) &&
                                         !kv.Key.Equals("LIA-1032", StringComparison.OrdinalIgnoreCase) && !kv.Key.Equals("LIA-1033", StringComparison.OrdinalIgnoreCase))
                                {
                                    principal += kv.Value;
                                    memberItems.Add((kv.Key, kv.Key, kv.Value));
                                    if (isGstApp) gstAppTotal += kv.Value;
                                }
                                seenCodes.Add(kv.Key);
                            }
                        }
                    }

                    if (principal <= 0 && m.OpPrin > 0) principal = m.OpPrin;
                    if (principal <= 0) continue;

                    if (interest <= 0 && userAmounts != null)
                    {
                        decimal fallbackInt = userAmounts.TryGetValue("INC-1008", out var iByC) ? iByC : (userAmounts.TryGetValue("Interest", out var iByN) ? iByN : 0m);
                        if (fallbackInt > 0) interest = fallbackInt;
                    }

                    principal = Math.Round(principal, 0, MidpointRounding.AwayFromZero);
                    interest = Math.Round(interest, 0, MidpointRounding.AwayFromZero);

                    decimal cgstAmt = 0m, sgstAmt = 0m;
                    if (isGstApp)
                    {
                        decimal taxableBase = (gstAppTotal + gstExmTotal) > exemptLimit ? (gstAppTotal + gstExmTotal) : gstAppTotal;
                        if (taxableBase > 0)
                        {
                            cgstAmt = Math.Round(taxableBase * (cgstPct / 100m), 0, MidpointRounding.AwayFromZero);
                            sgstAmt = Math.Round(taxableBase * (sgstPct / 100m), 0, MidpointRounding.AwayFromZero);
                        }
                        if (intDuesGST.Equals("Yes", StringComparison.OrdinalIgnoreCase) && interest > 0)
                        {
                            cgstAmt += Math.Round(interest * (cgstPct / 100m), 0, MidpointRounding.AwayFromZero);
                            sgstAmt += Math.Round(interest * (sgstPct / 100m), 0, MidpointRounding.AwayFromZero);
                        }
                    }

                    if (cgstAmt > 0) memberItems.Add(("LIA-1032", $"CGST {cgstPct}%", cgstAmt));
                    if (sgstAmt > 0) memberItems.Add(("LIA-1033", $"SGST {sgstPct}%", sgstAmt));

                    decimal billPrincipal = Math.Round(principal + cgstAmt + sgstAmt, 0, MidpointRounding.AwayFromZero);
                    decimal total = Math.Round(billPrincipal + interest, 0, MidpointRounding.AwayFromZero);
                    currentBillNum++;
                    string billNo = $"{prefix}{currentBillNum.ToString().PadLeft(padLen, '0')}";

                    int newBillId;
                    using (var insCmd = conn.CreateCommand())
                    {
                        insCmd.Transaction = tx;
                        insCmd.CommandText = @"
                            INSERT INTO SocMemberBill
                                (BillUid, SocietyId, FYId, BillNo, MemberId, MemberUid, BillTypeId, BillType, Period, Particular1, Particular2,
                                 BillDate, DueDate, PrincipalAmount, SubTotal, InterestAmount, TaxAmount, TotalAmount, PaidAmount, BalanceAmount, Status, IsDeleted, CreatedAt)
                            VALUES
                                (@buid, @sid, @fyid, @bno, @mid, @muid, @btid, @btype, @period, @p1, '',
                                 @bdate, @ddate, @prin, @prin, @interest, @tax, @total, 0, @total, 'Unpaid', 0, datetime('now'))
                            ON CONFLICT (SocietyId, FYId, BillNo) DO UPDATE
                            SET MemberId        = excluded.MemberId,
                                MemberUid       = excluded.MemberUid,
                                BillTypeId      = excluded.BillTypeId,
                                BillType        = excluded.BillType,
                                Period          = excluded.Period,
                                Particular1     = excluded.Particular1,
                                BillDate        = excluded.BillDate,
                                DueDate         = excluded.DueDate,
                                PrincipalAmount = excluded.PrincipalAmount,
                                SubTotal        = excluded.SubTotal,
                                InterestAmount  = excluded.InterestAmount,
                                TaxAmount       = excluded.TaxAmount,
                                TotalAmount     = excluded.TotalAmount,
                                BalanceAmount   = CASE WHEN UPPER(COALESCE(SocMemberBill.Status, '')) = 'DELETED' THEN excluded.TotalAmount ELSE excluded.TotalAmount - SocMemberBill.PaidAmount END,
                                PaidAmount      = CASE WHEN UPPER(COALESCE(SocMemberBill.Status, '')) = 'DELETED' THEN 0 ELSE SocMemberBill.PaidAmount END,
                                Status          = CASE WHEN UPPER(COALESCE(SocMemberBill.Status, '')) = 'DELETED' THEN 'Unpaid' WHEN SocMemberBill.PaidAmount >= excluded.TotalAmount AND excluded.TotalAmount > 0 THEN 'Paid' ELSE 'Unpaid' END,
                                IsDeleted       = 0;
                            SELECT BillId FROM SocMemberBill WHERE SocietyId = @sid AND FYId = @fyid AND BillNo = @bno LIMIT 1;";
                        insCmd.Parameters.AddWithValue("@buid", Guid.NewGuid().ToString("N"));
                        insCmd.Parameters.AddWithValue("@sid", model.SocietyId);
                        insCmd.Parameters.AddWithValue("@fyid", model.FYId);
                        insCmd.Parameters.AddWithValue("@bno", billNo);
                        insCmd.Parameters.AddWithValue("@mid", m.Id);
                        insCmd.Parameters.AddWithValue("@muid", idToUid.TryGetValue(m.Id, out var muidVal) ? muidVal : "");
                        insCmd.Parameters.AddWithValue("@btid", billTypeId > 0 ? (object)billTypeId : DBNull.Value);
                        insCmd.Parameters.AddWithValue("@btype", targetType);
                        insCmd.Parameters.AddWithValue("@period", periodStr);
                        insCmd.Parameters.AddWithValue("@p1", part1Str);
                        insCmd.Parameters.AddWithValue("@bdate", billDate.ToString("yyyy-MM-dd"));
                        insCmd.Parameters.AddWithValue("@ddate", dueDate.ToString("yyyy-MM-dd"));
                        insCmd.Parameters.AddWithValue("@prin", (double)billPrincipal);
                        insCmd.Parameters.AddWithValue("@interest", (double)interest);
                        insCmd.Parameters.AddWithValue("@tax", (double)(cgstAmt + sgstAmt));
                        insCmd.Parameters.AddWithValue("@total", (double)total);
                        newBillId = Convert.ToInt32(insCmd.ExecuteScalar());
                    }

                    using (var delItemCmd = conn.CreateCommand())
                    {
                        delItemCmd.Transaction = tx;
                        delItemCmd.CommandText = "DELETE FROM SocMemberBillItem WHERE BillId = @bid;";
                        delItemCmd.Parameters.AddWithValue("@bid", newBillId);
                        delItemCmd.ExecuteNonQuery();
                    }

                    if (interest > 0) memberItems.Add(("INC-1008", "Interest", interest));

                    foreach (var it in memberItems)
                    {
                        using var insItemCmd = conn.CreateCommand();
                        insItemCmd.Transaction = tx;
                        insItemCmd.CommandText = "INSERT INTO SocMemberBillItem (BillId, AccountCode, AccountName, Amount) VALUES (@bid, @code, @name, @amt);";
                        insItemCmd.Parameters.AddWithValue("@bid", newBillId);
                        insItemCmd.Parameters.AddWithValue("@code", it.code);
                        insItemCmd.Parameters.AddWithValue("@name", it.name);
                        insItemCmd.Parameters.AddWithValue("@amt", (double)it.amount);
                        insItemCmd.ExecuteNonQuery();
                    }

                    generatedCount++;
                }

                tx.Commit();
                SqliteScopeHelper.NotifyCommitted(mgr, targetSocietyId, resolvedFy, "BILLING", "SocMemberBill", "BATCH", "GENERATE");
                return Ok(new { success = true, message = $"Generated {generatedCount} bills successfully for {periodStr}.", count = generatedCount });
            }
            catch (Exception ex)
            {
                try { tx?.Rollback(); } catch { }
                return StatusCode(500, new { success = false, message = ex.Message });
            }
            finally
            {
                tx?.Dispose();
            }
        }

        // ── DELETE /api/member-bills/{id} ─────────────────────────
        [HttpDelete("{id:int}")]
        public IActionResult Delete(int id, [FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var sid = ResolveSocietyId(mgr, societyId);
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "BILL_DELETE");
                EnsureMemberBillSchema(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE SocMemberBill SET IsDeleted = 1, Status = 'DELETED' WHERE BillId = @id AND COALESCE(IsDeleted, 0) = 0;";
                cmd.Parameters.AddWithValue("@id", id);

                var rows = cmd.ExecuteNonQuery();
                if (rows == 0) return NotFound(new { success = false, message = "Bill not found." });

                SqliteScopeHelper.NotifyCommitted(mgr, sid, resolvedFy, "BILLING", "SocMemberBill", id.ToString(), "DELETE");
                return Ok(new { success = true, message = "Bill deleted." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-bills/multi-delete ───────────────────
        [HttpPost("multi-delete")]
        public IActionResult MultiDelete([FromBody] MultiDeleteBillModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });
            if (string.IsNullOrWhiteSpace(model.FromBillNo) || string.IsNullOrWhiteSpace(model.ToBillNo))
                return BadRequest(new { success = false, message = "FromBillNo and ToBillNo are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode, model.FYId);
                using var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "BILL_MULTI_DELETE");
                EnsureMemberBillSchema(conn);

                string fromNo = model.FromBillNo.Trim();
                string toNo = model.ToBillNo.Trim();
                var matchFrom = Regex.Match(fromNo, @"(\d+)$");
                var matchTo = Regex.Match(toNo, @"(\d+)$");
                bool hasNum = matchFrom.Success && matchTo.Success;
                int numFrom = hasNum ? int.Parse(matchFrom.Value) : 0;
                int numTo = hasNum ? int.Parse(matchTo.Value) : 0;
                if (numFrom > numTo) (numFrom, numTo) = (numTo, numFrom);

                var targetIds = new List<int>();
                using (var sel = conn.CreateCommand())
                {
                    sel.CommandText = "SELECT BillId, BillNo FROM SocMemberBill WHERE COALESCE(IsDeleted, 0) = 0 AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                    using var r = sel.ExecuteReader();
                    while (r.Read())
                    {
                        int id = ToInt(r.GetValue(0));
                        string bno = r.IsDBNull(1) ? "" : r.GetString(1);
                        bool match = string.Compare(bno, fromNo, StringComparison.OrdinalIgnoreCase) >= 0 &&
                                     string.Compare(bno, toNo, StringComparison.OrdinalIgnoreCase) <= 0;
                        if (!match && hasNum)
                        {
                            var m = Regex.Match(bno, @"(\d+)$");
                            if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n >= numFrom && n <= numTo)
                                match = true;
                        }
                        if (match) targetIds.Add(id);
                    }
                }

                int rows = 0;
                if (targetIds.Count > 0)
                {
                    using var upd = conn.CreateCommand();
                    var ph = string.Join(",", targetIds.Select((_, i) => $"@id{i}"));
                    upd.CommandText = $"UPDATE SocMemberBill SET IsDeleted = 1, Status = 'DELETED' WHERE BillId IN ({ph});";
                    for (int i = 0; i < targetIds.Count; i++) upd.Parameters.AddWithValue($"@id{i}", targetIds[i]);
                    rows = upd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "BILLING", "SocMemberBill", "MULTI", "DELETE");
                return Ok(new { success = true, message = $"Successfully deleted {rows} bill(s) in range.", count = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ── POST /api/member-bills/multi-change ───────────────────
        [HttpPost("multi-change")]
        public IActionResult MultiChange([FromBody] MultiChangeBillModel model, [FromQuery] string? fyCode = null)
        {
            if (model.SocietyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });
            if (string.IsNullOrWhiteSpace(model.FromBillNo) || string.IsNullOrWhiteSpace(model.ToBillNo) || string.IsNullOrWhiteSpace(model.Field) || string.IsNullOrWhiteSpace(model.NewValue))
                return BadRequest(new { success = false, message = "FromBillNo, ToBillNo, Field, and NewValue are required." });

            var allowedColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "dueDate", "DueDate" }, { "billDate", "BillDate" }, { "period", "Period" }, { "particular1", "Particular1" }
            };
            if (!allowedColumns.TryGetValue(model.Field.Trim(), out string? columnName))
                return BadRequest(new { success = false, message = "Invalid field specified for Multi Change." });

            bool isDateField = columnName == "DueDate" || columnName == "BillDate";
            DateTime parsedDate = DateTime.MinValue;
            if (isDateField && !DateTime.TryParse(model.NewValue.Trim(), out parsedDate))
                return BadRequest(new { success = false, message = $"Invalid date format for {columnName}. Please use YYYY-MM-DD." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode, model.FYId);

                if (columnName == "BillDate" && model.FYId > 0)
                {
                    using var sConn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "BILL_MULTI_CHANGE_FY");
                    var bounds = LoadFyBounds(sConn, model.FYId, resolvedFy);
                    if (bounds.Start.HasValue && bounds.End.HasValue && (parsedDate.Date < bounds.Start.Value || parsedDate.Date > bounds.End.Value))
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = $"Bill Date ({parsedDate:dd/MM/yyyy}) must fall within Financial Year {bounds.Label} ({bounds.Start.Value:dd/MM/yyyy} to {bounds.End.Value:dd/MM/yyyy})."
                        });
                    }
                }

                using var conn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "BILL_MULTI_CHANGE");
                EnsureMemberBillSchema(conn);

                string fromNo = model.FromBillNo.Trim();
                string toNo = model.ToBillNo.Trim();
                var matchFrom = Regex.Match(fromNo, @"^(.*?)(\d+)$");
                var matchTo = Regex.Match(toNo, @"^(.*?)(\d+)$");
                bool hasNum = matchFrom.Success && matchTo.Success;
                string prefixFilter = hasNum && matchFrom.Groups[1].Value.Equals(matchTo.Groups[1].Value, StringComparison.OrdinalIgnoreCase)
                    ? matchFrom.Groups[1].Value : "";
                int numFrom = hasNum ? int.Parse(matchFrom.Groups[2].Value) : 0;
                int numTo = hasNum ? int.Parse(matchTo.Groups[2].Value) : 0;
                if (numFrom > numTo) (numFrom, numTo) = (numTo, numFrom);

                bool filterType = !string.IsNullOrWhiteSpace(model.BillType) && !model.BillType.Trim().Equals("ALL", StringComparison.OrdinalIgnoreCase);

                var targetIds = new List<int>();
                using (var sel = conn.CreateCommand())
                {
                    sel.CommandText = "SELECT BillId, BillNo, COALESCE(BillType,'') FROM SocMemberBill WHERE SocietyId = @sid AND (@fyid <= 0 OR FYId = @fyid) AND COALESCE(IsDeleted, 0) = 0;";
                    sel.Parameters.AddWithValue("@sid", model.SocietyId);
                    sel.Parameters.AddWithValue("@fyid", model.FYId);
                    using var r = sel.ExecuteReader();
                    while (r.Read())
                    {
                        int id = ToInt(r.GetValue(0));
                        string bno = r.IsDBNull(1) ? "" : r.GetString(1);
                        string bt = r.GetString(2);
                        if (filterType && !bt.Trim().Equals(model.BillType!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.IsNullOrEmpty(prefixFilter) && !bno.StartsWith(prefixFilter, StringComparison.OrdinalIgnoreCase)) continue;

                        bool match = string.Compare(bno, fromNo, StringComparison.OrdinalIgnoreCase) >= 0 &&
                                     string.Compare(bno, toNo, StringComparison.OrdinalIgnoreCase) <= 0;
                        if (!match && hasNum)
                        {
                            var m = Regex.Match(bno, @"(\d+)$");
                            if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n >= numFrom && n <= numTo)
                                match = true;
                        }
                        if (match) targetIds.Add(id);
                    }
                }

                int rows = 0;
                if (targetIds.Count > 0)
                {
                    using var upd = conn.CreateCommand();
                    var ph = string.Join(",", targetIds.Select((_, i) => $"@id{i}"));
                    upd.CommandText = $"UPDATE SocMemberBill SET {columnName} = @newVal WHERE BillId IN ({ph});";
                    upd.Parameters.AddWithValue("@newVal", isDateField ? parsedDate.ToString("yyyy-MM-dd") : model.NewValue.Trim());
                    for (int i = 0; i < targetIds.Count; i++) upd.Parameters.AddWithValue($"@id{i}", targetIds[i]);
                    rows = upd.ExecuteNonQuery();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "BILLING", "SocMemberBill", "MULTI", "UPDATE");
                return Ok(new { success = true, message = $"Updated {columnName} for {rows} bill(s) in range.", count = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class CreateMemberBillModel
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public string? BillNo { get; set; }
        public int BillTypeId { get; set; }
        public string? BillType { get; set; } = "Maintenance";
        public string? Period { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
        public int MemberId { get; set; }
        public string? MemberName { get; set; }
        public DateTime BillDate { get; set; } = DateTime.Today;
        public DateTime? DueDate { get; set; }
        public decimal PrincipalAmount { get; set; }
        public decimal InterestAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public List<BillItemModel>? Items { get; set; }
    }

    public class BillItemModel
    {
        public string? AccountCode { get; set; }
        public string? AccountName { get; set; }
        public decimal Amount { get; set; }
    }

    public class CheckFirstBillModel
    {
        public int SocietyId { get; set; }
        public int? BillTypeId { get; set; }
        public string? BillType { get; set; } = "Maintenance";
        public List<int>? MemberIds { get; set; }
        public int? MemberFrom { get; set; }
        public int? MemberTo { get; set; }
    }

    public class GenerateBatchBillModel
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public int? BillTypeId { get; set; }
        public string? BillType { get; set; } = "Maintenance";
        public string? StartNo { get; set; }
        public string? Period { get; set; }
        public string? Particular1 { get; set; }
        public DateTime BillDate { get; set; } = DateTime.Today;
        public DateTime? DueDate { get; set; }
        public int? MemberFrom { get; set; }
        public int? MemberTo { get; set; }
    }

    public class MultiDeleteBillModel
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public string? FromBillNo { get; set; }
        public string? ToBillNo { get; set; }
    }

    public class MultiChangeBillModel
    {
        public int SocietyId { get; set; }
        public int FYId { get; set; }
        public string? BillType { get; set; }
        public string? FromBillNo { get; set; }
        public string? ToBillNo { get; set; }
        public string? Field { get; set; }
        public string? NewValue { get; set; }
    }
}
