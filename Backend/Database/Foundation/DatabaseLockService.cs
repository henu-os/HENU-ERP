using System;
using System.Collections.Concurrent;
using System.Threading;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Centralized per-database write lock coordinator preventing concurrent write contention.
    /// </summary>
    public sealed class DatabaseLockService
    {
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

        public T ExecuteLocked<T>(string dbPath, Func<T> work, int timeoutMs = 10000)
        {
            var gate = _locks.GetOrAdd(dbPath, _ => new SemaphoreSlim(1, 1));
            if (!gate.Wait(timeoutMs))
                throw new TimeoutException($"Timed out waiting for database lock on '{dbPath}'.");

            try
            {
                return work();
            }
            finally
            {
                gate.Release();
            }
        }

        public void ExecuteLocked(string dbPath, Action work, int timeoutMs = 10000)
        {
            ExecuteLocked(dbPath, () => { work(); return true; }, timeoutMs);
        }
    }
}
