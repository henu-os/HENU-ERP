/**
 * bill-format.js — Member Bill Format Engine
 * Supports 4 Formats controlled dynamically by Master (Bill Print Setup):
 *   1. GST_DETAILED  - Full Detailed A4 Tax Invoice
 *   2. GST_RECEIPT   - Modern Tax Invoice with Tear-off Counterfoil Slip
 *   3. NON_GST       - Standard Society Maintenance Bill (Bill of Supply)
 *   4. MARATHI       - Marathi Language Format (मराठी देखभाल देयक व पावती)
 * Fully connected to PostgreSQL database & Master Bill Print Setup API.
 */

(function () {
  'use strict';

  const REPORT_KEY = 'MEMBER_BILL_FORMAT';
  let activeDesign = null;
  let activeBpsConfig = {
    societyId: 1,
    format: 'GST_DETAILED',
    heading: 'TAX INVOICE',
    bldg: true,
    srno: true,
    newpage: false,
    arrears: true,
    receipt: false,
    blankhead: false,
    qr: 'upi',
    sign: 'sig'
  };

  let lastLoadedSociety = null;
  let lastLoadedBills = [];

  document.addEventListener('DOMContentLoaded', async () => {
    setupEventListeners();
    const urlParams = new URLSearchParams(window.location.search);
    const qBillNo = urlParams.get('billNo');
    if (qBillNo && document.getElementById('filterBillNo')) {
      document.getElementById('filterBillNo').value = qBillNo;
    }
    await loadMembersDropdown();
    activeDesign = await HenuOsReportEngine.loadActiveDesign(REPORT_KEY);
    await loadBills();
  });

  function setupEventListeners() {
    document.getElementById('btnRefresh')?.addEventListener('click', () => loadBills());
    document.getElementById('btnApplyFilters')?.addEventListener('click', () => loadBills());
    document.getElementById('btnReset')?.addEventListener('click', () => resetFilters());
    document.getElementById('btnPrint')?.addEventListener('click', () => handlePrintOrPreview('print'));
    document.getElementById('btnPdf')?.addEventListener('click', () => handlePrintOrPreview('pdf'));
    document.getElementById('filterFormat')?.addEventListener('change', (e) => {
      activeBpsConfig.format = e.target.value;
      const container = document.getElementById('billContainer');
      if (container && lastLoadedBills.length > 0) {
        renderBillsDispatch(lastLoadedSociety || {}, lastLoadedBills, activeBpsConfig, container);
      }
    });
  }

  async function handlePrintOrPreview() {
    const bridge = window.jeevikaDesktop || (window.parent && window.parent.jeevikaDesktop) || (window.top && window.top.jeevikaDesktop);
    const container = document.getElementById('billContainer');
    if (bridge && typeof bridge.previewA4Pdf === 'function' && container && container.innerHTML.trim()) {
      try {
        let cssText = '';
        for (const sheet of Array.from(document.styleSheets)) {
          try {
            if (sheet.href && sheet.href.includes('bill-format.css')) {
              cssText = Array.from(sheet.cssRules).map(r => r.cssText).join('\n');
              break;
            }
          } catch (_) {}
        }
        const htmlDoc = `<!DOCTYPE html><html><head><meta charset="UTF-8"><style>${cssText}\nbody{margin:0;padding:0;background:#fff;}.bill-page{margin:0;box-shadow:none;border:none;}</style></head><body>${container.innerHTML}</body></html>`;
        const res = await bridge.previewA4Pdf(htmlDoc, 'HENU ERP — A4 Bill Print Preview');
        if (res && res.success) return;
      } catch (e) {
        console.warn('[Bill Format] Desktop A4 PDF preview fallback:', e);
      }
    }
    window.print();
  }

  function resetFilters() {
    document.getElementById('filterBillNo').value = '';
    document.getElementById('filterWing').value = '';
    document.getElementById('filterMember').value = '';
    document.getElementById('filterBillFrom').value = '';
    document.getElementById('filterBillTo').value = '';
    loadBills();
  }

  async function loadMembersDropdown() {
    const select = document.getElementById('filterMember');
    if (!select) return;
    const ctx = HenuOsReportEngine.getSystemContext();

    try {
      const res = await fetch(`${HenuOsReportEngine.API_BASE}/reports/member/data-sheet?societyId=${ctx.societyId}`);
      if (res.ok) {
        const json = await res.json();
        const members = json.members || [];
        select.innerHTML = '<option value="">-- All Members --</option>';
        members.forEach(m => {
          const opt = document.createElement('option');
          opt.value = m.memberCode || m.memberId || '';
          opt.textContent = `${m.flat || ''} ${m.wing ? '(' + m.wing + ')' : ''} - ${m.memberName || ''}`.trim();
          select.appendChild(opt);
        });
      }
    } catch (err) {
      console.warn('[Bill Format] Could not load member dropdown:', err);
    }
  }

  async function fetchBpsConfig(societyId) {
    const localRaw = localStorage.getItem('jeevika_bps_config_' + societyId) || localStorage.getItem('jeevika_bps_config');
    let localCfg = {};
    if (localRaw) {
      try { localCfg = JSON.parse(localRaw) || {}; } catch (e) {}
    }

    try {
      const apiRoot = HenuOsReportEngine.API_BASE.replace(/\/reports\/?$/, '').replace(/\/api\/?$/, '');
      const fy = sessionStorage.getItem('activeFYCode') || sessionStorage.getItem('activeFYLabel') || '';
      const q = `societyId=${societyId}${fy ? `&fyCode=${encodeURIComponent(fy)}` : ''}`;
      const res = await fetch(`${apiRoot}/api/bill-print-setup?${q}`);
      if (res.ok) {
        const cfg = await res.json();
        if (cfg && cfg.format) {
          if (localCfg && localCfg._localOnly) {
            activeBpsConfig = Object.assign({}, activeBpsConfig, cfg, localCfg);
          } else {
            activeBpsConfig = Object.assign({}, activeBpsConfig, localCfg, cfg);
            ['upiId', 'upiPayeeName', 'bankName', 'bankAccountNo', 'ifscCode', 'notes', 'logoDataUrl', 'signImageDataUrl'].forEach(k => {
              if (!activeBpsConfig[k] && localCfg[k]) activeBpsConfig[k] = localCfg[k];
            });
          }
          return;
        }
      }
    } catch (err) {
      console.warn('[Bill Format] Could not fetch bill-print-setup from backend:', err);
    }
    if (localCfg && Object.keys(localCfg).length > 0) {
      activeBpsConfig = Object.assign({}, activeBpsConfig, localCfg);
    }
  }

  async function loadBills() {
    const container = document.getElementById('billContainer');
    const kpiStrip = document.getElementById('kpiStrip');
    if (!container) return;

    HenuOsReportEngine.renderLoading(container, 'Loading bills & layout configuration...');

    const ctx = HenuOsReportEngine.getSystemContext();
    await fetchBpsConfig(ctx.societyId);

    const billNo = document.getElementById('filterBillNo')?.value?.trim() || '';
    const wing = document.getElementById('filterWing')?.value?.trim() || '';
    const member = document.getElementById('filterMember')?.value?.trim() || '';
    const fromDate = document.getElementById('filterBillFrom')?.value || '';
    const toDate = document.getElementById('filterBillTo')?.value || '';

    try {
      const params = new URLSearchParams();
      params.append('societyId', ctx.societyId);
      if (ctx.fyId) params.append('fyId', ctx.fyId);
      if (billNo) params.append('fromBillNo', billNo);
      if (wing) params.append('wing', wing);
      if (member) params.append('fromMember', member);
      if (fromDate) params.append('billFrom', fromDate);
      if (toDate) params.append('billTo', toDate);

      const res = await fetch(`${HenuOsReportEngine.API_BASE}/reports/member/bill-format?${params.toString()}`);
      if (!res.ok) {
        throw new Error(`Server returned HTTP ${res.status}`);
      }

      const data = await res.json();
      const bills = data.bills || [];
      const society = data.society || {};

      if (data.printSetup) {
        activeBpsConfig = Object.assign({}, activeBpsConfig, data.printSetup);
      }
      const fmtSelect = document.getElementById('filterFormat');
      if (fmtSelect) {
        fmtSelect.value = normalizeFormatKey(activeBpsConfig.format);
      }
      lastLoadedSociety = society;
      lastLoadedBills = bills;

      if (bills.length === 0) {
        HenuOsReportEngine.renderEmpty(container, 'No billing records found for the selected criteria.');
        if (kpiStrip) kpiStrip.style.display = 'none';
        return;
      }

      // Update KPI strip
      if (kpiStrip) {
        let totalTaxable = 0;
        let totalTax = 0;
        let totalNet = 0;

        bills.forEach(b => {
          totalTaxable += (b.subtotalTaxable || b.taxableValue || b.principalAmount || 0);
          totalTax += ((b.cgstAmt || b.cgstTotal || 0) + (b.sgstAmt || b.sgstTotal || 0));
          totalNet += (b.netPayable || b.totalAmount || 0);
        });

        document.getElementById('kpiTotalBills').textContent = bills.length;
        document.getElementById('kpiTotalTaxable').textContent = HenuOsReportEngine.formatINR(totalTaxable);
        document.getElementById('kpiTotalTax').textContent = HenuOsReportEngine.formatINR(totalTax);
        document.getElementById('kpiNetPayable').textContent = HenuOsReportEngine.formatINR(totalNet);
        kpiStrip.style.display = 'flex';
      }

      renderBillsDispatch(society, bills, activeBpsConfig, container);
      HenuOsReportEngine.applyDesignToDOM(activeDesign);
    } catch (err) {
      console.error('[Bill Format] Error loading bills:', err);
      HenuOsReportEngine.renderError(container, 'Unable to load bill format records from server.', () => loadBills());
      if (kpiStrip) kpiStrip.style.display = 'none';
    }
  }

  // ═══════════════════════════════════════════════════════════
  // SHARED HELPERS & LOCALIZATION
  // ═══════════════════════════════════════════════════════════
  function translateMarathiHead(name) {
    if (!name) return 'देखभाल आकार';
    const n = name.toLowerCase();
    if (n.includes('repair') || n.includes('duru')) return 'दुरुस्ती व देखभाल निधी (Repair & Maintenance Fund)';
    if (n.includes('property')) return 'मालमत्ता कर (Property Tax)';
    if (n.includes('n.a') || n.includes('na tax')) return 'एन. ए. कर (N.A. Tax)';
    if (n.includes('maint')) return 'सामान्य देखभाल आकार (Maintenance Charges)';
    if (n.includes('sink')) return 'बुडीत निधी (Sinking Fund)';
    if (n.includes('water') || n.includes('pani')) return 'पाणी शुल्क (Water Charges)';
    if (n.includes('park') || n.includes('vahan')) return 'वाहनतळ शुल्क (Parking Charges)';
    if (n.includes('non') || n.includes('occ') || n.includes('bigar')) return 'बिगर वापर शुल्क (Non-Occupancy)';
    if (n.includes('elect') || n.includes('power')) return 'वीज शुल्क (Electricity Charges)';
    if (n.includes('insurance') || n.includes('vima')) return 'विमा शुल्क (Insurance Charges)';
    if (n.includes('service') || n.includes('seva')) return 'सेवा शुल्क (Service Charges)';
    if (n.includes('interest') || n.includes('vyaj')) return 'थकबाकीवरील व्याज (Interest)';
    return `${name}`;
  }

  function formatMarathiDate(dStr) {
    if (!dStr) return '-';
    try {
      const d = new Date(dStr);
      if (isNaN(d.getTime())) return dStr;
      const months = ['जानेवारी', 'फेब्रुवारी', 'मार्च', 'एप्रिल', 'मे', 'जून', 'जुलै', 'ऑगस्ट', 'सप्टेंबर', 'ऑक्टोबर', 'नोव्हेंबर', 'डिसेंबर'];
      const day = String(d.getDate()).padStart(2, '0');
      const mon = months[d.getMonth()];
      const yr = d.getFullYear();
      return `${day}-${mon}-${yr}`;
    } catch {
      return dStr;
    }
  }

  function getUpiQrSvg(socName, amount) {
    return `
      <div class="bill-qr-box" title="Scan to pay via UPI">
        <svg viewBox="0 0 100 100" xmlns="http://www.w3.org/2000/svg">
          <rect width="100" height="100" fill="#ffffff" />
          <path d="M10 10h30v30h-30z M15 15h20v20h-20z M20 20h10v10h-10z" fill="#1e3a8a"/>
          <path d="M60 10h30v30h-30z M65 15h20v20h-20z M70 20h10v10h-10z" fill="#1e3a8a"/>
          <path d="M10 60h30v30h-30z M15 65h20v20h-20z M20 70h10v10h-10z" fill="#1e3a8a"/>
          <rect x="45" y="15" width="8" height="25" fill="#1e3a8a"/>
          <rect x="15" y="45" width="25" height="8" fill="#1e3a8a"/>
          <rect x="45" y="45" width="10" height="10" fill="#dc2626"/>
          <rect x="60" y="45" width="28" height="8" fill="#1e3a8a"/>
          <rect x="45" y="60" width="8" height="28" fill="#1e3a8a"/>
          <rect x="60" y="60" width="12" height="12" fill="#1e3a8a"/>
          <rect x="76" y="76" width="12" height="12" fill="#1e3a8a"/>
        </svg>
        <span class="bill-qr-label">BHIM UPI QR</span>
      </div>
    `;
  }

  function getSignBlock(socName, signType, isMarathi) {
    if (signType === 'none') return '';
    let label = isMarathi ? 'मा. मानद सचिव / खजिनदार' : 'Hon. Secretary / Treasurer';
    let extra = '';
    if (signType === 'stamp') {
      extra = `<div style="height:32px; font-size:7.5pt; color:#64748b; display:flex; align-items:center; justify-content:center; border:1px dashed #cbd5e1; margin-bottom:4px;">${isMarathi ? '[संस्थेचा शिक्का]' : '[Society Stamp]'}</div>`;
    } else if (signType === 'seal') {
      extra = `<div style="height:36px; font-size:7.5pt; color:#1e3a8a; display:flex; align-items:center; justify-content:center; border:2px solid #1e3a8a; border-radius:50%; width:70px; margin:0 auto 4px auto;">${isMarathi ? 'मुद्रा' : 'SEAL'}</div>`;
    }
    return `
      <div style="width:160px; text-align:center;">
        <div style="font-size:7.5pt; color:#64748b; margin-bottom:2px;">${isMarathi ? 'संस्थेकरिता' : 'For ' + HenuOsReportEngine.escapeHtml(socName)}</div>
        ${extra}
        <div style="border-top:1px solid #1e3a8a; padding-top:4px; font-size:8pt; font-weight:700; color:#0f172a;">${label}</div>
      </div>
    `;
  }

  function getCounterfoilSlipHtml(soc, bill, mem, netPayable, isMarathi) {
    const socName = soc.SocietyName || soc.societyname || soc.name || 'CO-OPERATIVE HOUSING SOCIETY LTD.';
    const billNo = bill.billNo || '-';
    const billDate = isMarathi ? formatMarathiDate(bill.billDate) : HenuOsReportEngine.formatDate(bill.billDate);
    const dueDate = isMarathi ? formatMarathiDate(bill.dueDate) : HenuOsReportEngine.formatDate(bill.dueDate);
    const memName = mem.name || mem.memName || '-';
    const flatNo = `${mem.flatNo || mem.flat || '-'}${mem.wing ? ' (' + mem.wing + ')' : ''}`;

    return `
      <div class="bill-tear-off-line">
        <span class="bill-tear-off-badge">
          <i class="bi bi-scissors"></i> ${isMarathi ? 'फाडणी पावती / पोच पावती (कार्यालय प्रत)' : 'TEAR-OFF COUNTERFOIL / ACKNOWLEDGMENT SLIP (OFFICE COPY)'} <i class="bi bi-scissors"></i>
        </span>
      </div>

      <div class="bill-counterfoil-card">
        <div style="display:flex; justify-content:space-between; align-items:center; border-bottom:1px solid #cbd5e1; padding-bottom:4px; margin-bottom:6px;">
          <div style="font-weight:800; color:var(--bill-primary); font-size:8.5pt;">${HenuOsReportEngine.escapeHtml(socName)}</div>
          <div style="font-size:7.5pt; color:#64748b;">${isMarathi ? 'पावती / भरणा प्रत' : 'Payment Acknowledgment Slip'}</div>
        </div>

        <div class="bill-counterfoil-grid">
          <div>
            <div><strong>${isMarathi ? 'देयक क्रमांक' : 'Bill No'}:</strong> ${HenuOsReportEngine.escapeHtml(billNo)} &nbsp;|&nbsp; <strong>${isMarathi ? 'दिनांक' : 'Date'}:</strong> ${billDate}</div>
            <div><strong>${isMarathi ? 'सभासदाचे नाव' : 'Member Name'}:</strong> ${HenuOsReportEngine.escapeHtml(memName)}</div>
            <div><strong>${isMarathi ? 'सदनिका क्र.' : 'Flat / Unit'}:</strong> ${HenuOsReportEngine.escapeHtml(flatNo)}</div>
          </div>
          <div>
            <div><strong>${isMarathi ? 'अंतिम देय तारीख' : 'Due Date'}:</strong> <span style="color:var(--bill-accent); font-weight:700;">${dueDate}</span></div>
            <div style="margin-top:2px;"><strong>${isMarathi ? 'एकूण देय रक्कम' : 'Net Due Amount'}:</strong> <span style="font-size:9.5pt; font-weight:800; color:var(--bill-primary);">${HenuOsReportEngine.formatINR(netPayable)}</span></div>
          </div>
        </div>

        <div style="margin-top:6px; padding-top:4px; border-top:1px dashed #cbd5e1; font-size:7.5pt;">
          <span>${isMarathi ? 'भरणा प्रकार' : 'Payment Mode'}: [ &nbsp; ] Cheque &nbsp; [ &nbsp; ] UPI / NEFT &nbsp; [ &nbsp; ] Cash</span>
          &nbsp;&nbsp;&nbsp;&nbsp;
          <span>${isMarathi ? 'धनादेश / यूटीआर क्र.' : 'Cheque / UTR No'}: <span class="bill-fill-line"></span></span>
          &nbsp;&nbsp;
          <span>${isMarathi ? 'दिनांक' : 'Date'}: <span class="bill-fill-line" style="min-width:70px;"></span></span>
        </div>

        <div style="margin-top:6px; display:flex; justify-content:space-between; align-items:flex-end; font-size:7.5pt;">
          <div>
            ${isMarathi ? 'बँकेचे नाव' : 'Bank & Branch'}: <span class="bill-fill-line" style="min-width:180px;"></span>
          </div>
          <div style="text-align:right;">
            ${isMarathi ? 'अधिकृत सही व शिक्का' : 'Received By (Collector Sign & Stamp)'}: <span class="bill-fill-line" style="min-width:110px;"></span>
          </div>
        </div>
      </div>
    `;
  }

  // ═══════════════════════════════════════════════════════════
  // MAIN DISPATCH ROUTER (UNIFIED 6-FORMAT A4 ARCHITECTURE)
  // ═══════════════════════════════════════════════════════════
  function normalizeFormatKey(raw) {
    if (raw === 'NON_GST') return 'NON_GST_MULTI_RECEIPT';
    if (raw === 'GST_DETAILED') return 'GST_MULTI_RECEIPT';
    if (raw === 'GST_RECEIPT') return 'GST_SINGLE_RECEIPT';
    if (raw === 'MARATHI') return 'MARATHI_NON_GST_SINGLE';
    return raw || 'NON_GST_MULTI_RECEIPT';
  }

  function renderBillsDispatch(soc, bills, config, container) {
    const fmt = normalizeFormatKey(config.format);
    const isMarathi = fmt.startsWith('MARATHI');
    const isGst = fmt.startsWith('GST_');
    const receiptMode = fmt.endsWith('SINGLE') || fmt.endsWith('SINGLE_RECEIPT') ? 'single' : 'multi';

    let html = '';
    bills.forEach((bill, idx) => {
      const isLast = idx === bills.length - 1;
      html += renderUnifiedA4Bill(soc, bill, config, { isMarathi, isGst, receiptMode, isLast });
    });

    container.innerHTML = html;
    measureAndEnforceA4Fit(container);
  }

  function measureAndEnforceA4Fit(container) {
    const MAX_A4_PX = 1123; // 297mm at 96dpi
    const pages = container.querySelectorAll('.bill-page');
    const overflowBills = [];

    pages.forEach(page => {
      page.classList.remove('u-compact');
      if (page.scrollHeight > MAX_A4_PX) {
        page.classList.add('u-compact');
      }
      if (page.scrollHeight > MAX_A4_PX + 4) {
        const billNo = page.getAttribute('data-bill-no') || 'Unknown';
        overflowBills.push(billNo);
        if (!page.querySelector('.u-fit-warning')) {
          const warn = document.createElement('div');
          warn.className = 'u-fit-warning no-print';
          warn.textContent = `A4 Fit Notice: Bill ${billNo} exceeds 1 A4 page height (${page.scrollHeight}px). All records are preserved without clipping.`;
          page.insertBefore(warn, page.firstChild);
        }
      }
    });

    const bar = document.getElementById('fitWarningBar');
    if (bar) {
      if (overflowBills.length > 0) {
        bar.style.display = 'block';
        bar.textContent = `A4 Single-Page Fit Warning for Bill(s): ${overflowBills.join(', ')}. All financial and receipt rows are preserved without truncation.`;
      } else {
        bar.style.display = 'none';
        bar.textContent = '';
      }
    }
  }

  function esc(v) {
    return HenuOsReportEngine.escapeHtml(v == null ? '' : String(v));
  }

  function fmtAmt(v) {
    return Number(v || 0).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  function classifyGstHead(name) {
    const n = (name || '').toLowerCase();
    if (n.includes('property') || n.includes('water') || n.includes('elect') || n.includes('n.a.') || n.includes('na tax')) {
      return 'non_gst';
    }
    if (n.includes('non-occ') || n.includes('non occ') || n.includes('parking') || n.includes('bank') ||
        n.includes('transfer') || n.includes('tower') || n.includes('interest') || n.includes('penalty') ||
        n.includes('other income')) {
      return 'gst';
    }
    return 'exempt';
  }

  function renderUnifiedA4Bill(soc, bill, config, opts) {
    const { isMarathi, isGst, receiptMode, isLast } = opts;
    const m = bill.member || {};
    const socName = isMarathi
      ? (soc.SocMarName || soc.socmarname || soc.SocietyName || soc.societyname || 'सहकारी गृहनिर्माण संस्था मर्या.')
      : (soc.SocietyName || soc.societyname || soc.name || 'CO-OPERATIVE HOUSING SOCIETY LTD.');
    const regNo = soc.RegistrationNo || soc.registrationno || '-';
    const addr = [soc.Address || soc.address, soc.City || soc.city, soc.Pincode || soc.pincode].filter(Boolean).join(', ') || '-';
    const email = soc.Email || soc.email || '-';
    const phone = soc.Phone || soc.phone || '-';
    const pan = soc.PANNumber || soc.pannumber || '-';
    const gstin = soc.GSTNumber || soc.gstnumber || '-';
    const sac = bill.sacCode || soc.HSNCode || soc.hsncode || '999598';
    const logoPath = config.logoDataUrl || soc.LogoPath || soc.logopath || '';
    const signImage = (config.sign !== 'none' && config.signImageDataUrl) ? config.signImageDataUrl : '';
    const signImgHtml = signImage ? `<img src="${esc(signImage)}" alt="Sign" style="max-height:36px;max-width:130px;object-fit:contain;display:block;margin-left:auto;margin-bottom:2px;">` : '';

    const billNo = bill.billNo || '-';
    const invoiceNo = bill.invoiceNo || billNo;
    const billDate = isMarathi ? formatMarathiDate(bill.billDate) : HenuOsReportEngine.formatDate(bill.billDate);
    const invoiceDate = bill.invoiceDate ? (isMarathi ? formatMarathiDate(bill.invoiceDate) : HenuOsReportEngine.formatDate(bill.invoiceDate)) : billDate;
    const dueDate = isMarathi ? formatMarathiDate(bill.dueDate) : HenuOsReportEngine.formatDate(bill.dueDate);
    const period = bill.period || '-';
    const regDate = soc.StartingYear || soc.startingyear || '';
    const telPart = (phone && phone !== '-') ? ` | ${isMarathi ? 'दूरध्वनी:' : 'Tel:'} ${esc(phone)}` : '';
    const panPart = (pan && pan !== '-') ? ` | ${isMarathi ? 'पॅन:' : 'PAN:'} ${esc(pan)}` : '';

    const items = bill.items || [];
    const currentBill = Number(bill.principalAmount || 0);
    const cgstAmt = isGst ? Number(bill.cgstAmt || 0) : 0;
    const sgstAmt = isGst ? Number(bill.sgstAmt || 0) : 0;
    const igstAmt = isGst ? Number(bill.igstAmt || 0) : 0;
    const cgstPct = Number(bill.cgstPct || soc.CGSTPct || 9);
    const sgstPct = Number(bill.sgstPct || soc.SGSTPct || 9);
    const prevPrin = Number(bill.prevArrears || 0);
    const prevInt = Number(bill.interestAmount || bill.interest || 0);
    const totalArrears = prevPrin + prevInt;
    const advanceAmt = Number(bill.advanceAmount || 0);
    const lateFees = Number(bill.lateFees || 0);
    const totalDues = Number(bill.totalAmount || (currentBill + cgstAmt + sgstAmt + igstAmt + totalArrears + lateFees - advanceAmt));
    const words = isMarathi
      ? (bill.amountInWordsMarathi || `रुपये ${fmtAmt(totalDues)} फक्त`)
      : (bill.amountInWords || `${fmtAmt(totalDues)} Only`);

    const bankName = config.bankName || soc.BankName || soc.bankname || '';
    const accNo = config.bankAccountNo || soc.BankAccountNo || soc.bankaccountno || '';
    const ifsc = config.ifscCode || soc.IFSCCode || soc.ifsccode || '';
    const upiId = config.upiId || soc.UpiId || soc.upiId || '';
    const upiPayee = config.upiPayeeName || socName;
    const showQrLogo = true; // HENU-OS.png embedded on every QR by default
    const showQr = (config.qr || 'upi').toLowerCase() !== 'none';
    const upiUri = (showQr && upiId)
      ? `upi://pay?pa=${encodeURIComponent(upiId)}&pn=${encodeURIComponent(upiPayee)}&am=${totalDues.toFixed(2)}&cu=INR&tn=${encodeURIComponent('Bill ' + billNo)}`
      : '';
    const qrSvg = (upiUri && window.HenuUpiQr)
      ? window.HenuUpiQr.toSvg(upiUri, { showLogo: showQrLogo, logoUrl: config.qrLogoUrl || '../../../HENU-OS.png' })
      : '';
    const qrHtml = (showQr && qrSvg)
      ? `<div class="u-qr-cta">
           <span class="u-qr-arrow-pill">${isMarathi ? 'स्कॅन करा &rarr;' : 'Scan to Pay &rarr;'}</span>
           <div class="u-qr-box">${qrSvg}</div>
         </div>`
      : '';

    const receipts = bill.receipts || [];
    const totalReceived = receipts.reduce((s, r) => s + Number(r.amount || 0), 0);
    const statusClass = (totalDues > 0 && totalReceived >= totalDues) ? 'paid' : (totalReceived > 0 ? 'partial' : 'due');
    const statusText = statusClass === 'paid'
      ? (isMarathi ? 'भरणा पूर्ण' : 'PAID')
      : (statusClass === 'partial' ? (isMarathi ? 'अंशतः भरणा' : 'PARTIAL') : (isMarathi ? 'देय' : 'DUE'));

    const socInitials = socName.split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toUpperCase() || 'HS';
    const regLine = [
      (regNo && regNo !== '-') ? `${isMarathi ? 'नोंदणी क्र.:' : 'Reg. No.:'} ${esc(regNo)}` : '',
      regDate ? `${isMarathi ? 'दिनांक:' : 'Date:'} ${esc(regDate)}` : '',
      (addr && addr !== '-') ? `${isMarathi ? 'पत्ता:' : 'Address:'} ${esc(addr)}` : ''
    ].filter(Boolean).join(' &nbsp;|&nbsp; ');
    const contactLine = [
      (email && email !== '-') ? `${isMarathi ? 'ई-मेल:' : 'Email:'} ${esc(email)}` : '',
      telPart ? telPart.replace(/^ \| /, '') : '',
      panPart ? panPart.replace(/^ \| /, '') : ''
    ].filter(Boolean).join(' &nbsp;|&nbsp; ');

    const floorBldgVal = [m.floor, m.building].filter(v => v && String(v).trim() && String(v).trim() !== '-').join(' / ');
    const areaVal = Number(m.areaSqft || 0) > 0 ? `${esc(m.areaSqft)} Sq.Ft.` : '';
    const contactVal = (m.contactNo && String(m.contactNo).trim() && String(m.contactNo).trim() !== '-') ? esc(m.contactNo) : '';

    const payLines = [
      bankName ? `<div><strong>${isMarathi ? 'बँक:' : 'Bank:'}</strong> ${esc(bankName)}</div>` : '',
      (accNo || ifsc) ? `<div>${accNo ? `<strong>${isMarathi ? 'खाते क्र.:' : 'A/c No.:'}</strong> ${esc(accNo)}` : ''}${accNo && ifsc ? ' &nbsp;|&nbsp; ' : ''}${ifsc ? `<strong>IFSC:</strong> ${esc(ifsc)}` : ''}</div>` : '',
      (showQr && upiId) ? `<div><strong>UPI ID:</strong> ${esc(upiId)}${upiPayee && upiPayee !== socName ? ` (${esc(upiPayee)})` : ''}</div>` : ''
    ].filter(Boolean).join('');

    let particularsRows = '';
    let gstBreakdownHtml = '';

    if (!isGst) {
      const subtotal = items.reduce((s, it) => s + Number(it.amount || 0), 0) || currentBill;
      particularsRows = `
        <tr class="u-sec-hdr"><td colspan="3">${isMarathi ? 'देखभाल शुल्क (NON-GST ACCOUNT)' : 'NON-GST ACCOUNT'}</td></tr>
        ${items.length
          ? items.map(it => `<tr><td>${esc(isMarathi ? translateMarathiHead(it.accountName) : it.accountName)}</td><td class="right">${fmtAmt(it.amount)}</td><td></td></tr>`).join('')
          : `<tr><td>${isMarathi ? 'मासिक देखभाल शुल्क' : 'Maintenance Charges'}</td><td class="right">${fmtAmt(subtotal)}</td><td></td></tr>`}
        <tr class="u-subtot-row"><td colspan="2" class="right">${isMarathi ? 'उपएकूण:' : 'SUBTOTAL:'}</td><td class="right">${fmtAmt(subtotal)}</td></tr>
      `;
    } else {
      const g1 = [], g2 = [], g3 = [];
      items.forEach(it => {
        const bucket = classifyGstHead(it.accountName);
        if (bucket === 'non_gst') g1.push(it);
        else if (bucket === 'gst') g3.push(it);
        else g2.push(it);
      });
      const sum = arr => arr.reduce((s, x) => s + Number(x.amount || 0), 0);
      const t1 = sum(g1), t2 = sum(g2), t3 = sum(g3);
      const renderBucket = (title, arr, sub) => `
        <tr class="u-sec-hdr"><td colspan="3">${title}</td></tr>
        ${arr.length
          ? arr.map(it => `<tr><td>${esc(it.accountName)}</td><td class="right">${fmtAmt(it.amount)}</td><td></td></tr>`).join('')
          : `<tr><td style="color:#64748b;">—</td><td class="right">0.00</td><td></td></tr>`}
        <tr class="u-subtot-row"><td colspan="2" class="right">SUBTOTAL:</td><td class="right">${fmtAmt(sub)}</td></tr>
      `;
      particularsRows =
        renderBucket('1. NON-GST APPLICABLE ACCOUNT', g1, t1) +
        renderBucket('2. EXEMPT-GST ACCOUNT', g2, t2) +
        renderBucket('3. GST APPLICABLE ACCOUNT', g3, t3);

      gstBreakdownHtml = `
        <tr><td>Total GST Account Head:</td><td class="right">₹ ${fmtAmt(t3)}</td></tr>
        <tr><td>CGST @ ${cgstPct}%:</td><td class="right">₹ ${fmtAmt(cgstAmt)}</td></tr>
        <tr><td>SGST @ ${sgstPct}%:</td><td class="right">₹ ${fmtAmt(sgstAmt)}</td></tr>
        ${igstAmt > 0 ? `<tr><td>IGST:</td><td class="right">₹ ${fmtAmt(igstAmt)}</td></tr>` : ''}
        <tr><td>Total GST Account Head + GST:</td><td class="right">₹ ${fmtAmt(t3 + cgstAmt + sgstAmt + igstAmt)}</td></tr>
        <tr><td>Total Non-GST + Exempt GST:</td><td class="right">₹ ${fmtAmt(t1 + t2)}</td></tr>
      `;
    }

    let receiptHtml = '';

    if (receiptMode === 'single') {
      const r0 = receipts[0] || {};
      const rAmt = r0.amount != null ? fmtAmt(r0.amount) : '0.00';
      const rWords = isMarathi
        ? (r0.amountInWordsMarathi || (r0.amount != null ? `रुपये ${rAmt} फक्त` : '-'))
        : (r0.amountInWords || '-');
      receiptHtml = `
        <div class="u-receipt-tear">
          <div class="u-receipt-banner">${isMarathi ? 'पावती (RECEIPT)' : 'RECEIPT'}</div>
          <div class="u-receipt-meta">
            <div><span class="u-k">${isMarathi ? 'पावती क्र.:' : 'Receipt No.:'}</span> <strong>${esc(r0.receiptNo || '-')}</strong></div>
            <div><span class="u-k">${isMarathi ? 'दिनांक:' : 'Date:'}</span> <strong>${esc(r0.receiptDate ? (isMarathi ? formatMarathiDate(r0.receiptDate) : HenuOsReportEngine.formatDate(r0.receiptDate)) : '-')}</strong></div>
            <div><span class="u-k">${isMarathi ? 'संबंधित देयक क्र.:' : 'Against Bill No.:'}</span> <strong>${esc(billNo)}</strong></div>
            <div><span class="u-k">${isMarathi ? 'सभासद:' : 'Received From:'}</span> <strong>${esc(m.memName || '-')}</strong></div>
            <div><span class="u-k">${isMarathi ? 'सदनिका / विंग:' : 'Flat / Wing:'}</span> <strong>${esc(m.flatNo || '-')} / ${esc(m.wing || '-')}</strong></div>
            <div><span class="u-k">${isMarathi ? 'भरणा प्रकार:' : 'Payment Mode:'}</span> <strong>${esc(r0.paymentMode || '-')}</strong></div>
            <div><span class="u-k">${isMarathi ? 'धनादेश / UTR:' : 'Instrument / UTR:'}</span> <strong>${esc(r0.instrumentNo || '-')}</strong></div>
            <div><span class="u-k">${isMarathi ? 'बँक:' : 'Bank:'}</span> <strong>${esc(r0.bankName || '-')}</strong></div>
            <div><span class="u-k">${isMarathi ? 'प्राप्त रक्कम:' : 'Amount Received:'}</span> <strong>₹ ${rAmt}</strong></div>
          </div>
          <div style="font-size:7.5pt;display:flex;justify-content:space-between;align-items:flex-end;">
            <span><strong>${isMarathi ? 'अक्षरी रक्कम:' : 'Amount in Words:'}</strong> ${esc(rWords)}<br><em>${isMarathi ? '*धनादेश वटल्यावरच पावती ग्राह्य राहील.' : '*Subject to realisation of cheque(s), where applicable.'}</em></span>
            <span style="text-align:right;font-weight:700;color:var(--bill-primary);">${isMarathi ? `करिता ${esc(socName)}` : `For ${esc(socName)}`}<br><span style="font-weight:600;color:#475569;">${isMarathi ? 'अध्यक्ष / सचिव / खजिनदार' : 'Chairman / Secretary / Treasurer'}</span></span>
          </div>
        </div>
      `;
    } else {
      const rRows = receipts.length
        ? receipts.map(r => `
            <tr>
              <td>${esc(r.receiptNo || '-')}</td>
              <td>${esc(r.receiptDate ? (isMarathi ? formatMarathiDate(r.receiptDate) : HenuOsReportEngine.formatDate(r.receiptDate)) : '-')}</td>
              <td>${esc(r.paymentMode || '-')}</td>
              <td>${esc(r.instrumentNo || '-')}</td>
              <td>${esc(r.bankName || '-')}</td>
              <td class="right"><strong>₹ ${fmtAmt(r.amount)}</strong></td>
            </tr>`).join('')
        : `<tr><td colspan="6" class="center" style="color:#64748b;">${isMarathi ? 'संबंधित पावती नोंद आढळली नाही.' : 'No linked receipts recorded for this bill.'}</td></tr>`;

      receiptHtml = `
        <div class="u-receipt-tear">
          <div class="u-receipt-banner">${isMarathi ? 'पावती तपशील (RECEIPT)' : 'RECEIPT'}</div>
          <div style="font-size:8pt;margin-bottom:4px;display:flex;justify-content:space-between;">
            <span>${isMarathi ? 'खालील सभासदाकडून भरणा प्राप्त झाला:' : 'Received with thanks from:'} <strong>${esc(m.memName || '-')}</strong> | ${isMarathi ? 'फ्लॅट:' : 'Flat:'} <strong>${esc(m.flatNo || '-')}</strong> | ${isMarathi ? 'विंग:' : 'Wing:'} <strong>${esc(m.wing || '-')}</strong></span>
            <span>${isMarathi ? 'देयक क्र.:' : 'Bill No.:'} <strong>${esc(billNo)}</strong></span>
          </div>
          <table class="u-table" style="margin-bottom:4px;">
            <thead>
              <tr>
                <th>${isMarathi ? 'पावती क्र.' : 'Receipt No.'}</th>
                <th>${isMarathi ? 'दिनांक' : 'Date'}</th>
                <th>${isMarathi ? 'भरणा प्रकार' : 'Payment Mode'}</th>
                <th>${isMarathi ? 'धनादेश / UTR' : 'Instrument / UTR'}</th>
                <th>${isMarathi ? 'बँक' : 'Bank'}</th>
                <th class="right">${isMarathi ? 'रक्कम' : 'Amount'}</th>
              </tr>
            </thead>
            <tbody>${rRows}</tbody>
          </table>
          <div style="font-size:7.5pt;display:flex;justify-content:space-between;align-items:flex-end;">
            <span><strong>${isMarathi ? 'एकूण प्राप्त रक्कम:' : 'Total Received:'} ₹ ${fmtAmt(totalReceived)}</strong> &nbsp;|&nbsp; <em>${isMarathi ? '*धनादेश वटल्यावरच पावती ग्राह्य राहील.' : '*Subject to realisation of cheque(s), where applicable.'}</em></span>
            <span style="text-align:right;font-weight:700;color:var(--bill-primary);">${isMarathi ? `करिता ${esc(socName)}` : `For ${esc(socName)}`}<br><span style="font-weight:600;color:#475569;">${isMarathi ? 'अध्यक्ष / सचिव / खजिनदार' : 'Chairman / Secretary / Treasurer'}</span></span>
          </div>
        </div>
      `;
    }

    const rawNotes = (config.notes || bill.notes || '').trim();
    const noteLines = rawNotes
      ? rawNotes.split(/\r?\n/).map(s => s.trim()).filter(Boolean)
      : [];
    const notesBlockHtml = noteLines.length
      ? `<div class="u-notes-block">
           <div class="u-meta-col-title">${isMarathi ? 'महत्त्वाच्या सूचना' : 'NOTES / INSTRUCTIONS'}</div>
           <div style="font-size:7.3pt;color:var(--bill-text-muted);line-height:1.35;">
             ${noteLines.map(l => `<div>${esc(l)}</div>`).join('')}
           </div>
         </div>`
      : '';

    return `
      <div class="bill-page ${isLast ? '' : 'page-break'}" data-bill-no="${esc(billNo)}">
        <div class="u-exec-header">
          <div class="u-exec-left">
            ${logoPath ? `<img class="u-soc-logo" src="${esc(logoPath)}" alt="Logo" onerror="this.style.display='none'">` : `<div class="u-soc-monogram">${esc(socInitials)}</div>`}
            <div>
              <div class="u-soc-name">${esc(socName)}</div>
              ${regLine ? `<div class="u-soc-sub">${regLine}</div>` : ''}
              ${contactLine ? `<div class="u-soc-sub">${contactLine}</div>` : ''}
              ${isGst && (gstin !== '-' || sac) ? `<div class="u-soc-tax">${gstin !== '-' ? `GSTIN: ${esc(gstin)}` : ''}${gstin !== '-' && sac ? ' &nbsp;|&nbsp; ' : ''}${sac ? `SAC: ${esc(sac)}` : ''}</div>` : ''}
            </div>
          </div>
          <div class="u-exec-right">
            <div class="u-status-stamp ${statusClass}">${statusText}</div>
            <div class="u-doc-title-block">
              <div class="u-doc-title">${isMarathi ? 'मासिक देखभाल देयक' : (isGst ? 'GST INVOICE' : 'MAINTENANCE BILL')}</div>
              <div class="u-doc-subtitle">${isMarathi ? (receiptMode === 'single' ? 'एकल पावती' : 'एकत्रित पावती') : (receiptMode === 'single' ? 'Bill &amp; Single Receipt' : 'Bill &amp; Receipt Ledger')}</div>
            </div>
          </div>
        </div>

        <div class="u-meta-grid">
          <div class="u-meta-pane">
            <div class="u-meta-col-title">${isMarathi ? 'सभासदांची माहिती' : 'MEMBER DETAILS'}</div>
            <div class="u-kv-grid">
              <div class="u-kv-row"><span class="u-k">${isMarathi ? 'सदनिका क्र.:' : 'Flat No.:'}</span><span class="u-v">${esc(m.flatNo || '-')}</span></div>
              ${(m.wing && m.wing !== '-') ? `<div class="u-kv-row"><span class="u-k">${isMarathi ? 'विंग:' : 'Wing:'}</span><span class="u-v">${esc(m.wing)}</span></div>` : ''}
              <div class="u-kv-row" style="grid-column:span 2;"><span class="u-k">${isMarathi ? 'सभासदाचे नाव:' : 'Name:'}</span><span class="u-v">${esc(m.memName || '-')}</span></div>
              ${floorBldgVal ? `<div class="u-kv-row"><span class="u-k">${isMarathi ? 'मजला / इमारत:' : 'Floor / Bldg:'}</span><span class="u-v">${esc(floorBldgVal)}</span></div>` : ''}
              ${areaVal ? `<div class="u-kv-row"><span class="u-k">${isMarathi ? 'क्षेत्रफळ:' : 'Area:'}</span><span class="u-v">${areaVal}</span></div>` : ''}
              ${contactVal ? `<div class="u-kv-row" style="grid-column:span 2;"><span class="u-k">${isMarathi ? 'संपर्क:' : 'Contact:'}</span><span class="u-v">${contactVal}</span></div>` : ''}
            </div>
          </div>
          <div class="u-meta-pane">
            <div class="u-meta-col-title teal">${isMarathi ? 'देयक तपशील' : (isGst ? 'INVOICE DETAILS' : 'BILL DETAILS')}</div>
            ${isGst ? `<div class="u-kv-row"><span class="u-k">Invoice No.:</span><span class="u-v">${esc(invoiceNo)}</span></div>` : ''}
            <div class="u-kv-row"><span class="u-k">${isMarathi ? 'देयक क्रमांक:' : 'Bill No.:'}</span><span class="u-v">${esc(billNo)}</span></div>
            ${isGst ? `<div class="u-kv-row"><span class="u-k">Invoice Date:</span><span class="u-v">${esc(invoiceDate)}</span></div>` : ''}
            <div class="u-kv-row"><span class="u-k">${isMarathi ? 'देयक दिनांक:' : 'Bill Date:'}</span><span class="u-v">${esc(billDate)}</span></div>
            <div class="u-kv-row"><span class="u-k">${isMarathi ? 'देय दिनांक:' : 'Due Date:'}</span><span class="u-v">${esc(dueDate)}</span></div>
            <div class="u-kv-row"><span class="u-k">${isMarathi ? 'देयक कालावधी:' : 'Billing Period:'}</span><span class="u-v">${esc(period)}</span></div>
          </div>
        </div>

        <table class="u-table">
          <thead>
            <tr>
              <th>${isMarathi ? 'तपशील' : 'PARTICULARS'}</th>
              <th class="right" style="width:95px;">${isMarathi ? 'रक्कम (₹)' : 'AMOUNT (₹)'}</th>
              <th class="right" style="width:95px;">${isMarathi ? 'एकूण (₹)' : 'TOTAL (₹)'}</th>
            </tr>
          </thead>
          <tbody>${particularsRows}</tbody>
        </table>

        <div class="u-summary-wrap">
          <div class="u-words-box">
            <div>
              <div class="u-meta-col-title">${isMarathi ? 'अक्षरी रक्कम' : 'AMOUNT IN WORDS'}</div>
              <div style="font-weight:700;color:var(--bill-navy);">${esc(words)}</div>
              ${notesBlockHtml}
            </div>
            <div style="font-size:7.5pt;color:var(--bill-text-muted);margin-top:6px;">
              ${isMarathi ? 'हे देयक HENU-OS प्रणालीद्वारे तयार केले आहे.' : 'This is a HENU-OS-generated bill.'}
            </div>
          </div>
          <table class="u-sum-table">
            ${gstBreakdownHtml}
            <tr><td>${isMarathi ? 'चालू देयक:' : 'Current Bill:'}</td><td class="right">₹ ${fmtAmt(currentBill)}</td></tr>
            <tr><td>${isMarathi ? 'मागील थकबाकी - मुद्दल:' : 'Previous Arrears - Principal:'}</td><td class="right">₹ ${fmtAmt(prevPrin)}</td></tr>
            <tr><td>${isMarathi ? 'मागील थकबाकी - व्याज:' : 'Previous Arrears - Interest:'}</td><td class="right">₹ ${fmtAmt(prevInt)}</td></tr>
            <tr><td>${isMarathi ? 'एकूण थकबाकी:' : 'Total Arrears:'}</td><td class="right">₹ ${fmtAmt(totalArrears)}</td></tr>
            <tr><td>${isMarathi ? 'आगाऊ रक्कम:' : 'Advance Amount:'}</td><td class="right">₹ ${fmtAmt(advanceAmt)}</td></tr>
            ${lateFees > 0 ? `<tr><td>${isMarathi ? 'इतर व्याज / विलंब शुल्क:' : 'Other Interest / Late Fees:'}</td><td class="right">₹ ${fmtAmt(lateFees)}</td></tr>` : ''}
            <tr class="u-dues-row"><td>${isMarathi ? 'एकूण देय रक्कम:' : 'TOTAL DUES:'}</td><td class="right">₹ ${fmtAmt(totalDues)}</td></tr>
          </table>
        </div>

        ${(payLines || qrHtml) ? `
        <div class="u-pay-strip">
          <div class="u-pay-info">
            <div class="u-meta-col-title teal">${isMarathi ? 'भरणा तपशील' : 'PAYMENT DETAILS'}</div>
            ${payLines || `<div style="color:#64748b;">${isMarathi ? 'QR कोड स्कॅन करून भरणा करा.' : 'Scan QR code to pay via UPI.'}</div>`}
          </div>
          ${qrHtml}
        </div>` : ''}

        <div class="u-sig-row">
          <span style="font-size:7.5pt;color:#64748b;">${isMarathi ? 'वेळेवर सहकार्याबद्दल धन्यवाद.' : 'Thank you for timely payment.'}</span>
          <div class="u-sig-box">
            ${signImgHtml}
            <div class="u-sig-line" style="${signImgHtml ? 'margin-top:2px;' : ''}">${isMarathi ? `करिता ${esc(socName)}` : `For ${esc(socName)}`}</div>
            <div style="font-size:7.5pt;color:#475569;">${isMarathi ? 'अध्यक्ष / सचिव / खजिनदार' : 'Chairman / Secretary / Treasurer'}</div>
          </div>
        </div>

        ${receiptHtml}

        <div class="u-footer">
          ${esc(socName)} &nbsp;|&nbsp; E. &amp; O.E.
        </div>
      </div>
    `;
  }

  window.HenuBillFormatEngine = {
    normalizeFormatKey,
    renderBillsDispatch,
    renderUnifiedA4Bill,
    measureAndEnforceA4Fit
  };

  /* Legacy renderers retained below for reference only */

  // ═══════════════════════════════════════════════════════════
  // FORMAT 1: GST DETAILED (Full A4 Tax Invoice)
  // ═══════════════════════════════════════════════════════════
  function renderGstDetailed(soc, bill, config, isLast, idx) {
    const socName = soc.SocietyName || soc.societyname || soc.name || 'CO-OPERATIVE HOUSING SOCIETY LTD.';
    const regNo = soc.RegistrationNo || soc.registrationno || '';
    const pan = soc.PANNumber || soc.pannumber || soc.pan || '';
    const gstin = soc.GSTNumber || soc.gstnumber || soc.gstin || '';
    const addr = soc.Address || soc.address || '';
    const bankName = soc.BankName || soc.bankname || '';
    const accNo = soc.BankAccountNo || soc.bankaccountno || '';
    const ifsc = soc.IFSCCode || soc.ifsccode || '';

    const mem = bill.member || {};
    const items = bill.items || [];
    const isPageBreak = config.newpage ? true : !isLast;
    const netPayable = bill.netPayable || bill.totalAmount || 0;
    const words = HenuOsReportEngine.numberToWordsINR(netPayable);

    let chargeRows = '';
    let subtotalTaxable = 0;
    let subtotalCgst = 0;
    let subtotalSgst = 0;
    let subtotalTotal = 0;

    if (items.length > 0) {
      items.forEach((it, itIdx) => {
        const amt = it.amount || 0;
        if (!config.blankhead && amt === 0) return;
        const taxVal = it.taxable !== undefined ? it.taxable : amt;
        const cgst = it.cgst || (bill.isGst ? Math.round(taxVal * 0.09) : 0);
        const sgst = it.sgst || (bill.isGst ? Math.round(taxVal * 0.09) : 0);
        const rowTot = taxVal + cgst + sgst;

        subtotalTaxable += taxVal;
        subtotalCgst += cgst;
        subtotalSgst += sgst;
        subtotalTotal += rowTot;

        chargeRows += `
          <tr>
            ${config.srno ? `<td class="center" style="width:30px;">${itIdx + 1}</td>` : ''}
            <td>${HenuOsReportEngine.escapeHtml(it.accountName || it.description || 'Maintenance Charge')}</td>
            <td class="center" style="width:70px;">${HenuOsReportEngine.escapeHtml(it.sac || bill.sacCode || '999598')}</td>
            <td class="right" style="width:85px;">${HenuOsReportEngine.formatINR(taxVal)}</td>
            <td class="right" style="width:70px;">${HenuOsReportEngine.formatINR(cgst)}</td>
            <td class="right" style="width:70px;">${HenuOsReportEngine.formatINR(sgst)}</td>
            <td class="right" style="width:90px; font-weight:700;">${HenuOsReportEngine.formatINR(rowTot)}</td>
          </tr>
        `;
      });
    } else {
      const pAmt = bill.principalAmount || 0;
      const cgst = bill.cgstAmt || 0;
      const sgst = bill.sgstAmt || 0;
      subtotalTaxable = pAmt;
      subtotalCgst = cgst;
      subtotalSgst = sgst;
      subtotalTotal = bill.totalAmount || (pAmt + cgst + sgst);

      chargeRows = `
        <tr>
          ${config.srno ? `<td class="center">1</td>` : ''}
          <td>Society Maintenance Assessment Charges</td>
          <td class="center">${HenuOsReportEngine.escapeHtml(bill.sacCode || '999598')}</td>
          <td class="right">${HenuOsReportEngine.formatINR(pAmt)}</td>
          <td class="right">${HenuOsReportEngine.formatINR(cgst)}</td>
          <td class="right">${HenuOsReportEngine.formatINR(sgst)}</td>
          <td class="right" style="font-weight:700;">${HenuOsReportEngine.formatINR(subtotalTotal)}</td>
        </tr>
      `;
    }

    return `
      <div class="bill-page ${isPageBreak ? 'page-break' : ''}">
        <header class="bill-header">
          <div class="bill-header-left">
            <div class="bill-soc-name">${HenuOsReportEngine.escapeHtml(socName)}</div>
            <div class="bill-soc-meta">
              ${regNo ? `Reg. No: <strong>${HenuOsReportEngine.escapeHtml(regNo)}</strong> | ` : ''}
              ${pan ? `PAN: <strong>${HenuOsReportEngine.escapeHtml(pan)}</strong> | ` : ''}
              ${gstin ? `GSTIN: <strong>${HenuOsReportEngine.escapeHtml(gstin)}</strong> (State: 27)` : ''}
            </div>
            <div class="bill-soc-meta">${HenuOsReportEngine.escapeHtml(addr)}</div>
          </div>
        </header>

        <div class="bill-title-bar">
          <div class="bill-doc-title">${HenuOsReportEngine.escapeHtml(config.heading || 'TAX INVOICE')}</div>
          <div class="bill-doc-period">Billing Period: ${HenuOsReportEngine.escapeHtml(bill.period || HenuOsReportEngine.formatDate(bill.billDate))}</div>
        </div>

        <div class="bill-meta-grid">
          <div class="bill-meta-box">
            <div class="bill-meta-title">Bill To (Member Details)</div>
            <div class="bill-meta-row"><span class="bill-meta-label">Member Name:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.memName || mem.name || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Flat / Unit:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.flatNo || mem.flat || '-')}${config.bldg && mem.wing ? ' (' + HenuOsReportEngine.escapeHtml(mem.wing) + ')' : ''}${config.bldg && mem.building ? ', ' + HenuOsReportEngine.escapeHtml(mem.building) : ''}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Member Code:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.memCode || mem.code || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Area (Sq. Ft):</span><span class="bill-meta-val">${mem.areaSqft || mem.area || '-'}</span></div>
            ${mem.panNo ? `<div class="bill-meta-row"><span class="bill-meta-label">Member PAN:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.panNo)}</span></div>` : ''}
          </div>

          <div class="bill-meta-box">
            <div class="bill-meta-title">Invoice &amp; Tax Details</div>
            <div class="bill-meta-row"><span class="bill-meta-label">Invoice No:</span><span class="bill-meta-val" style="color:var(--bill-primary); font-weight:800;">${HenuOsReportEngine.escapeHtml(bill.billNo || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Invoice Date:</span><span class="bill-meta-val">${HenuOsReportEngine.formatDate(bill.billDate)}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Due Date:</span><span class="bill-meta-val" style="color:var(--bill-accent); font-weight:700;">${HenuOsReportEngine.formatDate(bill.dueDate)}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Reverse Charge:</span><span class="bill-meta-val">No</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Place of Supply:</span><span class="bill-meta-val">27 - Maharashtra</span></div>
          </div>
        </div>

        <div class="bill-table-wrapper">
          <table class="bill-table">
            <thead>
              <tr>
                ${config.srno ? `<th class="center" style="width:30px;">Sr</th>` : ''}
                <th>Particulars / Description</th>
                <th class="center" style="width:70px;">SAC</th>
                <th class="right" style="width:85px;">Taxable (₹)</th>
                <th class="right" style="width:70px;">CGST 9%</th>
                <th class="right" style="width:70px;">SGST 9%</th>
                <th class="right" style="width:90px;">Total (₹)</th>
              </tr>
            </thead>
            <tbody>
              ${chargeRows}
              <tr style="background:#e2e8f0; font-weight:bold;">
                ${config.srno ? `<td></td>` : ''}
                <td>Current Month Total Charges</td>
                <td class="center">-</td>
                <td class="right">${HenuOsReportEngine.formatINR(subtotalTaxable)}</td>
                <td class="right">${HenuOsReportEngine.formatINR(subtotalCgst)}</td>
                <td class="right">${HenuOsReportEngine.formatINR(subtotalSgst)}</td>
                <td class="right">${HenuOsReportEngine.formatINR(subtotalTotal)}</td>
              </tr>
            </tbody>
          </table>
        </div>

        <div class="bill-summary-grid">
          <div class="bill-words-box">
            <div>
              <div style="font-weight:700; color:var(--bill-primary); margin-bottom:2px;">Amount in Words:</div>
              <div style="font-style:italic; line-height:1.3;">${HenuOsReportEngine.escapeHtml(words)}</div>
            </div>

            <div style="display:flex; justify-content:space-between; align-items:center; margin-top:8px;">
              <div class="bill-payment-box" style="margin-bottom:0; flex:1; margin-right:8px;">
                <div>
                  <div style="font-weight:700; font-size:7.5pt; color:var(--bill-primary); margin-bottom:1px;">Bank Account for Payment:</div>
                  <div style="font-size:7.5pt;">Bank: <strong>${HenuOsReportEngine.escapeHtml(bankName || 'Society Bank')}</strong></div>
                  ${accNo ? `<div style="font-size:7.5pt;">A/C: <strong>${HenuOsReportEngine.escapeHtml(accNo)}</strong> | IFSC: <strong>${HenuOsReportEngine.escapeHtml(ifsc)}</strong></div>` : ''}
                </div>
              </div>
              ${config.qr !== 'none' ? getUpiQrSvg(socName, netPayable) : ''}
            </div>
          </div>

          <div>
            <table class="bill-totals-table">
              <tr>
                <td>Current Bill Amount:</td>
                <td class="right" style="font-weight:700;">${HenuOsReportEngine.formatINR(subtotalTotal)}</td>
              </tr>
              ${config.arrears ? `
                <tr>
                  <td>Previous Dues (Principal):</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.prevArrears || 0)}</td>
                </tr>
                <tr>
                  <td>Interest on Arrears @ 21%:</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.interest || 0)}</td>
                </tr>
                ${(bill.advanceCredit && bill.advanceCredit > 0) ? `
                  <tr>
                    <td>Less: Advance Credit:</td>
                    <td class="right" style="color:var(--bill-accent);">(-) ${HenuOsReportEngine.formatINR(bill.advanceCredit)}</td>
                  </tr>
                ` : ''}
              ` : `
                <tr>
                  <td>Previous Balance:</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.prevArrears || 0)}</td>
                </tr>
              `}
              <tr class="grand-total">
                <td><strong>NET PAYABLE AMOUNT:</strong></td>
                <td class="right" style="color:var(--bill-primary); font-size:10pt;"><strong>${HenuOsReportEngine.formatINR(netPayable)}</strong></td>
              </tr>
            </table>
          </div>
        </div>

        <div class="bill-terms" style="margin-top:6px; margin-bottom:8px; padding:4px 8px; background:#f8fafc; border:1px solid var(--bill-border); border-radius:3px; font-size:7pt; color:#475569; line-height:1.35;">
          <strong>TERMS:</strong> 1. Please pay on or before Due Date to avoid interest. 2. As per CHS Bye-Law 68, simple interest @ 21% p.a. will be levied after due date. 3. Cheques subject to realization.
        </div>

        <footer class="bill-footer" style="display:flex; justify-content:space-between; align-items:flex-end;">
          <div style="width:140px; text-align:center;">
            <div style="border-top:1px solid #94a3b8; padding-top:4px; font-size:7.5pt; font-weight:600; color:#475569;">Accountant / Manager</div>
          </div>
          ${getSignBlock(socName, config.sign, false)}
        </footer>

        ${config.receipt ? getCounterfoilSlipHtml(soc, bill, mem, netPayable, false) : ''}
      </div>
    `;
  }

  // ═══════════════════════════════════════════════════════════
  // FORMAT 2: GST RECEIPT (Tax Invoice with Perforated Counterfoil)
  // ═══════════════════════════════════════════════════════════
  function renderGstReceipt(soc, bill, config, isLast, idx) {
    const socName = soc.SocietyName || soc.societyname || soc.name || 'CO-OPERATIVE HOUSING SOCIETY LTD.';
    const regNo = soc.RegistrationNo || soc.registrationno || '';
    const pan = soc.PANNumber || soc.pannumber || soc.pan || '';
    const gstin = soc.GSTNumber || soc.gstnumber || soc.gstin || '';
    const addr = soc.Address || soc.address || '';
    const bankName = soc.BankName || soc.bankname || '';
    const accNo = soc.BankAccountNo || soc.bankaccountno || '';
    const ifsc = soc.IFSCCode || soc.ifsccode || '';

    const mem = bill.member || {};
    const items = bill.items || [];
    const isPageBreak = config.newpage ? true : !isLast;
    const netPayable = bill.netPayable || bill.totalAmount || 0;
    const words = HenuOsReportEngine.numberToWordsINR(netPayable);

    let chargeRows = '';
    let subtotalTaxable = 0;
    let subtotalCgst = 0;
    let subtotalSgst = 0;
    let subtotalTotal = 0;

    if (items.length > 0) {
      items.forEach((it, itIdx) => {
        const amt = it.amount || 0;
        if (!config.blankhead && amt === 0) return;
        const taxVal = it.taxable !== undefined ? it.taxable : amt;
        const cgst = it.cgst || (bill.isGst ? Math.round(taxVal * 0.09) : 0);
        const sgst = it.sgst || (bill.isGst ? Math.round(taxVal * 0.09) : 0);
        const rowTot = taxVal + cgst + sgst;

        subtotalTaxable += taxVal;
        subtotalCgst += cgst;
        subtotalSgst += sgst;
        subtotalTotal += rowTot;

        chargeRows += `
          <tr>
            ${config.srno ? `<td class="center" style="width:28px;">${itIdx + 1}</td>` : ''}
            <td>${HenuOsReportEngine.escapeHtml(it.accountName || it.description || 'Maintenance Head')}</td>
            <td class="center" style="width:65px;">${HenuOsReportEngine.escapeHtml(it.sac || bill.sacCode || '999598')}</td>
            <td class="right" style="width:80px;">${HenuOsReportEngine.formatINR(taxVal)}</td>
            <td class="right" style="width:65px;">${HenuOsReportEngine.formatINR(cgst)}</td>
            <td class="right" style="width:65px;">${HenuOsReportEngine.formatINR(sgst)}</td>
            <td class="right" style="width:85px; font-weight:700;">${HenuOsReportEngine.formatINR(rowTot)}</td>
          </tr>
        `;
      });
    } else {
      const pAmt = bill.principalAmount || 0;
      const cgst = bill.cgstAmt || 0;
      const sgst = bill.sgstAmt || 0;
      subtotalTaxable = pAmt;
      subtotalCgst = cgst;
      subtotalSgst = sgst;
      subtotalTotal = bill.totalAmount || (pAmt + cgst + sgst);

      chargeRows = `
        <tr>
          ${config.srno ? `<td class="center">1</td>` : ''}
          <td>Society Maintenance Assessment</td>
          <td class="center">${HenuOsReportEngine.escapeHtml(bill.sacCode || '999598')}</td>
          <td class="right">${HenuOsReportEngine.formatINR(pAmt)}</td>
          <td class="right">${HenuOsReportEngine.formatINR(cgst)}</td>
          <td class="right">${HenuOsReportEngine.formatINR(sgst)}</td>
          <td class="right" style="font-weight:700;">${HenuOsReportEngine.formatINR(subtotalTotal)}</td>
        </tr>
      `;
    }

    return `
      <div class="bill-page ${isPageBreak ? 'page-break' : ''}" style="padding-bottom:8mm;">
        <!-- Upper 68%: Tax Invoice -->
        <header class="bill-header" style="margin-bottom:6px; padding-bottom:6px;">
          <div class="bill-header-left">
            <div class="bill-soc-name" style="font-size:13.5pt;">${HenuOsReportEngine.escapeHtml(socName)}</div>
            <div class="bill-soc-meta" style="font-size:7.5pt;">
              ${regNo ? `Reg: <strong>${HenuOsReportEngine.escapeHtml(regNo)}</strong> | ` : ''}
              ${pan ? `PAN: <strong>${HenuOsReportEngine.escapeHtml(pan)}</strong> | ` : ''}
              ${gstin ? `GSTIN: <strong>${HenuOsReportEngine.escapeHtml(gstin)}</strong>` : ''}
            </div>
            <div class="bill-soc-meta" style="font-size:7.5pt;">${HenuOsReportEngine.escapeHtml(addr)}</div>
          </div>
        </header>

        <div class="bill-title-bar" style="padding:3px 8px; margin-bottom:8px;">
          <div class="bill-doc-title" style="font-size:9.5pt;">${HenuOsReportEngine.escapeHtml(config.heading || 'TAX INVOICE & RECEIPT')}</div>
          <div class="bill-doc-period" style="font-size:8pt;">Billing Period: ${HenuOsReportEngine.escapeHtml(bill.period || HenuOsReportEngine.formatDate(bill.billDate))}</div>
        </div>

        <div class="bill-meta-grid" style="margin-bottom:8px; gap:8px;">
          <div class="bill-meta-box" style="padding:6px 8px; font-size:8pt;">
            <div class="bill-meta-title" style="font-size:7.5pt;">Member Details</div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:85px;">Member:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.memName || mem.name || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:85px;">Flat / Unit:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.flatNo || mem.flat || '-')}${config.bldg && mem.wing ? ' (' + HenuOsReportEngine.escapeHtml(mem.wing) + ')' : ''}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:85px;">Area:</span><span class="bill-meta-val">${mem.areaSqft || mem.area || '-'} Sq.Ft.</span></div>
          </div>

          <div class="bill-meta-box" style="padding:6px 8px; font-size:8pt;">
            <div class="bill-meta-title" style="font-size:7.5pt;">Bill Info</div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:85px;">Bill No:</span><span class="bill-meta-val" style="color:var(--bill-primary); font-weight:800;">${HenuOsReportEngine.escapeHtml(bill.billNo || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:85px;">Bill Date:</span><span class="bill-meta-val">${HenuOsReportEngine.formatDate(bill.billDate)}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:85px;">Due Date:</span><span class="bill-meta-val" style="color:var(--bill-accent); font-weight:700;">${HenuOsReportEngine.formatDate(bill.dueDate)}</span></div>
          </div>
        </div>

        <div class="bill-table-wrapper" style="margin-bottom:6px;">
          <table class="bill-table" style="font-size:8pt;">
            <thead>
              <tr>
                ${config.srno ? `<th class="center" style="width:28px;">Sr</th>` : ''}
                <th>Particulars</th>
                <th class="center" style="width:65px;">SAC</th>
                <th class="right" style="width:80px;">Taxable</th>
                <th class="right" style="width:65px;">CGST</th>
                <th class="right" style="width:65px;">SGST</th>
                <th class="right" style="width:85px;">Total (₹)</th>
              </tr>
            </thead>
            <tbody>
              ${chargeRows}
            </tbody>
          </table>
        </div>

        <div class="bill-summary-grid" style="margin-bottom:6px; gap:8px;">
          <div class="bill-words-box" style="padding:6px 8px; font-size:7.5pt;">
            <div><strong>Amount in Words:</strong> <em>${HenuOsReportEngine.escapeHtml(words)}</em></div>
            <div style="margin-top:4px; display:flex; justify-content:space-between; align-items:center;">
              <div>Bank: <strong>${HenuOsReportEngine.escapeHtml(bankName || 'Society Bank')}</strong> | A/C: <strong>${HenuOsReportEngine.escapeHtml(accNo || '-')}</strong></div>
              ${config.qr !== 'none' ? getUpiQrSvg(socName, netPayable) : ''}
            </div>
          </div>

          <div>
            <table class="bill-totals-table" style="font-size:8pt;">
              <tr><td>Current Charges:</td><td class="right">${HenuOsReportEngine.formatINR(subtotalTotal)}</td></tr>
              ${config.arrears ? `
                <tr><td>Previous Arrears:</td><td class="right">${HenuOsReportEngine.formatINR(bill.prevArrears || 0)}</td></tr>
                <tr><td>Interest on Arrears:</td><td class="right">${HenuOsReportEngine.formatINR(bill.interest || 0)}</td></tr>
              ` : ''}
              <tr class="grand-total"><td><strong>NET PAYABLE:</strong></td><td class="right" style="font-size:9.5pt;"><strong>${HenuOsReportEngine.formatINR(netPayable)}</strong></td></tr>
            </table>
          </div>
        </div>

        <footer style="display:flex; justify-content:space-between; align-items:flex-end; margin-top:4px;">
          <div style="font-size:7pt; color:#64748b;">Subject to realization of cheque. Pay before due date.</div>
          ${getSignBlock(socName, config.sign, false)}
        </footer>

        <!-- Bottom 32%: Tear-off Counterfoil -->
        ${getCounterfoilSlipHtml(soc, bill, mem, netPayable, false)}
      </div>
    `;
  }

  // ═══════════════════════════════════════════════════════════
  // FORMAT 3: NON-GST FORMAT (Standard Society Maintenance Bill)
  // ═══════════════════════════════════════════════════════════
  function renderNonGst(soc, bill, config, isLast, idx) {
    const socName = soc.SocietyName || soc.societyname || soc.name || 'CO-OPERATIVE HOUSING SOCIETY LTD.';
    const regNo = soc.RegistrationNo || soc.registrationno || '';
    const pan = soc.PANNumber || soc.pannumber || soc.pan || '';
    const addr = soc.Address || soc.address || '';
    const bankName = soc.BankName || soc.bankname || '';
    const accNo = soc.BankAccountNo || soc.bankaccountno || '';
    const ifsc = soc.IFSCCode || soc.ifsccode || '';

    const mem = bill.member || {};
    const items = bill.items || [];
    const isPageBreak = config.newpage ? true : !isLast;
    const netPayable = bill.netPayable || bill.totalAmount || 0;
    const words = HenuOsReportEngine.numberToWordsINR(netPayable);

    let chargeRows = '';
    let currentTotal = 0;

    if (items.length > 0) {
      items.forEach((it, itIdx) => {
        const amt = it.amount || 0;
        if (!config.blankhead && amt === 0) return;
        currentTotal += amt;

        chargeRows += `
          <tr>
            ${config.srno ? `<td class="center" style="width:35px;">${itIdx + 1}</td>` : ''}
            <td>${HenuOsReportEngine.escapeHtml(it.accountName || it.description || 'Maintenance Head')}</td>
            <td class="right" style="width:130px; font-weight:600;">${HenuOsReportEngine.formatINR(amt)}</td>
          </tr>
        `;
      });
    } else {
      const pAmt = bill.principalAmount || 0;
      currentTotal = pAmt;

      chargeRows = `
        <tr>
          ${config.srno ? `<td class="center">1</td>` : ''}
          <td>General Maintenance Charges</td>
          <td class="right" style="font-weight:600;">${HenuOsReportEngine.formatINR(pAmt)}</td>
        </tr>
      `;
    }

    return `
      <div class="bill-page ${isPageBreak ? 'page-break' : ''}">
        <header class="bill-header">
          <div class="bill-header-left">
            <div class="bill-soc-name">${HenuOsReportEngine.escapeHtml(socName)}</div>
            <div class="bill-soc-meta">
              ${regNo ? `Reg. No: <strong>${HenuOsReportEngine.escapeHtml(regNo)}</strong> | ` : ''}
              ${pan ? `PAN: <strong>${HenuOsReportEngine.escapeHtml(pan)}</strong>` : ''}
            </div>
            <div class="bill-soc-meta">${HenuOsReportEngine.escapeHtml(addr)}</div>
          </div>
        </header>

        <div class="bill-title-bar">
          <div class="bill-doc-title">${HenuOsReportEngine.escapeHtml(config.heading || 'MAINTENANCE BILL')}</div>
          <div class="bill-doc-period">Period: ${HenuOsReportEngine.escapeHtml(bill.period || HenuOsReportEngine.formatDate(bill.billDate))}</div>
        </div>

        <div class="bill-meta-grid">
          <div class="bill-meta-box">
            <div class="bill-meta-title">Member Particulars</div>
            <div class="bill-meta-row"><span class="bill-meta-label">Member Name:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.memName || mem.name || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Flat / Unit No:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.flatNo || mem.flat || '-')}${config.bldg && mem.wing ? ' (' + HenuOsReportEngine.escapeHtml(mem.wing) + ')' : ''}${config.bldg && mem.building ? ', ' + HenuOsReportEngine.escapeHtml(mem.building) : ''}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Member Code:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.memCode || mem.code || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Carpet Area:</span><span class="bill-meta-val">${mem.areaSqft || mem.area || '-'} Sq.Ft.</span></div>
          </div>

          <div class="bill-meta-box">
            <div class="bill-meta-title">Billing Summary</div>
            <div class="bill-meta-row"><span class="bill-meta-label">Bill Number:</span><span class="bill-meta-val" style="color:var(--bill-primary); font-weight:800;">${HenuOsReportEngine.escapeHtml(bill.billNo || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Bill Date:</span><span class="bill-meta-val">${HenuOsReportEngine.formatDate(bill.billDate)}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Due Date:</span><span class="bill-meta-val" style="color:var(--bill-accent); font-weight:700;">${HenuOsReportEngine.formatDate(bill.dueDate)}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label">Contact No:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.contactNo || '-')}</span></div>
          </div>
        </div>

        <div class="bill-table-wrapper">
          <table class="bill-table">
            <thead>
              <tr>
                ${config.srno ? `<th class="center" style="width:35px;">Sr.No</th>` : ''}
                <th>Particulars / Maintenance Head</th>
                <th class="right" style="width:130px;">Amount (₹)</th>
              </tr>
            </thead>
            <tbody>
              ${chargeRows}
              <tr style="background:#e2e8f0; font-weight:bold;">
                ${config.srno ? `<td></td>` : ''}
                <td>Total Current Assessment</td>
                <td class="right">${HenuOsReportEngine.formatINR(currentTotal)}</td>
              </tr>
            </tbody>
          </table>
        </div>

        <div class="bill-summary-grid">
          <div class="bill-words-box">
            <div>
              <div style="font-weight:700; color:var(--bill-primary); margin-bottom:2px;">Amount in Words:</div>
              <div style="font-style:italic; line-height:1.3;">${HenuOsReportEngine.escapeHtml(words)}</div>
            </div>

            <div style="display:flex; justify-content:space-between; align-items:center; margin-top:8px;">
              <div class="bill-payment-box" style="margin-bottom:0; flex:1; margin-right:8px;">
                <div>
                  <div style="font-weight:700; font-size:7.5pt; color:var(--bill-primary); margin-bottom:1px;">Bank Account for Payment:</div>
                  <div style="font-size:7.5pt;">Bank: <strong>${HenuOsReportEngine.escapeHtml(bankName || 'Society Bank Account')}</strong></div>
                  ${accNo ? `<div style="font-size:7.5pt;">A/C: <strong>${HenuOsReportEngine.escapeHtml(accNo)}</strong> | IFSC: <strong>${HenuOsReportEngine.escapeHtml(ifsc)}</strong></div>` : ''}
                </div>
              </div>
              ${config.qr !== 'none' ? getUpiQrSvg(socName, netPayable) : ''}
            </div>
          </div>

          <div>
            <table class="bill-totals-table">
              <tr>
                <td>Current Bill Assessment:</td>
                <td class="right" style="font-weight:700;">${HenuOsReportEngine.formatINR(currentTotal)}</td>
              </tr>
              ${config.arrears ? `
                <tr>
                  <td>Previous Dues (Principal):</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.prevArrears || 0)}</td>
                </tr>
                <tr>
                  <td>Interest on Arrears @ 21%:</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.interest || 0)}</td>
                </tr>
                ${(bill.advanceCredit && bill.advanceCredit > 0) ? `
                  <tr>
                    <td>Less Advance / Credit Adjustment:</td>
                    <td class="right" style="color:var(--bill-accent);">(-) ${HenuOsReportEngine.formatINR(bill.advanceCredit)}</td>
                  </tr>
                ` : ''}
              ` : `
                <tr>
                  <td>Previous Balance:</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.prevArrears || 0)}</td>
                </tr>
              `}
              <tr class="grand-total">
                <td><strong>NET PAYABLE ON OR BEFORE DUE DATE:</strong></td>
                <td class="right" style="color:var(--bill-primary); font-size:10pt;"><strong>${HenuOsReportEngine.formatINR(netPayable)}</strong></td>
              </tr>
            </table>
          </div>
        </div>

        <div class="bill-terms" style="margin-top:6px; margin-bottom:8px; padding:4px 8px; background:#f8fafc; border:1px solid var(--bill-border); border-radius:3px; font-size:7pt; color:#475569; line-height:1.35;">
          <strong>RULES &amp; INSTRUCTIONS:</strong> 1. Cheque should be drawn in favour of "${HenuOsReportEngine.escapeHtml(socName)}". 2. Under Bye-Law No. 68, simple interest @ 21% p.a. will be levied after due date. 3. Please write Flat No. &amp; Bill No. behind the cheque.
        </div>

        <footer class="bill-footer" style="display:flex; justify-content:space-between; align-items:flex-end;">
          <div style="width:140px; text-align:center;">
            <div style="border-top:1px solid #94a3b8; padding-top:4px; font-size:7.5pt; font-weight:600; color:#475569;">Prepared By (Manager)</div>
          </div>
          ${getSignBlock(socName, config.sign, false)}
        </footer>

        ${config.receipt ? getCounterfoilSlipHtml(soc, bill, mem, netPayable, false) : ''}
      </div>
    `;
  }

  // ═══════════════════════════════════════════════════════════
  // FORMAT 4: MARATHI FORMAT (मराठी देखभाल देयक व पावती)
  // ═══════════════════════════════════════════════════════════
  function renderMarathi(soc, bill, config, isLast, idx) {
    const rawSocName = soc.SocietyName || soc.societyname || soc.name || 'सहकारी गृहनिर्माण संस्था मर्यादित';
    const socName = rawSocName.includes('सहकारी') ? rawSocName : `${rawSocName} सहकारी गृहनिर्माण संस्था मर्यादित`;
    const regNo = soc.RegistrationNo || soc.registrationno || '';
    const pan = soc.PANNumber || soc.pannumber || soc.pan || '';
    const addr = soc.Address || soc.address || '';
    const bankName = soc.BankName || soc.bankname || '';
    const accNo = soc.BankAccountNo || soc.bankaccountno || '';
    const ifsc = soc.IFSCCode || soc.ifsccode || '';

    const mem = bill.member || {};
    const items = bill.items || [];
    const isPageBreak = config.newpage ? true : !isLast;
    const netPayable = bill.netPayable || bill.totalAmount || 0;
    const words = HenuOsReportEngine.numberToWordsINR(netPayable);

    let chargeRows = '';
    let currentTotal = 0;

    if (items.length > 0) {
      items.forEach((it, itIdx) => {
        const amt = it.amount || 0;
        if (!config.blankhead && amt === 0) return;
        currentTotal += amt;

        chargeRows += `
          <tr>
            ${config.srno ? `<td class="center" style="width:35px;">${itIdx + 1}</td>` : ''}
            <td>${HenuOsReportEngine.escapeHtml(translateMarathiHead(it.accountName || it.description))}</td>
            <td class="right" style="width:130px; font-weight:600;">${HenuOsReportEngine.formatINR(amt)}</td>
          </tr>
        `;
      });
    } else {
      const pAmt = bill.principalAmount || 0;
      currentTotal = pAmt;

      chargeRows = `
        <tr>
          ${config.srno ? `<td class="center">1</td>` : ''}
          <td>सामान्य देखभाल आकार (General Maintenance)</td>
          <td class="right" style="font-weight:600;">${HenuOsReportEngine.formatINR(pAmt)}</td>
        </tr>
      `;
    }

    return `
      <div class="bill-page bill-marathi ${isPageBreak ? 'page-break' : ''}">
        <header class="bill-header">
          <div class="bill-header-left">
            <div class="bill-soc-name" style="font-size:14pt;">${HenuOsReportEngine.escapeHtml(socName)}</div>
            <div class="bill-soc-meta">
              ${regNo ? `नोंदणी क्र.: <strong>${HenuOsReportEngine.escapeHtml(regNo)}</strong> | ` : ''}
              ${pan ? `पॅन क्र.: <strong>${HenuOsReportEngine.escapeHtml(pan)}</strong>` : ''}
            </div>
            <div class="bill-soc-meta">${HenuOsReportEngine.escapeHtml(addr)}</div>
          </div>
        </header>

        <div class="bill-title-bar">
          <div class="bill-doc-title">${HenuOsReportEngine.escapeHtml(config.heading || 'मासिक देखभाल देयक')}</div>
          <div class="bill-doc-period">बिलिंग कालावधी: ${HenuOsReportEngine.escapeHtml(bill.period || formatMarathiDate(bill.billDate))}</div>
        </div>

        <div class="bill-meta-grid">
          <div class="bill-meta-box">
            <div class="bill-meta-title">सभासदाचा तपशील (Member Details)</div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">सभासदाचे नाव:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.memName || mem.name || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">सदनिका क्र. व विंग:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.flatNo || mem.flat || '-')}${config.bldg && mem.wing ? ' (विंग ' + HenuOsReportEngine.escapeHtml(mem.wing) + ')' : ''}${config.bldg && mem.building ? ', ' + HenuOsReportEngine.escapeHtml(mem.building) : ''}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">सभासद कोड:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.memCode || mem.code || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">सदनिका क्षेत्रफळ:</span><span class="bill-meta-val">${mem.areaSqft || mem.area || '-'} चौ.फूट</span></div>
          </div>

          <div class="bill-meta-box">
            <div class="bill-meta-title">देयक माहिती (Bill Particulars)</div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">देयक क्रमांक:</span><span class="bill-meta-val" style="color:var(--bill-primary); font-weight:800;">${HenuOsReportEngine.escapeHtml(bill.billNo || '-')}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">देयक दिनांक:</span><span class="bill-meta-val">${formatMarathiDate(bill.billDate)}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">अंतिम देय तारीख:</span><span class="bill-meta-val" style="color:var(--bill-accent); font-weight:700;">${formatMarathiDate(bill.dueDate)}</span></div>
            <div class="bill-meta-row"><span class="bill-meta-label" style="width:110px;">संपर्क क्र.:</span><span class="bill-meta-val">${HenuOsReportEngine.escapeHtml(mem.contactNo || '-')}</span></div>
          </div>
        </div>

        <div class="bill-table-wrapper">
          <table class="bill-table">
            <thead>
              <tr>
                ${config.srno ? `<th class="center" style="width:35px;">अ.क्र.</th>` : ''}
                <th>खर्चाचा तपशील / लेखा शीर्षके (Particulars)</th>
                <th class="right" style="width:130px;">रक्कम (₹)</th>
              </tr>
            </thead>
            <tbody>
              ${chargeRows}
              <tr style="background:#e2e8f0; font-weight:bold;">
                ${config.srno ? `<td></td>` : ''}
                <td>चालू महिन्याची एकूण आकारणी (Current Assessment)</td>
                <td class="right">${HenuOsReportEngine.formatINR(currentTotal)}</td>
              </tr>
            </tbody>
          </table>
        </div>

        <div class="bill-summary-grid">
          <div class="bill-words-box">
            <div>
              <div style="font-weight:700; color:var(--bill-primary); margin-bottom:2px;">अक्षरी रक्कम:</div>
              <div style="font-style:italic; line-height:1.3;">${HenuOsReportEngine.escapeHtml(words)}</div>
            </div>

            <div style="display:flex; justify-content:space-between; align-items:center; margin-top:8px;">
              <div class="bill-payment-box" style="margin-bottom:0; flex:1; margin-right:8px;">
                <div>
                  <div style="font-weight:700; font-size:7.5pt; color:var(--bill-primary); margin-bottom:1px;">बँक तपशील (Bank Details):</div>
                  <div style="font-size:7.5pt;">बँक: <strong>${HenuOsReportEngine.escapeHtml(bankName || 'सोसायटी बँक खाते')}</strong></div>
                  ${accNo ? `<div style="font-size:7.5pt;">खाते क्र.: <strong>${HenuOsReportEngine.escapeHtml(accNo)}</strong> | IFSC: <strong>${HenuOsReportEngine.escapeHtml(ifsc)}</strong></div>` : ''}
                </div>
              </div>
              ${config.qr !== 'none' ? getUpiQrSvg(socName, netPayable) : ''}
            </div>
          </div>

          <div>
            <table class="bill-totals-table">
              <tr>
                <td>चालू आकारणी रक्कम:</td>
                <td class="right" style="font-weight:700;">${HenuOsReportEngine.formatINR(currentTotal)}</td>
              </tr>
              ${config.arrears ? `
                <tr>
                  <td>मागील मुद्दल थकबाकी (Arrears):</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.prevArrears || 0)}</td>
                </tr>
                <tr>
                  <td>थकबाकीवरील व्याज (Interest @ 21%):</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.interest || 0)}</td>
                </tr>
                ${(bill.advanceCredit && bill.advanceCredit > 0) ? `
                  <tr>
                    <td>वजा: आगाऊ जमा रक्कम:</td>
                    <td class="right" style="color:var(--bill-accent);">(-) ${HenuOsReportEngine.formatINR(bill.advanceCredit)}</td>
                  </tr>
                ` : ''}
              ` : `
                <tr>
                  <td>मागील शिल्लक (Balance):</td>
                  <td class="right">${HenuOsReportEngine.formatINR(bill.prevArrears || 0)}</td>
                </tr>
              `}
              <tr class="grand-total">
                <td><strong>एकूण देय रक्कम (NET PAYABLE):</strong></td>
                <td class="right" style="color:var(--bill-primary); font-size:10pt;"><strong>${HenuOsReportEngine.formatINR(netPayable)}</strong></td>
              </tr>
            </table>
          </div>
        </div>

        <div class="bill-terms" style="margin-top:6px; margin-bottom:8px; padding:4px 8px; background:#f8fafc; border:1px solid var(--bill-border); border-radius:3px; font-size:7pt; color:#475569; line-height:1.35;">
          <strong>महत्त्वाच्या सूचना:</strong> १. धनादेश "${HenuOsReportEngine.escapeHtml(socName)}" यांच्या नावाने असावा. २. उपविधी क्र. ६८ नुसार अंतिम देय तारखेनंतर भरणा केल्यास दरमहा २१% दराने व्याज आकारले जाईल. ३. धनादेशाच्या मागे सदनिका क्र. व देयक क्र. अवश्य लिहावा.
        </div>

        <footer class="bill-footer" style="display:flex; justify-content:space-between; align-items:flex-end;">
          <div style="width:140px; text-align:center;">
            <div style="border-top:1px solid #94a3b8; padding-top:4px; font-size:7.5pt; font-weight:600; color:#475569;">तयार करणार (लेखापाल)</div>
          </div>
          ${getSignBlock(socName, config.sign, true)}
        </footer>

        ${config.receipt ? getCounterfoilSlipHtml(soc, bill, mem, netPayable, true) : ''}
      </div>
    `;
  }
})();
