# Jeevika ERP — Local EXE Database Folder Structure & Module Working Guide

> **Scope:** This document defines the **logical local folder structure** for the desktop EXE database and explains the **business purpose** of each module and submodule (3–4 lines each). Storage format decisions are intentionally excluded at this stage.

---

## 1. High-Level Local Folder Hierarchy

Extending your diagram (`Society → Financial Year → Folders → Sub Folders`), a desktop EXE requires **two additional boundaries** so data does not break or duplicate across years:

1. **Global / Root Level (Above `Society`):** Holds app-wide users, roles, system settings, and the index of all created societies so the EXE knows which societies exist before opening any one of them.
2. **Society-Level vs. Financial-Year-Level Split:** Permanent society identity and static member/property records live at the **Society** level, while period-specific accounting, billing, and vouchers live inside each **Financial Year** folder.
3. **Attachments & Backups:** Physical files (bank statements, generated PDFs, Excel imports/exports, and backups) sit alongside the structured data folders so they do not bloat the core database.

```text
Jeevika_ERP_Data/
│
├── _Global/                                  # App-wide data (independent of any single society/FY)
│   ├── Society_Registry/                     # List of societies & their folder paths
│   ├── Users_And_Roles/                      # Login accounts, roles, and access permissions
│   ├── System_Settings/                      # Global app preferences & defaults
│   └── Audit_Logs/                           # System-wide activity & security trail
│
└── Societies/
    └── <Society_Name>/                       # One folder per Housing Society
        │
        ├── Society_Core/                     # Permanent society-level data (shared across all FYs)
        │   ├── Society_Profile/              # Society registration, address, PAN/TAN, bank details
        │   ├── Committee_And_Staff/          # Managing committee members & society staff directory
        │   ├── Members_And_Properties/       # Flat/unit master, member directory, share & nomination records
        │   └── Statutory_Permanent_Registers/# I-Register, J-Register, Property & Share Registers
        │
        ├── Attachments_And_Backups/          # Physical local files (not core DB records)
        │   ├── Bank_Statements/              # Imported bank statement files
        │   ├── Generated_Documents/          # Exported bills, receipts, notices, and audit PDFs
        │   └── Local_Backups/                # Society-level backup snapshots
        │
        └── FY_<YYYY-YY>/                     # One folder per Financial Year (e.g., FY_2025-26)
            │
            ├── Master/                       # Year-specific masters & opening state (merged groups)
            │   ├── Accounts_And_Groups/      # Chart of Accounts, Account Groups, GST & Config Notes
            │   ├── Billing_Setup/            # Bill Types, Billing Heads, Bill Print & Config setups
            │   ├── Vendors_And_Assets/       # Vendor directory & Fixed Asset register for the year
            │   └── Opening_State/            # Opening Ledger Balances & Opening Bank Reconciliation
            │
            ├── Transaction/                  # All daily financial & member activity (merged groups)
            │   ├── Member_Billing_Receipts/  # Member Bills, Receipts, Debit/Credit Notes, Transfers, Reversals
            │   ├── Accounting_Vouchers/      # Payment, Receipt, Contra, Journal Vouchers & Other Receipts
            │   ├── Banking_And_FD/           # Bank Reconciliation, Statement Imports, Fixed Deposits & Accrued Interest
            │   └── Purchase_Orders/          # Vendor Purchase Orders
            │
            ├── Billing_And_Interest/         # Billing rules, interest calculation rules & zero-wise overrides
            ├── Statutory_FY/                 # Year-bound Sinking Fund Ledger, Investment Register & Audit Forms
            ├── Communication/                # Email/WhatsApp configs, templates, and sent message logs
            └── Utilities_Config/             # Custom voucher types, default group rules & year-carryover logs
```

---

## 2. Why All Submodules Are NOT Separate Subfolders (Merged Design)

Creating one database subfolder per UI screen (100+ subfolders) would fragment related records, slow down cross-screen lookups, and bloat the local data folder. Instead:
- **Related submodules are merged** into a single logical subfolder (e.g., Payment, Receipt, Contra, and Journal Vouchers all live in `Accounting_Vouchers/`).
- **Read-only & tool modules have NO database subfolder** — they read from `Master/`, `Transaction/`, and `Society_Core/` on demand:
  - `account-reports` (18 screens), `member-reports` (21 screens), `additional-reports` (9 screens)
  - `dashboard` (live summary view)
  - Pure tools in `utilities` (`calculator`, `gst-calculator`, `read-number`, `quick-note`, `check-difference`, `rebuild`, `renumber`, `select-year`)

---

## 3. Module & Submodule Working (Purpose-First, 3–4 Lines Each)

### A. `_Global` (Admin & System Modules)

- **User Management (`admin/user-management`):**
  Creates and manages operator login accounts for the desktop application. It ensures every staff member or committee operator has an identifiable login before accessing any society's financial records. It links each user to an assigned role so access can be controlled centrally.
- **Role Permissions (`admin/role-permissions`):**
  Defines what each user role (e.g., Admin, Accountant, Clerk, Auditor) is allowed to view, create, or approve across modules. This prevents unauthorized edits to sensitive financial vouchers, member balances, or statutory registers.
- **System Settings (`admin/system-settings`):**
  Stores global application-level preferences such as default date formats, financial year conventions, backup paths, and UI behavior. These settings apply across all societies opened in the EXE.
- **Audit Log (`admin/audit-log`):**
  Records a chronological trail of critical actions—such as logins, voucher modifications, master changes, and year-end operations—along with who performed them and when. It provides accountability during society audits and internal reviews.

---

### B. `Society_Core` (Permanent Society-Level Data)

- **Society Master (`master/society-master`):**
  Serves as the entry point for onboarding a new housing society into the ERP. It stores the society's legal name, registration number, address, PAN/TAN, GST details, and establishes its first Financial Year folder. Every subsequent module operates under the society context created here.
- **Member Master (`master/member-master`):**
  Maintains the complete directory of flat/shop owners and tenants mapped to their wings, floors, unit numbers, and area/share details. It acts as the central identity source for generating monthly maintenance bills, tracking receipts, and maintaining statutory ownership registers.
- **Committee Master (`master/committee-master`):**
  Tracks the elected Managing Committee members (Chairman, Secretary, Treasurer, and members) along with their designations and tenure dates. This data is used for official correspondence, signatory blocks on letters/notices, and committee-level communications.
- **Staff Master (`master/staff-master`):**
  Stores details of society employees such as security guards, housekeeping, managers, and technicians. It helps track staff roles, contact information, and salary/payment references without mixing them with external vendors.

---

### C. `FY_<YYYY-YY>/Master` (Year-Specific Masters)

#### Merged Subfolder: `Accounts_And_Groups/`
- **Group Master (`master/group-master`):**
  Organizes the society's Chart of Accounts into standard accounting hierarchies (Assets, Liabilities, Income, Expenses, and sub-groups). Proper grouping ensures that Trial Balance, Income & Expenditure, and Balance Sheet reports automatically classify every ledger correctly.
- **Account Master (`master/account-master`):**
  Defines individual financial ledgers such as bank accounts, cash-in-hand, maintenance income heads, electricity expenses, and sinking fund accounts. Every financial voucher and bill posts its debit/credit impact into accounts defined here.
- **GST Master (`master/gst-master`):**
  Configures applicable GST tax rates, HSN/SAC codes, and CGST/SGST/IGST split rules for taxable society services or vendor bills. It automates tax calculation during billing and feeds data into GST compliance reports.
- **Config Notes Master (`master/config-notes-master`):**
  Stores reusable standard notes, terms, disclaimers, and audit remarks that appear on bills, receipts, or financial statements. This keeps official printed documents consistent across the financial year.

#### Merged Subfolder: `Billing_Setup/`
- **Bill Type Master (`master/bill-type-master`):**
  Categorizes different billing streams a society may run separately, such as Regular Maintenance, Sinking/Repair Fund, Water Charges, or Parking Bills. It allows members to receive and track distinct bill series cleanly.
- **Billing Master (`master/billing-master`):**
  Defines the recurring charge heads (e.g., Maintenance per sq. ft., Fixed Water Charge, Non-Occupancy Charge) and their calculation formulas. It serves as the blueprint for generating accurate monthly or quarterly member bills in bulk.
- **Bill Print Setup (`master/bill-print-setup`):**
  Controls the visual layout, header/footer text, bank QR/payment instructions, and signature blocks used when printing or exporting member bills. It separates presentation preferences from the underlying billing numbers.

#### Merged Subfolder: `Vendors_And_Assets/`
- **Vendor Master (`master/vendor-master`):**
  Maintains profiles of external suppliers and service contractors (lift maintenance, plumbers, security agencies, auditors) along with their bank and TDS/GST details. It links directly to Purchase Orders and Payment Vouchers for expense tracking.
- **Fixed Asset (`master/fixed-asset`):**
  Tracks long-term physical assets owned by the society—such as lifts, generators, solar panels, pumps, and office equipment—along with purchase value and depreciation context. It supports accurate Balance Sheet asset reporting.

#### Merged Subfolder: `Opening_State/`
- **Opening Balances (`master/opening-balances`):**
  Establishes the starting debit/credit balances for all ledgers and member accounts at the beginning of a Financial Year (either entered manually on setup or carried forward from the previous year). Accurate opening balances ensure continuity of accounts across years.
- **Opening Bank Reco (`master/opening-bank-reco`):**
  Captures un-cleared cheques or pending bank entries carried over from the end of the previous Financial Year. This allows the current year's Bank Reconciliation to match the opening bank passbook balance seamlessly.

---

### D. `FY_<YYYY-YY>/Transaction` (Daily Operations)

#### Merged Subfolder: `Member_Billing_Receipts/`
- **Member Bill (`transaction/member-bill`):**
  Generates periodic maintenance and special bills for all or selected society members based on `Billing Master` rules and applicable interest. It posts receivable dues to each member's account and income to respective society ledgers.
- **Member Receipt (`transaction/member-receipt`):**
  Records maintenance payments received from members via cash, cheque, NEFT, or UPI and settles their outstanding bills. It updates both the member's due balance and the society's cash/bank ledger simultaneously.
- **Other Receipt (`transaction/other-receipt`):**
  Captures non-bill receipts from members or third parties, such as move-in/move-out charges, hall booking fees, or NOC fees. This keeps ad-hoc collections separate from regular maintenance billing cycles.
- **Member Debit Note (`transaction/member-debit-note`):**
  Adds specific extra charges or penalty adjustments to a member's account outside the regular billing run (e.g., damage recovery or late fee correction). It increases the member's receivable balance with a clear audit reason.
- **Member Credit Note (`transaction/member-credit-note`):**
  Grants waivers, rebates, or billing error reductions to a member's account without altering historical bills. It reduces the member's receivable balance and adjusts the corresponding income head.
- **Member Bill Type Transfer (`transaction/member-bill-type-transfer`):**
  Reclassifies or transfers an amount between two different bill types for a member (for example, moving an excess payment from Regular Maintenance to Repair Fund). It keeps bill-type-wise ledgers balanced.
- **Receipt Reversal (`transaction/receipt-reversal`):**
  Handles bounced cheques or wrongly posted member receipts by reversing the original receipt impact cleanly. It restores the member's unpaid dues and records cheque-return charges if applicable.

#### Merged Subfolder: `Accounting_Vouchers/`
- **Payment Entry (`transaction/payment-entry`):**
  Records all outgoing payments made by the society to vendors, staff, utilities, or statutory authorities via cash or bank. It reduces the cash/bank balance and settles vendor or expense ledgers.
- **Receipt Entry (`transaction/receipt-entry`):**
  Records general non-member inflows into the society's bank or cash accounts, such as bank interest, scrap sale, or advertisement income. It ensures all society inflows are accounted for in the cash/bank book.
- **Contra Entry (`transaction/contra-entry`):**
  Tracks internal fund movements between the society's own cash and bank accounts (cash deposits, cash withdrawals, or bank-to-bank transfers). It reflects movement of liquidity without affecting income or expenses.
- **Journal Voucher (`transaction/journal-voucher`):**
  Records non-cash accounting adjustments, accruals, TDS deductions, depreciation, and rectification entries between any two ledgers. It is essential for month-end and year-end accounting accuracy.
- **Voucher Check (`transaction/voucher-check`):**
  Provides a verification and approval workflow to review entered vouchers for errors, missing narrations, or imbalances before finalizing accounts.

#### Merged Subfolder: `Banking_And_FD/`
- **Bank Reco (`transaction/bank-reco`):**
  Matches the society's recorded bank vouchers against actual bank statement dates to identify cleared, pending, or unrecorded transactions. It ensures the ERP bank balance aligns with the real bank passbook.
- **Statement Import Hub (`transaction/statement-import-hub`):**
  Imports raw bank statement files (Excel/CSV) and assists in auto-matching or posting bank charges, interest, and direct NEFT receipts. It reduces manual data entry during monthly reconciliation.
- **Fixed Deposit (`transaction/fixed-deposit`):**
  Tracks the society's Fixed Deposits (bank name, FD number, principal, interest rate, start and maturity dates) for reserve and sinking funds. It helps the committee monitor renewals and investment compliance.
- **FD Accrued Interest (`transaction/fd-accrued-interest`):**
  Calculates and posts interest earned on Fixed Deposits that has accrued up to the year-end even if not yet credited by the bank. This ensures accurate accrual-based income reporting.

#### Subfolder: `Purchase_Orders/`
- **Purchase Order (`transaction/purchase-order`):**
  Creates formal work or material orders issued to vendors with agreed quantities, rates, and terms before work begins. It provides an approval trail before expenses are billed and paid.

---

### E. `FY_<YYYY-YY>/Billing_And_Interest`

- **Bill Master (`billing-utilities/bill-master`):**
  Manages bill-cycle-specific configurations, batch scheduling, and bill numbering rules for the active financial year. It coordinates how periodic bills are grouped and issued.
- **Bill Settings (`billing-utilities/bill-settings`):**
  Configures operational billing behaviors such as due dates, grace periods, rounding rules, and adjustment priority (e.g., adjusting interest before principal). It ensures consistent bill calculation across every cycle.
- **Interest Calculator (`billing-utilities/interest-calculator`):**
  Applies simple or compound interest rules on overdue member balances as per society bye-laws. It automates late-payment interest computation during bill generation.
- **Interest Zero Wise (`billing-utilities/interest-zero-wise`):**
  Allows selective exemption or zero-interest overrides for specific members or periods (e.g., disputed flats or committee-approved waivers) without changing the society-wide interest rate.

---

### F. `Statutory` (Split Between `Society_Core` & `FY_<YYYY-YY>`)

#### Permanent Registers (in `Society_Core/Statutory_Permanent_Registers/`)
- **I-Register (`statutory/i-register`):**
  Maintains the statutory Register of Members as mandated by Co-operative Housing Society bye-laws, recording admission dates, flat details, and membership cessation.
- **J-Register (`statutory/j-register`):**
  Maintains the statutory List of Members (Form J) showing active members, their addresses, and shareholdings for general body meetings and elections.
- **Share Register (`statutory/share-register`):**
  Tracks share certificates issued, share numbers, face value, and share transfers whenever a flat changes ownership.
- **Nomination Register (`statutory/nomination-register`):**
  Records member nominations (primary and alternate nominees) submitted to the society for legal succession of flat ownership and shares.
- **Property Register (`statutory/property-register`):**
  Maintains the official inventory of the society's land, building, common areas, and individual unit specifications for legal and audit reference.

#### Year-Bound Statutory Records (in `FY_<YYYY-YY>/Statutory_FY/`)
- **Investment Register (`statutory/investment-register`):**
  Tracks all society investments (FDs, bonds, co-operative bank deposits) made during the financial year to demonstrate statutory fund deployment.
- **Sinking Fund Ledger (`statutory/sinking-fund-ledger`):**
  Tracks member-wise and society-wide Sinking Fund collections and utilization separately, as required by housing society audit norms.
- **Audit Form 1 (`statutory/audit-form-1`) & Audit Form 28 (`statutory/audit-form-28`):**
  Compiles year-end financial and compliance schedules in the prescribed statutory audit formats required by the Co-operative Department auditor.

---

### G. `FY_<YYYY-YY>/Communication`

- **Email Settings (`communication/email-settings`), Mail to Member (`communication/mail-to-member`), Mail to Committee (`communication/mail-to-committee`):**
  Configures SMTP/email credentials and sends bills, receipts, reminders, or meeting notices directly to members or managing committee members.
- **WhatsApp API Control (`communication/whatsapp-api-control`) & WhatsApp Settings (`communication/whatsapp-settings`):**
  Manages WhatsApp gateway/API connectivity and sender settings so the society can automate official alerts without manual phone messaging.
- **WhatsApp Templates (`communication/whatsapp-templates`) & Quick Replies (`communication/whatsapp-quick-replies`):**
  Stores pre-approved message formats (bill alerts, payment confirmations, overdue reminders) and fast responses for common member queries.
- **WhatsApp Member / Committee / Community / Inbox (`whatsapp-member`, `whatsapp-committee`, `whatsapp-community`, `whatsapp-inbox`):**
  Provides targeted messaging channels to broadcast notices or handle two-way member support queries from within the ERP.
- **WhatsApp Logs (`communication/whatsapp-logs`):**
  Stores delivery status and timestamps of all sent messages so the committee has proof of notice delivery.

---

### H. `FY_<YYYY-YY>/Utilities_Config` & Non-DB Tools (`utilities/`)

#### Stored in `Utilities_Config/`
- **New Voucher Type (`utilities/new-voucher-type`):**
  Lets the accountant define custom voucher series (e.g., Petty Cash Voucher, Bank Payment Series) with custom numbering prefixes.
- **Default Group Setting (`utilities/default-group-setting`):**
  Maps system-generated transactions (like member billing or interest) to default accounting groups so postings never fail.

#### Operational / Year-End Tools (Operate on Existing Folders, No Separate DB)
- **Select Year (`utilities/select-year`):** Switches the active workspace context between different `FY_<YYYY-YY>` folders.
- **Year Extension (`utilities/year-extension`):** Extends or creates a new `FY_<YYYY-YY>` folder structure when a new financial year begins.
- **New Year C/F (`utilities/new-year-cf`) & Last Year B/F (`utilities/last-year-bf`):** Carries closing ledger, member, and bank balances forward from the old FY folder into the new FY folder's `Opening_State/`.
- **Import Master Data (`utilities/import-master-data`) & Export Member Master (`utilities/export-member-master`):** Bulk-imports initial member/ledger sheets from Excel into `Society_Core`/`Master` or exports member data for external use.
- **Check Difference (`utilities/check-difference`), Rebuild (`utilities/rebuild`), Renumber (`utilities/renumber`), Transfer (`utilities/transfer`):** Diagnostic and maintenance tools that detect trial-balance mismatches, recalculate ledger totals, re-sequence voucher numbers, or transfer entries between ledgers.
- **Calculator (`utilities/calculator`), GST Calculator (`utilities/gst-calculator`), Quick Note (`utilities/quick-note`), Read Number (`utilities/read-number`):** Helper utilities for quick arithmetic, tax checks, scratchpad notes, and number-to-words conversion.

---

### I. Read-Only Reporting & Dashboard Modules (NO DB Folders Needed)

These modules **do not store their own database files**. They query `Society_Core/`, `Master/`, and `Transaction/` to generate screen views, registers, and printable documents:

1. **Dashboard (`dashboard/`):**
   Displays a live executive overview of total collections, pending member dues, cash/bank balances, and recent activity for the active society and FY.
2. **Account Reports (`account-reports/`):**
   Generates statutory financial statements and books of accounts—including **Account Ledger, Trial Balance, Income & Expenditure, Balance Sheet, Cash/Bank Book, Receipt & Payment Report, Monthly Report, Dues/Advance Ledger**, **Registers** (Receipt, Payment, Contra, Journal, PO, Bill Type Transfer), and **Voucher Prints** (Receipt, Payment, Contra, Journal).
3. **Member Reports (`member-reports/`):**
   Generates member-facing and collection tracking reports—including **Outstanding & Outstanding List, Bill Register, Receipt & Receipt Register, Debit/Credit Note Registers, Adjustment & Adjustment Register, Member Account Head-Wise, Member Control Account, Member JV Register, Member Dr/Cr Registers, Bill Format, Balance Confirmation Letter, Bank Deposit List, and Data Sheet**.
4. **Additional Reports (`additional-reports/`):**
   Generates specialized analytical and compliance reports—including **Budget Report, Fund Reports, GST Report, TDS Report, Multi-Report**, plus shared **Voucher Print** views.
