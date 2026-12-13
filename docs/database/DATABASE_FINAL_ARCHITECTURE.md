# HENU ERP — Final Database Architecture

## 1. 3-Tier Local-First SQLite Topology

HENU ERP organizes local data under a user-selectable root (`HENU_ERP_DATA/`):
1. **System Database (`System/Database/system.sqlite`):** Users (`SoftUser`), roles (`SysRole`), permissions (`SysPermission`), global settings (`SysSetting`), society index (`SocietyRegistry`), database registry (`DatabaseRegistry`), hash-chained audit logs (`GlobalAuditLog`), backup config (`BackupConfig`), and backup history (`BackupHistory`).
2. **Society Database (`Societies/{SocietyFolder}/Society_Core/Database/society.sqlite`):** Permanent `SocietyInfo`, `FinancialYearIndex`, `SocPropertyUnit`, `SocMember`, `SocCommittee`, `SocStaff`, `SocMemberTransfer`, `SocMemberLien`, `SocMemberTenant`, `SocMemberNominee`, `SocShareRegister`, and `SocConfig`.
3. **Financial-Year Database (`Societies/{SocietyFolder}/FY_YYYY_YY/Database/FY_YYYY_YY.sqlite`):** Period-specific masters, opening balances, member billing/receipts, double-entry vouchers, FDs, purchase orders, interest rules, FY statutory tables, communication logs, `AttachmentRef`, and `FYAuditLog`.

> **Lean Design:** Module and submodule folders (`Master/*`, `Transaction/*`, etc.) hold supporting files only—never separate `.sqlite` databases.

## 2. Backend Engine (`Backend/Database/`)
- **Foundation (`Foundation/`):** `DatabaseManager`, `DatabasePathResolver`, `DatabaseConfigurationService`, `DatabaseRegistry`, `DatabaseVersionManager`, `DatabaseHealthService`, `DatabaseTransactionManager`, `SocietyDatabaseManager`, `FinancialYearDatabaseManager`, `StorageLocationManager`.
- **Security (`Security/`):** `AuditLogService`, `OperationalLogService`, `SensitiveDataRedactor`, `RolePermissionService`, `EncryptionService`.
- **Backup & Restore (`Backup/`, `Restore/`):** `BackupEngine` (`SqliteConnection.BackupDatabase`), `BackupDependencyAnalyzer`, `BackupSchedulerService`, `RestoreEngine` (18-step staging-first workflow), `ScopedJsonTransferService`, `PortabilityValidator`.
- **Integrity (`Integrity/`):** `IntegrityDiagnosticsEngine` (read-only accounting & cross-DB reconciliation) + 7 verification suites.
- **API & UI:** `Backend/Controllers/DatabaseManagementController.cs` (`/api/database-management/*`) + `modules/settings/database-manager/` + Electron whitelisted dialog IPC (`Desktop/src/main/ipc/ipc-handlers.js`, `Desktop/src/preload/preload.js`).
