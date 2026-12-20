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

        public static string GetDefaultDataRootPath()
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
                return Path.Combine(userProfile, "Downloads", "HENU_ERP_DB");

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "HENU_ERP", "HENU_ERP_DATA");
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
                try
                {
                    var json = File.ReadAllText(_configFilePath);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var cfg = JsonSerializer.Deserialize<StorageConfiguration>(json);
                        if (cfg != null && !string.IsNullOrWhiteSpace(cfg.DataRootPath))
                        {
                            if (cfg.StorageVersion <= 0) cfg.StorageVersion = 2;
                            if (string.IsNullOrWhiteSpace(cfg.MigrationStatus)) cfg.MigrationStatus = "READY";
                            return cfg;
                        }
                    }
                }
                catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    Console.WriteLine($"[StorageConfig WARNING] Ignoring unreadable or corrupt config '{_configFilePath}': {ex.Message}");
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
