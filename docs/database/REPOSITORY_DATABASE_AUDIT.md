# Repository Database Audit — HENU ERP (`jeevika_erp_v2`)

> **Audit Basis:** Verified directly against source files, schemas, migrations, Electron host scripts, and test/verification suites in `d:\jeevika_erp_v2`. No documentation claims were assumed without source verification.

---

## 1. Executive Summary

HENU ERP v2 is a hybrid web/desktop application consisting of:
- **Frontend:** Vanilla HTML/JS/CSS modules under `modules/` (12 module groups, 100+ screens), served via `workspace.html`, `login.html`, and `setup.html`.
- **Backend:** ASP.NET Core 8.0 (`Backend/JeevikaERP.csproj`) exposing REST controllers (`Backend/Controllers/*.cs`) and SignalR (`Backend/Hubs/CommunicationHub.cs`), listening on `http://*:5002`.
- **Desktop Host:** Electron (`Desktop/package.json`, `Desktop/src/main/main.js`) that spawns `Backend/publish_selfcontained/JeevikaERP.exe` (or `dotnet run`) via `BackendManager` (`Desktop/src/main/backend-manager.js`) with a strictly isolated `contextBridge` preload (`Desktop/src/preload/preload.js`).

### Critical Architectural Finding
While a clean **SQLite + PostgreSQL abstraction layer** (`IDbConnectionFactory`, `SqliteConnectionFactory`, `PostgresConnectionFactory`, `DatabaseInitializer`, `MigrationRunner`, `DatabaseIntegrityChecker`, `DatabaseExportService`, `DatabaseImportService`) **exists in `Backend/Database/` and passes CLI verification flags**, the **live runtime application is still ~96% hardcoded to PostgreSQL**:
- `Backend/appsettings.json` has no `DatabaseProvider` key (defaults to `"PostgreSQL"`) and no `ConnectionStrings:Sqlite`.
- Across `Backend/Controllers/*.cs` and `Backend/Services/*.cs`, there are **293 calls to `DbHelper.GetConn()`** (which returns `NpgsqlConnection` directly) versus only **12 calls to `DbHelper.GetDbConnection()`**.
- `DbHelper.EnsureDefaultAdmin()`, `DbHelper.EnsureDatabaseCreated()`, and `AuthController.Login()` directly query `NpgsqlConnection` with `jeevika_erp.` schema prefixes and PostgreSQL-specific syntax (`SERIAL`, `TIMESTAMPTZ`, `ON CONFLICT`, `LIMIT 1`).
- **Multi-DB topology (1 System DB + 1 Society DB per society + 1 FY DB per financial year) does NOT exist yet:** All societies and financial years currently share a single monolithic database (`jeevika_db_v2` in PostgreSQL or `Database/jeevika_local.db` in SQLite).

---

## 2. Architecture Inspection

### 2.1 Root & Packaging Structure
- **Root:** `Backend/` (.NET 8 API), `Database/` (SQL schemas, migrations, seeds), `Desktop/` (Electron wrapper + `electron-builder`), `modules/` (frontend UI), `docs/` (prior stage/phase reports), `Relese2026/` (installer output).
- **Desktop Packaging (`Desktop/package.json`):** Configured with `electron` `^44.4.3` and `electron-builder` `^26.15.3`, targeting **Windows NSIS x64 only** (`"dist": "electron-builder --win"`, `artifactName: "20261205_henuerp_setup_v05.exe"`). No macOS (`dmg`/`mas`) or Linux (`AppImage`/`deb`) build targets are configured.

### 2.2 Electron Main, Preload & IPC
- **`Desktop/src/main/main.js`:** Logs startup to `%APPDATA%/HENU ERP/startup.log`, loads `Desktop/src/shared/configuration.js`, registers IPC handlers, and calls `initializeApp(config)`.
- **`Desktop/src/main/backend-manager.js` (`BackendManager`):** Spawns `JeevikaERP.exe` (with `JEEVIKA_WEB_ROOT` env var) and tracks ownership (`isOwnedByElectron`, `processPid`). On exit, uses `taskkill /pid <pid> /T /F` on `win32` and `SIGTERM` on POSIX.
- **`Desktop/src/main/ipc/ipc-handlers.js` & `Desktop/src/preload/preload.js`:** Exposes only `window.jeevikaDesktop` (`getAppInfo`, `getBackendStatus`, `minimizeWindow`, `maximizeWindow`, `closeWindow`). **Zero** filesystem dialog, root-folder picker, backup/restore, or database IPC channels exist.
- **`Desktop/src/shared/configuration.js` (`DesktopConfig`):** Hardcodes `JeevikaERP.exe` (`.exe` extension) when checking packaged backend (`hasPackagedBackend` and `this.backendExe = path.join(this.backendDir, 'JeevikaERP.exe')`).

### 2.3 Database Initialization & Provider Switching
- **`Backend/Program.cs`:** Calls `DbHelper.Initialize(builder.Configuration)` on startup. Also supports 6 CLI verification flags (`--verify-db`, `--verify-export-import`, `--verify-sync`, `--verify-import-merge`, `--verify-financial-year`, `--verify-production-db`).
- **`Backend/DbHelper.cs`:**
  - `DbHelper.Initialize(IConfiguration)`: Checks `config["DatabaseProvider"] ?? "PostgreSQL"`. If `"SQLite"`, delegates to `DatabaseInitializer.Initialize(config)`. Otherwise initializes `PostgresConnectionFactory` and runs `EnsureDatabaseCreated()`, which creates `jeevika_erp` tables and seeds `report_definitions` via raw `NpgsqlCommand`.
  - `DbHelper.GetConn()`: Hardcoded `NpgsqlConnection` (used 293 times).
  - `DbHelper.GetDbConnection()`: Returns `ConnectionFactory?.CreateOpenConnection() ?? GetConn()` (used 12 times, e.g., `FinancialYearController`, `UtilityController`, `DataTransferController`).

### 2.4 Authentication, Permissions & Audit Logging
- **`Backend/Controllers/AuthController.cs`:** Issues JWT Bearer tokens (`BCrypt.Net.BCrypt.Verify` against `jeevika_erp.SoftUser` via `DbHelper.GetConn()`).
- **`modules/admin/`:** `user-management.js`, `role-permissions.js`, `system-settings.js`, and `audit-log.js` are **UI-only stubs** (e.g., 20-line scripts calling `showToast(...)` and filtering static HTML rows); they are not wired to backend endpoints.
- **Audit Logging:** `AuditLog` table exists in `V1__canonical_sqlite_schema.sql` and `DatabaseIntegrityChecker.RequiredTables`, but `AuditLog` is only referenced in 2 controllers (`SocietyController.cs`, `MemberReportController.cs`), with no centralized audit service or tamper-protection.

### 2.5 Settings & Import/Export
- **`modules/settings/henu-db-universal/`:** Provides UI for Financial-Year-Aware JSON export/import/merge (`DataTransferController` → `DatabaseExportService`, `DatabaseImportService`, `UniversalDataMergeService`).
- **Missing Settings → Database UI:** No `Settings → Database` module exists for root storage selection, multi-DB management, scheduled/manual ZIP backups, selective restore, or encryption.

---

## 3. Existing Automated Tests & Verification Suites

| Suite / Script | Location | Scope & Status |
| :--- | :--- | :--- |
| CLI DB Verification | `Backend/Database/Integrity/DatabaseVerificationSuite.cs` (`--verify-db`) | Tests SQLite migrations, pragmas, required tables, orphan checks on a temp `.db`. |
| Export/Import Suite | `Backend/Database/Integrity/ExportImportVerificationSuite.cs` (`--verify-export-import`) | Tests JSON `ExportPackage` export, checksum, and import. |
| Universal Merge Suite | `Backend/Database/Integrity/UniversalMergeVerificationSuite.cs` (`--verify-import-merge`) | Tests conflict preview and atomic merge. |
| FY Verification Suite | `Backend/Database/Integrity/FinancialYearVerificationSuite.cs` (`--verify-financial-year`) | Tests FY-scoped export/import. |
| Sync Verification Suite | `Backend/Database/Integrity/SynchronizationVerificationSuite.cs` (`--verify-sync`) | Tests `SyncBatch`/`SyncChangeLog`/`SyncAuditLog`. |
| Production DB Suite | `Backend/Database/Integrity/ProductionDatabaseVerificationSuite.cs` (`--verify-production-db`) | Checks live configured DB connectivity & tables. |
| Electron Verification | `Desktop/scripts/verify-electron.js` (`npm test`) | Verifies Electron security invariants (`contextIsolation: true`, `nodeIntegration: false`, `BackendManager` ownership). |
| E2E / PowerShell Scripts | `Desktop/scripts/test-e2e-scenarios.js`, `Backend/*.ps1`, `verify_*.ps1` | API/UI smoke tests against running backend. |

---

## 4. Key Risk Summary

1. **Data-Loss Risks:**
   - Single monolithic DB file/instance means corruption or failed migration affects all societies and all financial years simultaneously.
   - `DbHelper.ResolveWorkingConnectionString()` tries hardcoded fallback passwords (`postgres`, `admin`, `root`, `1234`, `henuos`) in plaintext.
   - `DatabaseExportService` builds SQL `IN (...)` clauses by string interpolation (`SocietyId = {request.SocietyId.Value}`) and excludes `PasswordHash`, but there is no automated pre-migration or pre-restore ZIP backup.
   - `UtilityController.EnsureConfigTable()` and `DbHelper.EnsureDatabaseCreated()` run DDL (`CREATE TABLE IF NOT EXISTS ...` with PostgreSQL `SERIAL` syntax) silently swallowing exceptions (`catch { }`).
2. **Cross-Platform Compatibility Issues:**
   - `Desktop/src/shared/configuration.js` hardcodes `JeevikaERP.exe` and `icon.ico`; macOS/Linux binaries do not have `.exe`.
   - `Desktop/package.json` only configures `win` (`nsis`).
   - `Backend/Program.cs` uses `Path.Combine(baseDir, "..", "..", "..", "..")` heuristics when `JEEVIKA_WEB_ROOT` is not set.
3. **Migration Risks:**
   - `MigrationRunner` only runs for SQLite (`DatabaseInitializer.Initialize`); PostgreSQL relies on `DbHelper.EnsureDatabaseCreated()` ad-hoc DDL rather than `MigrationRunner`.
   - `MigrationRunner` does not re-verify checksums of already-applied migrations or create a backup before applying new migrations.
   - Several runtime-created tables (`SocConfig`, `report_definitions`, `FixedAssetDepreciation`, communication tables) are missing from `V1__canonical_sqlite_schema.sql`.
