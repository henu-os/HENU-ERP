/**
 * Automated A4 Portrait PDF & PNG QA Harness for all 6 HENU ERP Bill & Receipt Formats.
 * Uses the actual bill-format.css, upi-qr.js, and bill-format.js with headless Chrome.
 */
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';

const ROOT = process.cwd();
const PREVIEWS_DIR = path.join(ROOT, 'docs', 'billing-print-redesign', 'previews');
fs.mkdirSync(PREVIEWS_DIR, { recursive: true });

const CHROME = [
  'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
  'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
].find(p => fs.existsSync(p));

if (!CHROME) {
  console.error('ERROR: Chrome or Edge not found.');
  process.exit(1);
}

const cssPath = path.join(ROOT, 'modules', 'member-reports', 'bill-format', 'bill-format.css');
const qrJsPath = path.join(ROOT, 'modules', 'member-reports', 'bill-format', 'upi-qr.js');
const fmtJsPath = path.join(ROOT, 'modules', 'member-reports', 'bill-format', 'bill-format.js');

const cssText = fs.readFileSync(cssPath, 'utf8');
const qrJsText = fs.readFileSync(qrJsPath, 'utf8');
const fmtJsText = fs.readFileSync(fmtJsPath, 'utf8');

const FORMATS = [
  { key: 'NON_GST_MULTI_RECEIPT', file: '01-non-gst-multiple', label: '1. English Non-GST — Multiple Receipts' },
  { key: 'NON_GST_SINGLE_RECEIPT', file: '02-non-gst-single', label: '2. English Non-GST — Single Receipt' },
  { key: 'GST_MULTI_RECEIPT', file: '03-gst-multiple', label: '3. English GST — Multiple Receipts' },
  { key: 'GST_SINGLE_RECEIPT', file: '04-gst-single', label: '4. English GST — Single Receipt' },
  { key: 'MARATHI_NON_GST_SINGLE', file: '05-marathi-non-gst-single', label: '5. Marathi Non-GST — Single Receipt' },
  { key: 'MARATHI_NON_GST_MULTI', file: '06-marathi-non-gst-multiple', label: '6. Marathi Non-GST — Multiple Receipts' }
];

const FIXTURE_SOC = {
  SocietyName: 'SHREE SAI USHA COMPLEX CO-OP. HOUSING SOCIETY LTD.',
  SocMarName: 'श्री साई उषा कॉम्प्लेक्स सहकारी गृहनिर्माण संस्था मर्या.',
  RegistrationNo: 'BOM/WSG/TC/9121/2001-2005',
  StartingYear: '17/08/2004',
  Address: 'Khandelwal Marg, Near Usha Nagar, Bhandup (West), Mumbai',
  Pincode: '400078',
  Email: 'shreesaiushachsl@gmail.com',
  Phone: '+91 9987962108',
  PANNumber: 'AACAS3185R',
  GSTNumber: '27AACAS3185R1ZR',
  HSNCode: '999598',
  CGSTPct: 9,
  SGSTPct: 9,
  BankName: 'Saraswat Co-op Bank Ltd.',
  BankAccountNo: '01234567890123',
  IFSCCode: 'SRCB0000012',
  UpiId: 'shreesaiusha@upi',
  LogoPath: ''
};

function makeFixtureBill(isGst) {
  const nonGstItems = [
    { accountName: 'Maintenance Charges', amount: 2200 },
    { accountName: 'Property Tax', amount: 450 },
    { accountName: 'Water Charges', amount: 350 },
    { accountName: 'Electricity Charges', amount: 250 },
    { accountName: 'N.A. Tax', amount: 100 },
    { accountName: 'Sinking Fund', amount: 300 },
    { accountName: 'Repair & Maintenance Fund', amount: 500 },
    { accountName: 'Insurance Charges', amount: 150 }
  ];
  const gstItems = [
    { accountName: 'Property Tax', amount: 450 },
    { accountName: 'Water Charges', amount: 350 },
    { accountName: 'Service Charges', amount: 1800 },
    { accountName: 'Sinking Fund', amount: 300 },
    { accountName: 'Repair & Maintenance Fund', amount: 500 },
    { accountName: 'Non-Occupancy Charges', amount: 500 },
    { accountName: '4-Wheeler Parking Charges - Members', amount: 1000 }
  ];
  const items = isGst ? gstItems : nonGstItems;
  const principal = items.reduce((s, x) => s + x.amount, 0);
  const gstTaxable = isGst ? 1500 : 0;
  const cgstAmt = isGst ? Math.round(gstTaxable * 0.09 * 100) / 100 : 0;
  const sgstAmt = isGst ? Math.round(gstTaxable * 0.09 * 100) / 100 : 0;
  const totalAmount = principal + cgstAmt + sgstAmt;

  return {
    billId: 412,
    billNo: 'BILL/2026-27/0412',
    invoiceNo: 'INV/2026-27/0412',
    billDate: '2026-04-01',
    invoiceDate: '2026-04-01',
    dueDate: '2026-04-15',
    period: '01/04/2026 TO 30/04/2026',
    sacCode: '999598',
    principalAmount: principal,
    prevArrears: 0,
    interestAmount: 0,
    advanceAmount: 0,
    lateFees: 0,
    cgstPct: 9,
    sgstPct: 9,
    cgstAmt,
    sgstAmt,
    igstAmt: 0,
    totalAmount,
    amountInWords: isGst
      ? 'Five Thousand One Hundred Seventy Rupees Only'
      : 'Four Thousand Three Hundred Rupees Only',
    amountInWordsMarathi: 'रुपये चार हजार तीनशे फक्त',
    member: {
      memCode: 'A-402',
      memName: 'Rajesh Kumar Sharma',
      flatNo: 'A-402',
      wing: 'A',
      floor: '4th',
      building: 'Bldg-1',
      areaSqft: 850,
      contactNo: '9820011223'
    },
    items,
    receipts: [
      {
        receiptNo: 'RCP/2026-27/0101',
        receiptDate: '2026-04-05',
        paymentMode: 'NEFT / UPI',
        instrumentNo: 'UTR609512348891',
        bankName: 'HDFC Bank',
        amount: 2500,
        amountInWords: 'Two Thousand Five Hundred Rupees Only'
      },
      {
        receiptNo: 'RCP/2026-27/0118',
        receiptDate: '2026-04-10',
        paymentMode: 'Cheque / UTR',
        instrumentNo: 'CHQ-448210',
        bankName: 'ICICI Bank',
        amount: totalAmount - 2500,
        amountInWords: 'One Thousand Eight Hundred Rupees Only'
      }
    ]
  };
}

function buildHtmlHarness(fmtKey) {
  const isGst = fmtKey.startsWith('GST_');
  const bill = makeFixtureBill(isGst);
  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<title>${fmtKey}</title>
<style>
${cssText}
body { margin: 0; padding: 0; background: #ffffff; }
.bill-page { margin: 0; box-shadow: none; border: none; }
</style>
</head>
<body>
<div id="fitWarningBar" style="display:none;"></div>
<div id="billContainer"></div>
<script>
window.HenuOsReportEngine = {
  API_BASE: '',
  escapeHtml: function (s) {
    return String(s == null ? '' : s)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;')
      .replace(/>/g, '&gt;').replace(/"/g, '&quot;');
  },
  formatDate: function (d) {
    if (!d) return '-';
    var p = String(d).split('T')[0].split('-');
    return p.length === 3 ? (p[2] + '/' + p[1] + '/' + p[0]) : d;
  },
  formatINR: function (n) {
    return '₹ ' + Number(n || 0).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  },
  getSystemContext: function () { return { societyId: 1, fyId: 1 }; },
  loadActiveDesign: async function () { return null; },
  applyDesignToDOM: function () {}
};
</script>
<script>${qrJsText}</script>
<script>${fmtJsText}</script>
<script>
(function() {
  var soc = ${JSON.stringify(FIXTURE_SOC)};
  var bill = ${JSON.stringify(bill)};
  var cfg = { format: ${JSON.stringify(fmtKey)}, qr: 'upi', sign: 'sig', showQrLogo: true, notes: ${JSON.stringify('1. Please pay on or before due date.\n2. Late payment interest applicable as per society rules.\n3. Cheque / NEFT / UPI in favour of society.')}, qrLogoUrl: ${JSON.stringify('file:///' + path.join(ROOT, 'HENU-OS.png').replace(/\\/g, '/'))} };
  var container = document.getElementById('billContainer');
  window.HenuBillFormatEngine.renderBillsDispatch(soc, [bill], cfg, container);
})();
</script>
</body>
</html>`;
}

function inspectPdf(pdfPath) {
  const buf = fs.readFileSync(pdfPath);
  const txt = buf.toString('latin1');
  const countMatches = [...txt.matchAll(/\/Type\s*\/Pages\b[\s\S]*?\/Count\s+(\d+)/g)];
  const pageCount = countMatches.length ? parseInt(countMatches[countMatches.length - 1][1], 10) : 0;
  const mediaMatch = txt.match(/\/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]/);
  const widthPt = mediaMatch ? parseFloat(mediaMatch[1]) : 0;
  const heightPt = mediaMatch ? parseFloat(mediaMatch[2]) : 0;
  const isA4Portrait = Math.abs(widthPt - 595) <= 2 && Math.abs(heightPt - 842) <= 2;
  return { pageCount, widthPt, heightPt, isA4Portrait, sizeBytes: buf.length };
}

const results = [];
let allPassed = true;

for (const fmt of FORMATS) {
  const htmlPath = path.join(PREVIEWS_DIR, `${fmt.file}.html`);
  const pdfPath = path.join(PREVIEWS_DIR, `${fmt.file}.pdf`);
  const pngPath = path.join(PREVIEWS_DIR, `${fmt.file}.png`);

  fs.writeFileSync(htmlPath, buildHtmlHarness(fmt.key), 'utf8');
  const fileUrl = 'file:///' + htmlPath.replace(/\\/g, '/');

  execFileSync(CHROME, [
    '--headless=new',
    '--disable-gpu',
    '--no-sandbox',
    '--no-pdf-header-footer',
    `--print-to-pdf=${pdfPath}`,
    fileUrl
  ], { stdio: 'pipe' });

  execFileSync(CHROME, [
    '--headless=new',
    '--disable-gpu',
    '--no-sandbox',
    '--window-size=794,1123',
    '--force-device-scale-factor=2',
    `--screenshot=${pngPath}`,
    fileUrl
  ], { stdio: 'pipe' });

  // Clean up temporary HTML harness so only PDF + PNG remain
  fs.unlinkSync(htmlPath);

  const pdfInfo = inspectPdf(pdfPath);
  const pngExists = fs.existsSync(pngPath) && fs.statSync(pngPath).size > 10000;
  const pass = pdfInfo.pageCount === 1 && pdfInfo.isA4Portrait && pdfInfo.sizeBytes > 50000 && pngExists;
  if (!pass) allPassed = false;

  results.push({ ...fmt, ...pdfInfo, pngExists, pass });
  console.log(`[${pass ? 'PASS' : 'FAIL'}] ${fmt.label} | Pages=${pdfInfo.pageCount} | Box=${pdfInfo.widthPt}x${pdfInfo.heightPt}pt | PDF=${pdfInfo.sizeBytes}B | PNG=${pngExists}`);
}

console.log(JSON.stringify({ allPassed, results }, null, 2));
if (!allPassed) process.exit(1);
