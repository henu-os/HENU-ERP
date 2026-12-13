# Database Relationship Design — HENU ERP (`jeevika_erp_v2`)

> **Status:** Architectural Blueprint (Prompt 2)

---

## 1. SQLite Foreign-Key Limitation Across Files

> **Critical SQLite Constraint:** Ordinary SQLite `FOREIGN KEY (...) REFERENCES ...` constraints **only work within a single `.sqlite` file**. Even when multiple databases are attached via `ATTACH DATABASE`, SQLite **cannot** enforce foreign-key constraints across separate `.sqlite` files.

Therefore, HENU ERP uses a **Dual-Layer Integrity Model**:
1. **Within a single `.sqlite` file:** Strict SQLite `PRAGMA foreign_keys = ON` enforces all intra-DB relationships (e.g., `SocVoucherDetail.VoucherId → SocVoucherHeader.VoucherId`, `SocMemberBillItem.BillId → SocMemberBill.BillId`, `SocMemberNominee.MemberId → SocMember.MemberId`).
2. **Across separate `.sqlite` files:** Enforced by **Application-Level Referential Validation + Stable Immutable UUIDs (`*Uid`) + Periodic Reconciliation**.

---

## 2. The Four Cross-Database Relationships

### 2.1 System DB ↔ Society DB (`system.sqlite` ↔ `society.sqlite`)
- **Link:** `SocietyRegistry.SocietyUid` & `SocietyRegistry.SocietyCode` (`system.sqlite`) ↔ `SocietyInfo.SocietyUid` & `SocietyInfo.SocietyCode` (`society.sqlite`).
- **Validation:**
  - Creating a society writes `society.sqlite` first (inside a transaction), then registers its `SocietyUid` and `RelativeFolderPath` in `system.sqlite` (`SocietyRegistry` + `DatabaseRegistry`).
  - If `system.sqlite` registration fails, the newly created `society.sqlite` directory is rolled back cleanly.
  - Opening a society validates that `SocietyInfo.SocietyUid == SocietyRegistry.SocietyUid`.

### 2.2 Society DB ↔ Financial-Year DB (`society.sqlite` ↔ `FY_YYYY_YY.sqlite`)
- **Link:** `FinancialYearIndex.FYUid` & `FinancialYearIndex.FYCode` (`society.sqlite`) ↔ `FYMetadata` / `FYId` (`FY_YYYY_YY.sqlite`).
- **Validation:**
  - Creating a new FY creates `FY_YYYY_YY.sqlite`, runs FY migrations, writes `FYMetadata(SocietyUid, FYUid, FYCode)` inside the FY DB, and inserts the row into `society.sqlite → FinancialYearIndex` + `system.sqlite → DatabaseRegistry`.

### 2.3 Previous FY ↔ Next FY (`FY_2025_26.sqlite` ↔ `FY_2026_27.sqlite`)
- **Link:** `New Year C/f` and `Last Year B/f` workflows (`UtilityController`).
- **Transaction-Safe Carry-Forward Workflow:**
  1. Verify `FY_2025_26.sqlite` passes `Check Difference` (Trial Balance balanced) and `DatabaseIntegrityChecker`.
  2. Create a pre-carryover snapshot of `FY_2026_27.sqlite` (if it already exists).
  3. Open `FY_2026_27.sqlite` in a single `BEGIN IMMEDIATE` transaction and `ATTACH` `FY_2025_26.sqlite` as `READ ONLY` (`prev_fy`).
  4. Copy Chart of Accounts (`SocGroup`, `SocAccount`), Billing Setup, and Closing Balances into `FY_2026_27.sqlite → SocOpeningBalance` & `SocOpeningBankReco`, matching by stable `AccountUid` / `MemberUid`.
  5. Record a `CarryForwardBatch` entry with source FY checksum and row counts, then `COMMIT`. If any step fails, `ROLLBACK` leaves `FY_2026_27.sqlite` untouched.

### 2.4 Members (`society.sqlite`) ↔ Financial Transactions (`FY_YYYY_YY.sqlite`)
- **Link:** `SocMember.MemberUid` (immutable UUIDv4) + `SocMember.MemberId` (cached local integer ID) stored on `SocMemberBill`, `SocMemberNote`, `SocVoucherDetail`, `SocMemberBillOverride`, and `SocOpeningBalance`.
- **Why `MemberUid` Matters:** If a member is ever merged or restored from a JSON/ZIP package where auto-increment `MemberId` shifts, `MemberUid` guarantees zero broken links.
- **Referential Rules:**
  - **Before Creating a Bill/Receipt/Note:** Application validates `MemberUid` exists and `IsDeleted = 0` in `society.sqlite`.
  - **Before Deleting/Deactivating a Member:** Application queries `FinancialYearIndex` in `society.sqlite` and checks active/historical FY databases. If any `SocMemberBill`, `SocVoucherDetail`, or `SocOpeningBalance` references that `MemberUid`, **permanent deletion is blocked**; only soft-deactivation (`IsActive = 0`) is permitted.

---

## 3. Cross-DB Reconciliation Checks

`DatabaseIntegrityChecker` is extended with a `CheckCrossDbReferences(societyUid, fyCode)` pass that detects:
- Orphan `MemberUid`s in `FY_*.sqlite` not present in `society.sqlite → SocMember`.
- Missing `.sqlite` files listed in `system.sqlite → DatabaseRegistry` or `society.sqlite → FinancialYearIndex`.
- Mismatched `SocietyUid` or `FYUid` headers between registry and target database.
