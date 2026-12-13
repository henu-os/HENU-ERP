using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.ExportImport
{
    public sealed class ManagedExportRequest
    {
        public int SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string Module { get; set; } = "Reports";
        public string Submodule { get; set; } = "Export";
        public string Format { get; set; } = "csv"; // xlsx, csv, json
        public Dictionary<string, string>? Filters { get; set; }
        public List<string>? Columns { get; set; }
        public List<Dictionary<string, object?>> Rows { get; set; } = new();
        public string RequestedByUserName { get; set; } = "ADMIN";
    }

    public sealed class ManagedExportResult
    {
        public string ExportId { get; set; } = Guid.NewGuid().ToString("D");
        public bool Success { get; set; }
        public string UserName { get; set; } = string.Empty;
        public int SocietyId { get; set; }
        public string SocietyCode { get; set; } = string.Empty;
        public string? FYCode { get; set; }
        public string Module { get; set; } = string.Empty;
        public string Submodule { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public Dictionary<string, string>? Filters { get; set; }
        public int RecordCount { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string StoragePath { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
        public string ChecksumSha256 { get; set; } = string.Empty;
        public string ContentType { get; set; } = "application/octet-stream";
        public string Status { get; set; } = "PENDING"; // COMPLETED, FAILED
        public string? Message { get; set; }
        public string? HistoryLogPath { get; set; }
        public string TimestampUtc { get; set; } = DateTime.UtcNow.ToString("O");
    }

    /// <summary>
    /// Centralized export service generating valid Excel (.xlsx), CSV (.csv), and JSON (.json) files.
    /// Automatically archives every export in Society_Core/Exports/{Excel|CSV|JSON}/ or
    /// Financial_Years/FY_YYYY_YY/Exports/{Excel|CSV|JSON}/ with non-overwriting names,
    /// records export history and GlobalAuditLog entries, and prevents cross-society leakage.
    /// </summary>
    public sealed class ManagedExportService
    {
        private readonly DatabaseManager _dbManager;

        public ManagedExportService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public ManagedExportResult Execute(ManagedExportRequest request)
        {
            var res = new ManagedExportResult
            {
                UserName = request.RequestedByUserName,
                SocietyId = request.SocietyId,
                Module = request.Module,
                Submodule = request.Submodule,
                Filters = request.Filters,
                RecordCount = request.Rows?.Count ?? 0
            };

            string? logsDir = null;
            try
            {
                if (request.SocietyId <= 0)
                    throw new ArgumentException("Valid SocietyId is required.");

                var soc = _dbManager.Registry.GetSociety(request.SocietyId)
                    ?? throw new InvalidOperationException($"Society {request.SocietyId} is not registered.");
                res.SocietyCode = soc.SocietyCode;

                string? fyCode = string.IsNullOrWhiteSpace(request.FYCode)
                    ? null
                    : DatabasePathResolver.NormalizeFyCode(request.FYCode);
                res.FYCode = fyCode;

                var (ext, folder, contentType) = NormalizeFormat(request.Format);
                res.Format = ext.TrimStart('.').ToUpperInvariant();
                res.ContentType = contentType;

                var safeSocCode = DatabasePathResolver.SanitizeSegment(soc.SocietyCode);
                var safeModule = DatabasePathResolver.SanitizeSegment(request.Module);
                var safeSub = DatabasePathResolver.SanitizeSegment(request.Submodule);
                var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                var shortId = res.ExportId.Replace("-", "")[..8];

                res.FileName = fyCode != null
                    ? $"{safeSocCode}_{fyCode}_{safeModule}_{safeSub}_{stamp}_{shortId}{ext}"
                    : $"{safeSocCode}_{safeModule}_{safeSub}_{stamp}_{shortId}{ext}";

                var exportDir = _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, fyCode, "Exports", folder);
                logsDir = _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, fyCode, "Logs");
                var fullPath = Path.Combine(exportDir, res.FileName);

                var rows = request.Rows ?? new List<Dictionary<string, object?>>();
                var columns = (request.Columns != null && request.Columns.Count > 0)
                    ? request.Columns
                    : rows.SelectMany(r => r.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                // Generate requested format
                byte[] fileBytes = ext switch
                {
                    ".csv" => GenerateCsv(columns, rows),
                    ".json" => GenerateJson(res, columns, rows),
                    ".xlsx" => GenerateXlsx(safeSub, columns, rows),
                    _ => throw new NotSupportedException($"Unsupported export format: {request.Format}")
                };

                if (fileBytes.Length == 0)
                    throw new InvalidOperationException("Generated export file is empty.");

                // Save non-overwriting file
                if (File.Exists(fullPath))
                    throw new IOException($"Export file collision prevented: {res.FileName}");

                File.WriteAllBytes(fullPath, fileBytes);
                res.StoragePath = fullPath;
                res.FileSizeBytes = fileBytes.LongLength;
                res.ChecksumSha256 = Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant();
                res.Success = true;
                res.Status = "COMPLETED";
                res.Message = $"Exported {res.RecordCount} record(s) to {res.FileName}.";
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.Status = "FAILED";
                res.Message = ex.Message;
            }
            finally
            {
                PersistHistoryAndAudit(res, logsDir);
            }

            return res;
        }

        public List<ManagedExportResult> ListHistory(int societyId, string? fyCode = null, int maxEntries = 50)
        {
            var list = new List<ManagedExportResult>();
            var soc = _dbManager.Registry.GetSociety(societyId);
            if (soc == null) return list;

            var dirs = new List<string> { _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, null, "Logs") };
            if (!string.IsNullOrWhiteSpace(fyCode))
                dirs.Add(_dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, fyCode, "Logs"));

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "export_*.json").OrderByDescending(f => f).Take(maxEntries))
                {
                    try
                    {
                        var entry = JsonSerializer.Deserialize<ManagedExportResult>(File.ReadAllText(file));
                        if (entry != null && entry.SocietyId == societyId) list.Add(entry);
                    }
                    catch { }
                }
            }

            return list.OrderByDescending(x => x.TimestampUtc).Take(maxEntries).ToList();
        }

        public (byte[] Bytes, string FileName, string ContentType)? ReadExportForDownload(int societyId, string? fyCode, string exportId)
        {
            var entry = ListHistory(societyId, fyCode, 200)
                .FirstOrDefault(e => string.Equals(e.ExportId, exportId, StringComparison.OrdinalIgnoreCase) && e.SocietyId == societyId);
            if (entry == null || string.IsNullOrWhiteSpace(entry.StoragePath) || !File.Exists(entry.StoragePath))
                return null;

            // Ensure resolved path strictly stays inside society root (anti-leakage)
            var soc = _dbManager.Registry.GetSociety(societyId);
            if (soc == null) return null;
            var socRoot = _dbManager.Paths.ResolveFullPath($"Societies/{soc.RelativeFolderPath}");
            var full = Path.GetFullPath(entry.StoragePath);
            if (!full.StartsWith(socRoot, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Cross-society export access blocked.");

            return (File.ReadAllBytes(full), entry.FileName, entry.ContentType);
        }

        private static byte[] GenerateCsv(List<string> columns, List<Dictionary<string, object?>> rows)
        {
            using var ms = new MemoryStream();
            using (var sw = new StreamWriter(ms, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true))
            {
                sw.WriteLine(string.Join(",", columns.Select(EscapeCsv)));
                foreach (var row in rows)
                {
                    var line = columns.Select(c =>
                    {
                        row.TryGetValue(c, out var v);
                        return EscapeCsv(FormatValue(v));
                    });
                    sw.WriteLine(string.Join(",", line));
                }
            }
            return ms.ToArray();
        }

        private static byte[] GenerateJson(ManagedExportResult meta, List<string> columns, List<Dictionary<string, object?>> rows)
        {
            var envelope = new
            {
                exportId = meta.ExportId,
                societyCode = meta.SocietyCode,
                fyCode = meta.FYCode,
                module = meta.Module,
                submodule = meta.Submodule,
                exportedBy = meta.UserName,
                exportedAtUtc = meta.TimestampUtc,
                filters = meta.Filters,
                recordCount = rows.Count,
                columns,
                data = rows
            };
            return JsonSerializer.SerializeToUtf8Bytes(envelope, new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>
        /// Generates a standards-compliant OOXML (.xlsx) workbook with zero external dependencies and zero macros.
        /// </summary>
        private static byte[] GenerateXlsx(string sheetName, List<string> columns, List<Dictionary<string, object?>> rows)
        {
            var safeSheet = new string((sheetName ?? "Export").Where(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == ' ').ToArray());
            if (string.IsNullOrWhiteSpace(safeSheet)) safeSheet = "Export";
            if (safeSheet.Length > 31) safeSheet = safeSheet[..31];

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipEntry(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                    "</Types>");

                WriteZipEntry(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "</Relationships>");

                WriteZipEntry(zip, "xl/workbook.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                    $"<sheets><sheet name=\"{SecurityElement.Escape(safeSheet)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");

                WriteZipEntry(zip, "xl/_rels/workbook.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                    "</Relationships>");

                var sb = new StringBuilder();
                sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");

                // Header row
                sb.Append("<row r=\"1\">");
                for (int c = 0; c < columns.Count; c++)
                {
                    sb.Append($"<c r=\"{ColRef(c)}1\" t=\"inlineStr\"><is><t>{SecurityElement.Escape(columns[c])}</t></is></c>");
                }
                sb.Append("</row>");

                // Data rows
                for (int r = 0; r < rows.Count; r++)
                {
                    int rowNum = r + 2;
                    sb.Append($"<row r=\"{rowNum}\">");
                    var row = rows[r];
                    for (int c = 0; c < columns.Count; c++)
                    {
                        row.TryGetValue(columns[c], out var val);
                        var cellRef = $"{ColRef(c)}{rowNum}";
                        if (val is int or long or double or decimal or float)
                        {
                            sb.Append($"<c r=\"{cellRef}\"><v>{Convert.ToString(val, CultureInfo.InvariantCulture)}</v></c>");
                        }
                        else
                        {
                            var str = FormatValue(val);
                            sb.Append($"<c r=\"{cellRef}\" t=\"inlineStr\"><is><t>{SecurityElement.Escape(str)}</t></is></c>");
                        }
                    }
                    sb.Append("</row>");
                }
                sb.Append("</sheetData></worksheet>");
                WriteZipEntry(zip, "xl/worksheets/sheet1.xml", sb.ToString());
            }
            return ms.ToArray();
        }

        private static void WriteZipEntry(ZipArchive zip, string path, string content)
        {
            var entry = zip.CreateEntry(path, CompressionLevel.Fastest);
            using var s = entry.Open();
            using var sw = new StreamWriter(s, new UTF8Encoding(false));
            sw.Write(content);
        }

        private static string ColRef(int index)
        {
            var name = "";
            index++;
            while (index > 0)
            {
                int rem = (index - 1) % 26;
                name = (char)('A' + rem) + name;
                index = (index - 1) / 26;
            }
            return name;
        }

        private static string EscapeCsv(string val)
        {
            if (val.Contains('"') || val.Contains(',') || val.Contains('\n') || val.Contains('\r'))
                return "\"" + val.Replace("\"", "\"\"") + "\"";
            return val;
        }

        private static string FormatValue(object? v) => v switch
        {
            null => string.Empty,
            DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            decimal d => d.ToString("0.00", CultureInfo.InvariantCulture),
            JsonElement je => je.ValueKind == JsonValueKind.String ? (je.GetString() ?? "") : je.ToString(),
            _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty
        };

        private static (string Ext, string Folder, string ContentType) NormalizeFormat(string? format) =>
            (format ?? "csv").Trim().TrimStart('.').ToLowerInvariant() switch
            {
                "xlsx" or "excel" => (".xlsx", "Excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
                "csv" => (".csv", "CSV", "text/csv"),
                "json" => (".json", "JSON", "application/json"),
                _ => throw new NotSupportedException($"Unsupported export format '{format}'. Allowed: xlsx, csv, json.")
            };

        private void PersistHistoryAndAudit(ManagedExportResult res, string? logsDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(logsDir))
                {
                    Directory.CreateDirectory(logsDir);
                    var logPath = Path.Combine(logsDir, $"export_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{res.ExportId[..8]}.json");
                    File.WriteAllText(logPath, JsonSerializer.Serialize(res, new JsonSerializerOptions { WriteIndented = true }));
                    res.HistoryLogPath = logPath;
                }
            }
            catch { }

            try
            {
                new AuditLogService(_dbManager, new OperationalLogService(_dbManager.Paths.RootPath)).RecordEvent(new AuditEventRecord
                {
                    UserName = res.UserName,
                    SocietyId = res.SocietyId > 0 ? res.SocietyId : null,
                    FYCode = res.FYCode,
                    Operation = $"EXPORT_{res.Status}",
                    Module = res.Module,
                    Submodule = res.Submodule,
                    RecordRef = $"{res.ExportId} ({res.FileName})"
                });
            }
            catch { }
        }
    }
}
