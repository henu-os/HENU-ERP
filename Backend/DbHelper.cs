// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — DbHelper.cs
// 3-Tier SQLite database initialization and connection helper.
// ═══════════════════════════════════════════════════════════

using Microsoft.Extensions.Configuration;

namespace JeevikaERP
{
    public static class DbHelper
    {
        public static IDbConnectionFactory? ConnectionFactory { get; private set; }

        public static void Initialize(IConfiguration config)
        {
            ConnectionFactory = JeevikaERP.Database.DatabaseInitializer.Initialize(config);
        }

        public static System.Data.Common.DbConnection GetDbConnection()
        {
            if (ConnectionFactory == null)
                throw new InvalidOperationException("DbHelper not initialized. Call DbHelper.Initialize() first.");
            return ConnectionFactory.CreateOpenConnection();
        }
    }
}
