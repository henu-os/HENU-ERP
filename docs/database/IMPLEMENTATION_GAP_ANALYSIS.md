# Implementation Gap Analysis — HENU ERP (`jeevika_erp_v2`)

> **Scope:** Compares the verified current codebase against the Master Execution Rules and the 3-tier local-first database architecture (`System DB + Society DB + FY DB`).

---

## 1. Feature Status Matrix

| Feature | Status | Evidence in Codebase |
| :--- | :--- | :--- |
| **SQLite Driver & Connection Factory** | **Implemented** | `Microsoft.Data.Sqlite` 8.0.8 in `Backend/JeevikaERP.csproj`; `SqliteConnectionFactory` enables `PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;`. |
| **PostgreSQL Driver & Connection Factory** | **Implemented** | `Npgsql` 8.0.5; `PostgresConnectionFactory` + `DbHelper.GetConn()`. |
| **Versioned Migration Runner (SQLite)** | **Implemented** | `Backend/Database/Migrations/MigrationRunner.cs` with `schema_migrations` and SHA256 checksums. |
| **JSON Export / Import / Universal Merge** | **Implemented** | `DatabaseExportService`, `DatabaseImportService`, `UniversalDataMergeService`, `DataTransferController`, `modules/settings/henu-db-universal/`. |
| **Database Integrity Verification** | **Implemented (CLI)** | `DatabaseIntegrityChecker` + 6 CLI `--verify-*` suites in `Program.cs`. |
| **Provider Switching (SQLite vs PostgreSQL)** | **Partially Implemented** | `DatabaseInitializer` supports `"SQLite"`, but `appsettings.json` lacks `DatabaseProvider`/`Sqlite`, and **293** controller call sites use `DbHelper.GetConn()` (`NpgsqlConnection`) vs **12** using `DbHelper.GetDbConnection()`. |
| **Audit Logging** | **Partially Implemented** | `AuditLog` table exists in `V1__canonical_sqlite_schema.sql`, but only 2 controllers reference it; `modules/admin/audit-log/` is a static UI stub; no tamper protection. |
| **User Management & Role Permissions** | **Partially Implemented** | `SoftUser` + JWT + BCrypt work in `AuthController.cs` (PostgreSQL-only), but `modules/admin/user-management/` and `role-permissions/` are UI stubs. |
| **3-Tier Database Topology (System + Society + FY)** | **Documented / Missing** | `docs/database-design-audit/phase-3` & `phase-4` discuss folder architecture, but code uses a single monolithic DB (`jeevika_db_v2` or `jeevika_local.db`). |
| **User-Selectable Root Storage Location** | **Missing** | No Electron `dialog.showOpenDialog` IPC handler, no root path persistence, and `Backend/Program.cs` uses relative `..` path fallbacks. |
| **ZIP Backup & Migration Packages** | **Missing** | Only raw JSON `ExportPackage` exists; no `.zip` packaging, selective restore of ZIPs, or attachments bundling. |
| **Scheduled Automatic & Unlimited Manual Backups** | **Missing** | No background backup scheduler, retention policy, or backup history catalog. |
| **Optional Encryption (Authorized Users)** | **Missing** | `DatabaseExportService` only strips `PasswordHash`; no SQLite/ZIP encryption (e.g., SQLCipher or AES-256 ZIP/payload encryption). |
| **Dedicated `Settings → Database` Module** | **Missing** | Only `modules/settings/henu-db-universal/` exists for JSON export/merge. |
| **Cross-Platform Packaging (macOS & Linux)** | **Missing** | `Desktop/package.json` builds Windows NSIS only; `Desktop/src/shared/configuration.js` hardcodes `JeevikaERP.exe` and `icon.ico`. |

---

## 2. Duplicated Features Identified

1. **Schema Definitions in Multiple Places:**
   - `Database/schema.sql` & `Database/seed.sql` (root) duplicate `Database/Web/schema/schema.sql` & `Database/Web/seeds/seed.sql`.
   - `DbHelper.EnsureDatabaseCreated()` (lines 164–541) embeds hardcoded `CREATE TABLE IF NOT EXISTS` and `ALTER TABLE` statements directly in C#, duplicating/diverging from `Database/Web/migrations/V1__canonical_postgres_schema.sql`.
   - `UtilityController.EnsureConfigTable()` creates `SocConfig` inline instead of using a migration.
2. **Database Connection Entry Points:**
   - `DbHelper.GetConn()` (`NpgsqlConnection`) vs `DbHelper.GetDbConnection()` (`DbConnection` via `IDbConnectionFactory`).
3. **Settings / DB Management UI:**
   - `modules/settings/henu-db-universal/` handles export/import while `modules/admin/system-settings/` is a separate stub.

---

## 3. Module Dependency Map

```text
Electron Main (main.js, backend-manager.js, ipc-handlers.js)
  └── spawns ASP.NET Core Backend (Program.cs)
        └── DbHelper.Initialize(config)
              ├── [PostgreSQL] PostgresConnectionFactory + EnsureDatabaseCreated()
              └── [SQLite]     DatabaseInitializer
                                 ├── SqliteConnectionFactory
                                 ├── MigrationRunner (V1, V2)
                                 └── DatabaseIntegrityChecker
        └── Controllers (36+ files)
              ├── AuthController ──► SoftUser (currently Npgsql-only)
              ├── SocietyController / FinancialYearController ──► Society & FY context
              ├── Master / Transaction / Statutory / Communication Controllers
              │     └── depend on active SocietyId + FYId
              ├── UtilityController (New Year C/f, Rebuild, Check Difference)
              │     └── reads/writes across FY boundaries
              └── DataTransferController ──► ExportService / ImportService / MergeService
```

---

## 4. Recommended Non-Destructive Resolution Before Prompt 2

1. **Confirm SQLite 3-Tier Routing Design:** In Prompt 2, design a `DatabaseContextResolver` (or `MultiDbConnectionFactory`) that routes:
   - Auth/Registry/Users/Audit → `_Global/system.db`
   - Society/Members/Permanent Statutory → `Societies/<Society>/society.db`
   - FY Masters/Transactions/Billing/Communication → `Societies/<Society>/FY_<YYYY-YY>/fy.db`
   while keeping `DbHelper.GetDbConnection()` backward-compatible for PostgreSQL mode.
2. **Merge Submodules into Logical Tables Inside the 3 DBs:** Do **not** create separate `.db` files per UI submodule (avoiding 100+ SQLite files per FY). Use the lean merged groupings defined in `Local_Database_Structure.md`.
3. **Incremental Controller Migration:** Refactor `DbHelper.GetConn()` call sites controller-by-controller to `DbHelper.GetDbConnection(scope)` with automated regression tests (`--verify-db`, `--verify-financial-year`, accounting balance checks) after each batch.
