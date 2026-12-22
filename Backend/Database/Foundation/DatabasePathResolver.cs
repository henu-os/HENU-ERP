using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
            "Users_And_Roles",
            "Permissions",
            "Security",
            "Audit_Logs",
            "Configuration",
            "Database_Registry",
            "Logs",
            "Backups",
            // Legacy-compatible subfolders preserved
            "Registry",
            "System_Settings",
            "Migration_History"
        };

        public static readonly string[] SystemSupportSubDirectories = new[]
        {
            "Logs",
            Path.Combine("Logs", "Application"),
            Path.Combine("Logs", "Database"),
            Path.Combine("Logs", "Security"),
            Path.Combine("Logs", "Audit"),
            Path.Combine("Logs", "Backup"),
            Path.Combine("Logs", "Restore"),
            Path.Combine("Logs", "Migration"),
            Path.Combine("Logs", "Error"),
            "Backups",
            Path.Combine("Backups", "Automatic"),
            Path.Combine("Backups", "Manual"),
            Path.Combine("Backups", "Pre_Migration"),
            "Recovery",
            "Configuration",
            "Metadata"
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
            Path.Combine("Imports", "Excel"),
            Path.Combine("Imports", "CSV"),
            Path.Combine("Imports", "JSON"),
            Path.Combine("Exports", "Excel"),
            Path.Combine("Exports", "CSV"),
            Path.Combine("Exports", "JSON"),
            "Attachments",
            "Documents",
            "Reports",
            "Logs",
            "Metadata"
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
            "DASHBOARD",
            "MASTERS",
            "TRANSACTIONS",
            "MEMBER_REPORTS",
            "ACCOUNT_REPORTS",
            "ADDITIONAL_REPORTS",
            "UTILITIES",
            "COMMUNICATION",
            "BILLING_UTILITIES",
            "STATUTORY",
            "ADMIN",
            Path.Combine("Imports", "Excel"),
            Path.Combine("Imports", "CSV"),
            Path.Combine("Imports", "JSON"),
            Path.Combine("Exports", "Excel"),
            Path.Combine("Exports", "CSV"),
            Path.Combine("Exports", "JSON"),
            "Attachments",
            "Documents",
            Path.Combine("Reports", "PDF"),
            Path.Combine("Reports", "Excel"),
            Path.Combine("Reports", "CSV"),
            "Logs",
            "Metadata"
        };

        public DatabasePathResolver(string rootPath, string migrationsRoot)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                throw new ArgumentException("Root storage path cannot be empty.", nameof(rootPath));

            _rootPath = Path.GetFullPath(rootPath);
            _migrationsRoot = migrationsRoot;
        }

        public string RootPath => _rootPath;
        public string ArchiveRootPath => Path.Combine(_rootPath, "Archive");
        public string SystemDbRelativePath => "_Global/Database/global.sqlite";
        public string SystemDbFullPath => Path.Combine(_rootPath, "_Global", "Database", "global.sqlite");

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
            Directory.CreateDirectory(Path.Combine(_rootPath, "Archive", "Societies"));
            Directory.CreateDirectory(Path.Combine(_rootPath, "Archive", "FinancialYears"));
            Directory.CreateDirectory(Path.Combine(_rootPath, "Archive", "Records"));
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
            $"Societies/{societyFolderName}/Society_Core/Database/society-core.sqlite";

        public string GetSocietyDbFullPath(string societyFolderName) =>
            Path.Combine(_rootPath, "Societies", societyFolderName, "Society_Core", "Database", "society-core.sqlite");

        public string GetFinancialYearDbRelativePath(string societyFolderName, string fyCode)
        {
            var safeFy = NormalizeFyCode(fyCode);
            return $"Societies/{societyFolderName}/Financial_Years/{safeFy}/Database/financial-year.sqlite";
        }

        public string GetFinancialYearDbFullPath(string societyFolderName, string fyCode)
        {
            var safeFy = NormalizeFyCode(fyCode);
            return Path.Combine(_rootPath, "Societies", societyFolderName, "Financial_Years", safeFy, "Database", "financial-year.sqlite");
        }

        public string ResolveFullPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("Relative path cannot be empty.", nameof(relativePath));
            var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            var combined = Path.GetFullPath(Path.Combine(_rootPath, normalized));
            var rootWithSep = _rootPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!combined.Equals(_rootPath.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) &&
                !combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException($"Path traversal blocked: {relativePath}");
            return combined;
        }

        /// <summary>
        /// Ensures a validated storage category directory exists under Society_Core or a Financial Year folder.
        /// Blocks path traversal and unsafe segment names.
        /// </summary>
        public string EnsureCategoryDirectory(string societyFolderName, string? fyCode, params string[] subSegments)
        {
            var safeSoc = SanitizeSegment(societyFolderName);
            var baseRel = string.IsNullOrWhiteSpace(fyCode)
                ? $"Societies/{safeSoc}/Society_Core"
                : $"Societies/{safeSoc}/Financial_Years/{NormalizeFyCode(fyCode)}";

            var safeSegments = new string[subSegments.Length];
            for (int i = 0; i < subSegments.Length; i++)
                safeSegments[i] = SanitizeSegment(subSegments[i]);

            var rel = safeSegments.Length > 0 ? $"{baseRel}/{string.Join("/", safeSegments)}" : baseRel;
            var full = ResolveFullPath(rel);
            Directory.CreateDirectory(full);
            return full;
        }

        public string WriteSocietyMetadata(string societyFolderName, int societyId, string societyUid, string societyCode, string societyName, string? regNo = null, int schemaVersion = 1)
        {
            var metaDir = EnsureCategoryDirectory(societyFolderName, null, "Metadata");
            var metaPath = Path.Combine(metaDir, "society-metadata.json");
            var payload = new
            {
                societyId,
                societyUid,
                societyCode,
                societyName,
                regNo,
                schemaVersion,
                folderName = societyFolderName,
                coreDatabase = GetSocietyDbRelativePath(societyFolderName),
                createdAtUtc = DateTime.UtcNow.ToString("O")
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            return metaPath;
        }

        public string WriteFinancialYearMetadata(string societyFolderName, int societyId, string societyUid, int fyId, string fyUid, string fyCode, string fyLabel, string fyStart, string fyEnd, int schemaVersion = 1)
        {
            var normFy = NormalizeFyCode(fyCode);
            var metaDir = EnsureCategoryDirectory(societyFolderName, normFy, "Metadata");
            var metaPath = Path.Combine(metaDir, "fy-metadata.json");
            var payload = new
            {
                fyId,
                fyUid,
                fyCode = normFy,
                fyLabel,
                fyStart,
                fyEnd,
                schemaVersion,
                ownerSocietyId = societyId,
                ownerSocietyUid = societyUid,
                fyDatabase = GetFinancialYearDbRelativePath(societyFolderName, normFy),
                createdAtUtc = DateTime.UtcNow.ToString("O")
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            return metaPath;
        }

        /// <summary>
        /// Ensures a readable module/submodule folder (preserving spaces and parentheses) while stripping
        /// Windows-invalid filename characters and blocking path traversal.
        /// </summary>
        public string EnsureReadableCategoryDirectory(string societyFolderName, string? fyCode, params string[] subSegments)
        {
            var safeSoc = SanitizeSegment(societyFolderName);
            var baseRel = string.IsNullOrWhiteSpace(fyCode)
                ? $"Societies/{safeSoc}/Society_Core"
                : $"Societies/{safeSoc}/Financial_Years/{NormalizeFyCode(fyCode)}";

            var safeSegments = new string[subSegments.Length];
            for (int i = 0; i < subSegments.Length; i++)
                safeSegments[i] = SanitizeReadableSegment(subSegments[i]);

            var rel = safeSegments.Length > 0 ? $"{baseRel}/{string.Join("/", safeSegments)}" : baseRel;
            var full = ResolveFullPath(rel);
            Directory.CreateDirectory(full);
            return full;
        }

        public static string SanitizeReadableSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Folder name cannot be empty.", nameof(value));
            if (value.Contains("..") || value.Contains('/') || value.Contains('\\'))
                throw new UnauthorizedAccessException($"Unsafe path segment rejected: {value}");

            var invalidChars = Path.GetInvalidFileNameChars();
            var cleanedChars = value.Trim().Select(ch => invalidChars.Contains(ch) ? '_' : ch).ToArray();
            var cleaned = new string(cleanedChars).Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(cleaned) || cleaned == "." || cleaned == "..")
                throw new UnauthorizedAccessException($"Invalid folder name: {value}");
            return cleaned;
        }

        public static string SanitizeSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Path segment cannot be empty.", nameof(value));
            if (value.Contains("..") || value.Contains('/') || value.Contains('\\'))
                throw new UnauthorizedAccessException($"Unsafe path segment rejected: {value}");
            var cleaned = Regex.Replace(value.Trim(), @"[^A-Za-z0-9._-]+", "_").Trim('_');
            if (string.IsNullOrEmpty(cleaned) || cleaned == "." || cleaned == "..")
                throw new UnauthorizedAccessException($"Invalid path segment: {value}");
            return cleaned;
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
            var raw = Regex.Replace((fyCode ?? "").Trim(), @"^\s*F\.?\s*Y\.?\s*", "", RegexOptions.IgnoreCase);
            var cleaned = Regex.Replace(raw, @"[^A-Za-z0-9_]+", "_").Trim('_');
            if (!cleaned.StartsWith("FY_", StringComparison.OrdinalIgnoreCase))
                cleaned = "FY_" + cleaned;
            var m = Regex.Match(cleaned, @"^FY_(\d{4})_(\d{4})$", RegexOptions.IgnoreCase);
            if (m.Success)
                cleaned = $"FY_{m.Groups[1].Value}_{m.Groups[2].Value.Substring(2, 2)}";
            return cleaned;
        }
    }
}
