using System;
using System.Collections.Generic;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.FinancialYear
{
    public sealed class FinancialYearStatusInfo
    {
        public string FYUid { get; set; } = string.Empty;
        public string DatabaseUid { get; set; } = string.Empty;
        public string FYCode { get; set; } = string.Empty;
        public string FYLabel { get; set; } = string.Empty;
        public string FYStart { get; set; } = string.Empty;
        public string FYEnd { get; set; } = string.Empty;
        public int SchemaVersion { get; set; }
        public int MigrationVersion { get; set; }
        public string Status { get; set; } = "OPEN";
        public bool IsClosed { get; set; }
        public bool IsLocked { get; set; }
    }

    public sealed class CarryForwardResult
    {
        public bool Success { get; set; }
        public string BatchUid { get; set; } = string.Empty;
        public int LedgersTransferred { get; set; }
        public int MembersTransferred { get; set; }
        public int BankRecoTransferred { get; set; }
        public string ReconciliationStatus { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Complete Financial-Year Lifecycle & Year-End Carry-Forward service.
    /// Enforces write protection on Closed/Locked/Archived FYs while keeping historical reports readable.
    /// </summary>
    public sealed class FinancialYearLifecycleService
    {
        private readonly DatabaseManager _dbManager;

        public FinancialYearLifecycleService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public FinancialYearStatusInfo GetStatus(int societyId, string fyCode)
        {
            using var conn = OpenFy(societyId, fyCode, "FY_STATUS_READ");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT FYUid, COALESCE(DatabaseUid, ''), FYCode, FYLabel, FYStart, FYEnd,
                       SchemaVersion, MigrationVersion, Status, IsClosed, IsLocked
                FROM FYMetadata WHERE Id = 1 LIMIT 1;";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException($"FYMetadata missing in {fyCode}.");
            return new FinancialYearStatusInfo
            {
                FYUid = r.GetString(0),
                DatabaseUid = r.GetString(1),
                FYCode = r.GetString(2),
                FYLabel = r.GetString(3),
                FYStart = r.GetString(4),
                FYEnd = r.GetString(5),
                SchemaVersion = r.GetInt32(6),
                MigrationVersion = r.GetInt32(7),
                Status = r.GetString(8),
                IsClosed = r.GetInt32(9) == 1,
                IsLocked = r.GetInt32(10) == 1
            };
        }

        public void EnsureWritableForTransactions(int societyId, string fyCode)
        {
            var st = GetStatus(societyId, fyCode);
            if (st.IsClosed || st.IsLocked || !string.Equals(st.Status, "OPEN", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Financial Year '{st.FYCode}' is {st.Status} (IsClosed={st.IsClosed}, IsLocked={st.IsLocked}) and cannot accept accounting transactions.");
            }
        }

        public void CloseFinancialYear(int societyId, string fyCode)
        {
            UpdateFyState(societyId, fyCode, "CLOSED", isClosed: 1, isLocked: 0, "ClosedAtUtc");
            SyncIndexClosedFlag(societyId, fyCode, isClosed: 1);
        }

        public void LockFinancialYear(int societyId, string fyCode)
        {
            UpdateFyState(societyId, fyCode, "LOCKED", isClosed: 1, isLocked: 1, "LockedAtUtc");
            SyncIndexClosedFlag(societyId, fyCode, isClosed: 1);
        }

        public void ReopenFinancialYear(int societyId, string fyCode, string userRole)
        {
            var r = (userRole ?? "").ToUpperInvariant();
            if (r is not ("SUPER_ADMIN" or "SUPERADMIN" or "ADMIN"))
                throw new UnauthorizedAccessException($"Role '{userRole}' is not authorized to reopen a closed/locked financial year.");

            UpdateFyState(societyId, fyCode, "OPEN", isClosed: 0, isLocked: 0, null);
            SyncIndexClosedFlag(societyId, fyCode, isClosed: 0);
        }

        public void ArchiveFinancialYear(int societyId, string fyCode)
        {
            UpdateFyState(societyId, fyCode, "ARCHIVED", isClosed: 1, isLocked: 1, "ArchivedAtUtc");
            SyncIndexClosedFlag(societyId, fyCode, isClosed: 1);
        }

        /// <summary>
        /// Controlled year-end opening-balance transfer from sourceFyCode to destFyCode.
        /// Never copies historical vouchers as new transactions. Prevents duplicate execution.
        /// </summary>
        public CarryForwardResult CarryForwardBalances(int societyId, string sourceFyCode, string destFyCode, string operatorName)
        {
            var normSrc = DatabasePathResolver.NormalizeFyCode(sourceFyCode);
            var normDst = DatabasePathResolver.NormalizeFyCode(destFyCode);
            if (string.Equals(normSrc, normDst, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Source and Destination Financial Years cannot be identical.");

            var srcStatus = GetStatus(societyId, normSrc);
            var dstStatus = GetStatus(societyId, normDst);
            EnsureWritableForTransactions(societyId, normDst);

            var batchUid = Guid.NewGuid().ToString("D");
            var res = new CarryForwardResult { BatchUid = batchUid };

            using var dstConn = OpenFy(societyId, normDst, "CARRY_FORWARD_WRITE", operatorName);

            // Prevent duplicate carry-forward execution
            using (var dupCmd = dstConn.CreateCommand())
            {
                dupCmd.CommandText = "SELECT COUNT(*) FROM CarryForwardBatch WHERE SourceFYCode = @s AND DestinationFYCode = @d;";
                dupCmd.Parameters.AddWithValue("@s", normSrc);
                dupCmd.Parameters.AddWithValue("@d", normDst);
                if (Convert.ToInt32(dupCmd.ExecuteScalar()) > 0)
                    throw new InvalidOperationException($"Carry-forward from {normSrc} to {normDst} has already been executed.");
            }

            // Read Source FY groups, accounts, ledger closing balances, member principal/interest, and uncleared bank reco
            var groups = new List<(string Uid, string Code, string Name, string Nature)>();
            var accounts = new List<(int OldId, string Uid, string GroupCode, string Code, string Name, string Type, int IsBank)>();
            var ledgerClosings = new List<(string AccountCode, decimal Dr, decimal Cr)>();
            var memberClosings = new List<(string MemberUid, decimal Principal, decimal Interest)>();
            var unclearedReco = new List<(string AccountCode, string? ChqNo, string? ChqDate, decimal Amount, string DrCr)>();

            using (var srcConn = OpenFy(societyId, normSrc, "CARRY_FORWARD_READ", operatorName))
            {
                using (var gCmd = srcConn.CreateCommand())
                {
                    gCmd.CommandText = "SELECT GroupUid, GroupCode, GroupName, Nature FROM SocGroup WHERE IsActive = 1;";
                    using var r = gCmd.ExecuteReader();
                    while (r.Read()) groups.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
                }

                using (var aCmd = srcConn.CreateCommand())
                {
                    aCmd.CommandText = @"
                        SELECT a.AccountId, a.AccountUid, g.GroupCode, a.AccountCode, a.AccountName, a.AccountType, a.IsBankOrCash
                        FROM SocAccount a JOIN SocGroup g ON g.GroupId = a.GroupId
                        WHERE a.IsActive = 1 AND a.IsDeleted = 0;";
                    using var r = aCmd.ExecuteReader();
                    while (r.Read()) accounts.Add((r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6)));
                }

                // Closing ledger balances (Opening + Vouchers)
                using (var lCmd = srcConn.CreateCommand())
                {
                    lCmd.CommandText = @"
                        SELECT a.AccountCode,
                               COALESCE((SELECT SUM(ob.DrAmount) FROM SocOpeningBalance ob WHERE ob.AccountId = a.AccountId AND (ob.MemberUid IS NULL OR ob.MemberUid = '')), 0)
                             + COALESCE((SELECT SUM(vd.DrAmount) FROM SocVoucherDetail vd WHERE vd.AccountId = a.AccountId), 0) AS TotalDr,
                               COALESCE((SELECT SUM(ob.CrAmount) FROM SocOpeningBalance ob WHERE ob.AccountId = a.AccountId AND (ob.MemberUid IS NULL OR ob.MemberUid = '')), 0)
                             + COALESCE((SELECT SUM(vd.CrAmount) FROM SocVoucherDetail vd WHERE vd.AccountId = a.AccountId), 0) AS TotalCr
                        FROM SocAccount a;";
                    using var r = lCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var net = r.GetDecimal(1) - r.GetDecimal(2);
                        if (net > 0) ledgerClosings.Add((r.GetString(0), net, 0m));
                        else if (net < 0) ledgerClosings.Add((r.GetString(0), 0m, Math.Abs(net)));
                    }
                }

                // Member unpaid principal & interest
                using (var mCmd = srcConn.CreateCommand())
                {
                    mCmd.CommandText = @"
                        SELECT MemberUid,
                               SUM(MAX(0, (SubTotal + TaxAmount) - PaidAmount)) AS UnpaidPrincipal,
                               SUM(InterestAmount) AS UnpaidInterest
                        FROM SocMemberBill
                        GROUP BY MemberUid
                        HAVING UnpaidPrincipal > 0 OR UnpaidInterest > 0;";
                    using var r = mCmd.ExecuteReader();
                    while (r.Read())
                        memberClosings.Add((r.GetString(0), r.GetDecimal(1), r.GetDecimal(2)));
                }

                // Uncleared opening bank reco
                using (var bCmd = srcConn.CreateCommand())
                {
                    bCmd.CommandText = @"
                        SELECT a.AccountCode, b.ChequeNo, b.ChequeDate, b.Amount, b.DrCr
                        FROM SocOpeningBankReco b JOIN SocAccount a ON a.AccountId = b.AccountId
                        WHERE b.IsCleared = 0;";
                    using var r = bCmd.ExecuteReader();
                    while (r.Read())
                        unclearedReco.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDecimal(3), r.GetString(4)));
                }
            }

            // Write into Destination FY inside a single atomic transaction
            using var tx = dstConn.BeginTransaction();
            try
            {
                var groupCodeToId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in groups)
                {
                    using var insG = dstConn.CreateCommand();
                    insG.Transaction = tx;
                    insG.CommandText = @"
                        INSERT OR IGNORE INTO SocGroup (GroupUid, GroupCode, GroupName, Nature) VALUES (@u, @c, @n, @nat);
                        SELECT GroupId FROM SocGroup WHERE GroupCode = @c;";
                    insG.Parameters.AddWithValue("@u", g.Uid);
                    insG.Parameters.AddWithValue("@c", g.Code);
                    insG.Parameters.AddWithValue("@n", g.Name);
                    insG.Parameters.AddWithValue("@nat", g.Nature);
                    groupCodeToId[g.Code] = Convert.ToInt32(insG.ExecuteScalar());
                }

                var acctCodeToId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in accounts)
                {
                    using var insA = dstConn.CreateCommand();
                    insA.Transaction = tx;
                    insA.CommandText = @"
                        INSERT OR IGNORE INTO SocAccount (AccountUid, GroupId, AccountCode, AccountName, AccountType, IsBankOrCash)
                        VALUES (@u, @gid, @c, @n, @t, @b);
                        SELECT AccountId FROM SocAccount WHERE AccountCode = @c;";
                    insA.Parameters.AddWithValue("@u", a.Uid);
                    insA.Parameters.AddWithValue("@gid", groupCodeToId[a.GroupCode]);
                    insA.Parameters.AddWithValue("@c", a.Code);
                    insA.Parameters.AddWithValue("@n", a.Name);
                    insA.Parameters.AddWithValue("@t", a.Type);
                    insA.Parameters.AddWithValue("@b", a.IsBank);
                    acctCodeToId[a.Code] = Convert.ToInt32(insA.ExecuteScalar());
                }

                decimal sumDr = 0, sumCr = 0;
                foreach (var l in ledgerClosings)
                {
                    if (!acctCodeToId.TryGetValue(l.AccountCode, out var aid)) continue;
                    using var insOb = dstConn.CreateCommand();
                    insOb.Transaction = tx;
                    insOb.CommandText = "INSERT INTO SocOpeningBalance (AccountId, DrAmount, CrAmount, CarryForwardBatchUid) VALUES (@a, @dr, @cr, @b);";
                    insOb.Parameters.AddWithValue("@a", aid);
                    insOb.Parameters.AddWithValue("@dr", l.Dr);
                    insOb.Parameters.AddWithValue("@cr", l.Cr);
                    insOb.Parameters.AddWithValue("@b", batchUid);
                    insOb.ExecuteNonQuery();
                    sumDr += l.Dr;
                    sumCr += l.Cr;
                    res.LedgersTransferred++;
                }

                // Member opening balances (linked via MemberUid, never duplicating SocMember!)
                int defaultMemAcctId = acctCodeToId.Values.Count > 0 ? new List<int>(acctCodeToId.Values)[0] : 1;
                foreach (var m in memberClosings)
                {
                    using var insMob = dstConn.CreateCommand();
                    insMob.Transaction = tx;
                    insMob.CommandText = @"
                        INSERT INTO SocOpeningBalance (AccountId, MemberUid, DrAmount, CrAmount, MemberOpeningPrincipal, MemberOpeningInterest, CarryForwardBatchUid)
                        VALUES (@a, @muid, @tot, 0, @prin, @intr, @b);";
                    insMob.Parameters.AddWithValue("@a", defaultMemAcctId);
                    insMob.Parameters.AddWithValue("@muid", m.MemberUid);
                    insMob.Parameters.AddWithValue("@tot", m.Principal + m.Interest);
                    insMob.Parameters.AddWithValue("@prin", m.Principal);
                    insMob.Parameters.AddWithValue("@intr", m.Interest);
                    insMob.Parameters.AddWithValue("@b", batchUid);
                    insMob.ExecuteNonQuery();
                    res.MembersTransferred++;
                }

                foreach (var rItem in unclearedReco)
                {
                    if (!acctCodeToId.TryGetValue(rItem.AccountCode, out var aid)) continue;
                    using var insReco = dstConn.CreateCommand();
                    insReco.Transaction = tx;
                    insReco.CommandText = @"
                        INSERT INTO SocOpeningBankReco (AccountId, ChequeNo, ChequeDate, Amount, DrCr, IsCleared)
                        VALUES (@a, @cno, @cdt, @amt, @dc, 0);";
                    insReco.Parameters.AddWithValue("@a", aid);
                    insReco.Parameters.AddWithValue("@cno", (object?)rItem.ChqNo ?? DBNull.Value);
                    insReco.Parameters.AddWithValue("@cdt", (object?)rItem.ChqDate ?? DBNull.Value);
                    insReco.Parameters.AddWithValue("@amt", rItem.Amount);
                    insReco.Parameters.AddWithValue("@dc", rItem.DrCr);
                    insReco.ExecuteNonQuery();
                    res.BankRecoTransferred++;
                }

                var reconStatus = Math.Abs(sumDr - sumCr) <= 0.01m ? "BALANCED" : "VARIANCE_DETECTED";
                res.ReconciliationStatus = reconStatus;

                var srcSnap = JsonSerializer.Serialize(new { sourceFy = normSrc, ledgers = ledgerClosings.Count, members = memberClosings.Count, bankReco = unclearedReco.Count, sumDr, sumCr });
                var dstSnap = JsonSerializer.Serialize(new { destFy = normDst, res.LedgersTransferred, res.MembersTransferred, res.BankRecoTransferred, sumDr, sumCr });

                using (var insBatch = dstConn.CreateCommand())
                {
                    insBatch.Transaction = tx;
                    insBatch.CommandText = @"
                        INSERT INTO CarryForwardBatch
                            (BatchUid, SourceFYCode, DestinationFYCode, SourceFYUid, DestFYUid, OperatorName, SourceClosingSnapshotJson, DestOpeningSnapshotJson, ReconciliationStatus, LedgersTransferred, MembersTransferred, BankRecoTransferred)
                        VALUES
                            (@buid, @s, @d, @suid, @duid, @op, @ss, @ds, @rec, @lt, @mt, @bt);";
                    insBatch.Parameters.AddWithValue("@buid", batchUid);
                    insBatch.Parameters.AddWithValue("@s", normSrc);
                    insBatch.Parameters.AddWithValue("@d", normDst);
                    insBatch.Parameters.AddWithValue("@suid", srcStatus.FYUid);
                    insBatch.Parameters.AddWithValue("@duid", dstStatus.FYUid);
                    insBatch.Parameters.AddWithValue("@op", operatorName);
                    insBatch.Parameters.AddWithValue("@ss", srcSnap);
                    insBatch.Parameters.AddWithValue("@ds", dstSnap);
                    insBatch.Parameters.AddWithValue("@rec", reconStatus);
                    insBatch.Parameters.AddWithValue("@lt", res.LedgersTransferred);
                    insBatch.Parameters.AddWithValue("@mt", res.MembersTransferred);
                    insBatch.Parameters.AddWithValue("@bt", res.BankRecoTransferred);
                    insBatch.ExecuteNonQuery();
                }

                tx.Commit();
                res.Success = true;
                return res;
            }
            catch (Exception ex)
            {
                try { tx.Rollback(); } catch { }
                res.Success = false;
                res.ErrorMessage = ex.Message;
                return res;
            }
        }

        private void UpdateFyState(int societyId, string fyCode, string status, int isClosed, int isLocked, string? tsColumn)
        {
            using var conn = OpenFy(societyId, fyCode, $"FY_{status}");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            var tsSql = string.IsNullOrEmpty(tsColumn) ? "" : $", {tsColumn} = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')";
            cmd.CommandText = $"UPDATE FYMetadata SET Status = @st, IsClosed = @cl, IsLocked = @lk {tsSql} WHERE Id = 1;";
            cmd.Parameters.AddWithValue("@st", status);
            cmd.Parameters.AddWithValue("@cl", isClosed);
            cmd.Parameters.AddWithValue("@lk", isLocked);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        private void SyncIndexClosedFlag(int societyId, string fyCode, int isClosed)
        {
            var normFy = DatabasePathResolver.NormalizeFyCode(fyCode);
            using var socConn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                OperationType = "SYNC_FY_INDEX"
            });
            using var tx = socConn.BeginTransaction();
            using var cmd = socConn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE FinancialYearIndex SET IsClosed = @cl WHERE FYCode = @code;";
            cmd.Parameters.AddWithValue("@cl", isClosed);
            cmd.Parameters.AddWithValue("@code", normFy);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        private SqliteConnection OpenFy(int societyId, string fyCode, string opType, string userName = "ADMIN")
        {
            return _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                UserName = userName,
                OperationType = opType
            });
        }
    }
}
