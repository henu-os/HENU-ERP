using System;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Modules
{
    /// <summary>
    /// Integrates Utilities: New Voucher Type, Default Group Setting, Check Difference,
    /// Rebuild, Renumber, Transfer, and User-Scoped Quick Notes.
    /// Pure calculators (Calculator, GST Calculator, Read Number) remain stateless and write 0 DB rows.
    /// </summary>
    public sealed class UtilitiesService
    {
        private readonly DatabaseManager _dbManager;

        public UtilitiesService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public void RegisterNewVoucherType(int societyId, string fyCode, string voucherType, string prefix, int padding = 4)
        {
            using var conn = OpenFy(societyId, fyCode, "UTIL_NEW_VTYPE");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO TxNumberConfig (VoucherType, Prefix, NextNumber, Padding)
                VALUES (@vt, @pre, 1, @pad)
                ON CONFLICT(VoucherType) DO UPDATE SET Prefix = @pre, Padding = @pad;";
            cmd.Parameters.AddWithValue("@vt", voucherType.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("@pre", prefix);
            cmd.Parameters.AddWithValue("@pad", padding);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public void SetDefaultGroup(int societyId, string fyCode, string settingKey, int groupId, int accountId)
        {
            using var conn = OpenFy(societyId, fyCode, "UTIL_DEF_GRP");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocDefaultGroupSetting (SettingKey, GroupId, AccountId)
                VALUES (@k, @g, @a)
                ON CONFLICT(SettingKey) DO UPDATE SET GroupId = @g, AccountId = @a;";
            cmd.Parameters.AddWithValue("@k", settingKey);
            cmd.Parameters.AddWithValue("@g", groupId);
            cmd.Parameters.AddWithValue("@a", accountId);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public (bool IsBalanced, decimal Difference) CheckDifference(int societyId, string fyCode)
        {
            using var conn = OpenFy(societyId, fyCode, "UTIL_CHECK_DIFF");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT COALESCE(SUM(d.DrAmount), 0) - COALESCE(SUM(d.CrAmount), 0)
                FROM SocVoucherDetail d
                JOIN SocVoucherHeader h ON h.VoucherId = d.VoucherId
                WHERE h.Status = 'POSTED';";
            var diff = Convert.ToDecimal(cmd.ExecuteScalar());
            return (Math.Abs(diff) <= 0.009m, diff);
        }

        public int SaveUserQuickNote(string userName, string title, string body)
        {
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.System,
                UserName = userName,
                OperationType = "UTIL_QUICK_NOTE"
            });
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO UserQuickNote (UserName, Title, Body) VALUES (@u, @t, @b);
                SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@u", userName);
            cmd.Parameters.AddWithValue("@t", title);
            cmd.Parameters.AddWithValue("@b", body);
            int id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
            return id;
        }

        private Microsoft.Data.Sqlite.SqliteConnection OpenFy(int societyId, string fyCode, string op) =>
            _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                OperationType = op
            });
    }
}
