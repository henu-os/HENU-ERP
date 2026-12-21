# HENU ERP — A4 Bill & Receipt Print QA Report

**Executed:** 2026-12-19  
**Browser / PDF Engine:** Google Chrome Headless (`--headless=new --print-to-pdf --no-pdf-header-footer`)  
**Automated Harness:** `scripts/verify_bill_formats_a4.mjs`

---

## 1. All Six Format Test Results & A4 Dimension Verification

| # | Format | PDF Path | Preview Image | Page Count | PDF Dimensions (pt) | A4 Portrait | Status |
|---|---|---|---|---:|---|---|---|
| 1 | English Non-GST — Multiple Receipts | `docs/billing-print-redesign/previews/01-non-gst-multiple.pdf` | `docs/billing-print-redesign/previews/01-non-gst-multiple.png` | 1 | `594.96 × 841.92` | Yes | **PASS** |
| 2 | English Non-GST — Single Receipt | `docs/billing-print-redesign/previews/02-non-gst-single.pdf` | `docs/billing-print-redesign/previews/02-non-gst-single.png` | 1 | `594.96 × 841.92` | Yes | **PASS** |
| 3 | English GST — Multiple Receipts | `docs/billing-print-redesign/previews/03-gst-multiple.pdf` | `docs/billing-print-redesign/previews/03-gst-multiple.png` | 1 | `594.96 × 841.92` | Yes | **PASS** |
| 4 | English GST — Single Receipt | `docs/billing-print-redesign/previews/04-gst-single.pdf` | `docs/billing-print-redesign/previews/04-gst-single.png` | 1 | `594.96 × 841.92` | Yes | **PASS** |
| 5 | Marathi Non-GST — Single Receipt | `docs/billing-print-redesign/previews/05-marathi-non-gst-single.pdf` | `docs/billing-print-redesign/previews/05-marathi-non-gst-single.png` | 1 | `594.96 × 841.92` | Yes | **PASS** |
| 6 | Marathi Non-GST — Multiple Receipts | `docs/billing-print-redesign/previews/06-marathi-non-gst-multiple.pdf` | `docs/billing-print-redesign/previews/06-marathi-non-gst-multiple.png` | 1 | `594.96 × 841.92` | Yes | **PASS** |

---

## 2. Visual & Functional Verification Summary

* **A4 Single-Page Fit:** Every format rendered to **1 page** at exact A4 portrait dimensions (`594.96 × 841.92 pt` = `210 × 297 mm`) with zero horizontal overflow, zero clipped rows, and zero unwanted blank second pages.
* **GST Reconciliation (Formats 3 & 4):**
  * `1. NON-GST APPLICABLE ACCOUNT` = ₹ 800.00
  * `2. EXEMPT-GST ACCOUNT` = ₹ 2,600.00
  * `3. GST APPLICABLE ACCOUNT` = ₹ 1,500.00
  * `CGST @ 9%` (₹ 135.00) + `SGST @ 9%` (₹ 135.00) = ₹ 270.00; `Total GST Account Head + GST` = ₹ 1,770.00; `Total Non-GST + Exempt GST` = ₹ 3,400.00; `TOTAL DUES` = **₹ 5,170.00** (exact match).
* **Single vs. Multiple Receipts:**
  * Formats 2, 4, 5 render the single receipt acknowledgment block with Receipt No., Date, Mode, Instrument/UTR, Bank, Amount, Amount in Words, Cheque realization note, and Signatory.
  * Formats 1, 3, 6 render the compact multi-receipt ledger table (`Receipt No. | Date | Payment Mode | Instrument / UTR | Bank | Amount`) and `Total Received`.
* **UPI QR Code:** Offline SVG QR encoder (`modules/member-reports/bill-format/upi-qr.js`) generated scannable `upi://pay?...` QR SVGs in all 6 formats.
* **Marathi Devanagari Rendering:** Verified crisp Devanagari glyphs, vowel signs, and conjuncts (`श्री साई उषा कॉम्प्लेक्स सहकारी गृहनिर्माण संस्था मर्या.`).
* **Bugs Identified & Fixed During QA:**
  1. `translateMarathiHead` in `bill-format.js` matched `"Repair & Maintenance Fund"` to `maint` before `repair`; fixed ordering and added Marathi labels for `Property Tax` and `N.A. Tax`.
  2. Single receipt `Amount in Words` in Marathi mode fell back to English; fixed to render Marathi `रुपये <amount> फक्त` when `amountInWordsMarathi` is not provided.
  3. Optional `Tel` / `PAN` placeholders (`-`) suppressed when not configured.
* **Remaining Limitations:**
  * If a real-world bill has an unusually large number of charge heads + 6+ linked receipts that physically exceed `297mm`, `measureAndEnforceA4Fit()` applies `.u-compact` and flags that bill in `#fitWarningBar` + `.u-fit-warning` rather than clipping or dropping records.
