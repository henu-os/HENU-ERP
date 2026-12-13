-- ============================================================
-- HENU ERP v2 — Tier 3 Migration V5: Billing, Statutory FY, Comm & Utilities
-- ============================================================

-- A. Billing & Interest
CREATE TABLE IF NOT EXISTS SocBillScheduleMaster (
    ScheduleId INTEGER PRIMARY KEY AUTOINCREMENT,
    BillTypeId INTEGER NOT NULL,
    BillingCycle TEXT NOT NULL,
    Frequency TEXT NOT NULL DEFAULT 'MONTHLY',
    BillDate TEXT NOT NULL,
    DueDate TEXT NOT NULL,
    EffectiveFrom TEXT,
    EffectiveTo TEXT,
    Status TEXT NOT NULL DEFAULT 'ACTIVE',
    FOREIGN KEY (BillTypeId) REFERENCES SocBillType(BillTypeId) ON DELETE RESTRICT
);

ALTER TABLE SocInterestRule ADD COLUMN CompoundMode TEXT DEFAULT 'SIMPLE';
ALTER TABLE SocInterestRule ADD COLUMN RoundingMode TEXT DEFAULT 'NEAREST_RUPEE';
ALTER TABLE SocInterestRule ADD COLUMN EffectiveFrom TEXT;
ALTER TABLE SocInterestRule ADD COLUMN EffectiveTo TEXT;
ALTER TABLE SocInterestRule ADD COLUMN IsActive INTEGER NOT NULL DEFAULT 1;

ALTER TABLE SocInterestZeroOverride ADD COLUMN ExemptionApprovalRef TEXT;
ALTER TABLE SocInterestZeroOverride ADD COLUMN ApprovedBy TEXT;
ALTER TABLE SocInterestZeroOverride ADD COLUMN IsActive INTEGER NOT NULL DEFAULT 1;

CREATE TABLE IF NOT EXISTS SocInterestCalcHistory (
    CalcId INTEGER PRIMARY KEY AUTOINCREMENT,
    CalcUid TEXT NOT NULL UNIQUE,
    MemberUid TEXT NOT NULL,
    BillId INTEGER,
    PrincipalAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    InterestRate NUMERIC(6,2) NOT NULL DEFAULT 0,
    DaysOverdue INTEGER NOT NULL DEFAULT 0,
    CalculatedInterest NUMERIC(18,2) NOT NULL DEFAULT 0,
    CalculationFormula TEXT NOT NULL,
    CalculatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

-- B. Statutory (FY-Bound)
CREATE TABLE IF NOT EXISTS SocInvestmentRegister (
    InvId INTEGER PRIMARY KEY AUTOINCREMENT,
    InvUid TEXT NOT NULL UNIQUE,
    InstitutionName TEXT NOT NULL,
    InstrumentNo TEXT NOT NULL,
    InvestmentType TEXT NOT NULL DEFAULT 'FD',
    PrincipalAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    InterestRate NUMERIC(6,2) DEFAULT 0,
    StartDate TEXT NOT NULL,
    MaturityDate TEXT NOT NULL,
    Status TEXT NOT NULL DEFAULT 'ACTIVE'
);

CREATE TABLE IF NOT EXISTS SocSinkingFundLedger (
    SfId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberUid TEXT NOT NULL,
    RefNo TEXT,
    EntryDate TEXT NOT NULL,
    DrAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    CrAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    Narration TEXT
);

CREATE TABLE IF NOT EXISTS SocAuditFormEntry (
    FormId INTEGER PRIMARY KEY AUTOINCREMENT,
    FormType TEXT NOT NULL CHECK (FormType IN ('FORM_1', 'FORM_28')),
    SectionKey TEXT NOT NULL,
    Label TEXT NOT NULL,
    Amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    Remarks TEXT,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    UNIQUE(FormType, SectionKey)
);

-- C. Communication (Tokens stored securely outside business tables via CredentialRefKey)
CREATE TABLE IF NOT EXISTS CommChannelConfig (
    ConfigId INTEGER PRIMARY KEY AUTOINCREMENT,
    Channel TEXT NOT NULL UNIQUE CHECK (Channel IN ('EMAIL', 'WHATSAPP')),
    SenderAddressOrNumber TEXT NOT NULL,
    ProviderName TEXT NOT NULL,
    CredentialRefKey TEXT NOT NULL,
    IsEnabled INTEGER NOT NULL DEFAULT 1,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS CommTemplate (
    TemplateId INTEGER PRIMARY KEY AUTOINCREMENT,
    Channel TEXT NOT NULL,
    TemplateCode TEXT NOT NULL UNIQUE,
    Title TEXT NOT NULL,
    Body TEXT NOT NULL,
    IsActive INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS CommQuickReply (
    ReplyId INTEGER PRIMARY KEY AUTOINCREMENT,
    Shortcut TEXT NOT NULL UNIQUE,
    MessageText TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS CommInboxMessage (
    InboxId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberUid TEXT,
    Channel TEXT NOT NULL,
    Direction TEXT NOT NULL CHECK (Direction IN ('INBOUND', 'OUTBOUND')),
    RecipientOrSender TEXT NOT NULL,
    MessageText TEXT NOT NULL,
    DeliveryStatus TEXT NOT NULL DEFAULT 'SENT',
    TimestampUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

-- D. Utilities & Budget
CREATE TABLE IF NOT EXISTS SocDefaultGroupSetting (
    SettingKey TEXT PRIMARY KEY,
    GroupId INTEGER,
    AccountId INTEGER
);

CREATE TABLE IF NOT EXISTS SocBudgetEntry (
    BudgetId INTEGER PRIMARY KEY AUTOINCREMENT,
    AccountId INTEGER NOT NULL,
    PeriodLabel TEXT NOT NULL,
    BudgetAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    FOREIGN KEY (AccountId) REFERENCES SocAccount(AccountId) ON DELETE RESTRICT
);
