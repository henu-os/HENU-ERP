-- ============================================================
-- HENU ERP v2 — Tier 3 Migration V6: FY Attachment Management
-- ============================================================

ALTER TABLE AttachmentRef ADD COLUMN OriginalFileName TEXT;
ALTER TABLE AttachmentRef ADD COLUMN StoredFileName TEXT;
ALTER TABLE AttachmentRef ADD COLUMN FileType TEXT;
ALTER TABLE AttachmentRef ADD COLUMN Module TEXT DEFAULT 'Transaction';
ALTER TABLE AttachmentRef ADD COLUMN UploadedByUserId INTEGER;
ALTER TABLE AttachmentRef ADD COLUMN VersionNo INTEGER NOT NULL DEFAULT 1;
ALTER TABLE AttachmentRef ADD COLUMN Status TEXT NOT NULL DEFAULT 'ACTIVE';

CREATE INDEX IF NOT EXISTS idx_attref_sha256 ON AttachmentRef(Sha256);
CREATE INDEX IF NOT EXISTS idx_attref_entity ON AttachmentRef(EntityType, EntityId);

CREATE TABLE IF NOT EXISTS AttachmentVersion (
    VersionId INTEGER PRIMARY KEY AUTOINCREMENT,
    AttachmentUid TEXT NOT NULL,
    VersionNo INTEGER NOT NULL,
    StoredFileName TEXT NOT NULL,
    RelativeFilePath TEXT NOT NULL,
    Sha256 TEXT,
    SizeBytes INTEGER DEFAULT 0,
    ArchivedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
