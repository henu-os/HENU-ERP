-- ============================================================
-- HENU ERP v2 — Tier 3 Migration V2: FY Lifecycle & Carry-Forward
-- Additive-only migration preserving all V1 records.
-- ============================================================

ALTER TABLE FYMetadata ADD COLUMN DatabaseUid TEXT;
ALTER TABLE FYMetadata ADD COLUMN SchemaVersion INTEGER NOT NULL DEFAULT 2;
ALTER TABLE FYMetadata ADD COLUMN MigrationVersion INTEGER NOT NULL DEFAULT 2;
ALTER TABLE FYMetadata ADD COLUMN Status TEXT NOT NULL DEFAULT 'OPEN';
ALTER TABLE FYMetadata ADD COLUMN IsLocked INTEGER NOT NULL DEFAULT 0;
ALTER TABLE FYMetadata ADD COLUMN ClosedAtUtc TEXT;
ALTER TABLE FYMetadata ADD COLUMN LockedAtUtc TEXT;
ALTER TABLE FYMetadata ADD COLUMN ArchivedAtUtc TEXT;

ALTER TABLE SocOpeningBalance ADD COLUMN MemberOpeningPrincipal NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocOpeningBalance ADD COLUMN MemberOpeningInterest NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocOpeningBalance ADD COLUMN CarryForwardBatchUid TEXT;

CREATE TABLE IF NOT EXISTS CarryForwardBatch (
    BatchId INTEGER PRIMARY KEY AUTOINCREMENT,
    BatchUid TEXT NOT NULL UNIQUE,
    SourceFYCode TEXT NOT NULL,
    DestinationFYCode TEXT NOT NULL,
    SourceFYUid TEXT NOT NULL,
    DestFYUid TEXT NOT NULL,
    OperatorName TEXT NOT NULL,
    TransferredAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    SourceClosingSnapshotJson TEXT NOT NULL,
    DestOpeningSnapshotJson TEXT NOT NULL,
    ReconciliationStatus TEXT NOT NULL DEFAULT 'BALANCED',
    LedgersTransferred INTEGER NOT NULL DEFAULT 0,
    MembersTransferred INTEGER NOT NULL DEFAULT 0,
    BankRecoTransferred INTEGER NOT NULL DEFAULT 0,
    UNIQUE(SourceFYCode, DestinationFYCode)
);
