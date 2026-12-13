# Existing Database Inventory — HENU ERP (`jeevika_erp_v2`)

> **Purpose:** Complete inventory of all existing database classes, interfaces, controllers, SQL schemas, migrations, and frontend data modules verified in the repository.

---

## 1. Backend Database Layer (`Backend/Database/` & `Backend/DbHelper.cs`)

| Component | File Path | Class / Interface / Key Methods | Notes |
| :--- | :--- | :--- | :--- |
| Legacy/Primary DB Helper | `Backend/DbHelper.cs` | `DbHelper`: `Initialize()`, `EnsureDatabaseCreated()`, `GetConn()`, `GetDbConnection()`, `Execute()`, `TestConnection()`, `EnsureDefaultAdmin()` | `GetConn()` returns `NpgsqlConnection` directly (293 call sites). `GetDbConnection()` uses `ConnectionFactory` (12 call sites). |
| Startup Orchestrator | `Backend/Database/DatabaseInitializer.cs` | `DatabaseInitializer.Initialize(IConfiguration)` | Runs `MigrationRunner` + `DatabaseIntegrityChecker` **only** when `DatabaseProvider == "SQLite"`. |
| Provider Abstractions | `Backend/Database/Abstractions/IDatabaseProvider.cs` | `IDatabaseProvider` | Provider metadata abstraction. |
| Connection Factory Interface | `Backend/Database/Abstractions/IDbConnectionFactory.cs` | `IDbConnectionFactory`: `ProviderName`, `CreateConnection()`, `CreateOpenConnection()` | Implemented by SQLite and PostgreSQL factories. |
| SQLite Factory | `Backend/Database/Local/SqliteConnectionFactory.cs` | `SqliteConnectionFactory`: `CreateConnection()`, `CreateOpenConnection()`, `CreateOpenSqliteConnection()` | Sets `PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;` on open. Auto-creates parent directory. |
| PostgreSQL Factory | `Backend/Database/Web/PostgresConnectionFactory.cs` | `PostgresConnectionFactory`: `CreateConnection()`, `CreateOpenConnection()`, `CreateOpenNpgsqlConnection()` | Wraps `NpgsqlConnection`. |
| Migration Engine | `Backend/Database/Migrations/MigrationRunner.cs` | `MigrationRunner`: `Execute()`, `EnsureMigrationTable()`, `GetAppliedMigrations()`, `DiscoverMigrations()` | Parses `V{version}__{name}.sql`, computes SHA256, tracks in `schema_migrations`. |
| Integrity Checker | `Backend/Database/Integrity/DatabaseIntegrityChecker.cs` | `DatabaseIntegrityChecker`: `RunAllChecks()`, `CheckSqlitePragmas()`, `CheckRequiredTables()`, `CheckOrphanRecords()`, `CheckSocietyFYScoping()` | Checks 30 `RequiredTables` and FK/orphan invariants. |
| JSON Export Engine | `Backend/Database/ExportImport/DatabaseExportService.cs` | `DatabaseExportService`: `GenerateExport()`, `ComputeCanonicalChecksum()`, `ComputeSha256()` | Exports 21+ tables to `ExportPackage` JSON with Society/FY scoping; strips `SensitiveColumns`. |
| JSON Import Engine | `Backend/Database/ExportImport/DatabaseImportService.cs` | `DatabaseImportService`: `NormalizePackage()`, `ValidatePackage()`, `ImportPackage()` | Validates `FormatVersion == "1.0.0"` and SHA256 checksum. |
| Universal Merge Engine | `Backend/Database/ExportImport/UniversalDataMergeService.cs` | `UniversalDataMergeService` | Previews conflicts and executes atomic merge (`DataTransferController`). |
| Export Models | `Backend/Database/ExportImport/ExportPackage.cs` | `ExportPackage`, `ExportRequest`, `MergeReport`, `ImportValidationResult` | DTOs for JSON interchange. |
| Sync Engine | `Backend/Database/Synchronization/SynchronizationService.cs`, `SyncModels.cs` | `SynchronizationService` | Tracks `SyncBatch`, `SyncChangeLog`, `SyncAuditLog`. |
| Verification Suites | `Backend/Database/Integrity/*VerificationSuite.cs` | `DatabaseVerificationSuite`, `ExportImportVerificationSuite`, `UniversalMergeVerificationSuite`, `FinancialYearVerificationSuite`, `SynchronizationVerificationSuite`, `ProductionDatabaseVerificationSuite` | Invoked via `Program.cs` CLI flags (`--verify-*`). |

---

## 2. Database Controllers (`Backend/Controllers/`)

| Controller | File Path | DB Connection Method Used |
| :--- | :--- | :--- |
| `FinancialYearController` | `Backend/Controllers/FinancialYearController.cs` | `DbHelper.GetDbConnection()` (provider-agnostic) |
| `DataTransferController` | `Backend/Controllers/DataTransferController.cs` | `DbHelper.GetDbConnection()` (provider-agnostic) |
| `UtilityController` | `Backend/Controllers/UtilityController.cs` | `DbHelper.GetDbConnection()` (partial; `EnsureConfigTable` uses PostgreSQL DDL) |
| `SynchronizationController` | `Backend/Controllers/SynchronizationController.cs` | `DbHelper.GetDbConnection()` |
| `AuthController` | `Backend/Controllers/AuthController.cs` | `DbHelper.GetConn()` (**PostgreSQL-only**, `jeevika_erp.SoftUser`) |
| `SocietyController`, `MemberController`, `AccountController`, `GroupController`, `VoucherController`, `MemberBillController`, `MemberReceiptController`, `BankRecoController`, `StatutoryController`, `CommunicationController`, `ReportController`, `MemberReportController`, `AdditionalReportsController`, `MultiReportController`, etc. (32+ controllers) | `Backend/Controllers/*.cs` | `DbHelper.GetConn()` (**PostgreSQL-only** — 293 total call sites) |

---

## 3. SQL Schemas, Migrations & Seeds (`Database/`)

| Asset | File Path | Tables / Contents |
| :--- | :--- | :--- |
| SQLite Migration V1 | `Database/Local/migrations/V1__canonical_sqlite_schema.sql` | 30 tables: `schema_migrations`, `SoftUser`, `SocietyInfo`, `FinancialYear`, `TxNumberConfig`, `SocGroup`, `SocAccount`, `SocMember`, `SocVendor`, `SocStaff`, `SocCommittee`, `SocBillType`, `SocBillingMatrix`, `SocBillingSetting`, `SocOpeningBankReco`, `SocVoucherHeader`, `SocVoucherDetail`, `SocMemberBill`, `SocMemberBillItem`, `SocMemberNote`, `SocOpeningBalance`, `SocFixedDeposit`, `SocMemberTransfer`, `SocMemberLien`, `SocMemberTenant`, `SocMemberNominee`, `SocMemberBillOverride`, `SocBillTypeHead`, `SocBillTypeNote`, `AuditLog`. |
| SQLite Migration V2 | `Database/Local/migrations/V2__sync_foundation.sql` | 3 sync tables: `SyncBatch`, `SyncChangeLog`, `SyncAuditLog`. |
| SQLite Schema & Seed | `Database/Local/schema/sqlite_schema.sql`, `Database/Local/seeds/sqlite_seed.sql` | Standalone SQLite schema and seed data. |
| Postgres Migrations | `Database/Web/migrations/V1__canonical_postgres_schema.sql`, `V2__sync_foundation.sql` | Canonical PostgreSQL schema (`jeevika_erp` schema) and sync tables. |
| Postgres Schema & Seed | `Database/Web/schema/schema.sql`, `Database/Web/seeds/seed.sql` (also root `Database/schema.sql`, `Database/seed.sql`) | Executed by `DbHelper.EnsureDatabaseCreated()` when `jeevika_erp` schema does not exist. |

---

## 4. Frontend & Electron Database Surface

| Component | File Path | Purpose |
| :--- | :--- | :--- |
| Universal DB UI | `modules/settings/henu-db-universal/henu-db-universal.html`, `henu-db-universal.js` | Society/FY-scoped JSON export, validation, conflict preview, and merge UI calling `/api/data-transfer/*`. |
| Admin UI Stubs | `modules/admin/user-management/*`, `role-permissions/*`, `system-settings/*`, `audit-log/*` | Static HTML + 20-line JS toast/filter stubs (no backend persistence yet). |
| Electron Main & IPC | `Desktop/src/main/main.js`, `Desktop/src/main/ipc/ipc-handlers.js`, `Desktop/src/preload/preload.js` | Exposes `window.jeevikaDesktop` (window controls, backend status, app info only). |
