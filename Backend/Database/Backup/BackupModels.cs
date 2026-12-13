using System;
using System.Collections.Generic;

namespace JeevikaERP.Database.Backup
{
    public enum BackupType
    {
        FullSystem,
        SelectedSociety,
        MultipleSocieties,
        SelectedFinancialYear,
        MultipleFinancialYears,
        SelectedModule,
        SelectedSubmodule,
        AttachmentsOnly,
        DocumentsOnly,
        ConfigAndLogs,
        Custom,
        DateRangeExport,
        DatabaseOnly
    }

    public enum BackupScheduleMode
    {
        Manual,
        Daily,
        Weekly,
        Monthly,
        OnAppClose,
        PreMigration,
        PreRestore,
        PreHighRiskOperation
    }

    public sealed class BackupRequest
    {
        public BackupType Type { get; set; } = BackupType.FullSystem;
        public BackupScheduleMode ScheduleMode { get; set; } = BackupScheduleMode.Manual;
        public List<int> SocietyIds { get; set; } = new();
        public List<string> FinancialYearCodes { get; set; } = new();
        public List<string> Modules { get; set; } = new();
        public List<string> Submodules { get; set; } = new();

        public bool IncludeSystem { get; set; }
        public bool IncludeSocietyCore { get; set; }
        public bool IncludeAttachments { get; set; }
        public bool IncludeDocuments { get; set; }
        public bool IncludeGeneratedReports { get; set; }
        public bool IncludeAuditLogs { get; set; }
        public bool IncludeAppLogs { get; set; }
        public bool IncludeConfigurations { get; set; }

        public bool AutoIncludeRequiredDependencies { get; set; } = true;
        public string? EncryptWithPassphrase { get; set; }
        public string? CustomOutputPath { get; set; }
        public string? FromDate { get; set; }
        public string? ToDate { get; set; }
        public int? RequestedByUserId { get; set; }
        public string RequestedByUserName { get; set; } = "ADMIN";
    }

    public sealed class DependencyAnalysisResult
    {
        public List<string> RequiredDependencies { get; set; } = new();
        public List<string> OptionalDependencies { get; set; } = new();
        public List<string> MissingReferences { get; set; } = new();
        public long EstimatedSizeBytes { get; set; }
        public string SelectedScopeSummary { get; set; } = string.Empty;
        public bool HasMissingReferences => MissingReferences.Count > 0;
    }

    public sealed class BackupFileInventoryEntry
    {
        public string RelativePath { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; } = string.Empty;
    }

    public sealed class BackupManifest
    {
        public string PackageId { get; set; } = Guid.NewGuid().ToString("D");
        public string FormatVersion { get; set; } = "2.0.0";
        public string AppVersion { get; set; } = "2.0.3";
        public Dictionary<string, int> SchemaVersions { get; set; } = new();
        public string BackupTimestampUtc { get; set; } = DateTime.UtcNow.ToString("O");
        public string BackupType { get; set; } = string.Empty;
        public string ScheduleMode { get; set; } = string.Empty;
        public List<string> SelectedSocieties { get; set; } = new();
        public List<string> SelectedFinancialYears { get; set; } = new();
        public List<string> SelectedModules { get; set; } = new();
        public List<string> IncludedDependencies { get; set; } = new();
        public bool IsEncrypted { get; set; }
        public string? EncryptionAlgorithm { get; set; }
        public List<BackupFileInventoryEntry> FileInventory { get; set; } = new();
    }

    public sealed class BackupExecutionResult
    {
        public bool Success { get; set; }
        public string BackupUid { get; set; } = string.Empty;
        public string ZipPath { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string ChecksumSha256 { get; set; } = string.Empty;
        public string VerificationStatus { get; set; } = "PENDING";
        public string? ErrorDetails { get; set; }
        public BackupManifest? Manifest { get; set; }
        public DependencyAnalysisResult? Dependencies { get; set; }
    }

    public sealed class BackupHistoryEntry
    {
        public int BackupId { get; set; }
        public string BackupUid { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public int? SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string BackupType { get; set; } = string.Empty;
        public string ZipPath { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string? ChecksumSha256 { get; set; }
        public bool IsEncrypted { get; set; }
        public string CreatedAtUtc { get; set; } = string.Empty;
    }
}
