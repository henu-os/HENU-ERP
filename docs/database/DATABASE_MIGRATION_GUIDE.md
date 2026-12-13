# HENU ERP — Database Migration Guide

## 1. Tiered Migration Folders
- **System DB:** `Database/Local/migrations/system/V{N}__*.sql`
- **Society DB:** `Database/Local/migrations/society/V{N}__*.sql`
- **Financial-Year DB:** `Database/Local/migrations/fy/V{N}__*.sql`
*(Legacy single-DB migrations `Database/Local/migrations/V1__canonical_sqlite_schema.sql` and `V2__sync_foundation.sql` remain preserved.)*

## 2. Safe Execution Guarantees (`MigrationRunner`)
1. **Ordered Execution:** Parses `V{version}__{name}.sql` deterministically.
2. **Applied Checksum Verification:** Re-computes SHA-256 of already-applied scripts on disk; aborts immediately if an applied migration was altered.
3. **Compatibility Check:** Rejects databases below `MinSupportedVersion`.
4. **Pre-Migration Backup:** Automatically checkpoints WAL and saves a pre-migration `.sqlite` snapshot in `System/Backups/Pre_Migration/` before applying pending migrations.
5. **Transactional Rollback:** Each migration runs inside a transaction; SQL errors roll back cleanly without partial schema changes and return `RecoveryGuidance` pointing to the pre-migration snapshot.

## 3. Authoring New Migrations
- Always use additive `V{N}__description.sql` files; never edit or delete already-applied `V1` scripts.
- Use `Database/Local/migrations/{tier}/` for SQLite and `Database/Web/migrations/` for PostgreSQL.
