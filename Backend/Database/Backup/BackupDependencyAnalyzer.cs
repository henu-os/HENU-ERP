using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Backup
{
    /// <summary>
    /// Detects required/optional dependencies, missing references, and estimated size
    /// before executing a backup so partial backups are never created silently.
    /// </summary>
    public sealed class BackupDependencyAnalyzer
    {
        private readonly DatabaseManager _dbManager;

        public BackupDependencyAnalyzer(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public DependencyAnalysisResult Analyze(BackupRequest request)
        {
            var result = new DependencyAnalysisResult();
            var targetSocieties = ResolveTargetSocieties(request);

            // Check dependency rules for FY / Module / Submodule backups
            bool needsTransactions = request.Type is BackupType.SelectedFinancialYear or BackupType.MultipleFinancialYears
                                     or BackupType.SelectedModule or BackupType.SelectedSubmodule
                                     || request.Modules.Any(m => m.Equals("Transaction", StringComparison.OrdinalIgnoreCase))
                                     || request.Submodules.Any(s => s.Contains("Voucher", StringComparison.OrdinalIgnoreCase) ||
                                                                    s.Contains("Billing", StringComparison.OrdinalIgnoreCase) ||
                                                                    s.Contains("Receipt", StringComparison.OrdinalIgnoreCase));

            if (needsTransactions && !request.IncludeSocietyCore && request.Type != BackupType.FullSystem)
            {
                result.RequiredDependencies.Add("Society_Core (SocMember & Property Units required by member bills/receipts)");
            }

            bool isSubmoduleOnly = request.Type is BackupType.SelectedModule or BackupType.SelectedSubmodule;
            if (isSubmoduleOnly && (request.Modules.Contains("Transaction", StringComparer.OrdinalIgnoreCase) ||
                                    request.Submodules.Any(s => s.Contains("Voucher", StringComparison.OrdinalIgnoreCase))))
            {
                result.RequiredDependencies.Add("Master/Accounts_And_Groups (SocGroup & SocAccount required by vouchers)");
                result.RequiredDependencies.Add("Master/Opening_State (SocOpeningBalance required for trial balance continuity)");
            }

            if (!request.IncludeAttachments && request.Type != BackupType.AttachmentsOnly && request.Type != BackupType.ConfigAndLogs)
                result.OptionalDependencies.Add("Attachments (supporting PDFs, KYC, bank statements)");
            if (!request.IncludeAuditLogs && request.Type != BackupType.FullSystem)
                result.OptionalDependencies.Add("Audit Logs (GlobalAuditLog & System/Logs/Audit)");

            // Estimate size & detect missing references
            long estimated = 0;
            if (request.IncludeSystem || request.Type == BackupType.FullSystem || request.Type == BackupType.ConfigAndLogs)
            {
                if (File.Exists(_dbManager.Paths.SystemDbFullPath))
                    estimated += new FileInfo(_dbManager.Paths.SystemDbFullPath).Length;
                else
                    result.MissingReferences.Add($"Missing System DB: {_dbManager.Paths.SystemDbFullPath}");
            }

            foreach (var soc in targetSocieties)
            {
                var socDbPath = _dbManager.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
                if (File.Exists(socDbPath))
                    estimated += new FileInfo(socDbPath).Length;
                else
                    result.MissingReferences.Add($"Missing Society DB for {soc.SocietyCode}: {socDbPath}");

                var fys = ResolveTargetFys(request, soc);
                foreach (var fyCode in fys)
                {
                    var fyDbPath = _dbManager.Paths.GetFinancialYearDbFullPath(soc.RelativeFolderPath, fyCode);
                    if (File.Exists(fyDbPath))
                        estimated += new FileInfo(fyDbPath).Length;
                    else
                        result.MissingReferences.Add($"Missing FY DB {fyCode} for {soc.SocietyCode}: {fyDbPath}");
                }

                if (request.IncludeAttachments || request.Type == BackupType.AttachmentsOnly || request.Type == BackupType.FullSystem)
                {
                    var attDir = Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath, "Attachments");
                    estimated += GetDirectorySize(attDir);
                }
            }

            result.EstimatedSizeBytes = estimated;
            result.SelectedScopeSummary = $"{request.Type} | Societies={targetSocieties.Count} | EstimatedBytes={estimated}";
            return result;
        }

        private List<SocietyRegistryEntry> ResolveTargetSocieties(BackupRequest request)
        {
            var all = _dbManager.Registry.ListSocieties();
            if (request.SocietyIds.Count == 0 || request.Type == BackupType.FullSystem)
                return all;
            return all.Where(s => request.SocietyIds.Contains(s.SocietyId)).ToList();
        }

        private List<string> ResolveTargetFys(BackupRequest request, SocietyRegistryEntry soc)
        {
            var list = new List<string>();
            var socDbPath = _dbManager.Paths.GetSocietyDbFullPath(soc.RelativeFolderPath);
            if (!File.Exists(socDbPath)) return list;

            var factory = new SqliteConnectionFactory($"Data Source={socDbPath};", allowCreate: false);
            using var conn = factory.CreateOpenSqliteConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FYCode FROM FinancialYearIndex ORDER BY FYStart;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var code = r.GetString(0);
                if (request.FinancialYearCodes.Count == 0 ||
                    request.FinancialYearCodes.Any(f => string.Equals(DatabasePathResolver.NormalizeFyCode(f), code, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(code);
                }
            }
            return list;
        }

        private static long GetDirectorySize(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }
    }
}
