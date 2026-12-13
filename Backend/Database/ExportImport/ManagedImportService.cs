using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.ExportImport
{
    public sealed class ManagedImportRequest
    {
        public int SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string Module { get; set; } = "Master";
        public string ImportType { get; set; } = "MemberMaster"; // MemberMaster, GroupMaster, AccountMaster, OpeningBalance
        public string DuplicateMode { get; set; } = "SKIP"; // SKIP, UPDATE, ERROR
        public string FileName { get; set; } = string.Empty;
        public string? FileBase64 { get; set; }
        public int BatchSize { get; set; } = 250;
        public string RequestedByUserName { get; set; } = "ADMIN";
        public bool Confirmed { get; set; }
        public List<Dictionary<string, JsonElement>> Items { get; set; } = new();
    }

    public sealed class ImportRowError
    {
        public int RowNumber { get; set; }
        public string Key { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
    }

    public sealed class ManagedImportResult
    {
        public string ImportId { get; set; } = Guid.NewGuid().ToString("D");
        public bool Success { get; set; }
        public bool DryRun { get; set; }
        public string UserName { get; set; } = string.Empty;
        public int SocietyId { get; set; }
        public string? FYCode { get; set; }
        public string Module { get; set; } = string.Empty;
        public string ImportType { get; set; } = string.Empty;
        public string DuplicateMode { get; set; } = "SKIP";
        public string SourceFileName { get; set; } = string.Empty;
        public string? ArchivedFilePath { get; set; }
        public string? FileSha256 { get; set; }
        public long FileSizeBytes { get; set; }
        public int TotalRows { get; set; }
        public int ValidRows { get; set; }
        public int ImportedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int SkippedCount { get; set; }
        public int ErrorCount { get; set; }
        public string Status { get; set; } = "PENDING"; // PREVIEW, COMPLETED, FAILED
        public string? Message { get; set; }
        public string? HistoryLogPath { get; set; }
        public string TimestampUtc { get; set; } = DateTime.UtcNow.ToString("O");
        public List<ImportRowError> Errors { get; set; } = new();
    }

    /// <summary>
    /// Centralized, transactional, audit-logged import service for Excel (.xlsx), CSV (.csv), and JSON (.json).
    /// Archives original uploaded files inside the Society_Core/Imports or Financial_Years/FY/Imports folder,
    /// validates file type/size/content, batches inserts inside a single SQLite transaction, detects duplicates,
    /// rolls back partial changes on failure while preserving the original file, and records full import history.
    /// </summary>
    public sealed class ManagedImportService
    {
        public const long MaxUploadBytes = 25L * 1024 * 1024; // 25 MB
        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".xlsx", ".csv", ".json"
        };

        private readonly DatabaseManager _dbManager;

        public ManagedImportService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public ManagedImportResult Preview(ManagedImportRequest request)
        {
            var res = CreateBaseResult(request, dryRun: true);
            try
            {
                ValidateRequestBasics(request, res, requireBytes: false);
                var (validRows, errors) = ValidateItems(request.ImportType, request.Items);
                res.TotalRows = request.Items.Count;
                res.ValidRows = validRows.Count;
                res.ErrorCount = errors.Count;
                res.Errors = errors;
                res.Success = true;
                res.Status = "PREVIEW";
                res.Message = $"Validated {res.ValidRows} valid row(s) and {res.ErrorCount} error row(s) out of {res.TotalRows}.";
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.Status = "FAILED";
                res.Message = ex.Message;
            }
            return res;
        }

        public ManagedImportResult Execute(ManagedImportRequest request)
        {
            var res = CreateBaseResult(request, dryRun: false);
            string? logsDir = null;

            try
            {
                if (!request.Confirmed)
                    throw new InvalidOperationException("Import confirmation is required before committing data.");

                ValidateRequestBasics(request, res, requireBytes: !string.IsNullOrWhiteSpace(request.FileBase64));

                var soc = _dbManager.Registry.GetSociety(request.SocietyId)
                    ?? throw new InvalidOperationException($"Society {request.SocietyId} is not registered.");

                bool isSocietyCoreTarget = string.Equals(request.ImportType, "MemberMaster", StringComparison.OrdinalIgnoreCase);
                string? targetFyCode = isSocietyCoreTarget ? null : DatabasePathResolver.NormalizeFyCode(request.FYCode ?? string.Empty);

                if (!isSocietyCoreTarget && string.IsNullOrWhiteSpace(request.FYCode))
                    throw new ArgumentException($"Financial year code (FYCode) is required for {request.ImportType} imports.");

                var formatFolder = ResolveFormatFolder(request.FileName);
                logsDir = _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, targetFyCode, "Logs");

                // 1. Archive original uploaded file first (preserved even if DB import later fails)
                if (!string.IsNullOrWhiteSpace(request.FileBase64))
                {
                    var fileBytes = Convert.FromBase64String(request.FileBase64);
                    ValidateFileBytes(request.FileName, fileBytes);
                    res.FileSizeBytes = fileBytes.LongLength;
                    res.FileSha256 = ComputeSha256(fileBytes);

                    var archiveDir = _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, targetFyCode, "Imports", formatFolder);
                    var safeName = SanitizeFileName(request.FileName);
                    var storedName = $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{res.ImportId[..8]}_{safeName}";
                    var archivePath = Path.Combine(archiveDir, storedName);
                    File.WriteAllBytes(archivePath, fileBytes);
                    res.ArchivedFilePath = archivePath;
                }

                // 2. Validate rows before opening transaction
                var (validRows, errors) = ValidateItems(request.ImportType, request.Items);
                res.TotalRows = request.Items.Count;
                res.ValidRows = validRows.Count;
                res.ErrorCount = errors.Count;
                res.Errors = errors;

                if (validRows.Count == 0)
                    throw new InvalidDataException("No valid rows available to import.");

                // 3. Open target SQLite DB (Society Core or FY) & run atomic batched transaction
                var dupMode = (request.DuplicateMode ?? "SKIP").Trim().ToUpperInvariant();
                if (dupMode is not ("SKIP" or "UPDATE" or "ERROR")) dupMode = "SKIP";
                res.DuplicateMode = dupMode;

                var batchSize = Math.Clamp(request.BatchSize, 10, 1000);
                var opCtx = new DatabaseOperationContext
                {
                    Tier = isSocietyCoreTarget ? DatabaseTier.Society : DatabaseTier.FinancialYear,
                    SocietyId = request.SocietyId,
                    FYCode = targetFyCode,
                    UserName = request.RequestedByUserName,
                    OperationType = $"IMPORT_{request.ImportType.ToUpperInvariant()}"
                };

                using (var conn = _dbManager.OpenConnection(opCtx))
                using (var tx = conn.BeginTransaction())
                {
                    try
                    {
                        for (int offset = 0; offset < validRows.Count; offset += batchSize)
                        {
                            var batch = validRows.Skip(offset).Take(batchSize);
                            foreach (var row in batch)
                            {
                                ProcessRow(conn, tx, request.ImportType, row, dupMode, res);
                            }
                        }
                        tx.Commit();
                    }
                    catch
                    {
                        try { tx.Rollback(); } catch { }
                        throw;
                    }
                }

                res.Success = true;
                res.Status = "COMPLETED";
                res.Message = $"Import completed: {res.ImportedCount} inserted, {res.UpdatedCount} updated, {res.SkippedCount} skipped, {res.ErrorCount} validation errors.";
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

        public List<ManagedImportResult> ListHistory(int societyId, string? fyCode = null, int maxEntries = 50)
        {
            var list = new List<ManagedImportResult>();
            var soc = _dbManager.Registry.GetSociety(societyId);
            if (soc == null) return list;

            var dirs = new List<string>();
            var coreLogs = _dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, null, "Logs");
            dirs.Add(coreLogs);

            if (!string.IsNullOrWhiteSpace(fyCode))
            {
                dirs.Add(_dbManager.Paths.EnsureCategoryDirectory(soc.RelativeFolderPath, fyCode, "Logs"));
            }

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "import_*.json").OrderByDescending(f => f).Take(maxEntries))
                {
                    try
                    {
                        var json = File.ReadAllText(file);
                        var entry = JsonSerializer.Deserialize<ManagedImportResult>(json);
                        if (entry != null) list.Add(entry);
                    }
                    catch { }
                }
            }

            return list.OrderByDescending(x => x.TimestampUtc).Take(maxEntries).ToList();
        }

        private static void ProcessRow(SqliteConnection conn, SqliteTransaction tx, string importType, Dictionary<string, string> row, string dupMode, ManagedImportResult res)
        {
            switch (importType)
            {
                case "MemberMaster":
                    UpsertMember(conn, tx, row, dupMode, res);
                    break;
                case "GroupMaster":
                    UpsertGroup(conn, tx, row, dupMode, res);
                    break;
                case "AccountMaster":
                    UpsertAccount(conn, tx, row, dupMode, res);
                    break;
                case "OpeningBalance":
                    UpsertOpeningBalance(conn, tx, row, dupMode, res);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported import type: {importType}");
            }
        }

        private static void UpsertMember(SqliteConnection conn, SqliteTransaction tx, Dictionary<string, string> row, string dupMode, ManagedImportResult res)
        {
            var flatNo = Get(row, "FlatNo", "Flat", "UnitNo", "Unit");
            var name = Get(row, "MemName", "MemberName", "Name", "Owner");
            var wing = Get(row, "Wing", "Block", "Building");
            var mobile = Get(row, "ContactNo", "Mobile", "Phone");
            var email = Get(row, "Email");
            var code = !string.IsNullOrWhiteSpace(flatNo) ? flatNo.ToUpperInvariant() : name.ToUpperInvariant();

            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT MemberId FROM SocMember WHERE UPPER(MemberCode) = @code LIMIT 1;";
            chk.Parameters.AddWithValue("@code", code);
            var existing = chk.ExecuteScalar();

            if (existing != null)
            {
                if (dupMode == "ERROR")
                    throw new InvalidOperationException($"Duplicate Member '{code}' detected. Import rolled back.");
                if (dupMode == "SKIP")
                {
                    res.SkippedCount++;
                    return;
                }
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE SocMember SET MemberName = @name, Mobile = @mob, Email = @email, UpdatedAtUtc = @ts WHERE MemberId = @id;";
                upd.Parameters.AddWithValue("@name", name);
                upd.Parameters.AddWithValue("@mob", string.IsNullOrWhiteSpace(mobile) ? DBNull.Value : mobile);
                upd.Parameters.AddWithValue("@email", string.IsNullOrWhiteSpace(email) ? DBNull.Value : email);
                upd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("O"));
                upd.Parameters.AddWithValue("@id", Convert.ToInt32(existing));
                upd.ExecuteNonQuery();
                res.UpdatedCount++;
                return;
            }

            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = @"
                INSERT INTO SocMember (MemberUid, MemberCode, MemberName, Mobile, Email, IsActive)
                VALUES (@uid, @code, @name, @mob, @email, 1);";
            ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            ins.Parameters.AddWithValue("@code", code);
            ins.Parameters.AddWithValue("@name", name);
            ins.Parameters.AddWithValue("@mob", string.IsNullOrWhiteSpace(mobile) ? DBNull.Value : mobile);
            ins.Parameters.AddWithValue("@email", string.IsNullOrWhiteSpace(email) ? DBNull.Value : email);
            ins.ExecuteNonQuery();
            res.ImportedCount++;
        }

        private static void UpsertGroup(SqliteConnection conn, SqliteTransaction tx, Dictionary<string, string> row, string dupMode, ManagedImportResult res)
        {
            var code = Get(row, "GrpCode", "GroupCode", "Code").ToUpperInvariant();
            var name = Get(row, "GrpName", "GroupName", "Name");
            var mainNature = Get(row, "GrpMainId", "Nature", "Type");
            var nature = mainNature switch
            {
                "2" or "LIABILITY" or "Liability" => "LIABILITY",
                "3" or "INCOME" or "Income" => "INCOME",
                "4" or "EXPENSE" or "Expense" => "EXPENSE",
                _ => "ASSET"
            };

            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT GroupId FROM SocGroup WHERE UPPER(GroupCode) = @code LIMIT 1;";
            chk.Parameters.AddWithValue("@code", code);
            var existing = chk.ExecuteScalar();

            if (existing != null)
            {
                if (dupMode == "ERROR")
                    throw new InvalidOperationException($"Duplicate Group '{code}' detected. Import rolled back.");
                if (dupMode == "SKIP") { res.SkippedCount++; return; }

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE SocGroup SET GroupName = @name, Nature = @nat WHERE GroupId = @id;";
                upd.Parameters.AddWithValue("@name", name);
                upd.Parameters.AddWithValue("@nat", nature);
                upd.Parameters.AddWithValue("@id", Convert.ToInt32(existing));
                upd.ExecuteNonQuery();
                res.UpdatedCount++;
                return;
            }

            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = @"
                INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature, IsActive)
                VALUES (@uid, @code, @name, @nat, 1);";
            ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            ins.Parameters.AddWithValue("@code", code);
            ins.Parameters.AddWithValue("@name", name);
            ins.Parameters.AddWithValue("@nat", nature);
            ins.ExecuteNonQuery();
            res.ImportedCount++;
        }

        private static void UpsertAccount(SqliteConnection conn, SqliteTransaction tx, Dictionary<string, string> row, string dupMode, ManagedImportResult res)
        {
            var code = Get(row, "AccCode", "AccountCode", "Code").ToUpperInvariant();
            var name = Get(row, "AccName", "AccountName", "Name", "Ledger");
            var groupName = Get(row, "GroupName", "Group", "GrpName");

            int groupId = EnsureGroupId(conn, tx, string.IsNullOrWhiteSpace(groupName) ? "General" : groupName);

            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT AccountId FROM SocAccount WHERE UPPER(AccountCode) = @code LIMIT 1;";
            chk.Parameters.AddWithValue("@code", code);
            var existing = chk.ExecuteScalar();

            if (existing != null)
            {
                if (dupMode == "ERROR")
                    throw new InvalidOperationException($"Duplicate Account '{code}' detected. Import rolled back.");
                if (dupMode == "SKIP") { res.SkippedCount++; return; }

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE SocAccount SET AccountName = @name, GroupId = @gid WHERE AccountId = @id;";
                upd.Parameters.AddWithValue("@name", name);
                upd.Parameters.AddWithValue("@gid", groupId);
                upd.Parameters.AddWithValue("@id", Convert.ToInt32(existing));
                upd.ExecuteNonQuery();
                res.UpdatedCount++;
                return;
            }

            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = @"
                INSERT INTO SocAccount (AccountUid, AccountCode, AccountName, GroupId, IsActive)
                VALUES (@uid, @code, @name, @gid, 1);";
            ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            ins.Parameters.AddWithValue("@code", code);
            ins.Parameters.AddWithValue("@name", name);
            ins.Parameters.AddWithValue("@gid", groupId);
            ins.ExecuteNonQuery();
            res.ImportedCount++;
        }

        private static void UpsertOpeningBalance(SqliteConnection conn, SqliteTransaction tx, Dictionary<string, string> row, string dupMode, ManagedImportResult res)
        {
            var code = Get(row, "AccCode", "AccountCode", "Code").ToUpperInvariant();
            var name = Get(row, "AccName", "AccountName", "Name");
            var balStr = Get(row, "OpenBal", "OpBal", "Balance", "Amount");
            var drcr = Get(row, "DrCr", "Type").ToUpperInvariant() == "CR" ? "CR" : "DR";

            if (!decimal.TryParse(balStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var bal))
                bal = 0m;

            using var findAcct = conn.CreateCommand();
            findAcct.Transaction = tx;
            findAcct.CommandText = "SELECT AccountId FROM SocAccount WHERE UPPER(AccountCode) = @code OR UPPER(AccountName) = @name LIMIT 1;";
            findAcct.Parameters.AddWithValue("@code", code);
            findAcct.Parameters.AddWithValue("@name", name.ToUpperInvariant());
            var acctObj = findAcct.ExecuteScalar();
            if (acctObj == null)
                throw new InvalidOperationException($"Account not found for opening balance: '{code}' / '{name}'.");

            int acctId = Convert.ToInt32(acctObj);
            decimal dr = drcr == "DR" ? Math.Abs(bal) : 0m;
            decimal cr = drcr == "CR" ? Math.Abs(bal) : 0m;

            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT OpeningId FROM SocOpeningBalance WHERE AccountId = @aid LIMIT 1;";
            chk.Parameters.AddWithValue("@aid", acctId);
            var existing = chk.ExecuteScalar();

            if (existing != null)
            {
                if (dupMode == "ERROR")
                    throw new InvalidOperationException($"Duplicate opening balance for account '{code}' detected. Import rolled back.");
                if (dupMode == "SKIP") { res.SkippedCount++; return; }

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE SocOpeningBalance SET Debit = @dr, Credit = @cr WHERE OpeningId = @id;";
                upd.Parameters.AddWithValue("@dr", dr);
                upd.Parameters.AddWithValue("@cr", cr);
                upd.Parameters.AddWithValue("@id", Convert.ToInt32(existing));
                upd.ExecuteNonQuery();
                res.UpdatedCount++;
                return;
            }

            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO SocOpeningBalance (AccountId, Debit, Credit) VALUES (@aid, @dr, @cr);";
            ins.Parameters.AddWithValue("@aid", acctId);
            ins.Parameters.AddWithValue("@dr", dr);
            ins.Parameters.AddWithValue("@cr", cr);
            ins.ExecuteNonQuery();
            res.ImportedCount++;
        }

        private static int EnsureGroupId(SqliteConnection conn, SqliteTransaction tx, string groupName)
        {
            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT GroupId FROM SocGroup WHERE UPPER(GroupName) = @name LIMIT 1;";
            chk.Parameters.AddWithValue("@name", groupName.Trim().ToUpperInvariant());
            var existing = chk.ExecuteScalar();
            if (existing != null) return Convert.ToInt32(existing);

            var autoCode = "GRP_" + Math.Abs(groupName.GetHashCode() % 90000 + 10000);
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, Nature, IsActive) VALUES (@uid, @code, @name, 'ASSET', 1); SELECT last_insert_rowid();";
            ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            ins.Parameters.AddWithValue("@code", autoCode);
            ins.Parameters.AddWithValue("@name", groupName.Trim());
            return Convert.ToInt32(ins.ExecuteScalar());
        }

        private static (List<Dictionary<string, string>> ValidRows, List<ImportRowError> Errors) ValidateItems(
            string importType, List<Dictionary<string, JsonElement>> items)
        {
            var valid = new List<Dictionary<string, string>>();
            var errors = new List<ImportRowError>();

            for (int i = 0; i < items.Count; i++)
            {
                var flat = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in items[i])
                {
                    var val = kv.Value.ValueKind == JsonValueKind.String
                        ? (kv.Value.GetString() ?? "").Trim()
                        : kv.Value.ToString().Trim();

                    // Block potential spreadsheet formula injection payloads
                    if (val.StartsWith("=") || val.StartsWith("+") || val.StartsWith("@"))
                    {
                        val = val.TrimStart('=', '+', '@');
                    }
                    flat[kv.Key] = val;
                }

                string key = string.Empty;
                string? err = null;

                switch (importType)
                {
                    case "MemberMaster":
                        key = Get(flat, "FlatNo", "Flat", "UnitNo", "Unit");
                        var memName = Get(flat, "MemName", "MemberName", "Name", "Owner");
                        if (string.IsNullOrWhiteSpace(key)) err = "Missing required Flat / Unit No.";
                        else if (string.IsNullOrWhiteSpace(memName)) err = "Missing required Member Name.";
                        break;
                    case "GroupMaster":
                        key = Get(flat, "GrpCode", "GroupCode", "Code");
                        var grpName = Get(flat, "GrpName", "GroupName", "Name");
                        if (string.IsNullOrWhiteSpace(grpName)) err = "Missing required Group Name.";
                        break;
                    case "AccountMaster":
                        key = Get(flat, "AccCode", "AccountCode", "Code");
                        var accName = Get(flat, "AccName", "AccountName", "Name", "Ledger");
                        if (string.IsNullOrWhiteSpace(accName)) err = "Missing required Account Name.";
                        break;
                    case "OpeningBalance":
                        key = Get(flat, "AccCode", "AccountCode", "Code");
                        var balName = Get(flat, "AccName", "AccountName", "Name");
                        if (string.IsNullOrWhiteSpace(key) && string.IsNullOrWhiteSpace(balName))
                            err = "Must specify Account Code or Account Name.";
                        break;
                    default:
                        err = $"Unsupported import type: {importType}";
                        break;
                }

                if (err != null)
                    errors.Add(new ImportRowError { RowNumber = i + 1, Key = key, Reason = err });
                else
                    valid.Add(flat);
            }

            return (valid, errors);
        }

        private void PersistHistoryAndAudit(ManagedImportResult res, string? logsDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(logsDir))
                {
                    Directory.CreateDirectory(logsDir);
                    var logPath = Path.Combine(logsDir, $"import_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{res.ImportId[..8]}.json");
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
                    Operation = $"IMPORT_{res.Status}",
                    Module = res.Module,
                    Submodule = res.ImportType,
                    RecordRef = $"{res.ImportId} ({res.SourceFileName})"
                });
            }
            catch { }
        }

        private static ManagedImportResult CreateBaseResult(ManagedImportRequest req, bool dryRun) => new()
        {
            DryRun = dryRun,
            UserName = req.RequestedByUserName,
            SocietyId = req.SocietyId,
            FYCode = req.FYCode,
            Module = req.Module,
            ImportType = req.ImportType,
            DuplicateMode = req.DuplicateMode,
            SourceFileName = req.FileName
        };

        private static void ValidateRequestBasics(ManagedImportRequest req, ManagedImportResult res, bool requireBytes)
        {
            if (req.SocietyId <= 0)
                throw new ArgumentException("Valid SocietyId is required.");
            if (string.IsNullOrWhiteSpace(req.FileName))
                throw new ArgumentException("Source FileName is required.");

            var ext = Path.GetExtension(req.FileName);
            if (!AllowedExtensions.Contains(ext))
                throw new InvalidOperationException($"Unsupported file format '{ext}'. Allowed: .xlsx, .csv, .json.");

            if (requireBytes && string.IsNullOrWhiteSpace(req.FileBase64))
                throw new ArgumentException("Uploaded file content (FileBase64) is required.");
        }

        private static void ValidateFileBytes(string fileName, byte[] bytes)
        {
            if (bytes.LongLength == 0)
                throw new InvalidDataException("Uploaded file is empty.");
            if (bytes.LongLength > MaxUploadBytes)
                throw new InvalidDataException($"File exceeds maximum allowed size of {MaxUploadBytes / (1024 * 1024)} MB.");

            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            if (ext == ".xlsx")
            {
                // Verify ZIP/OOXML magic header (PK\x03\x04)
                if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B || bytes[2] != 0x03 || bytes[3] != 0x04)
                    throw new InvalidDataException("Invalid .xlsx file header (expected OOXML ZIP archive).");
            }
            else if (ext == ".json")
            {
                using var _ = JsonDocument.Parse(bytes);
            }
        }

        private static string ResolveFormatFolder(string fileName) =>
            Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".xlsx" => "Excel",
                ".csv" => "CSV",
                ".json" => "JSON",
                _ => throw new InvalidOperationException($"Unsupported import format: {fileName}")
            };

        private static string SanitizeFileName(string fileName)
        {
            var baseName = Path.GetFileName(fileName);
            return DatabasePathResolver.SanitizeSegment(baseName);
        }

        private static string Get(Dictionary<string, string> row, params string[] keys)
        {
            foreach (var k in keys)
            {
                if (row.TryGetValue(k, out var val) && !string.IsNullOrWhiteSpace(val))
                    return val.Trim();
            }
            return string.Empty;
        }

        private static string ComputeSha256(byte[] data)
        {
            var hash = SHA256.HashData(data);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}
