-- V8: Missing legacy PostgreSQL business tables (exact schema parity for full SQLite migration).
-- Covers: SocAsset, SocAssetDepreciationLog, SocFundInvestment, SocGstChargeMap,
--         SocGSTRate, SocGstRule, SocSavedReportConfig, SocTdsChallan, SocTdsDeductee.
-- Note: jeevika_erp.socbillingmaster has zero CREATE TABLE or CRUD references in the codebase
--       (only one dead DELETE in SocietyController.cs); superseded by SocBillingMatrix / LegacyBillingMatrix.
-- Idempotent (CREATE TABLE/INDEX IF NOT EXISTS). Safe for fresh and existing FY databases.

CREATE TABLE IF NOT EXISTS SocAsset (
    AssetId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    AssetCode TEXT NOT NULL,
    AssetName TEXT NOT NULL,
    AssetCategory TEXT NOT NULL,
    PurchaseDate TEXT,
    DepreciationMethod TEXT NOT NULL DEFAULT 'SLM',
    DepreciationRate NUMERIC(6,2) NOT NULL DEFAULT 0.00,
    HalfYearRate NUMERIC(6,2) DEFAULT 0.00,
    UsefulLifeYears INTEGER DEFAULT 0,
    OpeningCost NUMERIC(14,2) DEFAULT 0.00,
    OpeningDepreciation NUMERIC(14,2) DEFAULT 0.00,
    MainAccountId INTEGER,
    AdditionsSubAccountId INTEGER,
    DepreciationSubAccountId INTEGER,
    AccumulatedDepAccountId INTEGER,
    Status TEXT DEFAULT 'ACTIVE',
    Remarks TEXT,
    IsDeleted INTEGER NOT NULL DEFAULT 0,
    CreatedAt TEXT DEFAULT (datetime('now')),
    UpdatedAt TEXT DEFAULT (datetime('now')),
    UNIQUE(SocietyId, AssetCode)
);
CREATE INDEX IF NOT EXISTS IX_SocAsset_Society ON SocAsset(SocietyId, IsDeleted);

CREATE TABLE IF NOT EXISTS SocAssetDepreciationLog (
    LogId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    FYId INTEGER NOT NULL,
    AssetId INTEGER NOT NULL REFERENCES SocAsset(AssetId),
    PeriodFrom TEXT,
    PeriodTo TEXT,
    GrossCost NUMERIC(14,2) DEFAULT 0.00,
    OpeningWDV NUMERIC(14,2) DEFAULT 0.00,
    AdditionsDuringYear NUMERIC(14,2) DEFAULT 0.00,
    DepreciationRate NUMERIC(6,2) DEFAULT 0.00,
    DepreciationMethod TEXT DEFAULT 'SLM',
    DepreciationAmount NUMERIC(14,2) DEFAULT 0.00,
    NetBookValue NUMERIC(14,2) DEFAULT 0.00,
    VoucherId INTEGER,
    VoucherNo TEXT,
    CalculatedAt TEXT DEFAULT (datetime('now')),
    CalculatedBy TEXT DEFAULT 'SYSTEM'
);
CREATE INDEX IF NOT EXISTS IX_SocAssetDepLog_Asset ON SocAssetDepreciationLog(AssetId, FYId);

CREATE TABLE IF NOT EXISTS SocFundInvestment (
    InvestmentId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    FundId INTEGER NOT NULL REFERENCES SocFundMaster(FundId),
    BankName TEXT NOT NULL,
    InvestmentType TEXT DEFAULT 'Fixed Deposit',
    InvestmentNo TEXT NOT NULL,
    Principal NUMERIC(18,2) NOT NULL DEFAULT 0.00,
    StartDate TEXT NOT NULL,
    MaturityDate TEXT NOT NULL,
    InterestRate NUMERIC(5,2) DEFAULT 6.50,
    ExpectedInterest NUMERIC(18,2) DEFAULT 0.00,
    ActualInterest NUMERIC(18,2) DEFAULT 0.00,
    MaturityAmount NUMERIC(18,2) DEFAULT 0.00,
    Status TEXT DEFAULT 'Active',
    Remarks TEXT,
    CreatedAt TEXT DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS IX_SocFundInvestment_Fund ON SocFundInvestment(FundId, Status);

CREATE TABLE IF NOT EXISTS SocGstChargeMap (
    MapId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    ChargeName TEXT NOT NULL,
    AccountId INTEGER,
    CategoryId INTEGER REFERENCES SocGstCategory(CategoryId),
    Taxability TEXT DEFAULT 'Taxable',
    HsnSac TEXT DEFAULT '999598',
    CgstRate NUMERIC(5,2) DEFAULT 9.00,
    SgstRate NUMERIC(5,2) DEFAULT 9.00,
    IgstRate NUMERIC(5,2) DEFAULT 18.00,
    EffectiveFrom TEXT DEFAULT '2017-07-01',
    IsActive INTEGER NOT NULL DEFAULT 1
);
CREATE INDEX IF NOT EXISTS IX_SocGstChargeMap_Society ON SocGstChargeMap(SocietyId, IsActive);

CREATE TABLE IF NOT EXISTS SocGSTRate (
    GSTRateId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    GSTCode TEXT,
    GSTName TEXT NOT NULL,
    CGSTRate NUMERIC(6,3) NOT NULL DEFAULT 0,
    SGSTRate NUMERIC(6,3) NOT NULL DEFAULT 0,
    IGSTRate NUMERIC(6,3) NOT NULL DEFAULT 0,
    IsDeleted INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS IX_SocGSTRate_Society ON SocGSTRate(SocietyId, IsDeleted);

CREATE TABLE IF NOT EXISTS SocGstRule (
    RuleId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    RuleName TEXT NOT NULL,
    Threshold NUMERIC(18,2) DEFAULT 7500.00,
    TurnoverThreshold NUMERIC(18,2) DEFAULT 2000000.00,
    ConditionDescription TEXT,
    EffectiveFrom TEXT DEFAULT '2019-01-01',
    EffectiveTo TEXT DEFAULT '2099-03-31',
    IsActive INTEGER NOT NULL DEFAULT 1
);
CREATE INDEX IF NOT EXISTS IX_SocGstRule_Society ON SocGstRule(SocietyId, IsActive);

CREATE TABLE IF NOT EXISTS SocSavedReportConfig (
    ConfigId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    ReportName TEXT NOT NULL,
    Description TEXT,
    SelectedSectionsJson TEXT,
    SelectedColumnsJson TEXT,
    FiltersJson TEXT,
    GroupBy TEXT,
    SortBy TEXT,
    Visibility TEXT DEFAULT 'Society',
    CreatedBy TEXT DEFAULT 'ADMIN',
    CreatedAt TEXT DEFAULT (datetime('now')),
    UpdatedAt TEXT DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS IX_SocSavedReportConfig_Society ON SocSavedReportConfig(SocietyId);

CREATE TABLE IF NOT EXISTS SocTdsChallan (
    ChallanId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    ChallanNo TEXT NOT NULL,
    BsrCode TEXT NOT NULL,
    ChallanDate TEXT NOT NULL,
    PaymentDate TEXT NOT NULL,
    TdsAmount NUMERIC(18,2) DEFAULT 0,
    Interest NUMERIC(18,2) DEFAULT 0,
    Fee NUMERIC(18,2) DEFAULT 0,
    OtherAmount NUMERIC(18,2) DEFAULT 0,
    TotalDeposited NUMERIC(18,2) NOT NULL,
    FYId INTEGER DEFAULT 1,
    Quarter TEXT DEFAULT 'Q1',
    PaymentRef TEXT,
    Status TEXT DEFAULT 'Matched',
    CreatedAt TEXT DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS IX_SocTdsChallan_Society ON SocTdsChallan(SocietyId, Quarter);

CREATE TABLE IF NOT EXISTS SocTdsDeductee (
    DeducteeId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER NOT NULL,
    Name TEXT NOT NULL,
    PartyType TEXT DEFAULT 'Vendor',
    PanNo TEXT,
    PanStatus TEXT DEFAULT 'Valid',
    Address TEXT,
    City TEXT,
    State TEXT,
    Pincode TEXT,
    Email TEXT,
    Mobile TEXT,
    TdsApplicable INTEGER NOT NULL DEFAULT 1,
    TdsSection TEXT DEFAULT '194C',
    NatureOfPayment TEXT DEFAULT 'Contractor Payment',
    DefaultTdsRate NUMERIC(5,2) DEFAULT 2.00,
    HasLowerDeductionCert INTEGER NOT NULL DEFAULT 0,
    CertNumber TEXT,
    CertValidFrom TEXT,
    CertValidTo TEXT,
    BankDetails TEXT,
    IsActive INTEGER NOT NULL DEFAULT 1,
    CreatedAt TEXT DEFAULT (datetime('now')),
    UpdatedAt TEXT DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS IX_SocTdsDeductee_Society ON SocTdsDeductee(SocietyId, IsActive);
