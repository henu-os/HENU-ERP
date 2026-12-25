/**
 * member-control-account.js — Member Control Account Ledger Engine
 * Connects 100% to Live ERP Database & Active HENU OS Design
 */

(function () {
  'use strict';

  const REPORT_KEY = 'MEMBER_CONTROL_ACCOUNT';
  let activeDesign = null;

  document.addEventListener('DOMContentLoaded', async () => {
    setupEventListeners();
    await loadMembersDropdown();
    activeDesign = await HenuOsReportEngine.loadActiveDesign(REPORT_KEY);
    loadControlAccount();
  });

  function setupEventListeners() {
    document.getElementById('btnRefresh')?.addEventListener('click', () => loadControlAccount());
    document.getElementById('btnApplyFilters')?.addEventListener('click', () => loadControlAccount());
    document.getElementById('btnReset')?.addEventListener('click', () => resetFilters());
    document.getElementById('filterBillType')?.addEventListener('change', () => loadControlAccount());
    document.getElementById('btnPrint')?.addEventListener('click', () => window.print());
    document.getElementById('btnPdf')?.addEventListener('click', () => window.print());
  }

  function resetFilters() {
    const bt = document.getElementById('filterBillType');
    const mf = document.getElementById('filterMemberFrom');
    const mt = document.getElementById('filterMemberTo');
    if (bt) bt.value = '';
    if (mf) mf.value = '';
    if (mt) mt.value = '';
    document.getElementById('filterDateFrom').value = '';
    document.getElementById('filterDateTo').value = '';
    loadControlAccount();
  }

  async function loadMembersDropdown() {
    const selFrom = document.getElementById('filterMemberFrom');
    const selTo = document.getElementById('filterMemberTo');
    if (!selFrom && !selTo) return;
    const ctx = HenuOsReportEngine.getSystemContext();

    try {
      const res = await fetch(`${HenuOsReportEngine.API_BASE}/reports/member/data-sheet?societyId=${ctx.societyId}`);
      if (res.ok) {
        const json = await res.json();
        const members = json.members || [];
        let optsFrom = '<option value="">All Members (Start)</option>';
        let optsTo = '<option value="">All Members (End)</option>';
        members.forEach(m => {
          const val = HenuOsReportEngine.escapeHtml(m.memberCode || m.memberId || '');
          const lbl = HenuOsReportEngine.escapeHtml(`${m.flat || ''} ${m.wing ? '(' + m.wing + ')' : ''} - ${m.memberName || ''}`.trim());
          optsFrom += `<option value="${val}">${lbl}</option>`;
          optsTo += `<option value="${val}">${lbl}</option>`;
        });
        if (selFrom) selFrom.innerHTML = optsFrom;
        if (selTo) selTo.innerHTML = optsTo;
      }
    } catch (err) {
      console.warn('[Control Account] Could not load member dropdowns:', err);
    }
  }

  function populateBillTypeDropdown(billTypes) {
    const sel = document.getElementById('filterBillType');
    if (!sel || !Array.isArray(billTypes) || billTypes.length === 0) return;
    const prev = sel.value;
    const seen = new Set();
    let html = '<option value="">-- All Bill Types --</option>';
    billTypes.forEach(bt => {
      const name = String(bt || '').trim();
      const key = name.toUpperCase();
      if (name && !seen.has(key)) {
        seen.add(key);
        html += `<option value="${HenuOsReportEngine.escapeHtml(name)}">${HenuOsReportEngine.escapeHtml(name)}</option>`;
      }
    });
    sel.innerHTML = html;
    if (prev) sel.value = prev;
  }

  async function loadControlAccount() {
    const container = document.getElementById('controlAccountContainer');
    const kpiStrip = document.getElementById('kpiStrip');
    if (!container) return;

    HenuOsReportEngine.renderLoading(container, 'Loading member control account from HENU ERP database...');

    const ctx = HenuOsReportEngine.getSystemContext();
    const billType = document.getElementById('filterBillType')?.value?.trim() || '';
    const fromMember = document.getElementById('filterMemberFrom')?.value?.trim() || '';
    const toMember = document.getElementById('filterMemberTo')?.value?.trim() || '';
    const fromDate = document.getElementById('filterDateFrom')?.value || '';
    const toDate = document.getElementById('filterDateTo')?.value || '';

    try {
      const params = new URLSearchParams();
      params.append('societyId', ctx.societyId);
      if (ctx.fyId) params.append('fyId', ctx.fyId);
      if (ctx.fyCode) params.append('fyCode', ctx.fyCode);
      if (billType) params.append('billType', billType);
      if (fromMember) params.append('fromMember', fromMember);
      if (toMember) params.append('toMember', toMember);
      if (fromDate) params.append('fromDate', fromDate);
      if (toDate) params.append('toDate', toDate);

      const res = await fetch(`${HenuOsReportEngine.API_BASE}/reports/member/control-account?${params.toString()}`);
      if (!res.ok) {
        throw new Error(`Server returned HTTP ${res.status}`);
      }

      const data = await res.json();
      if (data.billTypes) populateBillTypeDropdown(data.billTypes);
      const rows = data.rows || data.items || [];
      const society = data.society || {};
      const summary = data.summary || {};

      if (rows.length === 0) {
        HenuOsReportEngine.renderEmpty(container, 'No member control account records found for the selected criteria.');
        if (kpiStrip) kpiStrip.style.display = 'none';
        return;
      }

      // Update KPI strip
      if (kpiStrip) {
        document.getElementById('kpiOpening').textContent = HenuOsReportEngine.formatINR(summary.openingDebtors || 0);
        document.getElementById('kpiDemand').textContent = HenuOsReportEngine.formatINR(summary.totalDemandRaised || 0);
        document.getElementById('kpiCollections').textContent = HenuOsReportEngine.formatINR(summary.totalCollections || 0);
        document.getElementById('kpiClosing').textContent = HenuOsReportEngine.formatINR(summary.closingReceivable || 0);
        kpiStrip.style.display = 'flex';
      }

      renderControlAccountHTML(society, data, rows, container);
      HenuOsReportEngine.applyDesignToDOM(activeDesign);
    } catch (err) {
      console.error('[Control Account] Error loading control account:', err);
      HenuOsReportEngine.renderError(container, 'Unable to load member control account from server.', () => loadControlAccount());
      if (kpiStrip) kpiStrip.style.display = 'none';
    }
  }

  function fmtNum(val) {
    const num = Number(val || 0);
    if (isNaN(num) || Math.abs(num) < 0.005) return '0.00';
    return num.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  function renderControlAccountHTML(soc, data, rows, container) {
    const socName = soc.SocietyName || soc.societyname || soc.name || 'CO-OPERATIVE HOUSING SOCIETY LTD.';
    const regNo = soc.RegistrationNo || soc.registrationno || '';
    const pan = soc.PANNumber || soc.pannumber || soc.pan || '';
    const addr = soc.Address || soc.address || '';

    const heads = Array.isArray(data.heads) ? data.heads : [];
    const totals = data.totals || {};
    const fromStr = data.fromDate ? HenuOsReportEngine.formatDate(data.fromDate) : '';
    const toStr = data.toDate ? HenuOsReportEngine.formatDate(data.toDate) : '';
    const btLabel = (data.billType && data.billType !== 'ALL') ? ` | Bill Type: ${data.billType}` : ' | All Bill Types';

    const headThs = heads.map(h => `<th class="right" style="min-width:75px;">${HenuOsReportEngine.escapeHtml(h)}</th>`).join('');

    let trRows = '';
    rows.forEach(r => {
      const unitLabel = r.flat || r.memberCode || '-';
      const headMap = r.headAmounts || {};
      const headTds = heads.map(h => {
        const v = Number(headMap[h] || 0);
        return `<td class="right">${v !== 0 ? fmtNum(v) : '0.00'}</td>`;
      }).join('');

      trRows += `
        <tr>
          <td style="white-space:nowrap; font-weight:700;">${HenuOsReportEngine.escapeHtml(unitLabel)}</td>
          <td style="white-space:nowrap;">${HenuOsReportEngine.escapeHtml(r.memberName || '-')}</td>
          <td class="right">${fmtNum(r.opening)}</td>
          ${headTds}
          <td class="right">${fmtNum(r.interest)}</td>
          <td class="right" style="font-weight:700;">${fmtNum(r.debit)}</td>
          <td class="right" style="font-weight:700; color:#15803d;">${fmtNum(r.credit)}</td>
          <td class="right" style="font-weight:800; color:var(--ctrl-primary);">${fmtNum(r.balance)}</td>
        </tr>
      `;
    });

    const totHeadMap = totals.headAmounts || {};
    const totHeadTds = heads.map(h => `<td class="right">${fmtNum(totHeadMap[h] || 0)}</td>`).join('');

    container.innerHTML = `
      <div class="ctrl-report-page" style="max-width:100%; width:100%;">
        <!-- Header -->
        <header class="ctrl-header">
          <div class="ctrl-soc-name">${HenuOsReportEngine.escapeHtml(socName)}</div>
          <div class="ctrl-soc-meta">
            ${regNo ? `Reg No: <strong>${HenuOsReportEngine.escapeHtml(regNo)}</strong> | ` : ''}
            ${pan ? `PAN: <strong>${HenuOsReportEngine.escapeHtml(pan)}</strong>` : ''}
            ${addr ? `<br>${HenuOsReportEngine.escapeHtml(addr)}` : ''}
          </div>
        </header>

        <!-- Title Bar -->
        <div class="ctrl-title-bar">
          <div class="ctrl-doc-title">MEMBER CONTROL ACCOUNT${HenuOsReportEngine.escapeHtml(btLabel)}</div>
          <div>Period: <strong>${fromStr && toStr ? `${fromStr} to ${toStr}` : (data.fyLabel || 'Financial Year')}</strong></div>
        </div>

        <!-- Head-Wise Control Matrix Table -->
        <div style="overflow-x:auto; width:100%;">
          <table class="ctrl-table" style="font-size:8pt;">
            <thead>
              <tr>
                <th style="min-width:70px;">No.</th>
                <th style="min-width:130px;">Member Name</th>
                <th class="right" style="min-width:75px;">Opening</th>
                ${headThs}
                <th class="right" style="min-width:70px;">Interest</th>
                <th class="right" style="min-width:75px;">Debit</th>
                <th class="right" style="min-width:75px;">Credit</th>
                <th class="right" style="min-width:80px;">Balance</th>
              </tr>
            </thead>
            <tbody>
              ${trRows}
              <tr style="background:#e2e8f0; font-weight:800; border-top:2px solid var(--ctrl-primary); border-bottom:2px solid var(--ctrl-primary);">
                <td colspan="2" class="right">Total</td>
                <td class="right">${fmtNum(totals.opening)}</td>
                ${totHeadTds}
                <td class="right">${fmtNum(totals.interest)}</td>
                <td class="right">${fmtNum(totals.debit)}</td>
                <td class="right" style="color:#15803d;">${fmtNum(totals.credit)}</td>
                <td class="right" style="color:var(--ctrl-primary);">${fmtNum(totals.balance)}</td>
              </tr>
            </tbody>
          </table>
        </div>

        <!-- Footer -->
        <footer class="ctrl-footer">
          <div>Generated by HENU ERP on ${new Date().toLocaleString()}</div>
          <div>All figures in Indian Rupees (₹)</div>
        </footer>
      </div>
    `;
  }
})();
