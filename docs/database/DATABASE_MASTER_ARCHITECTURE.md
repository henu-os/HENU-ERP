# Database Master Architecture — HENU ERP (`jeevika_erp_v2`)

> **Status:** Architectural Blueprint (Prompt 2) — No implementation code yet.  
> **Foundation:** Extends existing `Backend/Database/` (`IDbConnectionFactory`, `SqliteConnectionFactory`, `MigrationRunner`, `DatabaseIntegrityChecker`, `DatabaseExportService`) and preserves PostgreSQL compatibility (`PostgresConnectionFactory`).

---

## 1. Architectural Overview

HENU ERP uses a **3-Tier Local-First SQLite Architecture** for desktop EXE deployments (Windows, macOS, Linux), supporting **100–500 societies** with zero arbitrary business-record limits:

1. **System Database (`_Global/Database/system.sqlite`):** One per installation root. Stores users, roles, permissions, global settings, society registry, database registry, global audit records, backup configuration, and system migration history.
2. **Society Database (`Societies/<SocietyCode>/Database/society.sqlite`):** One per housing society. Stores permanent society profile, members/properties, committee, staff, permanent statutory registers (I-Register, J-Register, Share, Nomination, Property), and society-level configuration.
3. **Financial-Year Database (`Societies/<SocietyCode>/FY_<YYYY_YY>/Database/FY_<YYYY_YY>.sqlite`):** One per financial year per society. Stores all year-specific masters, opening balances, member billing, receipts, accounting vouchers, bank reconciliation, fixed deposits, purchase orders, billing/interest rules, year-bound statutory registers, communication logs, and utilities config.

> **Strict Anti-Bloat Rule:** Do **not** create separate `.sqlite` files per module or submodule. All modules within a tier share that tier's single SQLite file. Read-only modules (`dashboard`, `account-reports`, `member-reports`, `additional-reports`) and pure calculator tools have **zero** database storage.

---

## 2. Routing & Connection Architecture (Extending Existing `Backend/Database/`)

Rather than replacing `IDbConnectionFactory` or `DbHelper`, the existing abstraction is extended with a **Scoped Connection Resolver**:

```text
Electron Renderer (HTML/JS)
   │  HTTPS/HTTP localhost:5002 (JWT + Active SocietyId + Active FYId)
   ▼
ASP.NET Core Controllers (Backend/Controllers/*.cs)
   │  Requests scoped connection: System | Society(societyId) | FinancialYear(societyId, fyId)
   ▼
DatabaseContextResolver (extends DbHelper / DatabaseInitializer)
   ├── Provider == "PostgreSQL" ──► PostgresConnectionFactory (single DB, schema jeevika_erp)
   └── Provider == "SQLite"     ──► Scoped SqliteConnectionFactory Pool
                                      ├── System        ──► <Root>/_Global/Database/system.sqlite
                                      ├── Society(id)   ──► <Root>/Societies/<Code>/Database/society.sqlite
                                      └── FY(id, fyId)  ──► <Root>/Societies/<Code>/FY_<YYYY_YY>/Database/FY_<YYYY_YY>.sqlite
```

### Cross-Tier Queries (e.g., Year-End Carry-Forward, Reports)
- SQLite allows `ATTACH DATABASE` on a single connection when needed (e.g., attaching `society.sqlite` + `FY_2025_26.sqlite` + `FY_2026_27.sqlite` during `New Year C/f`).
- **Connection Attachment Cap:** Never attach all 500 societies at once. At most **3–4 databases** (`system`, active `society`, active `fy`, and optionally previous/next `fy`) are attached per operation, staying well within SQLite's default 10-DB attach limit.

---

## 3. Electron IPC & Process Boundary

- **Renderer Isolation:** The Electron renderer (`Desktop/src/preload/preload.js`) **never** accesses `fs`, `path`, or `.sqlite` files directly.
- **IPC Role (`Desktop/src/main/ipc/ipc-handlers.js`):** Handles only OS-native dialogs (e.g., selecting root storage folder, picking backup `.zip` save/open paths) and forwards validated paths to the ASP.NET Core backend over `localhost:5002`.
- **Backend Ownership:** The ASP.NET Core backend (`Backend/`) owns all SQLite connections, migrations, integrity checks, ZIP packaging, and encryption.

---

## 4. Compatibility With Existing Components

| Existing Component | Role in Blueprint |
| :--- | :--- |
| `SqliteConnectionFactory` | Reused for each tier's `.sqlite` path; enforces `PRAGMA foreign_keys = ON` and `WAL`. |
| `MigrationRunner` | Reused with tier-tagged migration folders (`System/`, `Society/`, `FY/`). |
| `DatabaseIntegrityChecker` | Extended to validate each tier's required tables + cross-DB logical references. |
| `DatabaseExportService` / `ImportService` | Preserved for JSON interchange (`ExportPackage` v1.0.0+) and wrapped inside `.zip` packages. |
| `PostgresConnectionFactory` | Preserved untouched for web/cloud deployments. |
