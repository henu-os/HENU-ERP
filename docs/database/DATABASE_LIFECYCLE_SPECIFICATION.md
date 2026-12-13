# Database Lifecycle Specification — HENU ERP (`jeevika_erp_v2`)

> **Status:** Architectural Blueprint (Prompt 2)

---

## 1. Schema Versioning & Migration Strategy

- **Tiered Migration Directories:**
  - `Database/Local/migrations/system/` → applied to `system.sqlite`
  - `Database/Local/migrations/society/` → applied to every `society.sqlite`
  - `Database/Local/migrations/fy/` → applied to every `FY_<YYYY_YY>.sqlite`
- **Extending `MigrationRunner`:**
  - Every `.sqlite` file maintains its own `schema_migrations(version, name, checksum, applied_at)` table.
  - On opening any database (System on startup, Society on society switch, FY on FY switch), `MigrationRunner`:
    1. Checks `schema_migrations` against available `V{N}__*.sql` files.
    2. Verifies SHA-256 checksums of already-applied migrations (aborts safely if an applied script was altered).
    3. If pending migrations exist, **automatically creates a pre-migration `.sqlite` snapshot** in `Backups/Auto/` before running pending migrations inside a single transaction.
    4. Rolls back cleanly on any SQL error without partial schema changes.

---

## 2. Backup & Restore Lifecycle

### 2.1 ZIP Backup & Migration Packages
- **Full / Selective ZIP Structure:**
  ```text
  HENU_Backup_<Scope>_<YYYYMMDD_HHMMSS>.zip
  ├── manifest.json          # Scope, AppVersion, SchemaVersions, CreatedAtUtc, Sha256Map, IsEncrypted
  ├── system/                # Included if FULL or SYSTEM scope
  │   └── system.sqlite (or export.json)
  └── societies/
      └── <SocietyCode>/
          ├── society.sqlite (or society_export.json)
          ├── attachments/   # Optional when "Include Attachments" is checked
          └── fy/
              └── FY_2025_26.sqlite (or fy_2025_26_export.json)
  ```
- **JSON Interchange:** `DatabaseExportService` / `DatabaseImportService` (`ExportPackage` v1.0.0+) remains the canonical JSON format inside ZIPs for cross-provider (SQLite ↔ PostgreSQL) migration and universal merge.

### 2.2 Automatic & Manual Backups
- **Configurable Automatic Backups (`BackupConfig`):** User configures interval (e.g., on app close, daily, weekly), target folder, encryption, and retention count for auto-backups.
- **Unlimited Manual Backups:** Users can trigger manual backups anytime (Full, Selected Societies, or Selected FYs) with **no artificial count cap**—limited only by available disk space. Every backup is indexed in `system.sqlite → BackupHistory`.

### 2.3 Selective Restore
- Users can open any `.zip` backup in `Settings → Database`, inspect `manifest.json`, and selectively restore:
  - System settings/users, OR
  - One or more Societies, OR
  - Specific Financial Years within a Society.
- **Safety Gate:** Before overwriting any target `.sqlite` file during restore, the backend creates a mandatory **pre-restore safety backup** of the current state and validates `PRAGMA integrity_check` + `DatabaseIntegrityChecker` on the restored file before committing the swap.

---

## 3. Error Handling & Recovery Procedures

| Failure Scenario | Automated Handling & Recovery Procedure |
| :--- | :--- |
| **SQLITE_BUSY / Lock Contention** | `busy_timeout = 5000` + WAL mode minimizes contention; if still busy, return structured `409/503` retryable error to UI without partial writes. |
| **Power Loss / Unclean Shutdown** | WAL journal auto-recovers on next open; `PRAGMA wal_checkpoint(TRUNCATE)` runs cleanly on app shutdown. |
| **Corrupted `.sqlite` File** | `DatabaseIntegrityChecker` runs `PRAGMA integrity_check`. If failed, backend blocks writes, alerts user in `Settings → Database`, and offers one-click restore from the latest verified `BackupHistory` ZIP or `sqlite3 .recover` dump-and-reload recovery. |
| **Failed Migration** | Transaction rolls back; pre-migration snapshot is preserved; startup halts opening that specific DB with clear diagnostic message. |
| **Missing / Moved Society Folder** | `DatabaseRegistry` marks the society `MISSING_PATH` and lets the user re-link the folder via `Settings → Database` without deleting registry metadata. |
