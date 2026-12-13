-- ============================================================
-- HENU ERP v2 — Tier 2 Migration V2: Society Core Extensions
-- Additive-only migration preserving all V1 records.
-- ============================================================

-- 1. Extend SocietyInfo
ALTER TABLE SocietyInfo ADD COLUMN RegionalName TEXT;
ALTER TABLE SocietyInfo ADD COLUMN RegistrationDate TEXT;
ALTER TABLE SocietyInfo ADD COLUMN LogoRef TEXT;
ALTER TABLE SocietyInfo ADD COLUMN DocumentRefsJson TEXT;
ALTER TABLE SocietyInfo ADD COLUMN Status TEXT NOT NULL DEFAULT 'ACTIVE';
ALTER TABLE SocietyInfo ADD COLUMN IsDeleted INTEGER NOT NULL DEFAULT 0;
ALTER TABLE SocietyInfo ADD COLUMN DeletedAtUtc TEXT;

-- 2. Extend SocPropertyUnit
ALTER TABLE SocPropertyUnit ADD COLUMN Building TEXT;
ALTER TABLE SocPropertyUnit ADD COLUMN CarpetAreaSqFt NUMERIC(14,2) DEFAULT 0;
ALTER TABLE SocPropertyUnit ADD COLUMN BuiltUpAreaSqFt NUMERIC(14,2) DEFAULT 0;
ALTER TABLE SocPropertyUnit ADD COLUMN PropertyStatus TEXT NOT NULL DEFAULT 'OCCUPIED';
ALTER TABLE SocPropertyUnit ADD COLUMN CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
ALTER TABLE SocPropertyUnit ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

-- 3. Extend SocMember
ALTER TABLE SocMember ADD COLUMN PreviousName TEXT;
ALTER TABLE SocMember ADD COLUMN MemberType TEXT NOT NULL DEFAULT 'REGULAR';
ALTER TABLE SocMember ADD COLUMN MembershipStatus TEXT NOT NULL DEFAULT 'ACTIVE';
ALTER TABLE SocMember ADD COLUMN PanNo TEXT;
ALTER TABLE SocMember ADD COLUMN Address TEXT;
ALTER TABLE SocMember ADD COLUMN Shareholding INTEGER NOT NULL DEFAULT 0;
ALTER TABLE SocMember ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

-- 4. Extend SocCommittee & SocStaff
ALTER TABLE SocCommittee ADD COLUMN ElectionDate TEXT;
ALTER TABLE SocCommittee ADD COLUMN TenureYears INTEGER DEFAULT 5;
ALTER TABLE SocCommittee ADD COLUMN CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

ALTER TABLE SocStaff ADD COLUMN Designation TEXT;
ALTER TABLE SocStaff ADD COLUMN RelievingDate TEXT;
ALTER TABLE SocStaff ADD COLUMN Email TEXT;
ALTER TABLE SocStaff ADD COLUMN Address TEXT;
ALTER TABLE SocStaff ADD COLUMN CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
ALTER TABLE SocStaff ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

-- 5. Joint & Historical Property Ownership
CREATE TABLE IF NOT EXISTS SocPropertyOwnershipHistory (
    OwnershipId INTEGER PRIMARY KEY AUTOINCREMENT,
    OwnershipUid TEXT NOT NULL UNIQUE,
    UnitId INTEGER NOT NULL,
    MemberId INTEGER NOT NULL,
    OwnershipRole TEXT NOT NULL DEFAULT 'PRIMARY',
    OwnershipPct NUMERIC(5,2) NOT NULL DEFAULT 100.00,
    FromDate TEXT NOT NULL,
    ToDate TEXT,
    IsCurrent INTEGER NOT NULL DEFAULT 1,
    ResolutionNo TEXT,
    Remarks TEXT,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (UnitId) REFERENCES SocPropertyUnit(UnitId) ON DELETE RESTRICT,
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE RESTRICT
);

CREATE INDEX IF NOT EXISTS idx_prop_owner_unit ON SocPropertyOwnershipHistory(UnitId, IsCurrent);
CREATE INDEX IF NOT EXISTS idx_prop_owner_member ON SocPropertyOwnershipHistory(MemberId, IsCurrent);

-- 6. Member Status History
CREATE TABLE IF NOT EXISTS SocMemberStatusHistory (
    HistoryId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    OldStatus TEXT,
    NewStatus TEXT NOT NULL,
    EffectiveDate TEXT NOT NULL,
    Reason TEXT,
    ChangedBy TEXT DEFAULT 'SYSTEM',
    ChangedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE RESTRICT
);

-- 7. Permanent Statutory Registers (I, J, Property)
CREATE TABLE IF NOT EXISTS SocIRegister (
    IRegId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    UnitId INTEGER,
    SerialNo INTEGER NOT NULL,
    AdmissionDate TEXT NOT NULL,
    EntranceFee NUMERIC(14,2) DEFAULT 0,
    CessationDate TEXT,
    CessationReason TEXT,
    Remarks TEXT,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE RESTRICT,
    FOREIGN KEY (UnitId) REFERENCES SocPropertyUnit(UnitId) ON DELETE SET NULL
);

CREATE TABLE IF NOT EXISTS SocJRegister (
    JRegId INTEGER PRIMARY KEY AUTOINCREMENT,
    MemberId INTEGER NOT NULL,
    UnitId INTEGER,
    SerialNo INTEGER NOT NULL,
    MemberClass TEXT DEFAULT 'A',
    ShareCount INTEGER DEFAULT 0,
    AddressSnapshot TEXT,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (MemberId) REFERENCES SocMember(MemberId) ON DELETE RESTRICT,
    FOREIGN KEY (UnitId) REFERENCES SocPropertyUnit(UnitId) ON DELETE SET NULL
);

CREATE TABLE IF NOT EXISTS SocPropertyRegister (
    PropRegId INTEGER PRIMARY KEY AUTOINCREMENT,
    UnitId INTEGER NOT NULL UNIQUE,
    SurveyNo TEXT,
    CtsNo TEXT,
    CarpetAreaSqFt NUMERIC(14,2) DEFAULT 0,
    BuiltUpAreaSqFt NUMERIC(14,2) DEFAULT 0,
    OccupancyCertNo TEXT,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (UnitId) REFERENCES SocPropertyUnit(UnitId) ON DELETE RESTRICT
);

-- 8. Society-Level Attachments & Audit Log
CREATE TABLE IF NOT EXISTS SocAttachmentRef (
    AttachmentId INTEGER PRIMARY KEY AUTOINCREMENT,
    AttachmentUid TEXT NOT NULL UNIQUE,
    EntityType TEXT NOT NULL,
    EntityId INTEGER NOT NULL,
    RelativeFilePath TEXT NOT NULL,
    Sha256 TEXT,
    SizeBytes INTEGER DEFAULT 0,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS SocietyCoreAuditLog (
    AuditId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventUid TEXT NOT NULL UNIQUE,
    UserName TEXT NOT NULL DEFAULT 'SYSTEM',
    Action TEXT NOT NULL,
    EntityType TEXT NOT NULL,
    EntityId TEXT,
    DetailsJson TEXT,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
