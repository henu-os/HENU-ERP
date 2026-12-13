using System;
using System.Collections.Generic;
using JeevikaERP.Database.Backup;

namespace JeevikaERP.Database.Restore
{
    public enum RestoreScope
    {
        FullSystem,
        SelectedSociety,
        MultipleSocieties,
        SelectedFinancialYear,
        MultipleFinancialYears,
        SelectedModule,
        SelectedSubmodule,
        AttachmentsOnly,
        ConfigurationOnly
    }

    public enum ConflictPolicy
    {
        RejectConflicts,
        SkipExisting,
        AddAsNew,
        InteractiveResolution
    }

    public enum InteractiveChoice
    {
        KeepExisting,
        OverwriteWithIncoming,
        CreateNewCopy
    }

    public sealed class RestoreRequest
    {
        public string PackagePath { get; set; } = string.Empty;
        public RestoreScope Scope { get; set; } = RestoreScope.FullSystem;
        public List<string> SocietyCodes { get; set; } = new();
        public List<string> FYCodes { get; set; } = new();
        public List<string> Modules { get; set; } = new();
        public List<string> Submodules { get; set; } = new();
        public string? Passphrase { get; set; }
        public string? TargetDestinationRoot { get; set; }
        public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.RejectConflicts;
        public Dictionary<string, InteractiveChoice> InteractiveDecisions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int? RequestedByUserId { get; set; }
        public string RequestedByUserName { get; set; } = "ADMIN";
    }

    public sealed class RestorePreviewResult
    {
        public string SessionId { get; set; } = Guid.NewGuid().ToString("D");
        public bool IsValid { get; set; }
        public string StagingDirectory { get; set; } = string.Empty;
        public BackupManifest? Manifest { get; set; }
        public List<string> AffectedSocieties { get; set; } = new();
        public List<string> AffectedFinancialYears { get; set; } = new();
        public int StagedDatabasesVerified { get; set; }
        public long EstimatedRequiredBytes { get; set; }
        public List<string> Warnings { get; set; } = new();
        public List<string> Errors { get; set; } = new();
        public bool CanProceed => IsValid && Errors.Count == 0;
    }

    public sealed class RestoreExecutionResult
    {
        public bool Success { get; set; }
        public string? PreRestoreBackupPath { get; set; }
        public int RestoredFilesCount { get; set; }
        public int VerifiedFinalDatabases { get; set; }
        public string? ErrorDetails { get; set; }
    }

    public sealed class PortabilityValidationResult
    {
        public bool IsPortableAndValid { get; set; }
        public bool AppCompatible { get; set; }
        public bool SystemDbValid { get; set; }
        public int VerifiedSocieties { get; set; }
        public int VerifiedFinancialYears { get; set; }
        public int VerifiedAttachments { get; set; }
        public List<string> MissingAttachmentPaths { get; set; } = new();
        public List<string> Errors { get; set; } = new();
    }
}
