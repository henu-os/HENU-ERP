using System;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Executes transaction-safe operations with BEGIN IMMEDIATE locking and automatic rollback.
    /// </summary>
    public sealed class DatabaseTransactionManager
    {
        public T ExecuteInTransaction<T>(
            SqliteConnection connection,
            DatabaseOperationContext context,
            Func<SqliteConnection, SqliteTransaction, T> work)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (work == null) throw new ArgumentNullException(nameof(work));

            context.Validate();

            using var tx = connection.BeginTransaction(System.Data.IsolationLevel.Serializable);
            try
            {
                var result = work(connection, tx);
                tx.Commit();
                return result;
            }
            catch
            {
                try { tx.Rollback(); } catch { }
                throw;
            }
        }

        public void ExecuteInTransaction(
            SqliteConnection connection,
            DatabaseOperationContext context,
            Action<SqliteConnection, SqliteTransaction> work)
        {
            ExecuteInTransaction(connection, context, (c, t) =>
            {
                work(c, t);
                return true;
            });
        }
    }
}
