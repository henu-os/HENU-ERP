# Database Security Specification — HENU ERP (`jeevika_erp_v2`)

> **Status:** Architectural Blueprint (Prompt 2)

---

## 1. Electron Renderer & IPC Security

- **Zero Direct DB/FS Access in Renderer:** `Desktop/src/preload/preload.js` keeps `contextIsolation: true` and `nodeIntegration: false`. The renderer **never** receives `fs`, `path`, `sqlite3`, or raw connection strings.
- **Whitelisted IPC Only:** `Desktop/src/main/ipc/ipc-handlers.js` exposes only safe OS dialog pickers (`select-data-root`, `select-backup-path`, `select-restore-zip`) returning validated path strings to the UI, which then calls authenticated ASP.NET Core endpoints (`http://localhost:5002/api/...`).

---

## 2. Authentication, Roles & Permissions

- **Authentication (`system.sqlite → SoftUser`):** Passwords hashed with BCrypt (work factor 12, matching existing `DbHelper.EnsureDefaultAdmin()`). Plaintext fallback is removed for new accounts.
- **Role-Based Access Control (`SysRole` + `SysPermission`):**
  - Every API endpoint for database management (`Settings → Database`), backup/restore, encryption toggle, and year-end closing checks `[Authorize(Roles = ...)]` and module-level `SysPermission` (`CanView`, `CanCreate`, `CanEdit`, `CanDelete`, `CanExport`).
  - Only `SuperAdmin` / authorized `Admin` roles may enable/disable encryption, change root storage location, or restore/overwrite a database.

---

## 3. Optional Encryption (Authorized Users)

- **At-Rest Database Encryption (Optional):**
  - Controlled by an authorized user per Society or System level in `Settings → Database` (`DatabaseRegistry.IsEncrypted = 1`).
  - When enabled, SQLite encryption uses AES-256 page-level encryption (e.g., `SQLitePCLRaw.bundle_e_sqlcipher` or an approved .NET SQLite encryption bundle) with a user-supplied passphrase/key-derivation (PBKDF2/Argon2).
  - Keys are **never** stored in plaintext in `appsettings.json` or `system.sqlite`; they reside in memory for the unlocked session or OS keychain (`safeStorage` in Electron main) if the user opts into auto-unlock.
- **Backup ZIP Encryption (Optional):**
  - Backup `.zip` packages support optional AES-256 encryption when configured in `BackupConfig.EncryptBackups` or requested during manual backup.
  - JSON `ExportPackage` continues to strip `SensitiveColumns` (`PasswordHash`, `Password`, `Secret`, `SecretKey`), matching `DatabaseExportService`.

---

## 4. Protected Audit Records (Tamper-Evident)

- **`GlobalAuditLog` (`system.sqlite`) & `FYAuditLog` (`FY_*.sqlite`):**
  - Append-only: application DB layer **never** issues `UPDATE` or `DELETE` on audit tables.
  - **Hash Chaining:** Each row stores `PrevHash` (the `EntryHash` of the preceding row) and `EntryHash = SHA256(PrevHash | EventUid | UserId | Action | EntityType | EntityId | DetailsJson | CreatedAtUtc)`.
  - `DatabaseIntegrityChecker` verifies the hash chain; any manual SQLite tampering breaks the chain and surfaces an integrity alert.

---

## 5. Soft Deletion vs. Permanent Deletion Policies

| Record Category | Soft Delete (`IsDeleted = 1`) | Permanent Delete (`DELETE`) |
| :--- | :--- | :--- |
| **Posted Vouchers, Member Bills, Receipts, Debit/Credit Notes** | **Disallowed** (use **Receipt Reversal**, **Credit/Debit Note**, or **Contra/JV** to preserve accounting trail) | **Strictly Prohibited** |
| **Draft / Unposted Entries** | Allowed | Allowed only before posting, logged in Audit Log |
| **Members (`SocMember`), Accounts (`SocAccount`), Vendors** | Allowed (`IsActive = 0` / `IsDeleted = 1`) | **Blocked** if referenced in any FY transaction; allowed only if zero references exist |
| **Audit Logs (`GlobalAuditLog`, `FYAuditLog`)** | **Prohibited** | **Prohibited** |
