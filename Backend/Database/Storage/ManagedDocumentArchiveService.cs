using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Storage
{
    public sealed class ArchivePdfRequest
    {
        public int SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string Module { get; set; } = "Reports";
        public string Submodule { get; set; } = "Report";
        public string DocumentType { get; set; } = "PDF_REPORT"; // PDF_REPORT or DOCUMENT
        public string? RelatedRecordId { get; set; }
        public string? SuggestedFileName { get; set; }
        public string PdfBase64 { get; set; } = string.Empty;
        public bool StoreInDocumentsFolder { get; set; }
        public string GeneratedByUserName { get; set; } = "ADMIN";
    }

    public sealed class ArchivedDocumentMetadata
    {
        public string DocumentId { get; set; } = Guid.NewGuid().ToString("D");
        public bool Success { get; set; }
        public int SocietyId { get; set; }
        public string SocietyCode { get; set; } = string.Empty;
        public string? FYCode { get; set; }
        public string Module { get; set; } = string.Empty;
        public string Submodule { get; set; } = string.Empty;
        public string DocumentType { get; set; } = string.Empty;
        public string? RelatedRecordId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string StoragePath { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
        public string ChecksumSha256 { get; set; } = string.Empty;
        public string GeneratedBy { get; set; } = string.Empty;
        public string GeneratedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");
        public string Status { get; set; } = "PENDING"; // ARCHIVED, FAILED
        public string? ErrorMessage { get; set; }
        public string? HistoryLogPath { get; set; }
    }

    /// <summary>
    /// Centralized PDF report and document archiving service.
    /// Validates generated PDF output (%PDF- header, non-empty size), saves with unique non-overwriting names
    /// under Society_Core/Documents or Financial_Years/FY_YYYY_YY/Reports/PDF (or Documents),
    /// computes SHA-256 checksum, persists document history metadata, and records audit entries.
    /// </summary>
    public sealed class ManagedDocumentArchiveService
    {
        private const long MaxPdfBytes = 100L * 1024 * 1024; // 100 MB for large reports
        private readonly DatabaseManager _dbManager;

        public ManagedDocumentArchiveService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public ArchivedDocumentMetadata ArchivePdf(ArchivePdfRequest request)
        {
            var meta = new ArchivedDocumentMetadata
            {
                SocietyId = request.SocietyId,
                Module = request.Module,
                Submodule = request.Submodule,
                DocumentType = request.DocumentType,
                RelatedRecordId = request.RelatedRecordId,
                GeneratedBy = request.GeneratedByUserName
            };

            string? logsDir = null;
            try
            {
                if (request.SocietyId <= 0)
                    throw new ArgumentException("Valid SocietyId is required.");

                var soc = _dbManager.Registry.GetSociety(request.SocietyId)
                    ?? throw new InvalidOperationException($"Society {request.SocietyId} is not registered.");
                meta.SocietyCode = soc.SocietyCode;

                string? fyCode = string.IsNullOrWhiteSpace(request.FYCode)
                    ? null
                    : DatabasePathResolver.NormalizeFyCode(request.FYCode);
                meta.FYCode = fyCode;
                logsDir = _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, fyCode, "Logs");

                if (string.IsNullOrWhiteSpace(request.PdfBase64))
                    throw new InvalidDataException("PDF content is empty.");

                byte[] pdfBytes = Convert.FromBase64String(request.PdfBase64);
                ValidatePdfBytes(pdfBytes);

                // Determine destination folder: FY Reports/PDF by default, or Documents when requested / society-level
                string[] folderSegments = (request.StoreInDocumentsFolder || fyCode == null)
                    ? new[] { "Documents" }
                    : new[] { "Reports", "PDF" };

                var destDir = _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, fyCode, folderSegments);

                var safeSoc = DatabasePathResolver.SanitizeSegment(soc.SocietyCode);
                var safeMod = DatabasePathResolver.SanitizeSegment(request.Module);
                var safeSub = DatabasePathResolver.SanitizeSegment(request.Submodule);
                var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                var shortId = meta.DocumentId.Replace("-", "")[..8];

                meta.FileName = fyCode != null
                    ? $"{safeSoc}_{fyCode}_{safeMod}_{safeSub}_{stamp}_{shortId}.pdf"
                    : $"{safeSoc}_{safeMod}_{safeSub}_{stamp}_{shortId}.pdf";

                var fullPath = Path.Combine(destDir, meta.FileName);
                if (File.Exists(fullPath))
                    throw new IOException($"Document filename collision prevented: {meta.FileName}");

                // Write atomically via .tmp -> final so partial PDFs are never archived
                var tmpPath = fullPath + ".tmp";
                File.WriteAllBytes(tmpPath, pdfBytes);
                File.Move(tmpPath, fullPath, overwrite: false);

                meta.StoragePath = fullPath;
                meta.FileSizeBytes = pdfBytes.LongLength;
                meta.ChecksumSha256 = Convert.ToHexString(SHA256.HashData(pdfBytes)).ToLowerInvariant();
                meta.Success = true;
                meta.Status = "ARCHIVED";
            }
            catch (Exception ex)
            {
                meta.Success = false;
                meta.Status = "FAILED";
                meta.ErrorMessage = ex.Message;
            }
            finally
            {
                PersistHistoryAndAudit(meta, logsDir);
            }

            return meta;
        }

        public List<ArchivedDocumentMetadata> ListHistory(int societyId, string? fyCode = null, int maxEntries = 50)
        {
            var list = new List<ArchivedDocumentMetadata>();
            var soc = _dbManager.Registry.GetSociety(societyId);
            if (soc == null) return list;

            var dirs = new List<string> { _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, null, "Logs") };
            if (!string.IsNullOrWhiteSpace(fyCode))
                dirs.Add(_dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, fyCode, "Logs"));

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "doc_*.json").OrderByDescending(f => f).Take(maxEntries))
                {
                    try
                    {
                        var entry = JsonSerializer.Deserialize<ArchivedDocumentMetadata>(File.ReadAllText(file));
                        if (entry != null && entry.SocietyId == societyId) list.Add(entry);
                    }
                    catch { }
                }
            }

            return list.OrderByDescending(x => x.GeneratedAtUtc).Take(maxEntries).ToList();
        }

        public (byte[] Bytes, string FileName)? ReadDocumentForDownload(int societyId, string? fyCode, string documentId)
        {
            var entry = ListHistory(societyId, fyCode, 200)
                .FirstOrDefault(e => string.Equals(e.DocumentId, documentId, StringComparison.OrdinalIgnoreCase) && e.SocietyId == societyId);
            if (entry == null || string.IsNullOrWhiteSpace(entry.StoragePath) || !File.Exists(entry.StoragePath))
                return null;

            var soc = _dbManager.Registry.GetSociety(societyId);
            if (soc == null) return null;
            var socRoot = _dbManager.Paths.ResolveFullPath($"Societies/{soc.RelativeFolderPath}");
            var full = Path.GetFullPath(entry.StoragePath);
            if (!full.StartsWith(socRoot, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Cross-society document access blocked.");

            return (File.ReadAllBytes(full), entry.FileName);
        }

        private static void ValidatePdfBytes(byte[] bytes)
        {
            if (bytes.LongLength < 8)
                throw new InvalidDataException("Generated PDF is too small to be valid.");
            if (bytes.LongLength > MaxPdfBytes)
                throw new InvalidDataException($"PDF exceeds maximum allowed size of {MaxPdfBytes / (1024 * 1024)} MB.");

            // Check PDF magic header: "%PDF-"
            if (bytes[0] != 0x25 || bytes[1] != 0x50 || bytes[2] != 0x44 || bytes[3] != 0x46 || bytes[4] != 0x2D)
                throw new InvalidDataException("Invalid PDF header (expected %PDF-).");
        }

        private void PersistHistoryAndAudit(ArchivedDocumentMetadata meta, string? logsDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(logsDir))
                {
                    Directory.CreateDirectory(logsDir);
                    var logPath = Path.Combine(logsDir, $"doc_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{meta.DocumentId[..8]}.json");
                    File.WriteAllText(logPath, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
                    meta.HistoryLogPath = logPath;
                }
            }
            catch { }

            try
            {
                new AuditLogService(_dbManager, new OperationalLogService(_dbManager.Paths.RootPath)).RecordEvent(new AuditEventRecord
                {
                    UserName = meta.GeneratedBy,
                    SocietyId = meta.SocietyId > 0 ? meta.SocietyId : null,
                    FYCode = meta.FYCode,
                    Operation = $"DOC_{meta.Status}",
                    Module = meta.Module,
                    Submodule = meta.Submodule,
                    RecordRef = $"{meta.DocumentId} ({meta.FileName})"
                });
            }
            catch { }
        }
    }
}
