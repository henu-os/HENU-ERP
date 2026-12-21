# HENU ERP — Billing & Receipt Print Architecture Audit

**Document Status:** Phase 1 Technical Audit (Read-Only — Zero Production Code Modified)  
**Scope:** Society Maintenance Bill & Receipt Printing System (6 A4 Portrait Formats)

---

## 1. Existing System Architecture

| Layer | Technology / Pattern | Details Observed |
|---|---|---|
| **Desktop Host** | Electron (`Desktop/src/`) | Loads `login.html` → `setup.html` → `workspace.html`, exposes `window.jeevikaDesktop` via `preload.js` |
| **Frontend UI** | Vanilla HTML5, CSS3, ES6 JavaScript | Modular screens under `modules/<category>/<module>/` with `config.js` (`API_BASE`) and `henu-os-report-engine.css` |
| **Backend API** | ASP.NET Core 8.0 (`Backend/JeevikaERP.csproj`) | Controllers under `Backend/Controllers/`, JWT Bearer auth + `[AllowAnonymous]` on setup/print config |
| **Database Engine** | 3-Tier SQLite (`DatabaseManager`, `Microsoft.Data.Sqlite` 8.0.8) + transitional PostgreSQL (`Npgsql` 8.0.5) | Global (`_Global/Database/global.sqlite`), Society Core (`society-core.sqlite`), Financial Year (`financial-year.sqlite`) |
| **Print / PDF Engine** | Chromium / Browser `window.print()` | No server-side PDF NuGet package in `JeevikaERP.csproj`; both **Print** (`#btnPrint`) and **Export PDF** (`#btnPdf`) invoke `window.print()` with `@page { size: A4 portrait; margin: 0; }` |
| **Marathi / Devanagari Font** | Google Fonts CDN in `bill-format.html` | `<link href="https://fonts.googleapis.com/css2?family=Noto+Sans+Devanagari:wght@400;600;700;800&display=swap">` |

---

## 2. Relevant Source Files

### Frontend — Print Setup, Renderers & Triggers
* `modules/master/bill-print-setup/bill-print-setup.html` — Format selector (`#bps-format`), layout toggles, bank/UPI QR/notes configuration, and `BPS.previewBill()`.
* `modules/master/bill-print-setup/bill-print-setup.js` — Persistence logic calling `/api/bill-print-setup`.
* `modules/member-reports/bill-format/bill-format.html` — Main A4 report viewport, filter bar, `#btnPrint`, `#btnPdf`, and `Noto Sans Devanagari` font import.
* `modules/member-reports/bill-format/bill-format.css` — A4 sheet sizing (`.bill-page` `210mm × 297mm`, `padding: 12mm 12mm 10mm 12mm`), header, meta, table, and print styles.
* `modules/member-reports/bill-format/bill-format.js` — `renderBillsDispatch()` and 4 existing format functions (`renderGstDetailed`, `renderGstReceipt`, `renderNonGst`, `renderMarathi`).
* `modules/transaction/member-bill/member-bill.js` (L2080–2170) — Inline print window (`win.document.write(...)`) used when printing directly from the Member Bill transaction screen.
* `modules/member-reports/receipt/receipt.html` & `receipt.js` — Standalone receipt print view.
* `modules/member-reports/bill-register/bill-register.js` — Bill Register screen (separates Non-GST and GST views).
* `modules/billing-utilities/bill-settings/bill-settings.html` & `.js` — Billing utilities settings.

### Backend — Controllers, Services & Data Sources
* `Backend/Controllers/BillPrintSetupController.cs` — `GET/POST /api/bill-print-setup` reading/writing `SocBillPrintSetup` in the Financial Year SQLite DB.
* `Backend/Controllers/MemberReportController.cs` — `[HttpGet("member/bill-format")]` (L3680) and `[HttpGet("bill-format/gst-a4")]` (L2444).
* `Backend/Services/MemberReportService.cs` — `GetBillFormat(...)` (L113+) and `GetReceipt(...)` (L331+); loads society metadata, `SocMemberBill`, `SocMember`, `SocBillType`, line items, and linked receipt vouchers (`SocVoucherHeader`).
* `Backend/Controllers/MemberBillController.cs` — Bill creation, batch generation, and accounting postings (unchanged).
* `Backend/Controllers/MemberReceiptController.cs` — Receipt creation, bill allocation, advance handling, and payment modes (unchanged).

---

## 3. Existing Data Models & Calculation Dependencies

1. **Society Metadata (`GetSocietyMeta`):** Registered Name, Registration No., Reg. Date, Address, Email, Phone, PAN, GSTIN, SAC/HSN (`999598` default), `GSTApplicable`, `CGSTPct`, `SGSTPct`, Logo, Bank Name/Account/IFSC, UPI ID.
2. **Member & Unit (`SocMember`):** `MemberId`, `MemCode`, `MemName`, `MemName2`, `Building`, `Wing`, `FlatNo`, `Floor`, `AreaSqft`, `Email`, `ContactNo`, `PANNo`, `OpPrincipal`, `OpInterest`.
3. **Bill Header & Summary (`SocMemberBill`):** `BillId`, `BillNo`, `BillDate`, `DueDate`, `Period`, `PrincipalAmount`, `InterestAmount`, `TotalAmount`, `BalanceAmount`, `BillTypeId`, `BillTypeName`, `amountInWords` (`NumberToWordsINR`).
4. **Charge Heads (`items`):** Line items linked to each bill (Maintenance, Property Tax, Water, Electricity, N.A. Tax, Sinking Fund, Repair & Maintenance Fund, Insurance, Social Welfare, Non-Occupancy, 2W/4W Parking, etc.), which must be grouped into:
   * **Non-GST Applicable Account**
   * **Exempt-GST Account**
   * **GST Applicable Account** (with `CGST`, `SGST`, `IGST` where applicable)
5. **Linked Receipts (`SocVoucherHeader` / `MemberReceipt`):**
   * Supports multiple receipts per bill, partial payments, multiple payment modes (Cash, Cheque, NEFT, UPI, Other), Instrument/UTR No., Bank Name, and cheque realization status.
   * Used to populate either the **Single Receipt** block (Formats 2, 4, 5) or the **Multiple Receipts** table (Formats 1, 3, 6) at the bottom of the A4 page.

---

## 4. Current Print-Generation & Gap Analysis

* **4 Formats vs. 6 Required Formats:** Currently `BillPrintSetupController` and `bill-format.js` only support `GST_DETAILED`, `GST_RECEIPT`, `NON_GST`, and `MARATHI`. There is no distinction between **Single Receipt** and **Multiple Receipts** for Non-GST, GST, and Marathi Non-GST.
* **Duplicate Print Logic:** `modules/transaction/member-bill/member-bill.js` builds its own hardcoded HTML string instead of calling the unified print renderer.
* **Offline Devanagari Font Risk:** `bill-format.html` loads `Noto Sans Devanagari` from Google Fonts CDN; offline desktop EXE users need local/system Devanagari font fallbacks (`'Noto Sans Devanagari', 'Nirmala UI', 'Mangal', sans-serif`).
* **A4 Single-Page Fit & Print Margins:** `@page { size: A4 portrait; margin: 0; }` with `.bill-page { min-height: 297mm; }` can spill onto a second page when there are many charge heads or multiple receipt rows unless compact spacing, `break-inside: avoid`, and balanced column widths are enforced.
