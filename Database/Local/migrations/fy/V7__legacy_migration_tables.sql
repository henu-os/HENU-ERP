-- V7: Additive legacy PostgreSQL secondary tables for complete zero-loss migration.
-- Preserves exact numeric precision, foreign keys, and original relationships.

CREATE TABLE IF NOT EXISTS SocMemberOpBalance (
    OpBalId INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceSocietyId INTEGER,
    MemberUid TEXT,
    BillTypeId INTEGER,
    BillType TEXT,
    OpPrincipal NUMERIC(18,2) NOT NULL DEFAULT 0,
    OpInterest NUMERIC(18,2) NOT NULL DEFAULT 0,
    UNIQUE(MemberUid, BillTypeId)
);

CREATE TABLE IF NOT EXISTS SocAccountRole (
    RoleId INTEGER PRIMARY KEY AUTOINCREMENT,
    RoleKey TEXT NOT NULL UNIQUE,
    AccountId INTEGER,
    AccountCode TEXT,
    CreatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS SocGstCategory (
    CategoryId INTEGER PRIMARY KEY AUTOINCREMENT,
    CategoryName TEXT NOT NULL UNIQUE,
    Taxability TEXT,
    HsnSac TEXT,
    CgstRate NUMERIC(6,3) DEFAULT 0,
    SgstRate NUMERIC(6,3) DEFAULT 0,
    IgstRate NUMERIC(6,3) DEFAULT 0,
    CessRate NUMERIC(6,3) DEFAULT 0,
    EffectiveFrom TEXT,
    EffectiveTo TEXT,
    ExemptionReason TEXT,
    IsRcm INTEGER NOT NULL DEFAULT 0,
    IsActive INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS SocFundMaster (
    FundId INTEGER PRIMARY KEY AUTOINCREMENT,
    FundCode TEXT NOT NULL UNIQUE,
    FundName TEXT NOT NULL,
    FundType TEXT,
    OpeningBalance NUMERIC(18,2) NOT NULL DEFAULT 0,
    LedgerAccountId INTEGER,
    Purpose TEXT,
    IsRestricted INTEGER NOT NULL DEFAULT 0,
    IsActive INTEGER NOT NULL DEFAULT 1,
    EffectiveDate TEXT,
    CreatedAtUtc TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS SocFundTransaction (
    TxnId INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceTxnId INTEGER UNIQUE,
    FundId INTEGER,
    TxnDate TEXT,
    TxnType TEXT,
    Amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    Description TEXT,
    MemberUid TEXT,
    PartyName TEXT,
    VoucherRef TEXT,
    ApprovalStatus TEXT,
    CreatedAtUtc TEXT,
    FOREIGN KEY (FundId) REFERENCES SocFundMaster(FundId) ON DELETE RESTRICT
);

CREATE TABLE IF NOT EXISTS SocTdsRule (
    RuleId INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceRuleId INTEGER UNIQUE,
    Section TEXT,
    NatureOfPayment TEXT,
    DeducteeType TEXT,
    Rate NUMERIC(6,3) DEFAULT 0,
    Threshold NUMERIC(18,2) DEFAULT 0,
    EffectiveFrom TEXT,
    EffectiveTo TEXT,
    ApplicableAct TEXT,
    IsActive INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS SocTdsTransaction (
    TdsTxnId INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceTdsTxnId INTEGER UNIQUE,
    Quarter TEXT,
    VoucherNo TEXT,
    VoucherDate TEXT,
    DeducteeName TEXT,
    PanNo TEXT,
    NatureOfPayment TEXT,
    Section TEXT,
    DateOfCredit TEXT,
    DateOfPayment TEXT,
    GrossAmount NUMERIC(18,2) DEFAULT 0,
    TaxableAmount NUMERIC(18,2) DEFAULT 0,
    TdsRate NUMERIC(6,3) DEFAULT 0,
    TdsAmount NUMERIC(18,2) DEFAULT 0,
    NetPayable NUMERIC(18,2) DEFAULT 0,
    Status TEXT,
    Remarks TEXT,
    CreatedAtUtc TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS SocMultiReportSetting (
    SettingId INTEGER PRIMARY KEY AUTOINCREMENT,
    SettingsJson TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS CommConversation (
    ConversationId INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceId INTEGER UNIQUE,
    MemberUid TEXT,
    ContactName TEXT,
    PhoneNumber TEXT,
    Status TEXT,
    UnreadCount INTEGER DEFAULT 0,
    LastMessage TEXT,
    LastMessageAtUtc TEXT,
    AssignedUser TEXT,
    CreatedAtUtc TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS CommOutbox (
    OutboxId INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceId INTEGER UNIQUE,
    Channel TEXT,
    RecipientType TEXT,
    RecipientName TEXT,
    RecipientAddress TEXT,
    Subject TEXT,
    MessageBody TEXT,
    AttachmentPath TEXT,
    AttachmentName TEXT,
    CommunicationType TEXT,
    ProviderMessageId TEXT,
    Status TEXT,
    AttemptCount INTEGER DEFAULT 0,
    ScheduledAtUtc TEXT,
    SentAtUtc TEXT,
    DeliveredAtUtc TEXT,
    ReadAtUtc TEXT,
    FailedAtUtc TEXT,
    LastError TEXT,
    CreatedAtUtc TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS LegacyBillingMatrix (
    MatrixId INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceMatrixId INTEGER UNIQUE,
    BillTypeId INTEGER,
    MemberUid TEXT,
    AccountCode TEXT,
    Amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    UpdatedAtUtc TEXT
);
