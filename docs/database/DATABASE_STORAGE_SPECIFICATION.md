# Database Storage Specification — HENU ERP (`jeevika_erp_v2`)

> **Status:** Architectural Blueprint (Prompt 2)

---

## 1. User-Selectable Root Storage Location

- On first launch (or via `Settings → Database`), the user chooses any writable local directory as the **ERP Data Root** (e.g., `D:\HENU_ERP_Data` on Windows, `~/Documents/HENU_ERP_Data` on macOS/Linux).
- Default fallback if not yet chosen:
  - Windows: `%LOCALAPPDATA%\HENU_ERP\Data`
  - macOS: `~/Library/Application Support/HENU ERP/Data`
  - Linux: `~/.local/share/henu-erp/data`
- The chosen root path is persisted in a small bootstrap pointer file in Electron `app.getPath('userData')/storage-config.json` and passed to the backend via environment/startup config.
- **Relocation Rule:** Changing the root folder via `Settings → Database` copies/verifies all files to the new root before updating `storage-config.json`, never deleting the old root automatically without user confirmation.

---

## 2. Exact Local Folder Layout (100–500 Societies Scale)

```text
<ERP_DATA_ROOT>/
├── _Global/
│   ├── Database/
│   │   └── system.sqlite                     # System DB (Users, Roles, Registry, Audit, Backup Config)
│   └── Backups/
│       └── Global/                           # Full/System ZIP backups
│
└── Societies/
    └── <SocietyCode>_<ShortId>/              # e.g., SOC_001_a4f9 (safe filesystem name)
        ├── Database/
        │   └── society.sqlite                # Permanent Society DB
        ├── Attachments/
        │   ├── Members/                      # KYC, share certificate scans
        │   ├── BankStatements/               # Imported CSV/Excel statements
        │   └── GeneratedPDFs/                # Bills, receipts, audit reports
        ├── Backups/
        │   ├── Auto/                         # Scheduled automatic ZIP backups
        │   └── Manual/                       # Unlimited manual ZIP backups
        └── FY_<YYYY_YY>/                     # e.g., FY_2025_26
            └── Database/
                └── FY_2025_26.sqlite         # Independent FY Transaction DB
```

- **Filesystem-Safe Naming:** `<SocietyCode>` is sanitized (alphanumeric + underscore, max 32 chars) plus a 4-char hash/short-id suffix so renaming a society's display name in `SocietyInfo` never breaks folder paths.
- **Scale Target (100–500 Societies):** Each society is isolated in its own directory; opening Society #247 only opens `system.sqlite`, `Societies/SOC_247_.../Database/society.sqlite`, and its active `FY_*.sqlite`.

---

## 3. Attachment References (No BLOBs in SQLite)

- Binary files (PDFs, images, bank statement CSV/XLSX) are **never** stored as `BLOB` columns inside `.sqlite` files—keeping `.sqlite` files compact, fast to vacuum, and fast to back up.
- Instead, `FY_<YYYY_YY>.sqlite → AttachmentRef` (and `society.sqlite → SocAttachmentRef`) stores:
  - `AttachmentUid` (UUIDv4)
  - `EntityType` (`MemberBill`, `Voucher`, `BankReco`, `MemberKYC`) & `EntityId`
  - `RelativeFilePath` (relative to `<SocietyFolder>/Attachments/`, using `/` forward slashes for cross-platform portability)
  - `Sha256`, `FileSizeBytes`, `MimeType`, `CreatedAtUtc`
- ZIP backup packages include both the `.sqlite` / `.json` data and the referenced `Attachments/` files when selected.

---

## 4. SQLite Locking, Concurrency & Pragmas

Every opened SQLite connection (via `SqliteConnectionFactory`) applies:
- `PRAGMA foreign_keys = ON;`
- `PRAGMA journal_mode = WAL;` (allows concurrent readers while a write transaction runs, preventing `SQLITE_BUSY` during report generation)
- `PRAGMA synchronous = NORMAL;` (safe with WAL, high desktop performance; `FULL` during critical year-end/restore)
- `PRAGMA busy_timeout = 5000;` (waits up to 5 seconds on transient lock contention)
- **Transaction Boundaries:** All multi-table writes (e.g., `SocVoucherHeader` + `SocVoucherDetail`, `SocMemberBill` + `SocMemberBillItem`, `New Year C/f`) execute inside explicit `BEGIN IMMEDIATE` transactions with `Rollback()` on any error.
