# HENU ERP — Database Security Guide

## 1. Electron Renderer & IPC Isolation
- `Desktop/src/preload/preload.js` enforces `contextIsolation: true` and `nodeIntegration: false`.
- The renderer has zero access to `fs`, `path`, `sqlite3`, or connection strings.
- Native OS folder/file dialogs (`selectFolder`, `selectPackageFile`) are exposed strictly via whitelisted IPC (`Desktop/src/main/ipc/ipc-handlers.js`).

## 2. Path & Archive Safety
- `DatabasePathResolver.ResolveFullPath()` blocks `..` directory traversal (`UnauthorizedAccessException`).
- `RestoreEngine.SafeExtractZip()` validates every ZIP entry's resolved destination against the staging root to block ZIP-slip attacks.

## 3. Audit Protection & Secret Redaction
- `AuditLogService` writes append-only records to `GlobalAuditLog` with a SHA-256 hash chain (`PrevHash` → `EntryHash`). `VerifyAuditChain()` detects any direct SQLite modification.
- `SensitiveDataRedactor` strips passwords, tokens, passphrases, and keys from both JSON and key-value operational logs (`System/Logs/{Category}/`).

## 4. Optional Encryption & Honest Verification
- `EncryptionService` uses PBKDF2-SHA256 (100,000 iterations) for key/recovery-key verification (never storing plaintext passwords) and AES-256-GCM (`HENUENC1`) for encrypted backup packages.
- `VerifyDatabaseEncryptionStatus()` inspects the actual 16-byte SQLite header on disk. Because the bundled driver is standard `e_sqlite3` (unencrypted), it **honestly** reports `IsDatabaseFileEncrypted = false` for `.sqlite` files rather than making false encryption claims.
