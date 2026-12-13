# Database Schema Design — HENU ERP (`jeevika_erp_v2`)

> **Status:** Architectural Blueprint (Prompt 2) — Preserves existing canonical table names from `Database/Local/migrations/V1__canonical_sqlite_schema.sql` while distributing them cleanly across the 3 SQLite tiers.

---

## 1. Naming & Type Conventions

| Element | Convention | Example |
| :--- | :--- | :--- |
| **Database Files** | `system.sqlite`, `society.sqlite`, `FY_<YYYY_YY>.sqlite` | `FY_2025_26.sqlite` |
| **Tables** | PascalCase matching existing canonical schema (`SoftUser`, `SocMember`, `SocVoucherHeader`) + new system/registry tables in PascalCase | `SocietyRegistry`, `BackupConfig` |
| **Columns** | PascalCase matching existing C# models (`SocietyId`, `FYId`, `MemberId`, `VoucherId`) | `MemberUid`, `CreatedAtUtc` |
| **Primary Keys** | `INTEGER PRIMARY KEY AUTOINCREMENT` (`<Entity>Id`) **plus** `TEXT NOT NULL UNIQUE` (`<Entity>Uid`, UUIDv4) for cross-DB & JSON/sync stability | `MemberId`, `MemberUid` |
| **Monetary Fields** | Stored as `NUMERIC(18,2)` (compatible with existing schema) and **always** computed in C# `decimal` (2 decimal places, `MidpointRounding.AwayFromZero`). Optional exact-paise `INTEGER` (`*Paise`) shadows only if needed later without breaking existing queries. | `TotalAmount NUMERIC(18,2)` |
| **Dates & Timestamps** | Dates: ISO-8601 `TEXT` (`YYYY-MM-DD`). Timestamps: ISO-8601 UTC `TEXT` (`YYYY-MM-DDTHH:MM:SS.fffZ`). | `2026-04-01`, `2026-12-11T00:51:00.000Z` |
| **Booleans** | `INTEGER NOT NULL DEFAULT 0` (`0` = false, `1` = true). | `IsActive`, `IsDeleted` |
| **Soft Delete** | `IsDeleted INTEGER NOT NULL DEFAULT 0`, `DeletedAtUtc TEXT`, `DeletedByUserId INTEGER`. | Applied to master/draft tables |

---

## 2. Tier 1: System Database (`system.sqlite`)

| Table | Purpose | Key Columns |
| :--- | :--- | :--- |
| `schema_migrations` | Tracks System DB migrations | `version (PK)`, `name`, `checksum`, `applied_at` |
| `SoftUser` | Application login accounts (existing) | `UserId (PK)`, `UserUid (UQ)`, `UserName (UQ)`, `PasswordHash`, `RoleId`, `IsActive`, `IsDeleted` |
| `SysRole` | Role definitions (Admin, Accountant, Clerk, Auditor) | `RoleId (PK)`, `RoleCode (UQ)`, `RoleName`, `IsSystemRole` |
| `SysPermission` | Module/action permission matrix per role | `PermissionId (PK)`, `RoleId (FK)`, `ModuleKey`, `CanView`, `CanCreate`, `CanEdit`, `CanDelete`, `CanExport` |
| `SysSetting` | Global app preferences (root path, date format, UI prefs) | `SettingKey (PK)`, `SettingValue`, `UpdatedAtUtc` |
| `SocietyRegistry` | Master index of all 100–500 societies and their folder paths | `SocietyId (PK)`, `SocietyUid (UQ)`, `SocietyCode (UQ)`, `SocietyName`, `RelativeFolderPath`, `Status`, `IsActive` |
| `DatabaseRegistry` | Tracks every `.sqlite` file (System, Society, FY), schema version, encryption flag, last integrity check | `DbId (PK)`, `SocietyId`, `FYCode`, `DbTier`, `RelativeDbPath (UQ)`, `SchemaVersion`, `IsEncrypted`, `LastIntegrityCheckUtc` |
| `GlobalAuditLog` | Tamper-evident audit trail (login, DB create/restore, permission change, backup, migration) | `AuditId (PK)`, `EventUid`, `UserId`, `SocietyId`, `FYCode`, `Action`, `EntityType`, `EntityId`, `DetailsJson`, `PrevHash`, `EntryHash`, `CreatedAtUtc` |
| `BackupConfig` | Auto-backup schedule, target folder, retention count, encryption preference | `ConfigId (PK)`, `SocietyId (nullable=global)`, `ScheduleCronOrInterval`, `TargetPath`, `EncryptBackups`, `RetentionCount`, `IsEnabled` |
| `BackupHistory` | Unlimited manual + automatic backup catalog | `BackupId (PK)`, `BackupUid`, `Scope`, `SocietyId`, `FYCode`, `BackupType`, `ZipPath`, `SizeBytes`, `ChecksumSha256`, `IsEncrypted`, `CreatedByUserId`, `CreatedAtUtc` |

---

## 3. Tier 2: Society Database (`society.sqlite`)

| Table | Purpose | Key Columns |
| :--- | :--- | :--- |
| `schema_migrations` | Tracks Society DB migrations | `version (PK)`, `name`, `checksum`, `applied_at` |
| `SocietyInfo` | Permanent society legal/registration profile (existing) | `SocietyId (PK)`, `SocietyUid (UQ)`, `SocietyCode`, `SocietyName`, `RegNo`, `PanNo`, `TanNo`, `GstNo`, `Address` |
| `FinancialYearIndex` | Index of FYs belonging to this society and their `.sqlite` paths | `FYId (PK)`, `FYUid (UQ)`, `FYCode (UQ)`, `FYLabel`, `FYStart`, `FYEnd`, `RelativeDbPath`, `IsActive`, `IsClosed` |
| `SocPropertyUnit` | Permanent building/wing/flat/shop structural registry | `UnitId (PK)`, `UnitUid (UQ)`, `Wing`, `Floor`, `UnitNo`, `UnitType`, `AreaSqFt`, `ShareCount` |
| `SocMember` | Permanent member identity & ownership directory (existing) | `MemberId (PK)`, `MemberUid (UQ)`, `UnitId (FK)`, `MemberCode (UQ)`, `MemberName`, `Email`, `Mobile`, `OccupancyType`, `IsActive`, `IsDeleted` |
| `SocCommittee` | Managing committee members & tenure (existing) | `CommitteeId (PK)`, `MemberId (FK)`, `Designation`, `FromDate`, `ToDate`, `IsSignatory`, `IsActive` |
| `SocStaff` | Society staff directory (existing) | `StaffId (PK)`, `StaffCode`, `StaffName`, `Role`, `Phone`, `Salary`, `StartDate`, `IsActive` |
| `SocMemberTransfer` | Permanent Share/Ownership transfer history (existing) | `TransferId (PK)`, `MemberId (FK)`, `FromName`, `ToName`, `TransferDate`, `ResolutionNo` |
| `SocMemberLien` | Permanent bank/society lien records (existing) | `LienId (PK)`, `MemberId (FK)`, `BankName`, `LoanAmount`, `StartDate`, `ReleaseDate` |
| `SocMemberTenant` | Tenant & police verification records (existing) | `TenantId (PK)`, `MemberId (FK)`, `TenantName`, `PeriodFrom`, `PeriodTo`, `Status` |
| `SocMemberNominee` | Nomination Register (existing) | `NomineeId (PK)`, `MemberId (FK)`, `NomineeName`, `Relationship`, `SharePct`, `ResolutionNo` |
| `SocShareRegister` | Permanent Share Certificate & I/J Register metadata | `ShareRegId (PK)`, `MemberId (FK)`, `CertNo`, `DistinctiveFrom`, `DistinctiveTo`, `FaceValue`, `IssueDate` |
| `SocConfig` | Society-level persistent configuration key-value store | `ConfigKey (PK)`, `ConfigValue`, `UpdatedAtUtc` |

---

## 4. Tier 3: Financial-Year Database (`FY_<YYYY_YY>.sqlite`)

| Logical Group | Tables (Existing Canonical Names Preserved) |
| :--- | :--- |
| **Schema Tracking** | `schema_migrations` |
| **Master — Accounts & Groups** | `SocGroup`, `SocAccount`, `SocGstMaster`, `SocConfigNote` |
| **Master — Billing Setup** | `SocBillType`, `SocBillTypeHead`, `SocBillTypeNote`, `SocBillingMatrix`, `SocBillingSetting`, `SocBillPrintSetup`, `SocMemberBillOverride` |
| **Master — Vendors & Assets** | `SocVendor`, `SocFixedAsset`, `FixedAssetDepreciation` |
| **Master — Opening State** | `SocOpeningBalance`, `SocOpeningBankReco` |
| **Transaction — Member Billing & Receipts** | `SocMemberBill`, `SocMemberBillItem`, `SocMemberNote` |
| **Transaction — Accounting Vouchers** | `SocVoucherHeader`, `SocVoucherDetail`, `TxNumberConfig` |
| **Transaction — Banking & FD** | `SocBankReco`, `SocBankStatementImport`, `SocFixedDeposit`, `SocFdAccruedInterest` |
| **Transaction — Purchase Orders** | `SocPurchaseOrder`, `SocPurchaseOrderItem` |
| **Billing & Interest** | `SocInterestRule`, `SocInterestZeroOverride` |
| **Statutory (FY-Bound)** | `SocInvestmentRegister`, `SocSinkingFundLedger`, `SocAuditFormCache` |
| **Communication** | `CommEmailSettings`, `CommWhatsAppSettings`, `CommTemplate`, `CommMessageLog` |
| **Sync & FY Audit** | `SyncBatch`, `SyncChangeLog`, `SyncAuditLog`, `FYAudiLog` |
| **Attachments Index** | `AttachmentRef` (stores `AttachmentUid`, `EntityType`, `EntityId`, `RelativeFilePath`, `Sha256`, `MimeType`, `SizeBytes`) |

---

## 5. Indexing & Unique Constraint Strategy

- **Every Foreign Key column** (`SocietyId`, `MemberId`, `UnitId`, `AccountId`, `GroupId`, `VoucherId`, `BillId`, `BillTypeId`) gets an explicit `CREATE INDEX`.
- **Composite Lookup Indexes** on high-volume FY tables:
  - `SocVoucherHeader(VoucherType, VoucherDate)` and `UNIQUE(VoucherType, VoucherNo)`
  - `SocVoucherDetail(AccountId, VoucherId)`
  - `SocMemberBill(MemberUid, BillTypeId, BillDate)` and `UNIQUE(BillTypeId, BillNo)`
  - `SocMemberNote(MemberUid, NoteType, NoteDate)`
- **Unique Business Keys:** `SoftUser(UserName)`, `SocietyRegistry(SocietyCode)`, `SocMember(MemberCode)`, `SocAccount(AccountCode)`, `SocGroup(GroupCode)`.
