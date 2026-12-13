-- ============================================================
-- HENU ERP v2 — Tier 1 Migration V2: User-Scoped Quick Notes
-- ============================================================

CREATE TABLE IF NOT EXISTS UserQuickNote (
    NoteId INTEGER PRIMARY KEY AUTOINCREMENT,
    UserName TEXT NOT NULL,
    Title TEXT NOT NULL,
    Body TEXT,
    UpdatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
