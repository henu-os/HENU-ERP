-- V3: Global report metadata & audit tables migrated from PostgreSQL report_* tables.

CREATE TABLE IF NOT EXISTS ReportDefinition (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ReportKey TEXT NOT NULL UNIQUE,
    ReportName TEXT NOT NULL,
    Category TEXT,
    ParentGroup TEXT,
    Description TEXT,
    SourceType TEXT,
    Active INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS ReportTemplate (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceId INTEGER UNIQUE,
    ReportKey TEXT NOT NULL,
    TemplateKey TEXT NOT NULL,
    TemplateName TEXT NOT NULL,
    TemplateVersion INTEGER DEFAULT 1,
    TemplateJson TEXT,
    IsSystemTemplate INTEGER NOT NULL DEFAULT 0,
    IsActive INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS ReportTemplateVersion (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceId INTEGER UNIQUE,
    TemplateId INTEGER,
    VersionNo INTEGER NOT NULL DEFAULT 1,
    TemplateJson TEXT,
    CreatedBy TEXT,
    IsPublished INTEGER NOT NULL DEFAULT 0,
    CreatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS ReportFilterPreset (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceId INTEGER UNIQUE,
    ReportKey TEXT NOT NULL,
    PresetName TEXT NOT NULL,
    FilterJson TEXT,
    CreatedBy TEXT,
    CreatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS ReportRuntimeSetting (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ReportKey TEXT NOT NULL UNIQUE,
    SettingJson TEXT,
    UpdatedBy TEXT,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS ReportAuditLog (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    SourceId INTEGER UNIQUE,
    ReportKey TEXT,
    Action TEXT,
    ChangedBy TEXT,
    OldValue TEXT,
    NewValue TEXT,
    Version INTEGER,
    CreatedAtUtc TEXT
);
