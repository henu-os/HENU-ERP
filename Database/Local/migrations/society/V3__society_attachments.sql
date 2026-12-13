-- ============================================================
-- HENU ERP v2 — Tier 2 Migration V3: Society Attachment Management
-- ============================================================

ALTER TABLE SocAttachmentRef ADD COLUMN OriginalFileName TEXT;
ALTER TABLE SocAttachmentRef ADD COLUMN StoredFileName TEXT;
ALTER TABLE SocAttachmentRef ADD COLUMN FileType TEXT;
ALTER TABLE SocAttachmentRef ADD COLUMN MimeType TEXT;
ALTER TABLE SocAttachmentRef ADD COLUMN Module TEXT DEFAULT 'Society_Core';
ALTER TABLE SocAttachmentRef ADD COLUMN UploadedByUserId INTEGER;
ALTER TABLE SocAttachmentRef ADD COLUMN VersionNo INTEGER NOT NULL DEFAULT 1;
ALTER TABLE SocAttachmentRef ADD COLUMN Status TEXT NOT NULL DEFAULT 'ACTIVE';

CREATE TABLE IF NOT EXISTS SocAttachmentVersion (
    VersionId INTEGER PRIMARY KEY AUTOINCREMENT,
    AttachmentUid TEXT NOT NULL,
    VersionNo INTEGER NOT NULL,
    StoredFileName TEXT NOT NULL,
    RelativeFilePath TEXT NOT NULL,
    Sha256 TEXT,
    SizeBytes INTEGER DEFAULT 0,
    ArchivedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
