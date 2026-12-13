# Data Preservation Plan — HENU ERP (`jeevika_erp_v2`)

> **Objective:** Guarantee zero data loss, zero silent accounting changes, and full backward compatibility while transitioning from a single PostgreSQL-centric database to the 3-tier local-first SQLite architecture (`System DB + Society DB + FY DB`).

---

## 1. Components That Must Remain Untouched

To protect existing accounting accuracy and working features:
1. **Accounting & Financial-Year Business Logic:**
   - Voucher double-entry validation, GST/TDS calculations, interest calculations, rounding rules, and voucher numbering (`TxNumberConfig`) in `MemberBillController`, `MemberReceiptController`, `VoucherController`, `PaymentEntryController`, `ContraEntryController`, `AdditionalReportsController`, and `UtilityController` (`New Year C/f`, `Last Year B/f`, `Rebuild`, `Check Difference`).
2. **Electron Security & Process Ownership Invariants:**
   - `Desktop/src/preload/preload.js` (`contextIsolation: true`, `nodeIntegration: false`, zero Node primitives leaked).
   - `Desktop/src/main/backend-manager.js` (`BackendManager` strict PID ownership — never kill externally started processes).
   - `Desktop/src/main/navigation-guard.js` (navigation restrictions).
3. **Existing Database Abstractions & Verification Suites:**
   - `IDbConnectionFactory`, `SqliteConnectionFactory`, `PostgresConnectionFactory`, `MigrationRunner`, `DatabaseIntegrityChecker`, `DatabaseExportService`, `DatabaseImportService`, `UniversalDataMergeService`, and all 6 CLI `--verify-*` suites must remain functional and non-breaking.
4. **Existing PostgreSQL Production Path:**
   - `DbHelper.Initialize()` with `DatabaseProvider = "PostgreSQL"` and `Database/Web/` schemas/migrations must continue to work for web/cloud deployments without breaking existing `jeevika_db_v2` databases.

---

## 2. Components That Must Be Extended (Non-Destructively)

1. **`Backend/DbHelper.cs` & Connection Resolution:**
   - Migrate the 293 `DbHelper.GetConn()` (`NpgsqlConnection`) call sites to a context-aware `DbConnection` abstraction (`System` vs `Society` vs `Financial Year` scope) without breaking PostgreSQL mode.
   - Replace hardcoded `jeevika_erp.` table prefixes and PostgreSQL-only SQL (`SERIAL`, `TIMESTAMPTZ`, `ON CONFLICT`, `LIMIT 1`, `ILIKE`) with provider-safe SQL or dialect helpers.
2. **`Backend/Database/DatabaseInitializer.cs` & `SqliteConnectionFactory.cs`:**
   - Extend from single-file `Database/jeevika_local.db` to multi-database routing:
     - `_Global` System DB (`SoftUser`, `SocietyRegistry`, `SystemSettings`, `AuditLog`).
     - Per-Society Permanent DB (`SocietyInfo`, `SocMember`, `SocCommittee`, `SocStaff`, statutory permanent registers).
     - Per-FY Transaction DB (`Master` year state, `Transaction` vouchers/bills/receipts, `Billing_And_Interest`, `Statutory_FY`, `Communication`, `Utilities_Config`).
3. **`Backend/Database/Migrations/MigrationRunner.cs`:**
   - Add pre-migration automatic backup before applying pending migrations.
   - Add checksum verification for already-applied migrations (detecting tampered/drifted scripts).
   - Add missing tables (`SocConfig`, `report_definitions`, `FixedAssetDepreciation`, communication tables) via new versioned migrations (`V3__...`) — never editing `V1` or `V2`.
4. **`Desktop/src/main/ipc/ipc-handlers.js` & `Desktop/src/preload/preload.js`:**
   - Add strictly whitelisted IPC channels for native folder selection (`dialog.showOpenDialog`) for user-selectable root storage, and safe ZIP export/import triggers—never exposing raw `fs` or SQLite handles to the renderer.
5. **`modules/settings/`:**
   - Add a dedicated `Settings → Database` module while preserving `modules/settings/henu-db-universal/` as the JSON/universal merge engine.

---

## 3. Non-Destructive Preservation Rules During Implementation

1. **Additive-Only Schema Changes:** Never `DROP TABLE`, `DROP COLUMN`, or `TRUNCATE` existing user tables. All schema additions use new `V{N}__*.sql` migrations.
2. **Pre-Operation Snapshot Rule:** Any migration, restore, or PostgreSQL-to-SQLite split must automatically create a timestamped ZIP/file backup of the target database first.
3. **Read-Before-Write Verification:** Before switching a society to the 3-tier SQLite folder structure, provide a non-destructive import/migration path from existing `jeevika_db_v2` (PostgreSQL) or `jeevika_local.db` (single SQLite) using `ExportPackage` + row-count & Trial Balance verification (`Check Difference`).
4. **No Hardcoded Fallback Passwords:** Remove or gate plaintext password fallback lists in `DbHelper.ResolveWorkingConnectionString()` behind explicit dev-only flags.
5. **Cross-Platform Path Safety:** Resolve `AppData` / `userData` / user-selected root paths via `path.join` (Node) and `Path.Combine` (.NET), and avoid `.exe` assumptions on macOS/Linux.
