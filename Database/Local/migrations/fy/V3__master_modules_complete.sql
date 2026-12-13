-- ============================================================
-- HENU ERP v2 — Tier 3 Migration V3: Complete Master Modules
-- Additive-only migration preserving all V1 and V2 records.
-- ============================================================

-- A. Accounts_And_Groups
ALTER TABLE SocGroup ADD COLUMN RegionalName TEXT;
ALTER TABLE SocGroup ADD COLUMN MainGroup TEXT;
ALTER TABLE SocGroup ADD COLUMN GroupType TEXT DEFAULT 'SCHEDULE';
ALTER TABLE SocGroup ADD COLUMN SubtotalFlag INTEGER NOT NULL DEFAULT 0;
ALTER TABLE SocGroup ADD COLUMN IsSystemDefault INTEGER NOT NULL DEFAULT 0;
ALTER TABLE SocGroup ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

ALTER TABLE SocAccount ADD COLUMN BalanceSheetName TEXT;
ALTER TABLE SocAccount ADD COLUMN OpeningBalance NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocAccount ADD COLUMN DrCrNature TEXT NOT NULL DEFAULT 'DR';
ALTER TABLE SocAccount ADD COLUMN PrevYearBalance NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocAccount ADD COLUMN PrevYearDrCr TEXT DEFAULT 'DR';
ALTER TABLE SocAccount ADD COLUMN DepAnnualRate NUMERIC(6,2) DEFAULT 0;
ALTER TABLE SocAccount ADD COLUMN DepHalfYearRate NUMERIC(6,2) DEFAULT 0;
ALTER TABLE SocAccount ADD COLUMN Address TEXT;
ALTER TABLE SocAccount ADD COLUMN Contact1 TEXT;
ALTER TABLE SocAccount ADD COLUMN Contact2 TEXT;
ALTER TABLE SocAccount ADD COLUMN Email TEXT;
ALTER TABLE SocAccount ADD COLUMN PanNo TEXT;
ALTER TABLE SocAccount ADD COLUMN TanNo TEXT;
ALTER TABLE SocAccount ADD COLUMN GstNo TEXT;
ALTER TABLE SocAccount ADD COLUMN TdsSection TEXT;
ALTER TABLE SocAccount ADD COLUMN TdsRate NUMERIC(6,2) DEFAULT 0;
ALTER TABLE SocAccount ADD COLUMN IsDefaultAccount INTEGER NOT NULL DEFAULT 0;
ALTER TABLE SocAccount ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

ALTER TABLE SocGstMaster ADD COLUMN TaxType TEXT DEFAULT 'GST';
ALTER TABLE SocGstMaster ADD COLUMN TotalRate NUMERIC(6,2) DEFAULT 0;
ALTER TABLE SocGstMaster ADD COLUMN InterestApply INTEGER NOT NULL DEFAULT 1;
ALTER TABLE SocGstMaster ADD COLUMN ExemptLimit NUMERIC(18,2) DEFAULT 0;
ALTER TABLE SocGstMaster ADD COLUMN EffectiveFrom TEXT;
ALTER TABLE SocGstMaster ADD COLUMN EffectiveTo TEXT;

ALTER TABLE SocConfigNote ADD COLUMN Category TEXT DEFAULT 'GENERAL';
ALTER TABLE SocConfigNote ADD COLUMN IsActive INTEGER NOT NULL DEFAULT 1;
ALTER TABLE SocConfigNote ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

-- B. Billing_Setup
ALTER TABLE SocBillType ADD COLUMN IncomeAccountId INTEGER;
ALTER TABLE SocBillType ADD COLUMN ApplicableRules TEXT;
ALTER TABLE SocBillType ADD COLUMN SequenceNo INTEGER NOT NULL DEFAULT 1;

ALTER TABLE SocBillingMatrix ADD COLUMN BillingHead TEXT;
ALTER TABLE SocBillingMatrix ADD COLUMN Unit TEXT DEFAULT 'SQFT';
ALTER TABLE SocBillingMatrix ADD COLUMN Frequency TEXT DEFAULT 'MONTHLY';
ALTER TABLE SocBillingMatrix ADD COLUMN EffectiveFrom TEXT;
ALTER TABLE SocBillingMatrix ADD COLUMN EffectiveTo TEXT;
ALTER TABLE SocBillingMatrix ADD COLUMN TaxConfig TEXT;
ALTER TABLE SocBillingMatrix ADD COLUMN IsActive INTEGER NOT NULL DEFAULT 1;

-- C. Vendors_And_Assets
ALTER TABLE SocVendor ADD COLUMN Category TEXT;
ALTER TABLE SocVendor ADD COLUMN ContactPerson TEXT;
ALTER TABLE SocVendor ADD COLUMN Address TEXT;
ALTER TABLE SocVendor ADD COLUMN TdsSection TEXT;
ALTER TABLE SocVendor ADD COLUMN TdsRate NUMERIC(6,2) DEFAULT 0;
ALTER TABLE SocVendor ADD COLUMN BankName TEXT;
ALTER TABLE SocVendor ADD COLUMN BankAccountNo TEXT;
ALTER TABLE SocVendor ADD COLUMN BankIfsc TEXT;
ALTER TABLE SocVendor ADD COLUMN ContractDetails TEXT;
ALTER TABLE SocVendor ADD COLUMN IsDeleted INTEGER NOT NULL DEFAULT 0;

ALTER TABLE SocFixedAsset ADD COLUMN AssetCode TEXT;
ALTER TABLE SocFixedAsset ADD COLUMN Category TEXT;
ALTER TABLE SocFixedAsset ADD COLUMN UsefulLifeYears INTEGER DEFAULT 0;
ALTER TABLE SocFixedAsset ADD COLUMN DepreciationMethod TEXT DEFAULT 'SLM';
ALTER TABLE SocFixedAsset ADD COLUMN AccumulatedDepreciation NUMERIC(18,2) DEFAULT 0;
ALTER TABLE SocFixedAsset ADD COLUMN DisposalDate TEXT;
ALTER TABLE SocFixedAsset ADD COLUMN DisposalAmount NUMERIC(18,2) DEFAULT 0;
ALTER TABLE SocFixedAsset ADD COLUMN Status TEXT DEFAULT 'ACTIVE';

-- D. Opening_State
ALTER TABLE SocOpeningBalance ADD COLUMN DrCrNature TEXT DEFAULT 'DR';
ALTER TABLE SocOpeningBalance ADD COLUMN SourceFYCode TEXT;
ALTER TABLE SocOpeningBalance ADD COLUMN VerificationStatus TEXT NOT NULL DEFAULT 'UNVERIFIED';

ALTER TABLE SocOpeningBankReco ADD COLUMN InstrumentNo TEXT;
ALTER TABLE SocOpeningBankReco ADD COLUMN TransactionDate TEXT;
ALTER TABLE SocOpeningBankReco ADD COLUMN SourceFYCode TEXT;

-- E. Master Audit Log & Indexes
CREATE TABLE IF NOT EXISTS MasterAuditLog (
    AuditId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventUid TEXT NOT NULL UNIQUE,
    UserName TEXT NOT NULL DEFAULT 'SYSTEM',
    Action TEXT NOT NULL,
    EntityType TEXT NOT NULL,
    EntityId TEXT,
    BeforeJson TEXT,
    AfterJson TEXT,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE INDEX IF NOT EXISTS idx_socgroup_code ON SocGroup(GroupCode);
CREATE INDEX IF NOT EXISTS idx_socaccount_code_active ON SocAccount(AccountCode, IsActive, IsDeleted);
CREATE INDEX IF NOT EXISTS idx_socvendor_code ON SocVendor(VendorCode, IsActive);
CREATE INDEX IF NOT EXISTS idx_socasset_code ON SocFixedAsset(AssetCode);
