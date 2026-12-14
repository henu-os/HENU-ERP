using System;
using System.Collections.Generic;
using System.Linq;

namespace JeevikaERP.Database.Foundation
{
    public sealed class TableOwnershipEntry
    {
        public string TableName { get; init; } = string.Empty;
        public string PostgresSource { get; init; } = string.Empty;
        public DatabaseTier TargetTier { get; init; }
        public bool SocietyOwned { get; init; }
        public bool FyOwned { get; init; }
        public string PrimaryKey { get; init; } = string.Empty;
        public string[] ForeignKeys { get; init; } = Array.Empty<string>();
        public string[] Dependencies { get; init; } = Array.Empty<string>();
        public int MigrationOrder { get; init; }
        public string ModuleId { get; init; } = string.Empty;
    }

    public sealed class OwnershipValidationReport
    {
        public bool IsValid { get; set; }
        public int TotalTables { get; set; }
        public int GlobalCount { get; set; }
        public int SocietyCoreCount { get; set; }
        public int FinancialYearCount { get; set; }
        public List<string> Duplicates { get; set; } = new();
        public List<string> MissingFields { get; set; } = new();
        public List<string> OrderViolations { get; set; } = new();
        public List<string> AmbiguousOwnership { get; set; } = new();
    }

    /// <summary>
    /// Authoritative table ownership matrix across the strictly 3-tier SQLite architecture:
    /// GLOBAL (global.sqlite), SOCIETY_CORE (society-core.sqlite), FY (financial-year.sqlite).
    /// </summary>
    public static class TableOwnershipMatrix
    {
        public static readonly IReadOnlyList<TableOwnershipEntry> Entries = new List<TableOwnershipEntry>
        {
            // ── GLOBAL (global.sqlite) ──────────────────────────────────
            new() { TableName = "schema_migrations", PostgresSource = "(sqlite-only)", TargetTier = DatabaseTier.System, PrimaryKey = "version", MigrationOrder = 1, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "SysRole", PostgresSource = "(new-global)", TargetTier = DatabaseTier.System, PrimaryKey = "RoleId", MigrationOrder = 2, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "SysPermission", PostgresSource = "(new-global)", TargetTier = DatabaseTier.System, PrimaryKey = "PermissionId", ForeignKeys = new[] { "RoleId->SysRole" }, Dependencies = new[] { "SysRole" }, MigrationOrder = 3, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "SoftUser", PostgresSource = "jeevika_erp.softuser", TargetTier = DatabaseTier.System, PrimaryKey = "UserId", MigrationOrder = 4, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "SysSetting", PostgresSource = "(new-global)", TargetTier = DatabaseTier.System, PrimaryKey = "SettingKey", MigrationOrder = 5, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "SocietyRegistry", PostgresSource = "jeevika_erp.societyinfo", TargetTier = DatabaseTier.System, PrimaryKey = "SocietyId", MigrationOrder = 6, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "DatabaseRegistry", PostgresSource = "(new-global)", TargetTier = DatabaseTier.System, PrimaryKey = "DbId", ForeignKeys = new[] { "SocietyId->SocietyRegistry" }, Dependencies = new[] { "SocietyRegistry" }, MigrationOrder = 7, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "GlobalAuditLog", PostgresSource = "jeevika_erp.auditlog", TargetTier = DatabaseTier.System, PrimaryKey = "AuditId", MigrationOrder = 8, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "BackupConfig", PostgresSource = "(new-global)", TargetTier = DatabaseTier.System, PrimaryKey = "ConfigId", MigrationOrder = 9, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "BackupHistory", PostgresSource = "(new-global)", TargetTier = DatabaseTier.System, PrimaryKey = "BackupId", MigrationOrder = 10, ModuleId = "GLOBAL_ADMIN" },
            new() { TableName = "UserQuickNote", PostgresSource = "(new-global)", TargetTier = DatabaseTier.System, PrimaryKey = "NoteId", MigrationOrder = 11, ModuleId = "UTILITIES" },

            // ── SOCIETY CORE (society-core.sqlite) ──────────────────────
            new() { TableName = "SocietyInfo", PostgresSource = "jeevika_erp.societyinfo", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "SocietyId", MigrationOrder = 20, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "FinancialYearIndex", PostgresSource = "jeevika_erp.financialyear", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "FYId", MigrationOrder = 21, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocConfig", PostgresSource = "jeevika_erp.socconfig", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "ConfigKey", MigrationOrder = 22, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocPropertyUnit", PostgresSource = "(derived from socmember)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "UnitId", MigrationOrder = 23, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocMember", PostgresSource = "jeevika_erp.socmember", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "MemberId", ForeignKeys = new[] { "UnitId->SocPropertyUnit" }, Dependencies = new[] { "SocPropertyUnit" }, MigrationOrder = 24, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocCommittee", PostgresSource = "jeevika_erp.soccommittee", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "CommitteeId", ForeignKeys = new[] { "MemberId->SocMember" }, Dependencies = new[] { "SocMember" }, MigrationOrder = 25, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocStaff", PostgresSource = "jeevika_erp.socstaff", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "StaffId", MigrationOrder = 26, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocMemberTransfer", PostgresSource = "jeevika_erp.socmembertransfer", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "TransferId", ForeignKeys = new[] { "MemberId->SocMember" }, Dependencies = new[] { "SocMember" }, MigrationOrder = 27, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocMemberLien", PostgresSource = "jeevika_erp.socmemberlien", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "LienId", ForeignKeys = new[] { "MemberId->SocMember" }, Dependencies = new[] { "SocMember" }, MigrationOrder = 28, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocMemberTenant", PostgresSource = "jeevika_erp.socmembertenant", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "TenantId", ForeignKeys = new[] { "MemberId->SocMember" }, Dependencies = new[] { "SocMember" }, MigrationOrder = 29, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocMemberNominee", PostgresSource = "jeevika_erp.socmembernominee", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "NomineeId", ForeignKeys = new[] { "MemberId->SocMember" }, Dependencies = new[] { "SocMember" }, MigrationOrder = 30, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocShareRegister", PostgresSource = "(permanent statutory)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "ShareId", ForeignKeys = new[] { "MemberId->SocMember" }, Dependencies = new[] { "SocMember" }, MigrationOrder = 31, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocPropertyOwnershipHistory", PostgresSource = "(permanent history)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "HistoryId", ForeignKeys = new[] { "UnitId->SocPropertyUnit", "MemberId->SocMember" }, Dependencies = new[] { "SocPropertyUnit", "SocMember" }, MigrationOrder = 32, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocMemberStatusHistory", PostgresSource = "(permanent history)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "HistoryId", ForeignKeys = new[] { "MemberId->SocMember" }, Dependencies = new[] { "SocMember" }, MigrationOrder = 33, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocIRegister", PostgresSource = "(statutory)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "EntryId", ForeignKeys = new[] { "MemberId->SocMember", "UnitId->SocPropertyUnit" }, Dependencies = new[] { "SocMember", "SocPropertyUnit" }, MigrationOrder = 34, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocJRegister", PostgresSource = "(statutory)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "EntryId", ForeignKeys = new[] { "MemberId->SocMember", "UnitId->SocPropertyUnit" }, Dependencies = new[] { "SocMember", "SocPropertyUnit" }, MigrationOrder = 35, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocPropertyRegister", PostgresSource = "(statutory)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "EntryId", ForeignKeys = new[] { "UnitId->SocPropertyUnit" }, Dependencies = new[] { "SocPropertyUnit" }, MigrationOrder = 36, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocAttachmentRef", PostgresSource = "(attachment index)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "AttachmentId", MigrationOrder = 37, ModuleId = "SOCIETY_CORE" },
            new() { TableName = "SocietyCoreAuditLog", PostgresSource = "(society audit)", TargetTier = DatabaseTier.Society, SocietyOwned = true, PrimaryKey = "AuditId", MigrationOrder = 38, ModuleId = "SOCIETY_CORE" },

            // ── FINANCIAL YEAR (financial-year.sqlite) ──────────────────
            new() { TableName = "FYMetadata", PostgresSource = "jeevika_erp.financialyear", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "Id", MigrationOrder = 40, ModuleId = "MASTERS" },
            new() { TableName = "TxNumberConfig", PostgresSource = "jeevika_erp.txnumberconfig", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "VoucherType", MigrationOrder = 41, ModuleId = "UTILITIES" },
            new() { TableName = "SocGroup", PostgresSource = "jeevika_erp.socgroup", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "GroupId", ForeignKeys = new[] { "ParentGroupId->SocGroup" }, MigrationOrder = 42, ModuleId = "MASTERS" },
            new() { TableName = "SocAccount", PostgresSource = "jeevika_erp.socaccount", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "AccountId", ForeignKeys = new[] { "GroupId->SocGroup" }, Dependencies = new[] { "SocGroup" }, MigrationOrder = 43, ModuleId = "MASTERS" },
            new() { TableName = "SocGstMaster", PostgresSource = "jeevika_erp.socgstcategory", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "GstId", MigrationOrder = 44, ModuleId = "MASTERS" },
            new() { TableName = "SocConfigNote", PostgresSource = "(fy config)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "NoteId", MigrationOrder = 45, ModuleId = "MASTERS" },
            new() { TableName = "SocBillType", PostgresSource = "jeevika_erp.socbilltype", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "BillTypeId", MigrationOrder = 46, ModuleId = "MASTERS" },
            new() { TableName = "SocBillTypeHead", PostgresSource = "jeevika_erp.socbilltypehead", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "HeadId", ForeignKeys = new[] { "BillTypeId->SocBillType", "AccountId->SocAccount" }, Dependencies = new[] { "SocBillType", "SocAccount" }, MigrationOrder = 47, ModuleId = "MASTERS" },
            new() { TableName = "SocBillTypeNote", PostgresSource = "jeevika_erp.socbilltypenote", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "NoteId", ForeignKeys = new[] { "BillTypeId->SocBillType" }, Dependencies = new[] { "SocBillType" }, MigrationOrder = 48, ModuleId = "MASTERS" },
            new() { TableName = "SocBillingMatrix", PostgresSource = "jeevika_erp.socbillingmatrix", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "MatrixId", ForeignKeys = new[] { "BillTypeId->SocBillType", "AccountId->SocAccount" }, Dependencies = new[] { "SocBillType", "SocAccount" }, MigrationOrder = 49, ModuleId = "MASTERS" },
            new() { TableName = "SocBillingSetting", PostgresSource = "jeevika_erp.socbillingsetting", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "SettingId", ForeignKeys = new[] { "BillTypeId->SocBillType" }, Dependencies = new[] { "SocBillType" }, MigrationOrder = 50, ModuleId = "MASTERS" },
            new() { TableName = "SocBillPrintSetup", PostgresSource = "jeevika_erp.socbillprintsetup", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "SetupId", ForeignKeys = new[] { "BillTypeId->SocBillType" }, Dependencies = new[] { "SocBillType" }, MigrationOrder = 51, ModuleId = "MASTERS" },
            new() { TableName = "SocMemberBillOverride", PostgresSource = "jeevika_erp.socmemberbilloverride", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "OverrideId", ForeignKeys = new[] { "AccountId->SocAccount" }, Dependencies = new[] { "SocAccount" }, MigrationOrder = 52, ModuleId = "MASTERS" },
            new() { TableName = "SocVendor", PostgresSource = "jeevika_erp.socvendor", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "VendorId", MigrationOrder = 53, ModuleId = "MASTERS" },
            new() { TableName = "SocFixedAsset", PostgresSource = "jeevika_erp.socasset", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "AssetId", ForeignKeys = new[] { "AccountId->SocAccount" }, Dependencies = new[] { "SocAccount" }, MigrationOrder = 54, ModuleId = "MASTERS" },
            new() { TableName = "SocOpeningBalance", PostgresSource = "jeevika_erp.socopeningbalance", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "OpeningId", ForeignKeys = new[] { "AccountId->SocAccount" }, Dependencies = new[] { "SocAccount" }, MigrationOrder = 55, ModuleId = "MASTERS" },
            new() { TableName = "SocOpeningBankReco", PostgresSource = "jeevika_erp.socopeningbankreco", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "RecoId", ForeignKeys = new[] { "AccountId->SocAccount" }, Dependencies = new[] { "SocAccount" }, MigrationOrder = 56, ModuleId = "MASTERS" },
            new() { TableName = "SocVoucherHeader", PostgresSource = "jeevika_erp.socvoucherheader", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "VoucherId", MigrationOrder = 60, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocVoucherDetail", PostgresSource = "jeevika_erp.socvoucherdetail", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "DetailId", ForeignKeys = new[] { "VoucherId->SocVoucherHeader", "AccountId->SocAccount" }, Dependencies = new[] { "SocVoucherHeader", "SocAccount" }, MigrationOrder = 61, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocMemberBill", PostgresSource = "jeevika_erp.socmemberbill", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "BillId", ForeignKeys = new[] { "BillTypeId->SocBillType" }, Dependencies = new[] { "SocBillType" }, MigrationOrder = 62, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocMemberBillItem", PostgresSource = "jeevika_erp.socmemberbillitem", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ItemId", ForeignKeys = new[] { "BillId->SocMemberBill", "AccountId->SocAccount" }, Dependencies = new[] { "SocMemberBill", "SocAccount" }, MigrationOrder = 63, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocMemberReceipt", PostgresSource = "jeevika_erp.socmemberreceipt", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ReceiptId", ForeignKeys = new[] { "CashBankAccountId->SocAccount", "VoucherId->SocVoucherHeader" }, Dependencies = new[] { "SocAccount", "SocVoucherHeader" }, MigrationOrder = 64, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocReceiptAllocation", PostgresSource = "(receipt alloc)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "AllocationId", ForeignKeys = new[] { "ReceiptId->SocMemberReceipt", "BillId->SocMemberBill" }, Dependencies = new[] { "SocMemberReceipt", "SocMemberBill" }, MigrationOrder = 65, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocReceiptReversal", PostgresSource = "(receipt reversal)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ReversalId", ForeignKeys = new[] { "OriginalReceiptId->SocMemberReceipt", "ReversalVoucherId->SocVoucherHeader" }, Dependencies = new[] { "SocMemberReceipt", "SocVoucherHeader" }, MigrationOrder = 66, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocMemberNote", PostgresSource = "jeevika_erp.socmembernote", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "NoteId", MigrationOrder = 67, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocFixedDeposit", PostgresSource = "jeevika_erp.socfixeddeposit", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "FdId", MigrationOrder = 68, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocFdAccruedInterest", PostgresSource = "(fd accrual)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "AccrualId", ForeignKeys = new[] { "FdId->SocFixedDeposit" }, Dependencies = new[] { "SocFixedDeposit" }, MigrationOrder = 69, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocPurchaseOrder", PostgresSource = "jeevika_erp.socpurchaseorder", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "POId", ForeignKeys = new[] { "VendorId->SocVendor" }, Dependencies = new[] { "SocVendor" }, MigrationOrder = 70, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocPurchaseOrderItem", PostgresSource = "jeevika_erp.socpurchaseorderitem", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "POItemId", ForeignKeys = new[] { "POId->SocPurchaseOrder" }, Dependencies = new[] { "SocPurchaseOrder" }, MigrationOrder = 71, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocBankRecoEntry", PostgresSource = "(bank reco)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "RecoId", ForeignKeys = new[] { "AccountId->SocAccount" }, Dependencies = new[] { "SocAccount" }, MigrationOrder = 72, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocBankStatementImport", PostgresSource = "(statement import)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ImportId", ForeignKeys = new[] { "AccountId->SocAccount" }, Dependencies = new[] { "SocAccount" }, MigrationOrder = 73, ModuleId = "TRANSACTIONS" },
            new() { TableName = "SocInvestmentRegister", PostgresSource = "jeevika_erp.socfundinvestment", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "InvestmentId", MigrationOrder = 80, ModuleId = "STATUTORY" },
            new() { TableName = "SocSinkingFundLedger", PostgresSource = "jeevika_erp.socfundtransaction", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "EntryId", MigrationOrder = 81, ModuleId = "STATUTORY" },
            new() { TableName = "SocAuditFormEntry", PostgresSource = "(audit forms)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "EntryId", MigrationOrder = 82, ModuleId = "STATUTORY" },
            new() { TableName = "CommChannelConfig", PostgresSource = "jeevika_erp.communication_configurations", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ConfigId", MigrationOrder = 85, ModuleId = "COMMUNICATION" },
            new() { TableName = "CommTemplate", PostgresSource = "jeevika_erp.communication_templates", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "TemplateId", MigrationOrder = 86, ModuleId = "COMMUNICATION" },
            new() { TableName = "CommQuickReply", PostgresSource = "jeevika_erp.communication_quick_replies", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ReplyId", MigrationOrder = 87, ModuleId = "COMMUNICATION" },
            new() { TableName = "CommInboxMessage", PostgresSource = "jeevika_erp.communication_messages", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "MessageId", MigrationOrder = 88, ModuleId = "COMMUNICATION" },
            new() { TableName = "CommMessageLog", PostgresSource = "jeevika_erp.communication_logs", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "LogId", MigrationOrder = 89, ModuleId = "COMMUNICATION" },
            new() { TableName = "SocBudgetEntry", PostgresSource = "jeevika_erp.socbudget", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "BudgetId", ForeignKeys = new[] { "AccountId->SocAccount" }, Dependencies = new[] { "SocAccount" }, MigrationOrder = 90, ModuleId = "UTILITIES" },
            new() { TableName = "CarryForwardBatch", PostgresSource = "(fy lifecycle)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "BatchId", MigrationOrder = 91, ModuleId = "UTILITIES" },
            new() { TableName = "AttachmentRef", PostgresSource = "(fy attachments)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "AttachmentId", MigrationOrder = 92, ModuleId = "TRANSACTIONS" },
            new() { TableName = "FYAuditLog", PostgresSource = "(fy audit)", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "AuditId", MigrationOrder = 93, ModuleId = "ADMIN" },
            new() { TableName = "SocAsset", PostgresSource = "jeevika_erp.socasset", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "AssetId", MigrationOrder = 94, ModuleId = "MASTERS" },
            new() { TableName = "SocAssetDepreciationLog", PostgresSource = "jeevika_erp.socassetdepreciationlog", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "LogId", ForeignKeys = new[] { "AssetId->SocAsset" }, Dependencies = new[] { "SocAsset" }, MigrationOrder = 95, ModuleId = "MASTERS" },
            new() { TableName = "SocFundInvestment", PostgresSource = "jeevika_erp.socfundinvestment", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "InvestmentId", MigrationOrder = 96, ModuleId = "STATUTORY" },
            new() { TableName = "SocGstChargeMap", PostgresSource = "jeevika_erp.socgstchargemap", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "MapId", MigrationOrder = 97, ModuleId = "MASTERS" },
            new() { TableName = "SocGSTRate", PostgresSource = "jeevika_erp.socgstrate", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "GSTRateId", MigrationOrder = 98, ModuleId = "MASTERS" },
            new() { TableName = "SocGstRule", PostgresSource = "jeevika_erp.socgstrule", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "RuleId", MigrationOrder = 99, ModuleId = "MASTERS" },
            new() { TableName = "SocSavedReportConfig", PostgresSource = "jeevika_erp.socsavedreportconfig", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ConfigId", MigrationOrder = 100, ModuleId = "ADDITIONAL_REPORTS" },
            new() { TableName = "SocTdsChallan", PostgresSource = "jeevika_erp.soctdschallan", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "ChallanId", MigrationOrder = 101, ModuleId = "ADDITIONAL_REPORTS" },
            new() { TableName = "SocTdsDeductee", PostgresSource = "jeevika_erp.soctdsdeductee", TargetTier = DatabaseTier.FinancialYear, SocietyOwned = true, FyOwned = true, PrimaryKey = "DeducteeId", MigrationOrder = 102, ModuleId = "ADDITIONAL_REPORTS" }
        };

        public static OwnershipValidationReport Validate()
        {
            var report = new OwnershipValidationReport
            {
                TotalTables = Entries.Count,
                GlobalCount = Entries.Count(e => e.TargetTier == DatabaseTier.System),
                SocietyCoreCount = Entries.Count(e => e.TargetTier == DatabaseTier.Society),
                FinancialYearCount = Entries.Count(e => e.TargetTier == DatabaseTier.FinancialYear)
            };

            report.Duplicates = Entries
                .GroupBy(e => e.TableName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();

            var byName = Entries.GroupBy(e => e.TableName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var e in Entries)
            {
                if (string.IsNullOrWhiteSpace(e.TableName) || string.IsNullOrWhiteSpace(e.PrimaryKey) || string.IsNullOrWhiteSpace(e.ModuleId))
                    report.MissingFields.Add(e.TableName);

                if (e.TargetTier == DatabaseTier.System && (e.SocietyOwned || e.FyOwned))
                    report.AmbiguousOwnership.Add($"{e.TableName}: System table cannot be Society/FY owned.");
                if (e.TargetTier == DatabaseTier.Society && e.FyOwned)
                    report.AmbiguousOwnership.Add($"{e.TableName}: Society Core table cannot be FY owned.");
                if (e.TargetTier == DatabaseTier.FinancialYear && (!e.SocietyOwned || !e.FyOwned))
                    report.AmbiguousOwnership.Add($"{e.TableName}: FY table must be both Society and FY owned.");

                foreach (var dep in e.Dependencies)
                {
                    if (!byName.TryGetValue(dep, out var depEntry))
                        report.OrderViolations.Add($"{e.TableName} depends on unknown table {dep}.");
                    else if (depEntry.MigrationOrder > e.MigrationOrder)
                        report.OrderViolations.Add($"{e.TableName} (order {e.MigrationOrder}) migrates before dependency {dep} (order {depEntry.MigrationOrder}).");
                }
            }

            report.IsValid = report.Duplicates.Count == 0 &&
                             report.MissingFields.Count == 0 &&
                             report.OrderViolations.Count == 0 &&
                             report.AmbiguousOwnership.Count == 0;
            return report;
        }
    }
}
