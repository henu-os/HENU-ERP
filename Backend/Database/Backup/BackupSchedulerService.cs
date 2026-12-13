using System;
using System.Collections.Generic;
using System.IO;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Backup
{
    /// <summary>
    /// Manages configurable backup schedules and retention policies.
    /// Retention ONLY prunes AUTOMATIC backups; MANUAL backups are never deleted silently.
    /// </summary>
    public sealed class BackupSchedulerService
    {
        private readonly DatabaseManager _dbManager;

        public BackupSchedulerService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public void SaveScheduleConfig(BackupScheduleMode mode, int retentionCount, bool encryptBackups, bool isEnabled)
        {
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "BACKUP_CONFIG_SAVE" });
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                DELETE FROM BackupConfig WHERE SocietyId IS NULL;
                INSERT INTO BackupConfig (SocietyId, ScheduleMode, EncryptBackups, RetentionCount, IsEnabled)
                VALUES (NULL, @mode, @enc, @ret, @en);";
            cmd.Parameters.AddWithValue("@mode", mode.ToString());
            cmd.Parameters.AddWithValue("@enc", encryptBackups ? 1 : 0);
            cmd.Parameters.AddWithValue("@ret", Math.Max(1, retentionCount));
            cmd.Parameters.AddWithValue("@en", isEnabled ? 1 : 0);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public int EnforceAutomaticRetention(int keepCount)
        {
            if (keepCount < 1) keepCount = 1;
            var toDelete = new List<(int Id, string Path)>();

            using (var conn = _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.System, OperationType = "BACKUP_RETENTION" }))
            {
                using var sel = conn.CreateCommand();
                sel.CommandText = @"
                    SELECT BackupId, ZipPath
                    FROM BackupHistory
                    WHERE BackupType = 'AUTOMATIC'
                    ORDER BY BackupId DESC
                    LIMIT -1 OFFSET @keep;";
                sel.Parameters.AddWithValue("@keep", keepCount);
                using var r = sel.ExecuteReader();
                while (r.Read())
                {
                    toDelete.Add((r.GetInt32(0), r.GetString(1)));
                }

                if (toDelete.Count > 0)
                {
                    using var tx = conn.BeginTransaction();
                    foreach (var item in toDelete)
                    {
                        using var del = conn.CreateCommand();
                        del.Transaction = tx;
                        del.CommandText = "DELETE FROM BackupHistory WHERE BackupId = @id AND BackupType = 'AUTOMATIC';";
                        del.Parameters.AddWithValue("@id", item.Id);
                        del.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
            }

            foreach (var item in toDelete)
            {
                try { if (File.Exists(item.Path)) File.Delete(item.Path); } catch { }
            }

            return toDelete.Count;
        }
    }
}
