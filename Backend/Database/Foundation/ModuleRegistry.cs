using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace JeevikaERP.Database.Foundation
{
    public sealed class ModuleRegistryEntry
    {
        public string ModuleId { get; init; } = string.Empty;
        public string ModuleName { get; init; } = string.Empty;
        public string SubmoduleId { get; init; } = string.Empty;
        public string SubmoduleName { get; init; } = string.Empty;
        public string? ParentId { get; init; }
        public string FolderPath { get; init; } = string.Empty; // Canonical nested folder path under FY or Society_Core
        public string DatabaseOwnership { get; init; } = "FY"; // GLOBAL, SOCIETY_CORE, FY
        public string[] Tables { get; init; } = Array.Empty<string>();
        public bool SupportsImport { get; init; }
        public bool SupportsExport { get; init; }
        public string[] SupportedFormats { get; init; } = Array.Empty<string>();
        public bool SupportsReports { get; init; }
        public bool SupportsAttachments { get; init; }
        public bool SupportsLogs { get; init; } = true;
        public bool IsActive { get; init; } = true;
        public bool AvailableForFy { get; init; } = true;
        public string RequiredPermission { get; init; } = "VIEW";
        public string[] StorageCategories { get; init; } = Array.Empty<string>();
    }

    public sealed class RegistryConsistencyReport
    {
        public bool IsConsistent { get; set; }
        public int TotalEntries { get; set; }
        public int RegisteredModulesCount { get; set; }
        public int RegisteredSubmodulesCount { get; set; }
        public List<string> DuplicateIds { get; set; } = new();
        public List<string> MissingParents { get; set; } = new();
        public List<string> ConflictingPaths { get; set; } = new();
        public List<string> ExpectedFolders { get; set; } = new();
        public List<string> ActualFolders { get; set; } = new();
        public List<string> MissingFolders { get; set; } = new();
        public List<string> UnexpectedFolders { get; set; } = new();
    }

    public sealed class ModuleInitializationResult
    {
        public bool Success { get; set; }
        public string Scope { get; set; } = string.Empty;
        public string SocietyFolderName { get; set; } = string.Empty;
        public string? FYCode { get; set; }
        public int ModulesProcessed { get; set; }
        public int SubmodulesProcessed { get; set; }
        public int DirectoriesEnsured { get; set; }
        public int DirectoriesCreated { get; set; }
        public List<string> ConflictingPaths { get; set; } = new();
        public List<string> Errors { get; set; } = new();
    }

    /// <summary>
    /// Authoritative, centralized registry matching the exact nested HENU ERP folder tree A-to-Z.
    /// Single source of truth for folder creation, Explorer trees, and consistency validation.
    /// Strictly 3 SQLite database tiers (GLOBAL, SOCIETY_CORE, FY) — zero per-module SQLite DBs.
    /// </summary>
    public static class ModuleRegistry
    {
        private static readonly ConcurrentDictionary<string, ModuleRegistryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private static bool _seeded;
        private static readonly object _seedLock = new();

        public static void EnsureDefaultModulesRegistered()
        {
            if (_seeded) return;
            lock (_seedLock)
            {
                if (_seeded) return;

                var list = new List<ModuleRegistryEntry>();

                void Add(string modId, string modName, string subId, string subName, string folderPath, string ownership,
                    string[] tables, bool imp, bool exp, string[] fmts, bool rep, bool att, string perm, string[] cats)
                {
                    list.Add(new ModuleRegistryEntry
                    {
                        ModuleId = modId,
                        ModuleName = modName,
                        SubmoduleId = subId,
                        SubmoduleName = subName,
                        FolderPath = folderPath,
                        DatabaseOwnership = ownership,
                        Tables = tables,
                        SupportsImport = imp,
                        SupportsExport = exp,
                        SupportedFormats = fmts,
                        SupportsReports = rep,
                        SupportsAttachments = att,
                        RequiredPermission = perm,
                        StorageCategories = cats
                    });
                }

                // ── SOCIETY CORE (PERMANENT) ────────────────────────────
                Add("SOCIETY_CORE", "Society Core", "PROFILE_MEMBERS", "Society Profile & Members",
                    "SOCIETY_PROFILE", "SOCIETY_CORE",
                    new[] { "SocietyInfo", "SocPropertyUnit", "SocMember", "SocMemberNominee", "SocMemberTenant", "SocMemberTransfer", "SocMemberLien" },
                    true, true, new[] { "xlsx", "csv", "json" }, true, true, "SOCIETY_VIEW",
                    new[] { "IMPORTS", "EXPORTS", "ATTACHMENTS", "DOCUMENTS", "METADATA" });

                Add("SOCIETY_CORE", "Society Core", "COMMITTEE_STAFF", "Committee, Staff & Permanent Statutory Registers",
                    "STATUTORY_REGISTERS", "SOCIETY_CORE",
                    new[] { "SocCommittee", "SocStaff", "SocShareRegister", "SocIRegister", "SocJRegister", "SocPropertyRegister" },
                    false, true, new[] { "xlsx", "csv", "json" }, true, true, "SOCIETY_VIEW",
                    new[] { "EXPORTS", "ATTACHMENTS", "DOCUMENTS", "REPORTS" });

                // ── 1. DASHBOARD ────────────────────────────────────────
                Add("DASHBOARD", "DASHBOARD", "HOME", "DASHBOARD",
                    "DASHBOARD", "FY", Array.Empty<string>(),
                    false, false, Array.Empty<string>(), true, false, "VIEW",
                    new[] { "DASHBOARD" });

                // ── 2. MASTERS (15 exact entries) ───────────────────────
                var masters = new (string Id, string Name, string Folder, string[] Tables, bool Imp, bool Att)[]
                {
                    ("SOCIETY_MASTER", "SOCIETY MASTER", "MASTERS/SOCIETY MASTER", new[] { "SocietyInfo" }, false, true),
                    ("GROUP_MASTER", "GROUP MASTER", "MASTERS/GROUP MASTER", new[] { "SocGroup" }, true, false),
                    ("ACCOUNT_MASTER", "ACCOUNT MASTER", "MASTERS/ACCOUNT MASTER", new[] { "SocAccount" }, true, false),
                    ("MEMBER_MASTER", "MEMBER MASTER", "MASTERS/MEMBER MASTER", new[] { "SocMember", "SocPropertyUnit" }, true, true),
                    ("BILL_TYPE_NOTES_MASTER", "BILL TYPE & NOTES MASTER", "MASTERS/BILL TYPE & NOTES MASTER", new[] { "SocBillType", "SocBillTypeHead", "SocBillTypeNote" }, false, false),
                    ("BILLING_MASTER", "BILLING MASTER", "MASTERS/BILLING MASTER", new[] { "SocBillingMatrix", "SocBillingSetting" }, true, false),
                    ("OPENING_BANK_RECO", "OPENING BANK RECO", "MASTERS/OPENING BANK RECO", new[] { "SocOpeningBankReco" }, true, false),
                    ("OPENING_BALANCES", "OPENING BALANCES", "MASTERS/OPENING BALANCES", new[] { "SocOpeningBalance" }, true, false),
                    ("BILL_PRINT_SETUP", "BILL PRINT SETUP", "MASTERS/BILL PRINT SETUP", new[] { "SocBillPrintSetup" }, false, false),
                    ("GST_MASTER", "GST MASTER", "MASTERS/GST MASTER", new[] { "SocGstMaster" }, false, false),
                    ("COMMITTEE_MASTER", "COMMITTEE MASTER", "MASTERS/COMMITTEE MASTER", new[] { "SocCommittee" }, false, true),
                    ("STAFF_MASTER", "STAFF MASTER", "MASTERS/STAFF MASTER", new[] { "SocStaff" }, false, true),
                    ("VENDOR_MASTER", "VENDOR MASTER", "MASTERS/VENDOR MASTER", new[] { "SocVendor" }, true, true),
                    ("FIXED_ASSET_DEPRECIATION", "FIXED ASSET & DEPRECIATION", "MASTERS/FIXED ASSET & DEPRECIATION", new[] { "SocFixedAsset" }, true, true),
                    ("CONFIG_NOTES_MASTER", "CONFIGURATION & NOTES MASTER", "MASTERS/CONFIGURATION & NOTES MASTER", new[] { "SocConfigNote" }, false, false)
                };
                foreach (var m in masters)
                    Add("MASTERS", "MASTERS", m.Id, m.Name, m.Folder, "FY", m.Tables, m.Imp, true,
                        new[] { "xlsx", "csv", "json" }, true, m.Att, "MASTER_VIEW", new[] { "IMPORTS", "EXPORTS", "ATTACHMENTS" });

                // ── 3. TRANSACTIONS (nested exact tree) ─────────────────
                var txs = new (string Id, string Name, string Folder, string[] Tables)[]
                {
                    ("BILL_INVOICE_GEN", "BILL / INVOICE GENERATION", "TRANSACTIONS/BILL - INVOICE GENERATION", new[] { "SocMemberBill", "SocMemberBillItem" }),
                    ("MEMBER_RECEIPT_ENTRY", "MEMBER RECEIPT ENTRY", "TRANSACTIONS/MEMBER RECEIPT ENTRY", new[] { "SocMemberReceipt", "SocReceiptAllocation" }),
                    ("MEMBER_RECEIPT_REVERSAL", "MEMBER RECEIPT REVERSAL", "TRANSACTIONS/MEMBER RECEIPT REVERSAL", new[] { "SocReceiptReversal" }),
                    ("MEMBER_DEBIT_NOTE", "MEMBER DEBIT NOTE", "TRANSACTIONS/MEMBER NOTES/MEMBER DEBIT NOTE", new[] { "SocMemberNote" }),
                    ("MEMBER_CREDIT_NOTE", "MEMBER CREDIT NOTE", "TRANSACTIONS/MEMBER NOTES/MEMBER CREDIT NOTE", new[] { "SocMemberNote" }),
                    ("MEMBER_BILL_TYPE_TRANSFER", "MEMBER BILL TYPE TRANSFER", "TRANSACTIONS/MEMBER BILL TYPE TRANSFER", new[] { "SocBillTypeTransfer" }),
                    ("OTHER_RECEIPT_RV", "OTHER RECEIPT ENTRY (RV)", "TRANSACTIONS/OTHER RECEIPT ENTRY (RV)", new[] { "SocVoucherHeader", "SocVoucherDetail" }),
                    ("PAYMENT_ENTRY_PV", "PAYMENT ENTRY (PV)", "TRANSACTIONS/PAYMENT ENTRY (PV)", new[] { "SocVoucherHeader", "SocVoucherDetail" }),
                    ("CONTRA_ENTRY_CV", "CONTRA ENTRY (CV)", "TRANSACTIONS/CONTRA ENTRY (CV)", new[] { "SocVoucherHeader", "SocVoucherDetail" }),
                    ("JOURNAL_VOUCHER_JV", "JOURNAL VOUCHER (JV)", "TRANSACTIONS/JOURNAL VOUCHER (JV)", new[] { "SocVoucherHeader", "SocVoucherDetail" }),
                    ("PURCHASE_ORDER_PO", "PURCHASE ORDER (PO)", "TRANSACTIONS/PURCHASE ORDER (PO)", new[] { "SocPurchaseOrder", "SocPurchaseOrderItem" }),
                    ("FIXED_DEPOSIT_MAIN", "FIXED DEPOSIT", "TRANSACTIONS/FIXED DEPOSIT/FIXED DEPOSIT", new[] { "SocFixedDeposit" }),
                    ("FD_ACCRUED_INTEREST", "FD ACCRUED INTEREST", "TRANSACTIONS/FIXED DEPOSIT/FD ACCRUED INTEREST", new[] { "SocFdAccruedInterest" }),
                    ("BANK_RECONCILIATION", "BANK RECONCILIATION", "TRANSACTIONS/BANK RECONCILIATION", new[] { "SocBankRecoEntry", "SocBankStatementImport" })
                };
                foreach (var t in txs)
                    Add("TRANSACTIONS", "TRANSACTIONS", t.Id, t.Name, t.Folder, "FY", t.Tables, true, true,
                        new[] { "xlsx", "csv", "json" }, true, true, "TX_VIEW", new[] { "IMPORTS", "EXPORTS", "ATTACHMENTS", "DOCUMENTS" });

                // ── 4. MEMBER REPORTS (nested exact tree) ───────────────
                var memReps = new (string Name, string Folder)[]
                {
                    ("BILL FORMAT", "MEMBER_REPORTS/BILL FORMAT"),
                    ("RECEIPT", "MEMBER_REPORTS/RECEIPT"),
                    ("DEBIT NOTE", "MEMBER_REPORTS/DEBIT NOTE"),
                    ("CREDIT NOTE", "MEMBER_REPORTS/CREDIT NOTE"),
                    ("MEMBER REVERSAL RECEIPTS", "MEMBER_REPORTS/MEMBER REVERSAL RECEIPTS"),
                    ("OUTSTANDING LIST", "MEMBER_REPORTS/OUTSTANDING LIST"),
                    ("MEMBER ACCOUNT | HEAD WISE", "MEMBER_REPORTS/MEMBER LEDGER/MEMBER ACCOUNT - HEAD WISE"),
                    ("MEMBER REGISTER [DR/CR]", "MEMBER_REPORTS/MEMBER LEDGER/MEMBER REGISTER [DR-CR]"),
                    ("MEMBER CONTROL ACCOUNT", "MEMBER_REPORTS/MEMBER CONTROL ACCOUNT"),
                    ("BALANCE CONFIRMATION LETTER", "MEMBER_REPORTS/BALANCE CONFIRMATION LETTER"),
                    ("BANK DEPOSIT LIST", "MEMBER_REPORTS/BANK DEPOSIT LIST"),
                    ("BILL REGISTER", "MEMBER_REPORTS/BILL & RECEIPTS REGISTER/BILL REGISTER"),
                    ("RECEIPT REGISTER", "MEMBER_REPORTS/BILL & RECEIPTS REGISTER/RECEIPT REGISTER"),
                    ("DATA SHEET", "MEMBER_REPORTS/BILL & RECEIPTS REGISTER/DATA SHEET"),
                    ("DEBIT NOTE REGISTER", "MEMBER_REPORTS/NOTE REGISTER/DEBIT NOTE REGISTER"),
                    ("CREDIT NOTE REGISTER", "MEMBER_REPORTS/NOTE REGISTER/CREDIT NOTE REGISTER"),
                    ("BILL TYPE TRF REGISTER", "MEMBER_REPORTS/BILL TYPE TRF REGISTER")
                };
                foreach (var r in memReps)
                    Add("MEMBER_REPORTS", "MEMBER REPORTS", ToId(r.Name), r.Name, r.Folder, "FY",
                        new[] { "SocMemberBill", "SocMemberReceipt", "SocMemberNote" }, false, true,
                        new[] { "pdf", "xlsx", "csv", "json" }, true, false, "REPORT_VIEW", new[] { "REPORTS", "EXPORTS" });

                // ── 5. ACCOUNT REPORTS (14 exact entries) ───────────────
                var accReps = new (string Name, string Folder)[]
                {
                    ("CASH/BANK BOOK", "ACCOUNT_REPORTS/CASH-BANK BOOK"),
                    ("ACCOUNT LEDGER", "ACCOUNT_REPORTS/ACCOUNT LEDGER"),
                    ("RECEIPT & PAYMENT REPORT", "ACCOUNT_REPORTS/RECEIPT & PAYMENT REPORT"),
                    ("TRIAL BALANCE", "ACCOUNT_REPORTS/TRIAL BALANCE"),
                    ("INCOME & EXPENDITURE", "ACCOUNT_REPORTS/INCOME & EXPENDITURE"),
                    ("BALANCE SHEET", "ACCOUNT_REPORTS/BALANCE SHEET"),
                    ("DUES/ADVANCE LEDGER", "ACCOUNT_REPORTS/DUES-ADVANCE LEDGER"),
                    ("RECEIPT REGISTER", "ACCOUNT_REPORTS/RECEIPT REGISTER"),
                    ("PAYMENT REGISTER", "ACCOUNT_REPORTS/PAYMENT REGISTER"),
                    ("CONTRA REGISTER", "ACCOUNT_REPORTS/CONTRA REGISTER"),
                    ("JOURNAL REGISTER", "ACCOUNT_REPORTS/JOURNAL REGISTER"),
                    ("PURCHASE ORDER REGISTER", "ACCOUNT_REPORTS/PURCHASE ORDER REGISTER"),
                    ("BILL TYPE TRANSFER REGISTER", "ACCOUNT_REPORTS/BILL TYPE TRANSFER REGISTER"),
                    ("MONTHLY REPORT", "ACCOUNT_REPORTS/MONTHLY REPORT")
                };
                foreach (var r in accReps)
                    Add("ACCOUNT_REPORTS", "ACCOUNT REPORTS", ToId(r.Name), r.Name, r.Folder, "FY",
                        new[] { "SocVoucherHeader", "SocVoucherDetail", "SocAccount", "SocGroup", "SocOpeningBalance" }, false, true,
                        new[] { "pdf", "xlsx", "csv", "json" }, true, false, "REPORT_VIEW", new[] { "REPORTS", "EXPORTS" });

                // ── 6. ADDITIONAL REPORTS (7 exact entries) ─────────────
                var addReps = new[]
                {
                    "VOUCHER CHECK", "BUDGET REPORT", "TDS REPORT", "GST REPORT",
                    "FUND REPORTS", "MULTI REPORT", "TRANSFER"
                };
                foreach (var r in addReps)
                    Add("ADDITIONAL_REPORTS", "ADDITIONAL REPORTS", ToId(r), r, $"ADDITIONAL_REPORTS/{r}", "FY",
                        new[] { "SocVoucherHeader", "SocVoucherDetail", "SocBudgetEntry" }, false, true,
                        new[] { "pdf", "xlsx", "csv", "json" }, true, false, "REPORT_VIEW", new[] { "REPORTS", "EXPORTS" });

                // ── 7. UTILITIES (5 exact entries) ──────────────────────
                var utils = new (string Name, string Folder)[]
                {
                    ("LAST YEAR B/F", "UTILITIES/LAST YEAR B-F"),
                    ("REBUILD", "UTILITIES/REBUILD"),
                    ("CHECK DIFFERENCE", "UTILITIES/CHECK DIFFERENCE"),
                    ("NEW YEAR C/F", "UTILITIES/NEW YEAR C-F"),
                    ("YEAR EXTENSION", "UTILITIES/YEAR EXTENSION")
                };
                foreach (var u in utils)
                    Add("UTILITIES", "UTILITIES", ToId(u.Name), u.Name, u.Folder, "FY",
                        new[] { "TxNumberConfig", "SocDefaultGroupSetting", "CarryForwardBatch" }, false, true,
                        new[] { "xlsx", "csv", "json" }, false, false, "UTILITY_ACCESS", new[] { "IMPORTS", "EXPORTS", "LOGS" });

                // ── 8. COMMUNICATION (full deep nested tree) ────────────
                var mailToMember = new[]
                {
                    "BILL FORMAT", "RECEIPT", "MEMBER REGISTER", "OUTSTANDING REMINDER",
                    "OUTSTANDING LETTER", "MESSAGE", "BALANCE CONFIRMATION LETTER", "MESSAGE WITH PDF"
                };
                foreach (var c in mailToMember)
                    Add("COMMUNICATION", "COMMUNICATION", "MAIL_MEM_" + ToId(c), $"MAIL TO MEMBER / {c}",
                        $"COMMUNICATION/MAIL TO MEMBER/{c}", "FY", new[] { "CommMessageLog" }, false, true,
                        new[] { "pdf", "csv", "json" }, true, true, "COMM_VIEW", new[] { "LOGS", "ATTACHMENTS" });

                var commCommitteeReports = new (string Name, string SafeFolder)[]
                {
                    ("INCOME & EXPENDITURE", "INCOME & EXPENDITURE"),
                    ("BALANCE SHEET", "BALANCE SHEET"),
                    ("TRIAL BALANCE", "TRIAL BALANCE"),
                    ("CASH / BANK BOOK", "CASH - BANK BOOK"),
                    ("ACCOUNT LEDGER (CODE WISE)", "ACCOUNT LEDGER (CODE WISE)"),
                    ("ACCOUNT LEDGER (GROUP WISE)", "ACCOUNT LEDGER (GROUP WISE)"),
                    ("RECEIPT & PAYMENT - GROUPWISE", "RECEIPT & PAYMENT - GROUPWISE"),
                    ("RECEIPT & PAYMENT - ACCOUNTWISE", "RECEIPT & PAYMENT - ACCOUNTWISE"),
                    ("SCHEDULE", "SCHEDULE"),
                    ("MONTHLY REPORT", "MONTHLY REPORT"),
                    ("RECEIPT REGISTER", "RECEIPT REGISTER"),
                    ("PAYMENT REGISTER", "PAYMENT REGISTER"),
                    ("CONTRA REGISTER", "CONTRA REGISTER"),
                    ("JOURNAL REGISTER", "JOURNAL REGISTER")
                };
                foreach (var c in commCommitteeReports)
                {
                    Add("COMMUNICATION", "COMMUNICATION", "MAIL_COM_" + ToId(c.Name), $"MAIL TO COMMITTEE / {c.Name}",
                        $"COMMUNICATION/MAIL TO COMMITTEE/{c.SafeFolder}", "FY", new[] { "CommMessageLog" }, false, true,
                        new[] { "pdf", "csv", "json" }, true, true, "COMM_VIEW", new[] { "LOGS", "ATTACHMENTS" });
                    Add("COMMUNICATION", "COMMUNICATION", "WA_COM_" + ToId(c.Name), $"WHATSAPP TO COMMITTEE / {c.Name}",
                        $"COMMUNICATION/WHATSAPP TO COMMITTEE/{c.SafeFolder}", "FY", new[] { "CommMessageLog" }, false, true,
                        new[] { "pdf", "csv", "json" }, true, true, "COMM_VIEW", new[] { "LOGS", "ATTACHMENTS" });
                }

                Add("COMMUNICATION", "COMMUNICATION", "EMAIL_ID_SETTING", "EMAIL ID SETTING",
                    "COMMUNICATION/EMAIL ID SETTING", "FY", new[] { "CommChannelConfig" }, false, false,
                    new[] { "json" }, false, false, "COMM_VIEW", new[] { "LOGS" });

                var waMain = new[] { "WHATSAPP INBOX", "TEMPLATES", "QUICK REPLIES", "WHATSAPP LOGS" };
                foreach (var w in waMain)
                    Add("COMMUNICATION", "COMMUNICATION", "WA_" + ToId(w), $"WHATSAPP / {w}",
                        $"COMMUNICATION/WHATSAPP/{w}", "FY", new[] { "CommInboxMessage", "CommTemplate", "CommQuickReply", "CommMessageLog" }, false, true,
                        new[] { "csv", "json" }, true, true, "COMM_VIEW", new[] { "LOGS", "ATTACHMENTS" });

                var waToMember = new[]
                {
                    "BILL FORMAT", "RECEIPT", "MEMBER ACCOUNT", "MEMBER REGISTER",
                    "OUTSTANDING REMINDER", "MESSAGE", "BALANCE CONFIRMATION LETTER", "MESSAGE WITH PDF"
                };
                foreach (var w in waToMember)
                    Add("COMMUNICATION", "COMMUNICATION", "WA_MEM_" + ToId(w), $"WHATSAPP TO MEMBER / {w}",
                        $"COMMUNICATION/WHATSAPP TO MEMBER/{w}", "FY", new[] { "CommMessageLog" }, false, true,
                        new[] { "pdf", "csv", "json" }, true, true, "COMM_VIEW", new[] { "LOGS", "ATTACHMENTS" });

                Add("COMMUNICATION", "COMMUNICATION", "WHATSAPP_SETTING", "WHATSAPP SETTING",
                    "COMMUNICATION/WHATSAPP SETTING", "FY", new[] { "CommChannelConfig" }, false, false,
                    new[] { "json" }, false, false, "COMM_VIEW", new[] { "LOGS" });
                Add("COMMUNICATION", "COMMUNICATION", "WHATSAPP_API_DELIVERY_DASHBOARD", "WHATSAPP API DELIVERY DASHBOARD",
                    "COMMUNICATION/WHATSAPP API DELIVERY DASHBOARD", "FY", new[] { "CommMessageLog" }, false, true,
                    new[] { "csv", "json" }, true, false, "COMM_VIEW", new[] { "LOGS" });
                Add("COMMUNICATION", "COMMUNICATION", "COMM_COMMITTEE_MASTER", "COMMITTEE MASTER",
                    "COMMUNICATION/COMMITTEE MASTER", "FY", new[] { "CommChannelConfig" }, false, true,
                    new[] { "csv", "json" }, false, false, "COMM_VIEW", new[] { "LOGS" });

                // ── 9. BILLING UTILITIES (3 exact entries) ──────────────
                var billUtils = new[]
                {
                    "BILL SCHEDULE MASTER", "BILL CALCULATION SETTINGS", "OVERDUE INTEREST CALC"
                };
                foreach (var b in billUtils)
                    Add("BILLING_UTILITIES", "BILLING UTILITIES", ToId(b), b, $"BILLING_UTILITIES/{b}", "FY",
                        new[] { "SocBillScheduleMaster", "SocInterestRule", "SocInterestZeroOverride", "SocInterestCalcHistory" }, false, true,
                        new[] { "xlsx", "csv", "json" }, true, false, "UTILITY_ACCESS", new[] { "EXPORTS", "REPORTS" });

                // ── 10. STATUTORY (3 exact entries) ─────────────────────
                var stat = new[]
                {
                    "FORM I REGISTER", "FORM J REGISTER", "SHARE CERTIFICATE REGISTER"
                };
                foreach (var s in stat)
                    Add("STATUTORY", "STATUTORY", ToId(s), s, $"STATUTORY/{s}", "FY",
                        new[] { "SocInvestmentRegister", "SocSinkingFundLedger", "SocAuditFormEntry" }, false, true,
                        new[] { "pdf", "xlsx", "csv", "json" }, true, true, "STATUTORY_VIEW", new[] { "REPORTS", "DOCUMENTS", "ATTACHMENTS" });

                // ── 11. ADMIN (2 exact entries) ─────────────────────────
                var admin = new[] { "USER & PASSWORD SETUP", "ROLE ACCESS PERMISSIONS" };
                foreach (var a in admin)
                    Add("ADMIN", "ADMIN", ToId(a), a, $"ADMIN/{a}", "FY",
                        new[] { "FYAuditLog" }, false, true, new[] { "csv", "json" }, true, false, "SETTINGS_DATABASE", new[] { "LOGS" });

                // ── GLOBAL ADMIN ────────────────────────────────────────
                Add("GLOBAL_ADMIN", "Global Admin", "DATABASE_MANAGEMENT", "Users, Roles, Permissions, Backups & Registry",
                    "Global", "GLOBAL",
                    new[] { "SoftUser", "SysRole", "SysPermission", "SysSetting", "SocietyRegistry", "DatabaseRegistry", "GlobalAuditLog", "BackupConfig", "BackupHistory" },
                    false, true, new[] { "json", "zip" }, true, false, "SETTINGS_DATABASE",
                    new[] { "Database", "Audit_Logs", "Backups", "Configuration" });

                foreach (var entry in list)
                    _entries[$"{entry.ModuleId}:{entry.SubmoduleId}"] = entry;

                _seeded = true;
            }
        }

        private static string ToId(string label)
        {
            var chars = label.ToUpperInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
            return new string(chars).Trim('_').Replace("__", "_");
        }

        public static void Register(ModuleRegistryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrWhiteSpace(entry.ModuleId) || string.IsNullOrWhiteSpace(entry.SubmoduleId))
                throw new ArgumentException("ModuleId and SubmoduleId are required.");

            EnsureDefaultModulesRegistered();
            var key = $"{entry.ModuleId}:{entry.SubmoduleId}";
            if (!_entries.TryAdd(key, entry))
                throw new InvalidOperationException($"Module/submodule '{key}' is already registered.");
        }

        public static IReadOnlyList<ModuleRegistryEntry> ListAll()
        {
            EnsureDefaultModulesRegistered();
            return _entries.Values.OrderBy(e => e.ModuleId).ThenBy(e => e.SubmoduleName).ToList();
        }

        public static IReadOnlyList<object> GetGroupedForExplorer(string? ownershipFilter = null)
        {
            EnsureDefaultModulesRegistered();
            var query = _entries.Values.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(ownershipFilter))
                query = query.Where(e => string.Equals(e.DatabaseOwnership, ownershipFilter, StringComparison.OrdinalIgnoreCase));

            return query
                .GroupBy(e => e.ModuleName)
                .OrderBy(g => g.Key)
                .Select(g => (object)new
                {
                    module = g.Key,
                    submodules = g.Select(s => s.SubmoduleName).ToArray(),
                    folderPaths = g.Select(s => s.FolderPath).ToArray(),
                    tables = g.SelectMany(s => s.Tables).Distinct().ToArray()
                })
                .ToList();
        }

        /// <summary>
        /// Idempotently creates every registered module and nested submodule directory for Society_Core or FY.
        /// Never deletes or overwrites existing files.
        /// </summary>
        public static int EnsureStorageDirectoriesForRegisteredModules(DatabasePathResolver paths, string societyFolderName, string? fyCode)
        {
            return EnsureStorageDirectoriesWithReport(paths, societyFolderName, fyCode).DirectoriesEnsured;
        }

        public static ModuleInitializationResult EnsureStorageDirectoriesWithReport(DatabasePathResolver paths, string societyFolderName, string? fyCode)
        {
            EnsureDefaultModulesRegistered();
            var filter = string.IsNullOrWhiteSpace(fyCode) ? "SOCIETY_CORE" : "FY";
            var matching = _entries.Values.Where(e => string.Equals(e.DatabaseOwnership, filter, StringComparison.OrdinalIgnoreCase)).ToList();

            var result = new ModuleInitializationResult
            {
                Scope = filter,
                SocietyFolderName = societyFolderName,
                FYCode = fyCode,
                ModulesProcessed = matching.Select(e => e.ModuleId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                SubmodulesProcessed = matching.Count
            };

            // Detect duplicate/conflicting folder paths within the same ownership tier
            result.ConflictingPaths = matching
                .Where(e => !string.IsNullOrWhiteSpace(e.FolderPath))
                .GroupBy(e => e.FolderPath.Replace('\\', '/').Trim('/'), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => $"{g.Key} <- [{string.Join(", ", g.Select(x => $"{x.ModuleId}:{x.SubmoduleId}"))}]")
                .ToList();

            var rootRel = string.IsNullOrWhiteSpace(fyCode)
                ? $"Societies/{societyFolderName}/Society_Core"
                : $"Societies/{societyFolderName}/Financial_Years/{DatabasePathResolver.NormalizeFyCode(fyCode)}";
            var rootFull = paths.ResolveFullPath(rootRel);

            foreach (var entry in matching)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(entry.FolderPath))
                    {
                        var segments = entry.FolderPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                        var targetPath = Path.Combine(rootFull, Path.Combine(segments));
                        var existed = Directory.Exists(targetPath);
                        paths.EnsureReadableCategoryDirectory(societyFolderName, fyCode, segments);
                        result.DirectoriesEnsured++;
                        if (!existed) result.DirectoriesCreated++;
                    }

                    foreach (var cat in entry.StorageCategories)
                    {
                        var targetCat = Path.Combine(rootFull, cat);
                        var existed = Directory.Exists(targetCat);
                        paths.EnsureReadableCategoryDirectory(societyFolderName, fyCode, cat);
                        result.DirectoriesEnsured++;
                        if (!existed) result.DirectoriesCreated++;
                    }
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"{entry.ModuleId}:{entry.SubmoduleId} ({entry.FolderPath}): {ex.Message}");
                }
            }

            result.Success = result.Errors.Count == 0;
            return result;
        }

        public static RegistryConsistencyReport ValidateConsistency(
            DatabasePathResolver? paths = null,
            string? societyFolderName = null,
            string? fyCode = null)
        {
            EnsureDefaultModulesRegistered();
            var report = new RegistryConsistencyReport
            {
                TotalEntries = _entries.Count,
                RegisteredModulesCount = _entries.Values.Select(e => e.ModuleId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                RegisteredSubmodulesCount = _entries.Count
            };

            var allKeys = _entries.Values.Select(e => $"{e.ModuleId}:{e.SubmoduleId}").ToList();
            report.DuplicateIds = allKeys.GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();

            // Detect conflicting folder paths within the same ownership tier
            report.ConflictingPaths = _entries.Values
                .Where(e => !string.IsNullOrWhiteSpace(e.FolderPath))
                .GroupBy(e => $"{e.DatabaseOwnership}:{e.FolderPath.Replace('\\', '/').Trim('/')}", StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => $"{g.Key} <- [{string.Join(", ", g.Select(x => $"{x.ModuleId}:{x.SubmoduleId}"))}]")
                .ToList();

            var modIds = new HashSet<string>(_entries.Values.Select(e => e.ModuleId), StringComparer.OrdinalIgnoreCase);
            foreach (var e in _entries.Values)
            {
                if (!string.IsNullOrWhiteSpace(e.ParentId) && !modIds.Contains(e.ParentId))
                    report.MissingParents.Add($"{e.ModuleId}:{e.SubmoduleId} -> {e.ParentId}");
            }

            if (paths != null && !string.IsNullOrWhiteSpace(societyFolderName))
            {
                var filter = string.IsNullOrWhiteSpace(fyCode) ? "SOCIETY_CORE" : "FY";
                var expected = _entries.Values
                    .Where(e => string.Equals(e.DatabaseOwnership, filter, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.FolderPath))
                    .Select(e => e.FolderPath.Replace('\\', '/').Trim('/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(p => p)
                    .ToList();

                report.ExpectedFolders = expected;

                var rootRel = string.IsNullOrWhiteSpace(fyCode)
                    ? $"Societies/{societyFolderName}/Society_Core"
                    : $"Societies/{societyFolderName}/Financial_Years/{DatabasePathResolver.NormalizeFyCode(fyCode)}";
                var rootFull = paths.ResolveFullPath(rootRel);

                if (Directory.Exists(rootFull))
                {
                    foreach (var rel in expected)
                    {
                        var full = Path.Combine(rootFull, rel.Replace('/', Path.DirectorySeparatorChar));
                        if (Directory.Exists(full))
                            report.ActualFolders.Add(rel);
                        else
                            report.MissingFolders.Add(rel);
                    }

                    var allowedTop = new HashSet<string>(
                        expected.Select(p => p.Split('/')[0])
                            .Concat(new[] { "Database", "IMPORTS", "EXPORTS", "ATTACHMENTS", "DOCUMENTS", "REPORTS", "LOGS", "METADATA" }),
                        StringComparer.OrdinalIgnoreCase);

                    foreach (var dir in Directory.GetDirectories(rootFull))
                    {
                        var name = Path.GetFileName(dir);
                        if (!allowedTop.Contains(name))
                            report.UnexpectedFolders.Add(name);
                    }
                }
                else
                {
                    report.MissingFolders.AddRange(expected);
                }
            }

            report.IsConsistent = report.DuplicateIds.Count == 0 &&
                                  report.MissingParents.Count == 0 &&
                                  report.ConflictingPaths.Count == 0 &&
                                  report.MissingFolders.Count == 0;
            return report;
        }
    }
}
