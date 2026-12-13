# HENU ERP — Database Administrator Guide

## 1. Root Storage Management & Moving Data
- Default root: `%LOCALAPPDATA%\HENU_ERP\HENU_ERP_DATA` (Windows) or platform `LocalApplicationData`.
- To move data to another drive, open **2. Database Location**, browse to the destination folder, and click **Move Data Directory**. The 8-step move engine checks disk space, creates a SHA-256 manifest, copies files after WAL checkpoint, verifies all SQLite databases, updates `storage-config.json`, and retains the original folder until you confirm operation.
- To reconnect a moved folder on another PC, use **Recover Root** and **9. Import & Export → Validate Cross-PC Portability**.

## 2. Permissions & Access Control
- `SUPER_ADMIN` and `ADMIN` roles have full `SETTINGS_DATABASE` access (create societies/FYs, move data, configure encryption, run restores, edit concurrency settings).
- `AUDITOR` has read/export-only access.
- `ACCOUNTANT` and `CLERK` cannot modify database configuration or restore packages.

## 3. Integrity Diagnostics & Audit Verification
- Run **15. Integrity Diagnostics** regularly for any Society + FY to verify `PRAGMA integrity_check`, `PRAGMA foreign_key_check`, cross-DB `MemberUid` links, `AttachmentRef` files, and accounting invariants (`Dr == Cr`, bill totals, opening balances).
- Note: Diagnostics **never** auto-modify posted accounting records. Use the suggested controlled workflow (JV, Credit/Debit Note, or Receipt Reversal) to correct discrepancies.
- Use **13. Audit Logs → Verify Hash Chain** to confirm `GlobalAuditLog` has not been tampered with.

## 4. Advanced Concurrency Settings (`18. Advanced Settings`)
- Default SQLite pragmas: `JournalMode = WAL`, `SynchronousMode = NORMAL`, `BusyTimeoutMs = 5000`, `PRAGMA foreign_keys = ON`.
