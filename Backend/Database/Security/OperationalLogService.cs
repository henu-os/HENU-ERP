using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace JeevikaERP.Database.Security
{
    public enum LogCategory
    {
        Application,
        Database,
        Initialization,
        Connection,
        Security,
        Audit,
        Backup,
        Restore,
        Migration,
        Storage,
        Integrity,
        Error
    }

    public sealed class LogRetentionOptions
    {
        public long MaxFileSizeBytes { get; set; } = 5 * 1024 * 1024;
        public int RetentionDays { get; set; } = 30;
    }

    /// <summary>
    /// Writes categorized operational logs under System/Logs/{Category}/ with rotation,
    /// retention cleanup, secret redaction, and diagnostic ZIP export.
    /// </summary>
    public sealed class OperationalLogService
    {
        private readonly string _logsRoot;
        private readonly LogRetentionOptions _options;
        private readonly object _writeLock = new();

        public OperationalLogService(string dataRootPath, LogRetentionOptions? options = null)
        {
            _logsRoot = Path.Combine(dataRootPath, "System", "Logs");
            _options = options ?? new LogRetentionOptions();
            foreach (LogCategory cat in Enum.GetValues(typeof(LogCategory)))
            {
                Directory.CreateDirectory(Path.Combine(_logsRoot, cat.ToString()));
            }
        }

        public void Write(LogCategory category, string level, string message, object? details = null, string? correlationId = null, string component = "DatabaseEngine", string operation = "GENERAL")
        {
            var catDir = Path.Combine(_logsRoot, category.ToString());
            Directory.CreateDirectory(catDir);
            var logFile = Path.Combine(catDir, $"{category}_{DateTime.UtcNow:yyyy-MM-dd}.log");

            var entry = new
            {
                ts = DateTime.UtcNow.ToString("O"),
                correlationId = correlationId ?? Guid.NewGuid().ToString("N")[..12],
                category = category.ToString(),
                component,
                operation,
                level,
                message = SensitiveDataRedactor.RedactText(message),
                details = details == null ? null : SensitiveDataRedactor.RedactText(JsonSerializer.Serialize(details))
            };
            var line = JsonSerializer.Serialize(entry) + Environment.NewLine;

            lock (_writeLock)
            {
                RotateIfNeeded(logFile, catDir, category);
                File.AppendAllText(logFile, line);
            }
        }

        public int ApplyRetentionCleanup()
        {
            int deleted = 0;
            var cutoff = DateTime.UtcNow.AddDays(-_options.RetentionDays);
            foreach (var file in Directory.GetFiles(_logsRoot, "*.log", SearchOption.AllDirectories))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                    deleted++;
                }
            }
            return deleted;
        }

        public string ExportDiagnosticsZip(string destinationZipPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationZipPath))!);
            if (File.Exists(destinationZipPath)) File.Delete(destinationZipPath);
            ZipFile.CreateFromDirectory(_logsRoot, destinationZipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            return destinationZipPath;
        }

        private void RotateIfNeeded(string logFile, string catDir, LogCategory category)
        {
            if (!File.Exists(logFile)) return;
            var info = new FileInfo(logFile);
            if (info.Length < _options.MaxFileSizeBytes) return;

            var rotated = Path.Combine(catDir, $"{category}_{DateTime.UtcNow:yyyy-MM-dd_HHmmss_fff}.log");
            File.Move(logFile, rotated, overwrite: true);
        }
    }
}
