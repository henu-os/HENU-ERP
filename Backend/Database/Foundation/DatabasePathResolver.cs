using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Centrally resolves cross-platform local paths for Global, Society Core, and Financial-Year
    /// SQLite databases and supporting artifact folders under HENU_ERP_DATA.
    /// </summary>
    public sealed class DatabasePathResolver
    {
        private readonly string _rootPath;
        private readonly string _migrationsRoot;

        public static readonly string[] GlobalSubDirectories = new[]
        {
            "Database",
            "Registry",
            "Users_And_Roles",
            "Permissions",
            "System_Settings",
            "Audit_Logs",
            "Database_Registry",
            "Migration_History",
            "Security",
            "Temporary"
        };

        public static readonly string[] SystemSupportSubDirectories = new[]
        {
            "Metadata",
            "Configuration",
            Path.Combine("Logs", "Application"),
            Path.Combine("Logs", "Database"),
            Path.Combine("Logs", "Security"),
            Path.Combine("Logs", "Audit"),
            Path.Combine("Logs", "Backup"),
            Path.Combine("Logs", "Restore"),
            Path.Combine("Logs", "Migration"),
            Path.Combine("Logs", "Error"),
            Path.Combine("Backups", "Automatic"),
            Path.Combine("Backups", "Manual"),
            Path.Combine("Backups", "Pre_Migration"),
            "Recovery",
            "Temp"
        };

        public static readonly string[] PackageSubDirectories = new[]
        {
            "Full_Backups",
            "Society_Backups",
            "Financial_Year_Backups",
            "Migration_Packages"
        };

        public static readonly string[] SocietyCoreSubDirectories = new[]
        {
            "Database",
            "Members",
            "Properties",
            "Committee",
            "Statutory"
        };

        public static readonly string[] SocietyTopSubDirectories = new[]
        {
            "Attachments",
            "Documents",
            "Imports",
            "Exports",
            "Backups"
        };

        public static readonly string[] FinancialYearSubDirectories = new[]
        {
            "Database",
            Path.Combine("Master", "Accounts_And_Groups"),
            Path.Combine("Master", "Billing_Setup"),
            Path.Combine("Master", "Vendors_And_Assets"),
            Path.Combine("Master", "Opening_State"),
            Path.Combine("Transaction", "Member_Billing_Receipts"),
            Path.Combine("Transaction", "Accounting_Vouchers"),
            Path.Combine("Transaction", "Banking_And_FD"),
            Path.Combine("Transaction", "Purchase_Orders"),
            "Billing_And_Interest",
            "Statutory_FY",
            "Communication",
            "Utilities_Config",
            "Attachments",
            "Generated_Documents",
            "Imports",
            "Exports",
            "Logs"
        };

        public DatabasePathResolver(string rootPath, string migrationsRoot)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                throw new ArgumentException("Root storage path cannot be empty.", nameof(rootPath));

            _rootPath = Path.GetFullPath(rootPath);
            _migrationsRoot = migrationsRoot;
        }

        public string RootPath => _rootPath;
        public string SystemDbRelativePath => Path.Combine("_Global", "Database", "global.sqlite");
        public string SystemDbFullPath => Path.Combine(_rootPath, SystemDbRelativePath);

        public void EnsureSystemDirectories()
        {
            foreach (var sub in GlobalSubDirectories)
            {
                Directory.CreateDirectory(Path.Combine(_rootPath, "_Global", sub));
            }
            foreach (var sub in SystemSupportSubDirectories)
            {
                Directory.CreateDirectory(Path.Combine(_rootPath, "System", sub));
            }
            foreach (var pkg in PackageSubDirectories)
            {
                Directory.CreateDirectory(Path.Combine(_rootPath, "Packages", pkg));
            }
            Directory.CreateDirectory(Path.Combine(_rootPath, "Societies"));
        }

        public void EnsureSocietyDirectories(string societyFolderName)
        {
            var socRoot = Path.Combine(_rootPath, "Societies", societyFolderName);
            foreach (var coreSub in SocietyCoreSubDirectories)
            {
                Directory.CreateDirectory(Path.Combine(socRoot, "Society_Core", coreSub));
            }
            foreach (var topSub in SocietyTopSubDirectories)
            {
                Directory.CreateDirectory(Path.Combine(socRoot, topSub));
            }
            Directory.CreateDirectory(Path.Combine(socRoot, "Financial_Years"));
        }

        public void EnsureFinancialYearDirectories(string societyFolderName, string fyCode)
        {
            var normFy = NormalizeFyCode(fyCode);
            var fyRoot = Path.Combine(_rootPath, "Societies", societyFolderName, "Financial_Years", normFy);
            foreach (var fySub in FinancialYearSubDirectories)
            {
                Directory.CreateDirectory(Path.Combine(fyRoot, fySub));
            }
        }

        public string GetSocietyFolderName(string societyCode, string societyUid)
        {
            var sanitized = Regex.Replace(societyCode ?? "SOC", @"[^A-Za-z0-9_]+", "_").Trim('_');
            if (string.IsNullOrEmpty(sanitized)) sanitized = "SOC";
            if (sanitized.Length > 32) sanitized = sanitized[..32];
            var shortId = (societyUid ?? Guid.NewGuid().ToString("N")).Replace("-", "");
            if (shortId.Length > 4) shortId = shortId[..4];
            return $"{sanitized}_{shortId}";
        }

        public string GetSocietyDbRelativePath(string societyFolderName) =>
            Path.Combine("Societies", societyFolderName, "Society_Core", "Database", "society-core.sqlite");

        public string GetSocietyDbFullPath(string societyFolderName) =>
            Path.Combine(_rootPath, GetSocietyDbRelativePath(societyFolderName));

        public string GetFinancialYearDbRelativePath(string societyFolderName, string fyCode)
        {
            var safeFy = NormalizeFyCode(fyCode);
            return Path.Combine("Societies", societyFolderName, "Financial_Years", safeFy, "Database", "financial-year.sqlite");
        }

        public string GetFinancialYearDbFullPath(string societyFolderName, string fyCode) =>
            Path.Combine(_rootPath, GetFinancialYearDbRelativePath(societyFolderName, fyCode));

        public string ResolveFullPath(string relativePath)
        {
            var combined = Path.GetFullPath(Path.Combine(_rootPath, relativePath));
            if (!combined.StartsWith(_rootPath, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException($"Path traversal blocked: {relativePath}");
            return combined;
        }

        public string GetMigrationsDirectory(DatabaseTier tier) => tier switch
        {
            DatabaseTier.System => Path.Combine(_migrationsRoot, "system"),
            DatabaseTier.Society => Path.Combine(_migrationsRoot, "society"),
            DatabaseTier.FinancialYear => Path.Combine(_migrationsRoot, "fy"),
            _ => throw new ArgumentOutOfRangeException(nameof(tier))
        };

        public static string NormalizeFyCode(string fyCode)
        {
            var cleaned = Regex.Replace((fyCode ?? "").Trim(), @"[^A-Za-z0-9_]+", "_").Trim('_');
            if (!cleaned.StartsWith("FY_", StringComparison.OrdinalIgnoreCase))
                cleaned = "FY_" + cleaned;
            return cleaned;
        }
    }
}
