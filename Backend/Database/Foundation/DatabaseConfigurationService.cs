using System;
using System.IO;
using System.Text.Json;

namespace JeevikaERP.Database.Foundation
{
    public sealed class StorageConfiguration
    {
        public string DataRootPath { get; set; } = string.Empty;
        public int StorageVersion { get; set; } = 2;
        public string? LastVerifiedAtUtc { get; set; }
        public string? PreviousDataRootPath { get; set; }
        public string MigrationStatus { get; set; } = "READY";
        public int BusyTimeoutMs { get; set; } = 5000;
        public string JournalMode { get; set; } = "WAL";
        public string SynchronousMode { get; set; } = "NORMAL";
    }

    /// <summary>
    /// Manages user-selectable root storage path and SQLite operational settings.
    /// Single central per-user configuration source stored outside the movable database directory.
    /// </summary>
    public sealed class DatabaseConfigurationService
    {
        private readonly string _configFilePath;

        public string ConfigFilePath => _configFilePath;

        public bool HasSavedConfiguration()
        {
            if (!File.Exists(_configFilePath)) return false;
            try
            {
                var cfg = JsonSerializer.Deserialize<StorageConfiguration>(File.ReadAllText(_configFilePath));
                return cfg != null && !string.IsNullOrWhiteSpace(cfg.DataRootPath);
            }
            catch
            {
                return false;
            }
        }

        public static string GetDefaultDataRootPath()
        {
            // If running from an installed package (e.g. D:\DATABASE-Nhenu\HENU ERP\resources\backend),
            // place HENU_ERP_DATA alongside the installed application folder (D:\DATABASE-Nhenu\HENU_ERP_DATA).
            var baseDir = AppContext.BaseDirectory?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                var dir = new DirectoryInfo(baseDir);
                if (dir.Name.Equals("backend", StringComparison.OrdinalIgnoreCase) &&
                    dir.Parent != null &&
                    dir.Parent.Name.Equals("resources", StringComparison.OrdinalIgnoreCase) &&
                    dir.Parent.Parent?.Parent != null)
                {
                    return Path.Combine(dir.Parent.Parent.Parent.FullName, "HENU_ERP_DATA");
                }
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "HENU_ERP", "HENU_ERP_DATA");
        }

        /// <summary>
        /// Automatically removes legacy Temporary/Temp folders inside the active data root
        /// and clears stale staging files in the OS temp directory.
        /// </summary>
        public static void CleanupOldTempAndCaches(string? dataRootPath)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(dataRootPath))
            {
                candidates.Add(Path.Combine(dataRootPath, "_Global", "Temporary"));
                candidates.Add(Path.Combine(dataRootPath, "System", "Temporary"));
                candidates.Add(Path.Combine(dataRootPath, "System", "Temp"));
            }

            var osTempDir = Path.Combine(Path.GetTempPath(), "HENU_ERP");
            if (Directory.Exists(osTempDir))
            {
                try
                {
                    foreach (var entry in Directory.GetFileSystemEntries(osTempDir))
                    {
                        var info = new FileInfo(entry);
                        if (info.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))
                        {
                            if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                            else File.Delete(entry);
                        }
                    }
                }
                catch { /* best-effort cleanup */ }
            }

            foreach (var dir in candidates)
            {
                try
                {
                    if (Directory.Exists(dir))
                        Directory.Delete(dir, recursive: true);
                }
                catch { /* best-effort cleanup */ }
            }
        }

        public DatabaseConfigurationService(string? configFilePath = null)
        {
            if (!string.IsNullOrWhiteSpace(configFilePath))
            {
                _configFilePath = configFilePath;
            }
            else
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _configFilePath = Path.Combine(appData, "HENU_ERP", "storage-config.json");
            }
        }

        public StorageConfiguration LoadOrCreateDefault()
        {
            if (File.Exists(_configFilePath))
            {
                var json = File.ReadAllText(_configFilePath);
                var cfg = JsonSerializer.Deserialize<StorageConfiguration>(json);
                if (cfg != null && !string.IsNullOrWhiteSpace(cfg.DataRootPath))
                {
                    if (cfg.StorageVersion <= 0) cfg.StorageVersion = 2;
                    if (string.IsNullOrWhiteSpace(cfg.MigrationStatus)) cfg.MigrationStatus = "READY";
                    return cfg;
                }
            }

            var defaultRoot = GetDefaultDataRootPath();

            var config = new StorageConfiguration
            {
                DataRootPath = defaultRoot,
                StorageVersion = 2,
                MigrationStatus = "INITIALIZED"
            };
            Save(config);
            return config;
        }

        public void Save(StorageConfiguration config)
        {
            var dir = Path.GetDirectoryName(_configFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configFilePath, json);
        }
    }
}
