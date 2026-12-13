using System;
using System.IO;
using System.Text.Json;

namespace JeevikaERP.Database.Foundation
{
    public sealed class StorageConfiguration
    {
        public string DataRootPath { get; set; } = string.Empty;
        public int BusyTimeoutMs { get; set; } = 5000;
        public string JournalMode { get; set; } = "WAL";
        public string SynchronousMode { get; set; } = "NORMAL";
    }

    /// <summary>
    /// Manages user-selectable root storage path and SQLite operational settings.
    /// </summary>
    public sealed class DatabaseConfigurationService
    {
        private readonly string _configFilePath;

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
                    return cfg;
            }

            var defaultRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HENU_ERP",
                "HENU_ERP_DATA");

            var config = new StorageConfiguration { DataRootPath = defaultRoot };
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
