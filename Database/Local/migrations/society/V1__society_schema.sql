-- ============================================================
-- HENU ERP v2 — Tier 2: Society Database Schema (society.sqlite)
-- ============================================================

CREATE TABLE IF NOT EXISTS SocietyInfo (
    SocietyId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyUid TEXT NOT NULL UNIQUE,
    SocietyCode TEXT NOT NULL UNIQUE,
    SocietyName TEXT NOT NULL,
    RegNo TEXT,
    PanNo TEXT,
    TanNo TEXT,
    GstNo TEXT,
    Address TEXT,
    City TEXT,
    State TEXT,
    PinCode TEXT,
    Email TEXT,
    Phone TEXT,
    BankName TEXT,
    BankAccountNo TEXT,
    BankIfsc TEXT,
    IsActive INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS FinancialYearIndex (
    FYId INTEGER PRIMARY KEY AUTOINCREMENT,
    FYUid TEXT NOT NULL UNIQUE,
    FYCode TEXT NOT NULL UNIQUE,
    FYLabel TEXT NOT NULL,
    FYStart TEXT NOT NULL,
    FYEnd TEXT NOT NULL,
    RelativeDbPath TEXT NOT NULL UNIQUE,
    IsActive INTEGER NOT NULL DEFAULT 0,
    IsClosed INTEGER NOT NULL DEFAULT 0,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS SocPropertyUnit (
    UnitId INTEGER PRIMARY KEY AUTOINCREMENT,
    UnitUid TEXT NOT NULL UNIQUE,
    Wing TEXT,
    Floor TEXT,
    UnitNo TEXT NOT NULL,
    UnitType TEXT DEFAULT 'Residential',
    AreaSqFt NUMERIC(14,2) DEFAULT 0,
    ShareCount INTEGER DEFAULT 0,
    IsActive INTEGER NOT NULL DEFAULT 1,
    UNIQUE(Wing, UnitNo)
);

CREATE TABLE IF NOT EXISTS SocMember (
    MemberId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberUid TEXT NOT NULL UNIQUE,
    UnitId INTEGER,
    MemberCode TEXT NOT NULL UNIQUE,
    MemberName TEXT NOT NULL,
    Email TEXT,
    Mobile TEXT,
    OccupancyType TEXT DEFAULT 'Owner',
    MembershipDate TEXT,
    IsActive INTEGER NOT NULL DEFAULT 1,
    IsDeleted INTEGER NOT NULL DEFAULT 0,
    DeletedAtUtc TEXT,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (UnitId) REFERENCES SocPropertyUnit(UnitId) ON DELETE SET NULL
);

CREATE INDEX IF NOT EXISTS idx_socmember_unit ON SocMember(UnitId);

CREATE TABLE IF NOT EXISTS SocCommittee (
    CommitteeId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER,
    MemberName TEXT,
    Designation TEXT NOT NULL,
    FromDate TEXT,
    ToDate TEXT,
    ContactNo TEXT,
    Email TEXT,
    IsSignatory INTEGER NOT NULL DEFAULT 0,
    IsActive INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE SET NULL
);

CREATE TABLE IF NOT EXISTS SocStaff (
    StaffId INTEGER PRIMARY KEY AUTOINCREMENT,
    StaffUid TEXT NOT NULL UNIQUE,
    StaffCode TEXT,
    StaffName TEXT NOT NULL,
    Role TEXT,
    Phone TEXT,
    Salary NUMERIC(18,2) DEFAULT 0,
    StartDate TEXT,
    IsActive INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS SocMemberTransfer (
    TransferId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    FromName TEXT,
    ToName TEXT,
    TransferDate TEXT,
    ResolutionNo TEXT,
    Remarks TEXT,
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS SocMemberLien (
    LienId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    BankName TEXT,
    LoanAmount NUMERIC(18,2) DEFAULT 0,
    StartDate TEXT,
    ReleaseDate TEXT,
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS SocMemberTenant (
    TenantId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    TenantName TEXT NOT NULL,
    PrimaryMobile TEXT,
    PeriodFrom TEXT,
    PeriodTo TEXT,
    PoliceVerifyLetter TEXT DEFAULT 'NO',
    Status TEXT DEFAULT 'Active',
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS SocMemberNominee (
    NomineeId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    NomineeName TEXT NOT NULL,
    Relationship TEXT,
    SharePct NUMERIC(5,2) DEFAULT 100,
    ResolutionNo TEXT,
    Status TEXT DEFAULT 'Active',
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS SocShareRegister (
    ShareRegId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    CertNo TEXT NOT NULL,
    DistinctiveFrom INTEGER,
    DistinctiveTo INTEGER,
    FaceValue NUMERIC(14,2) DEFAULT 0,
    IssueDate TEXT,
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS SocConfig (
    ConfigKey TEXT PRIMARY KEY,
    ConfigValue TEXT,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
