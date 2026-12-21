# HENU ERP — 6-Format A4 Bill & Receipt Implementation

**Status:** Implemented & Verified  
**Constraint Compliance:** Zero changes to database schemas, accounting calculations, GST math, or payment records.

---

## 1. Implemented 6 Formats (A4 Portrait, Single Page)

| # | Format Key | Legacy Alias | Language | Tax Classification | Receipt Section |
|---|---|---|---|---|---|
| 1 | `NON_GST_MULTI_RECEIPT` | `NON_GST` | English | Non-GST | Multiple Receipts Ledger |
| 2 | `NON_GST_SINGLE_RECEIPT` | — | English | Non-GST | Single Receipt Slip |
| 3 | `GST_MULTI_RECEIPT` | `GST_DETAILED` | English | GST (Non-GST / Exempt / GST + CGST/SGST/IGST) | Multiple Receipts Ledger |
| 4 | `GST_SINGLE_RECEIPT` | `GST_RECEIPT` | English | GST (Non-GST / Exempt / GST + CGST/SGST/IGST) | Single Receipt Slip |
| 5 | `MARATHI_NON_GST_SINGLE` | `MARATHI` | Marathi | Non-GST | Single Receipt Slip |
| 6 | `MARATHI_NON_GST_MULTI` | — | Marathi | Non-GST | Multiple Receipts Ledger |

---

## 2. Modified & Added Files

1. `Backend/Controllers/BillPrintSetupController.cs` — Documents and supports all 6 format keys with backward-compatible mapping for existing `SocBillPrintSetup` records.
2. `Backend/Services/MemberReportService.cs` (`GetBillFormat`) — Attaches linked receipts (`receipts[]`) from `SocVoucherHeader` per member/bill in read-only mode (Receipt No., Date, Payment Mode, Instrument/UTR, Bank, Amount, Amount in Words).
3. `modules/master/bill-print-setup/bill-print-setup.html` — Updated `<select id="bps-format">` with all 6 formats, legacy alias normalization (`normalizeBpsFormat`), and live preview alignment.
4. `modules/member-reports/bill-format/upi-qr.js` *(New)* — Self-contained offline QR Code SVG generator (`HenuUpiQr.toSvg`) encoding live `upi://pay?pa=...&pn=...&am=...&cu=INR` URIs.
5. `modules/member-reports/bill-format/bill-format.html` — Added `upi-qr.js`, 6-format selector (`#filterFormat`), `?billNo=` query param support, and non-printing `#fitWarningBar`.
6. `modules/member-reports/bill-format/bill-format.css` — Unified A4 Portrait design system (`210mm × 297mm`, white paper, Deep Navy `#1E3A8A`, Subtle Teal `#0F766E`, `.u-compact` tightening, `.u-fit-warning`, Devanagari font stack `'Segoe UI', 'Noto Sans Devanagari', 'Nirmala UI', 'Mangal'`).
7. `modules/member-reports/bill-format/bill-format.js` — Composable `renderUnifiedA4Bill` renderer for all 6 formats + `measureAndEnforceA4Fit` overflow measurement (never clips or drops rows).
8. `modules/transaction/member-bill/member-bill.js` — Routes `previewInvoice` to `../member-reports/bill-format/bill-format.html?billNo=...` when popup is allowed.

---

## 3. Verification & Remaining Notes

* `node --check` passed on `upi-qr.js` and `bill-format.js`.
* `dotnet build` passed with 0 errors.
* `--verify-foundation`, `--verify-masters`, `--verify-transactions`, and `--verify-all-modules` all passed.
* **Remaining Note:** For offline environments where Google Fonts is unreachable, ensure `Noto Sans Devanagari` or Windows `Nirmala UI` / `Mangal` is present (already included in the CSS font stack).
