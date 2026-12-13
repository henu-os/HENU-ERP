# HENU ERP — Backup & Restore Guide

## 1. Backup Types Supported
- **Full System**, **Selected / Multiple Societies**, **Selected / Multiple Financial Years**, **Selected Module / Submodule** (JSON slice + folder artifacts), **Attachments Only**, **Documents Only**, **Configuration & Logs**, and **Custom**.

## 2. Package Structure (`HENU_ERP_BACKUP_*.zip`)
- `manifest.json` (Package ID, Format Version `2.0.0`, Schema Versions, Societies, FYs, SHA-256 inventory)
- `backup_info.json`
- `Databases/system.sqlite` & `Societies/{Code}/.../*.sqlite` (captured via `SqliteConnection.BackupDatabase()`)
- `Attachments/`, `Documents/`, `Configurations/`, `Logs/`, `Checksums/sha256sums.txt`

## 3. Retention Rules
- **Manual Backups:** Unlimited history (`System/Backups/Manual/`), **never** deleted automatically.
- **Automatic Backups (`Daily`, `Weekly`, `Monthly`, `OnAppClose`):** Stored in `System/Backups/Automatic/` and pruned by `BackupSchedulerService.EnforceAutomaticRetention()` according to `RetentionCount`.

## 4. 18-Step Safe Restore Workflow
1. Preview extracts the ZIP into an isolated `System/Temp/restore_stage_*` folder with **ZIP-slip** protection.
2. Verifies `manifest.json`, format compatibility (`2.x`), all SHA-256 checksums, disk space, and staged SQLite `integrity_check` + `foreign_key_check`.
3. Requires explicit user confirmation (`CommitRestore`).
4. Automatically creates a **Pre-Restore Backup** (`System/Backups/Pre_Migration/` or `PreRestore`) before touching any active file.
5. Replaces target files atomically; if any error occurs mid-restore, rolls back from the pre-restore backup and logs the event to `GlobalAuditLog`.
