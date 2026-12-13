using System;
using System.IO;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Restore
{
    /// <summary>
    /// Validates a complete HENU_ERP_DATA directory transferred to another computer:
    /// checks app/schema compatibility, DB identity, registries, and attachment paths.
    /// </summary>
    public sealed class PortabilityValidator
    {
        private readonly DatabaseHealthService _health = new();

        public PortabilityValidationResult ValidateTransferredDataRoot(string rootPath, string migrationsRoot)
        {
            var result = new PortabilityValidationResult();
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                result.Errors.Add($"Transferred root directory does not exist: {rootPath}");
                return result;
            }

            var paths = new DatabasePathResolver(rootPath, migrationsRoot);
            var sysHealth = _health.ValidateRegisteredDatabaseFile(paths.SystemDbFullPath);
            if (!sysHealth.IsHealthy)
            {
                result.Errors.Add($"System DB invalid: {sysHealth.ErrorMessage}");
                return result;
            }
            result.SystemDbValid = true;

            var sysFactory = new SqliteConnectionFactory($"Data Source={paths.SystemDbFullPath};", allowCreate: false);
            using (var sysConn = sysFactory.CreateOpenSqliteConnection())
            using (var cmd = sysConn.CreateCommand())
            {
                cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
                var sysVer = Convert.ToInt32(cmd.ExecuteScalar());
                result.AppCompatible = sysVer >= 1;
                if (!result.AppCompatible)
                    result.Errors.Add($"System DB schema version {sysVer} is incompatible.");
            }

            var registry = new DatabaseRegistry(sysFactory);
            foreach (var soc in registry.ListSocieties())
            {
                var socDbPath = paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                var socHealth = _health.ValidateRegisteredDatabaseFile(socDbPath);
                if (!socHealth.IsHealthy)
                {
                    result.Errors.Add($"Society '{soc.SocietyCode}' DB invalid: {socHealth.ErrorMessage}");
                    continue;
                }

                try
                {
                    _health.ValidateSocietyIdentity(socDbPath, soc.SocietyUid);
                    result.VerifiedSocieties++;
                }
                catch (Exception ex)
                {
                    result.Errors.Add(ex.Message);
                    continue;
                }

                var socRoot = Path.Combine(rootPath, "Societies", soc.RelativeFolderPath);
                var socFactory = new SqliteConnectionFactory($"Data Source={socDbPath};", allowCreate: false);
                using var socConn = socFactory.CreateOpenSqliteConnection();
                using var fyCmd = socConn.CreateCommand();
                fyCmd.CommandText = "SELECT FYCode, RelativeDbPath FROM FinancialYearIndex;";
                using var r = fyCmd.ExecuteReader();
                while (r.Read())
                {
                    var fyCode = r.GetString(0);
                    var relFy = r.GetString(1);
                    var fullFy = paths.ResolveFullPath(relFy);
                    var fyHealth = _health.ValidateRegisteredDatabaseFile(fullFy);
                    if (!fyHealth.IsHealthy)
                    {
                        result.Errors.Add($"FY '{fyCode}' ({soc.SocietyCode}) DB invalid: {fyHealth.ErrorMessage}");
                        continue;
                    }

                    try
                    {
                        _health.ValidateFinancialYearIdentity(fullFy, soc.SocietyUid, fyCode);
                        result.VerifiedFinancialYears++;
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add(ex.Message);
                        continue;
                    }

                    // Validate AttachmentRef relative paths resolve cleanly on this computer
                    var fyFactory = new SqliteConnectionFactory($"Data Source={fullFy};", allowCreate: false);
                    using var fyConn = fyFactory.CreateOpenSqliteConnection();
                    using var attCmd = fyConn.CreateCommand();
                    attCmd.CommandText = "SELECT RelativeFilePath FROM AttachmentRef;";
                    using var ar = attCmd.ExecuteReader();
                    while (ar.Read())
                    {
                        var relAtt = ar.GetString(0);
                        var fullAtt = Path.GetFullPath(Path.Combine(socRoot, relAtt));
                        if (!File.Exists(fullAtt))
                            result.MissingAttachmentPaths.Add(relAtt);
                        else
                            result.VerifiedAttachments++;
                    }
                }
            }

            if (result.MissingAttachmentPaths.Count > 0)
                result.Errors.Add($"Missing {result.MissingAttachmentPaths.Count} referenced attachment file(s).");

            result.IsPortableAndValid = result.SystemDbValid && result.AppCompatible && result.Errors.Count == 0;
            return result;
        }
    }
}
