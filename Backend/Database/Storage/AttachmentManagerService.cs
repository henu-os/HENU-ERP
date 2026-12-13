using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Storage
{
    public sealed class AttachmentUploadRequest
    {
        public int SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string Module { get; set; } = "Transaction";
        public string EntityType { get; set; } = "Voucher";
        public int EntityId { get; set; }
        public string OriginalFileName { get; set; } = string.Empty;
        public byte[] Content { get; set; } = Array.Empty<byte>();
        public int? UploadedByUserId { get; set; }
    }

    public sealed class AttachmentMetadataDto
    {
        public string AttachmentUid { get; set; } = string.Empty;
        public string OriginalFileName { get; set; } = string.Empty;
        public string StoredFileName { get; set; } = string.Empty;
        public string FileType { get; set; } = string.Empty;
        public string MimeType { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string RelativeFilePath { get; set; } = string.Empty;
        public int VersionNo { get; set; } = 1;
        public string Status { get; set; } = "ACTIVE";
        public bool IsDuplicateContent { get; set; }
        public string? DuplicateOfUid { get; set; }
        public bool IsPreviewSupported { get; set; }
    }

    /// <summary>
    /// Centralized local attachment manager: stores binaries on disk under Society/FY Attachments,
    /// tracks metadata + SHA-256 + version history in SQLite, and detects missing/duplicate/corrupt files.
    /// </summary>
    public sealed class AttachmentManagerService
    {
        private readonly DatabaseManager _dbManager;

        private static readonly Dictionary<string, string> ApprovedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            [".pdf"] = "application/pdf",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            [".xls"] = "application/vnd.ms-excel",
            [".csv"] = "text/csv",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [".doc"] = "application/msword",
            [".txt"] = "text/plain"
        };

        public AttachmentManagerService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public AttachmentMetadataDto UploadAttachment(AttachmentUploadRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.OriginalFileName))
                throw new ArgumentException("OriginalFileName is required.");

            var ext = Path.GetExtension(req.OriginalFileName);
            if (string.IsNullOrEmpty(ext) || !ApprovedMimeTypes.TryGetValue(ext, out var mime))
                throw new InvalidOperationException($"Unsupported or disallowed file type '{ext}'.");

            var soc = _dbManager.Registry.GetSociety(req.SocietyId)
                ?? throw new InvalidOperationException($"Society {req.SocietyId} is not registered.");

            var attUid = Guid.NewGuid().ToString("D");
            var safeOrig = Regex.Replace(Path.GetFileName(req.OriginalFileName), @"[^A-Za-z0-9._-]+", "_");
            var storedName = $"{attUid[..8]}_{safeOrig}";
            var sha256 = ComputeSha256(req.Content);

            string relPath;
            if (string.IsNullOrWhiteSpace(req.FYCode))
            {
                relPath = Path.Combine("Attachments", storedName).Replace('\\', '/');
            }
            else
            {
                var normFy = DatabasePathResolver.NormalizeFyCode(req.FYCode);
                relPath = Path.Combine("Financial_Years", normFy, "Attachments", storedName).Replace('\\', '/');
            }

            var socRoot = Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath);
            var fullDest = Path.GetFullPath(Path.Combine(socRoot, relPath));
            if (!fullDest.StartsWith(socRoot, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Attachment path traversal blocked.");

            Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
            File.WriteAllBytes(fullDest, req.Content);

            string? dupUid = null;
            using var conn = OpenTargetConn(req.SocietyId, req.FYCode, "ATT_UPLOAD");
            using (var dupCmd = conn.CreateCommand())
            {
                dupCmd.CommandText = string.IsNullOrWhiteSpace(req.FYCode)
                    ? "SELECT AttachmentUid FROM SocAttachmentRef WHERE Sha256 = @h AND Status = 'ACTIVE' LIMIT 1;"
                    : "SELECT AttachmentUid FROM AttachmentRef WHERE Sha256 = @h AND Status = 'ACTIVE' LIMIT 1;";
                dupCmd.Parameters.AddWithValue("@h", sha256);
                var val = dupCmd.ExecuteScalar();
                if (val != null && val != DBNull.Value) dupUid = Convert.ToString(val);
            }

            using var tx = conn.BeginTransaction();
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = string.IsNullOrWhiteSpace(req.FYCode)
                    ? @"INSERT INTO SocAttachmentRef (AttachmentUid, EntityType, EntityId, RelativeFilePath, Sha256, SizeBytes, OriginalFileName, StoredFileName, FileType, MimeType, Module, UploadedByUserId, VersionNo, Status)
                        VALUES (@uid, @et, @eid, @rp, @sha, @sz, @orig, @st, @ft, @mime, @mod, @by, 1, 'ACTIVE');"
                    : @"INSERT INTO AttachmentRef (AttachmentUid, EntityType, EntityId, RelativeFilePath, Sha256, SizeBytes, MimeType, OriginalFileName, StoredFileName, FileType, Module, UploadedByUserId, VersionNo, Status)
                        VALUES (@uid, @et, @eid, @rp, @sha, @sz, @mime, @orig, @st, @ft, @mod, @by, 1, 'ACTIVE');";
                ins.Parameters.AddWithValue("@uid", attUid);
                ins.Parameters.AddWithValue("@et", req.EntityType);
                ins.Parameters.AddWithValue("@eid", req.EntityId);
                ins.Parameters.AddWithValue("@rp", relPath);
                ins.Parameters.AddWithValue("@sha", sha256);
                ins.Parameters.AddWithValue("@sz", req.Content.LongLength);
                ins.Parameters.AddWithValue("@orig", safeOrig);
                ins.Parameters.AddWithValue("@st", storedName);
                ins.Parameters.AddWithValue("@ft", ext.TrimStart('.').ToUpperInvariant());
                ins.Parameters.AddWithValue("@mime", mime);
                ins.Parameters.AddWithValue("@mod", req.Module);
                ins.Parameters.AddWithValue("@by", (object?)req.UploadedByUserId ?? DBNull.Value);
                ins.ExecuteNonQuery();
            }
            tx.Commit();

            return new AttachmentMetadataDto
            {
                AttachmentUid = attUid,
                OriginalFileName = safeOrig,
                StoredFileName = storedName,
                FileType = ext.TrimStart('.').ToUpperInvariant(),
                MimeType = mime,
                SizeBytes = req.Content.LongLength,
                Sha256 = sha256,
                RelativeFilePath = relPath,
                VersionNo = 1,
                Status = "ACTIVE",
                IsDuplicateContent = dupUid != null,
                DuplicateOfUid = dupUid,
                IsPreviewSupported = ext.ToLowerInvariant() is ".pdf" or ".png" or ".jpg" or ".jpeg" or ".csv" or ".txt"
            };
        }

        public byte[] DownloadAttachment(int societyId, string? fyCode, string attachmentUid)
        {
            var soc = _dbManager.Registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} not registered.");
            var socRoot = Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath);

            using var conn = OpenTargetConn(societyId, fyCode, "ATT_DOWNLOAD");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = string.IsNullOrWhiteSpace(fyCode)
                ? "SELECT RelativeFilePath, Sha256 FROM SocAttachmentRef WHERE AttachmentUid = @u AND Status != 'DELETED';"
                : "SELECT RelativeFilePath, Sha256 FROM AttachmentRef WHERE AttachmentUid = @u AND Status != 'DELETED';";
            cmd.Parameters.AddWithValue("@u", attachmentUid);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new FileNotFoundException($"Attachment '{attachmentUid}' not found.");

            var fullPath = Path.GetFullPath(Path.Combine(socRoot, r.GetString(0)));
            var expectedSha = r.GetString(1);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Attachment binary missing on disk: {fullPath}");

            var bytes = File.ReadAllBytes(fullPath);
            var actualSha = ComputeSha256(bytes);
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Attachment '{attachmentUid}' failed SHA-256 integrity check.");

            return bytes;
        }

        public int ReplaceAttachmentWithHistory(int societyId, string? fyCode, string attachmentUid, string newFileName, byte[] newContent)
        {
            var soc = _dbManager.Registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} not registered.");
            var ext = Path.GetExtension(newFileName);
            if (!ApprovedMimeTypes.TryGetValue(ext, out var mime))
                throw new InvalidOperationException($"Unsupported file type '{ext}'.");

            var socRoot = Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath);
            using var conn = OpenTargetConn(societyId, fyCode, "ATT_REPLACE");
            using var tx = conn.BeginTransaction();

            int oldVer;
            string oldStored, oldRel, oldSha;
            long oldSize;
            using (var sel = conn.CreateCommand())
            {
                sel.Transaction = tx;
                sel.CommandText = string.IsNullOrWhiteSpace(fyCode)
                    ? "SELECT VersionNo, StoredFileName, RelativeFilePath, Sha256, SizeBytes FROM SocAttachmentRef WHERE AttachmentUid = @u;"
                    : "SELECT VersionNo, StoredFileName, RelativeFilePath, Sha256, SizeBytes FROM AttachmentRef WHERE AttachmentUid = @u;";
                sel.Parameters.AddWithValue("@u", attachmentUid);
                using var r = sel.ExecuteReader();
                if (!r.Read()) throw new KeyNotFoundException($"Attachment '{attachmentUid}' not found.");
                oldVer = r.GetInt32(0);
                oldStored = r.GetString(1);
                oldRel = r.GetString(2);
                oldSha = r.GetString(3);
                oldSize = r.GetInt64(4);
            }

            // Archive old version into *Version table
            using (var verCmd = conn.CreateCommand())
            {
                verCmd.Transaction = tx;
                verCmd.CommandText = string.IsNullOrWhiteSpace(fyCode)
                    ? "INSERT INTO SocAttachmentVersion (AttachmentUid, VersionNo, StoredFileName, RelativeFilePath, Sha256, SizeBytes) VALUES (@u, @v, @st, @rp, @sha, @sz);"
                    : "INSERT INTO AttachmentVersion (AttachmentUid, VersionNo, StoredFileName, RelativeFilePath, Sha256, SizeBytes) VALUES (@u, @v, @st, @rp, @sha, @sz);";
                verCmd.Parameters.AddWithValue("@u", attachmentUid);
                verCmd.Parameters.AddWithValue("@v", oldVer);
                verCmd.Parameters.AddWithValue("@st", oldStored);
                verCmd.Parameters.AddWithValue("@rp", oldRel);
                verCmd.Parameters.AddWithValue("@sha", oldSha);
                verCmd.Parameters.AddWithValue("@sz", oldSize);
                verCmd.ExecuteNonQuery();
            }

            int newVer = oldVer + 1;
            var newStored = $"{attachmentUid[..8]}_v{newVer}_{Path.GetFileName(newFileName)}";
            var newRel = string.IsNullOrWhiteSpace(fyCode)
                ? Path.Combine("Attachments", newStored).Replace('\\', '/')
                : Path.Combine("Financial_Years", DatabasePathResolver.NormalizeFyCode(fyCode), "Attachments", newStored).Replace('\\', '/');
            var fullNew = Path.GetFullPath(Path.Combine(socRoot, newRel));
            Directory.CreateDirectory(Path.GetDirectoryName(fullNew)!);
            File.WriteAllBytes(fullNew, newContent);

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = string.IsNullOrWhiteSpace(fyCode)
                    ? "UPDATE SocAttachmentRef SET VersionNo = @v, OriginalFileName = @orig, StoredFileName = @st, RelativeFilePath = @rp, Sha256 = @sha, SizeBytes = @sz, MimeType = @m WHERE AttachmentUid = @u;"
                    : "UPDATE AttachmentRef SET VersionNo = @v, OriginalFileName = @orig, StoredFileName = @st, RelativeFilePath = @rp, Sha256 = @sha, SizeBytes = @sz, MimeType = @m WHERE AttachmentUid = @u;";
                upd.Parameters.AddWithValue("@v", newVer);
                upd.Parameters.AddWithValue("@orig", Path.GetFileName(newFileName));
                upd.Parameters.AddWithValue("@st", newStored);
                upd.Parameters.AddWithValue("@rp", newRel);
                upd.Parameters.AddWithValue("@sha", ComputeSha256(newContent));
                upd.Parameters.AddWithValue("@sz", newContent.LongLength);
                upd.Parameters.AddWithValue("@m", mime);
                upd.Parameters.AddWithValue("@u", attachmentUid);
                upd.ExecuteNonQuery();
            }

            tx.Commit();
            return newVer;
        }

        public void SetAttachmentStatus(int societyId, string? fyCode, string attachmentUid, string status, bool deletePhysicalFile = false)
        {
            var soc = _dbManager.Registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} not registered.");
            var socRoot = Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath);

            using var conn = OpenTargetConn(societyId, fyCode, "ATT_STATUS");
            using var tx = conn.BeginTransaction();
            string? relPath = null;
            if (deletePhysicalFile)
            {
                using var sel = conn.CreateCommand();
                sel.Transaction = tx;
                sel.CommandText = string.IsNullOrWhiteSpace(fyCode)
                    ? "SELECT RelativeFilePath FROM SocAttachmentRef WHERE AttachmentUid = @u;"
                    : "SELECT RelativeFilePath FROM AttachmentRef WHERE AttachmentUid = @u;";
                sel.Parameters.AddWithValue("@u", attachmentUid);
                relPath = Convert.ToString(sel.ExecuteScalar());
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = string.IsNullOrWhiteSpace(fyCode)
                    ? "UPDATE SocAttachmentRef SET Status = @st WHERE AttachmentUid = @u;"
                    : "UPDATE AttachmentRef SET Status = @st WHERE AttachmentUid = @u;";
                upd.Parameters.AddWithValue("@st", status);
                upd.Parameters.AddWithValue("@u", attachmentUid);
                upd.ExecuteNonQuery();
            }
            tx.Commit();

            if (deletePhysicalFile && !string.IsNullOrEmpty(relPath))
            {
                var full = Path.GetFullPath(Path.Combine(socRoot, relPath));
                if (File.Exists(full)) File.Delete(full);
            }
        }

        public (int TotalActive, int MissingFiles, int CorruptedChecksums) VerifyAllAttachments(int societyId, string? fyCode)
        {
            var soc = _dbManager.Registry.GetSociety(societyId)
                ?? throw new InvalidOperationException($"Society {societyId} not registered.");
            var socRoot = Path.Combine(_dbManager.Paths.RootPath, "Societies", soc.RelativeFolderPath);

            int total = 0, missing = 0, corrupt = 0;
            using var conn = OpenTargetConn(societyId, fyCode, "ATT_VERIFY");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = string.IsNullOrWhiteSpace(fyCode)
                ? "SELECT RelativeFilePath, Sha256 FROM SocAttachmentRef WHERE Status = 'ACTIVE';"
                : "SELECT RelativeFilePath, Sha256 FROM AttachmentRef WHERE Status = 'ACTIVE';";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                total++;
                var full = Path.GetFullPath(Path.Combine(socRoot, r.GetString(0)));
                var expected = r.IsDBNull(1) ? "" : r.GetString(1);
                if (!File.Exists(full))
                {
                    missing++;
                }
                else if (!string.IsNullOrEmpty(expected) && !string.Equals(ComputeSha256(File.ReadAllBytes(full)), expected, StringComparison.OrdinalIgnoreCase))
                {
                    corrupt++;
                }
            }
            return (total, missing, corrupt);
        }

        private SqliteConnection OpenTargetConn(int societyId, string? fyCode, string op)
        {
            return string.IsNullOrWhiteSpace(fyCode)
                ? _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = societyId, OperationType = op })
                : _dbManager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = societyId, FYCode = fyCode, OperationType = op });
        }

        private static string ComputeSha256(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }
}
