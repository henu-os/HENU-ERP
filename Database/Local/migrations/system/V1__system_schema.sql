-- ============================================================
-- HENU ERP v2 — Tier 1: System Database Schema (system.sqlite)
-- ============================================================

CREATE TABLE IF NOT EXISTS SoftUser (
    UserId INTEGER PRIMARY KEY AUTOINCREMENT,
    UserUid TEXT NOT NULL UNIQUE,
    UserName TEXT NOT NULL UNIQUE,
    PasswordHash TEXT NOT NULL,
    UserType TEXT NOT NULL DEFAULT 'USER',
    UserLevel TEXT NOT NULL DEFAULT '1',
    Role TEXT NOT NULL DEFAULT 'StandardUser',
    RoleId INTEGER,
    IsActive INTEGER NOT NULL DEFAULT 1,
    IsDeleted INTEGER NOT NULL DEFAULT 0,
    DeletedAtUtc TEXT,
    CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    UpdatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS SysRole (
    RoleId INTEGER PRIMARY KEY AUTOINCREMENT,
    RoleCode TEXT NOT NULL UNIQUE,
    RoleName TEXT NOT NULL,
    IsSystemRole INTEGER NOT NULL DEFAULT 0,
    CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS SysPermission (
    PermissionId INTEGER PRIMARY KEY AUTOINCREMENT,
    RoleId INTEGER NOT NULL,
    ModuleKey TEXT NOT NULL,
    CanView INTEGER NOT NULL DEFAULT 1,
    CanCreate INTEGER NOT NULL DEFAULT 0,
    CanEdit INTEGER NOT NULL DEFAULT 0,
    CanDelete INTEGER NOT NULL DEFAULT 0,
    CanExport INTEGER NOT NULL DEFAULT 0,
    FOREIGN KEY (RoleId) REFERENCES SysRole(RoleId) ON DELETE CASCADE,
    UNIQUE(RoleId, ModuleKey)
);

CREATE TABLE IF NOT EXISTS SysSetting (
    SettingKey TEXT PRIMARY KEY,
    SettingValue TEXT,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS SocietyRegistry (
    SocietyId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyUid TEXT NOT NULL UNIQUE,
    SocietyCode TEXT NOT NULL UNIQUE,
    SocietyName TEXT NOT NULL,
    RelativeFolderPath TEXT NOT NULL UNIQUE,
    Status TEXT NOT NULL DEFAULT 'ACTIVE',
    IsActive INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS DatabaseRegistry (
    DbId INTEGER PRIMARY KEY AUTOINCREMENT,
    DbUid TEXT NOT NULL UNIQUE,
    SocietyId INTEGER,
    FYCode TEXT,
    DbTier TEXT NOT NULL CHECK (DbTier IN ('SYSTEM', 'SOCIETY', 'FY')),
    RelativeDbPath TEXT NOT NULL UNIQUE,
    SchemaVersion INTEGER NOT NULL DEFAULT 1,
    IsEncrypted INTEGER NOT NULL DEFAULT 0,
    Status TEXT NOT NULL DEFAULT 'ACTIVE',
    LastIntegrityCheckUtc TEXT,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (SocietyId) REFERENCES SocietyRegistry(SocietyId) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS idx_dbreg_society_tier ON DatabaseRegistry(SocietyId, DbTier, FYCode);

CREATE TABLE IF NOT EXISTS GlobalAuditLog (
    AuditId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventUid TEXT NOT NULL UNIQUE,
    UserId INTEGER,
    UserName TEXT,
    SocietyId INTEGER,
    FYCode TEXT,
    Action TEXT NOT NULL,
    EntityType TEXT NOT NULL,
    EntityId TEXT,
    DetailsJson TEXT,
    PrevHash TEXT NOT NULL,
    EntryHash TEXT NOT NULL,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE INDEX IF NOT EXISTS idx_globalaudit_soc_time ON GlobalAuditLog(SocietyId, CreatedAtUtc);

CREATE TABLE IF NOT EXISTS BackupConfig (
    ConfigId INTEGER PRIMARY KEY AUTOINCREMENT,
    SocietyId INTEGER,
    ScheduleMode TEXT NOT NULL DEFAULT 'MANUAL',
    TargetPath TEXT,
    EncryptBackups INTEGER NOT NULL DEFAULT 0,
    RetentionCount INTEGER NOT NULL DEFAULT 10,
    IsEnabled INTEGER NOT NULL DEFAULT 1,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS BackupHistory (
    BackupId INTEGER PRIMARY KEY AUTOINCREMENT,
    BackupUid TEXT NOT NULL UNIQUE,
    Scope TEXT NOT NULL,
    SocietyId INTEGER,
    FYCode TEXT,
    BackupType TEXT NOT NULL DEFAULT 'MANUAL',
    ZipPath TEXT NOT NULL,
    SizeBytes INTEGER NOT NULL DEFAULT 0,
    ChecksumSha256 TEXT,
    IsEncrypted INTEGER NOT NULL DEFAULT 0,
    CreatedByUserId INTEGER,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
