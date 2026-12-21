# HENU ERP — 6-Format A4 Bill & Receipt Implementation Plan

**Document Status:** Phase 1 Implementation Plan (Ready for Prompt 2 & Prompt 3 Execution)  
**Constraint:** Zero changes to database schemas, accounting calculations, GST math, or payment records.

---

## 1. Proposed 6-Format Architecture

Expand the format key set in `BillPrintSetupController`, `bill-print-setup.html`, and `bill-format.js` from 4 to **6 standardized keys** (while keeping backward-compatible aliases for existing saved configs):

| # | Format Key | Legacy Alias | Language | Tax Type | Bottom Receipt Mode |
|---|---|---|---|---|---|
| 1 | `NON_GST_MULTI_RECEIPT` | `NON_GST` | English | Non-GST | Multiple Receipts Table |
| 2 | `NON_GST_SINGLE_RECEIPT` | — | English | Non-GST | Single Receipt Slip |
| 3 | `GST_MULTI_RECEIPT` | `GST_DETAILED` | English | GST (3-Tier Heads + CGST/SGST/IGST) | Multiple Receipts Table |
| 4 | `GST_SINGLE_RECEIPT` | `GST_RECEIPT` | English | GST (3-Tier Heads + CGST/SGST/IGST) | Single Receipt Slip |
| 5 | `MARATHI_NON_GST_SINGLE` | `MARATHI` | Marathi | Non-GST | Single Receipt Slip |
| 6 | `MARATHI_NON_GST_MULTI` | — | Marathi | Non-GST | Multiple Receipts Table |

---

## 2. Reusable Print Design System & Shared Components

Instead of 6 separate HTML/CSS implementations, build **one shared A4 print stylesheet (`bill-format.css`)** and **composable section renderers** in `bill-format.js` (also reused by `BPS.previewBill()` and `member-bill.js`):

1. **Design Tokens:** White `#FFFFFF` paper, Deep Navy `#1E3A8A` primary headers/titles, Subtle Teal `#0F766E` / `#0D9488` accents, Slate `#CBD5E1` thin `1px` borders, `#0F172A` body text, zero heavy outer boxes around every field.
2. **A4 Sizing Strategy:**
   * `@page { size: A4 portrait; margin: 8mm; }` (or `0` with `.bill-page` `width: 210mm; min-height: 297mm; padding: 10mm 11mm;`).
   * Compact typography (`9pt`–`10pt` body, `8pt`–`8.5pt` tables/notes, `13.5pt` society title) so Bill + Summary + Payment/QR + Notes + Receipt fit cleanly on **one A4 portrait page**.
   * `page-break-inside: avoid` on summary, payment/QR, and receipt blocks; `page-break-after: always` between consecutive member bills.
3. **Composable Section Builders:**
   * `renderSocietyHeader(soc, lang)` — Logo, Registered Name, Reg. No. & Date, Address, Email, Phone, PAN, and (for GST formats) GSTIN + SAC.
   * `renderMemberAndBillMeta(bill, lang, isGst)` — Two-column clean strip: Member Details (Flat, Name, Wing, Floor, Bldg No., Area, Contact) + Bill/Invoice Meta (No., Date, Due Date, Billing Period).
   * `renderParticularsSection(bill, lang, isGst)` —
     * Non-GST (Formats 1, 2, 5, 6): Single clean table + subtotal + additional configured heads.
     * GST (Formats 3, 4): 3 grouped sections (`1. NON-GST APPLICABLE ACCOUNT`, `2. EXEMPT-GST ACCOUNT`, `3. GST APPLICABLE ACCOUNT`), each with its own subtotal.
   * `renderSummaryAndWords(bill, lang, isGst)` — Right-aligned financial summary (Current Bill, Arrears Principal/Interest, Total Arrears, Advance, Late Fees, Total Dues; plus CGST/SGST/IGST breakdown for GST) + Amount in Words.
   * `renderPaymentAndNotes(soc, bill, config, lang)` — Left: Bank Name, Account Name, Account No., IFSC, UPI ID, Payment Instructions; Right: Real UPI QR image; Below: Numbered Notes 1–6 + Authorized Signatory (`For <Society Name>` / `Chairman / Secretary / Treasurer`).
   * `renderReceiptSection(bill, receipts, mode, lang)` —
     * `single`: Receipt No., Date, Received from, Flat/Wing/Bldg, Against Bill No., Payment Mode, Instrument/UTR, Payment Date, Bank Name, Amount Received + Words, Cheque realization note, Signatory.
     * `multi`: Compact table (`Receipt No. | Date | Payment Mode | Instrument / UTR | Bank | Amount`), Related Bill No. & Date, Total Amount Received + Words, Cheque realization note, Signatory.
   * `renderSocietyFooter(soc, lang)` — Centered E & O.E. / society footer line.
4. **Marathi / Devanagari Font Requirements:**
   * Primary: `Noto Sans Devanagari` (bundle local WOFF2 in `assets/fonts/` or retain Google Fonts with local fallback `'Noto Sans Devanagari', 'Nirmala UI', 'Mangal', sans-serif`) so Devanagari renders crisply offline in Electron and Chromium Print-to-PDF.

---

## 3. Exact Files to Modify in Prompt 2 & Prompt 3

1. `Backend/Controllers/BillPrintSetupController.cs` — Accept/return all 6 format keys while mapping legacy keys (`GST_DETAILED`, `GST_RECEIPT`, `NON_GST`, `MARATHI`) seamlessly.
2. `Backend/Services/MemberReportService.cs` (only if `GetBillFormat` needs any missing display field such as linked `receipts[]` array, `igstAmt`, `floor`, `building`, or `upiId` from existing DB columns — zero calculation changes).
3. `modules/master/bill-print-setup/bill-print-setup.html` & `bill-print-setup.js` — 6-format selector & live preview alignment.
4. `modules/member-reports/bill-format/bill-format.css` — Unified A4 portrait print design system.
5. `modules/member-reports/bill-format/bill-format.js` — Composable 6-format renderers.
6. `modules/transaction/member-bill/member-bill.js` — Route direct bill printing through the unified 6-format layout.

---

## 4. Risks & Testing Strategy

* **Risks:** Long charge-head lists or 4+ receipt rows overflowing 1 A4 page; offline Devanagari glyph fallback on older Windows; missing QR image when UPI ID is blank.
* **Testing Strategy:**
  1. Test all 6 formats in `Bill Print Setup → Preview` and `Member Reports → Bill Format` with real DB data (including 0 receipts, 1 receipt, and 3+ partial receipts).
  2. Test `Print` and `Export PDF` (`window.print()` → Save as PDF) in A4 Portrait to verify exact page fit, margins, QR image, society logo, and Marathi Devanagari rendering.
  3. Verify existing `--verify-masters`, `--verify-transactions`, and `--verify-all-modules` suites remain 100% PASS.
