# HENU ERP — Database Test Report

> **Verified On:** Windows (`.NET 8.0` / `Microsoft.Data.Sqlite 8.0.8` / `Electron 44.4.3`). All results below were directly observed from command execution after final edits.

## 1. Verification Suites Summary

| CLI Flag / Command | Scope | Result |
| :--- | :--- | :--- |
| `dotnet build Backend/JeevikaERP.csproj --no-restore` | Full backend compilation | **PASS** (0 Warnings, 0 Errors) |
| `npm test` (`Desktop/scripts/verify-electron.js`) | Electron security & preload invariants | **PASS** (Exit code 0) |
| `--verify-db` | Legacy Phase 3 SQLite schema, FK, isolation & accounting | **PASS** (12/12 checks) |
| `--verify-export-import` | JSON `ExportPackage` export, checksum & import | **PASS** |
| `--verify-financial-year` | FY-scoped export/import | **PASS** |
| `--verify-foundation` | Prompt 3: System/Society/FY init, switching, missing/corrupt DB, 8-way WAL writes, shutdown | **PASS** (8/8 checks) |
| `--verify-storage` | Prompt 4: Physical hierarchy, no submodule DB bloat, 8-step move, recovery | **PASS** (5/5 checks) |
| `--verify-integrity-engine` | Prompt 5: Diagnostics, orphan/attachment/unbalanced voucher detection, failed migration rollback | **PASS** (3/3 checks) |
| `--verify-security` | Prompt 6: RBAC, log redaction, audit immutability/tamper detection, AES-GCM & honest DB status | **PASS** (4/4 checks) |
| `--verify-backup` | Prompt 7: Dependency analysis, full/submodule/encrypted ZIPs, auto-retention vs manual history | **PASS** (4/4 checks) |
| `--verify-restore` | Prompt 8: Corrupt ZIP rejection, interrupted restore safety, full restore, 4 JSON conflict policies, portability | **PASS** (5/5 checks) |
| `--verify-production-suite` | Prompt 10: 100/500-society scale, throughput, failure scenarios, ZIP-slip & path traversal | **PASS** (9/9 checks) |

## 2. Measured Performance Baselines (`--verify-production-suite`)

| Operation | Measured Duration | Details |
| :--- | :--- | :--- |
| System DB Initialization | **156 ms** | Creates & migrates `system.sqlite` |
| 100 Full Societies DB Initialization | **3,862 ms** | ~38.6 ms per society (`society.sqlite` + folders) |
| 500 Societies Registry Scale | **72 ms** | Register 400 additional societies + list all 500 |
| Society & FY Switching (5 switches) | **48 ms** | Validates identity & updates active context |
| Throughput (500 Members + 1,000 Vouchers) | **47 ms** | 500 `SocMember` + 1,000 `SocVoucherHeader` + 2,000 `SocVoucherDetail` rows |
| Integrity Diagnostics (500 Members, 1,000 Vouchers) | **20 ms** | 11 full SQLite, cross-DB & accounting checks |
| Society ZIP Backup (`BackupDatabase`) | **330 ms** | 199,837 bytes verified ZIP |
| Society Restore + 100-Society Verification | **7,570 ms** | Includes pre-restore backup, atomic swap, and full 100-society verification |
| Failure Scenarios (Dup, FK, Missing FY, Wrong Key) | **93 ms** | All 4 rejected cleanly |
| Security (Path Traversal & ZIP-Slip) | **9 ms** | Both blocked with `UnauthorizedAccessException` |
