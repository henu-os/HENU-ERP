/**
 * balance-confirmation-letter.js — Member Balance Confirmation Letter Engine
 * Connects 100% to Live ERP Database & Active HENU OS Design
 */

(function () {
  'use strict';

  const REPORT_KEY = 'MEMBER_BALANCE_CONFIRMATION';
  let activeDesign = null;

  document.addEventListener('DOMContentLoaded', async () => {
    setupEventListeners();
    await loadMembersDropdown();
    activeDesign = await HenuOsReportEngine.loadActiveDesign(REPORT_KEY);
    loadLetters();
  });

  function setupEventListeners() {
    document.getElementById('btnRefresh')?.addEventListener('click', () => loadLetters());
    document.getElementById('btnApplyFilters')?.addEventListener('click', () => loadLetters());
    document.getElementById('btnReset')?.addEventListener('click', () => resetFilters());
    document.getElementById('filterBillType')?.addEventListener('change', () => loadLetters());
    document.getElementById('btnPrint')?.addEventListener('click', () => window.print());
    document.getElementById('btnPdf')?.addEventListener('click', () => window.print());
  }

  function resetFilters() {
    const btEl = document.getElementById('filterBillType');
    if (btEl) btEl.value = '';
    document.getElementById('filterMember').value = '';
    document.getElementById('filterWing').value = '';
    const fEl = document.getElementById('filterFromDate');
    const tEl = document.getElementById('filterToDate');
    if (fEl) fEl.value = '';
    if (tEl) tEl.value = '';
    loadLetters();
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
      console.warn('[Balance Confirmation] Could not load member dropdown:', err);
    }
  }

  async function loadLetters() {
    const container = document.getElementById('letterContainer');
    const kpiStrip = document.getElementById('kpiStrip');
    if (!container) return;

    HenuOsReportEngine.renderLoading(container, 'Loading balance confirmation statements from HENU ERP database...');

    const ctx = HenuOsReportEngine.getSystemContext();
    const billType = document.getElementById('filterBillType')?.value?.trim() || '';
    const member = document.getElementById('filterMember')?.value?.trim() || '';
    const wing = document.getElementById('filterWing')?.value?.trim() || '';
    const fromDate = document.getElementById('filterFromDate')?.value || '';
    const toDate = document.getElementById('filterToDate')?.value || '';

    try {
      const params = new URLSearchParams();
      params.append('societyId', ctx.societyId);
      if (ctx.fyId) params.append('fyId', ctx.fyId);
      if (ctx.fyCode) params.append('fyCode', ctx.fyCode);
      if (billType) params.append('billType', billType);
      if (member) params.append('fromMember', member);
      if (wing) params.append('wing', wing);
      if (fromDate) params.append('fromDate', fromDate);
      if (toDate) params.append('toDate', toDate);

      const res = await fetch(`${HenuOsReportEngine.API_BASE}/reports/member/balance-confirmation?${params.toString()}`);
      if (!res.ok) {
        throw new Error(`Server returned HTTP ${res.status}`);
      }

      const data = await res.json();
      if (data.billTypes) populateBillTypeDropdown(data.billTypes);
      const letters = data.letters || data.items || [];
      const society = data.society || {};

      if (letters.length === 0) {
        HenuOsReportEngine.renderEmpty(container, 'No member records found for balance confirmation.');
        if (kpiStrip) kpiStrip.style.display = 'none';
        return;
      }

      // Update KPI strip
      if (kpiStrip) {
        let totalOut = 0;
        letters.forEach(l => {
          totalOut += (l.closingBalance || l.closingDue || 0);
        });
        document.getElementById('kpiTotalLetters').textContent = letters.length;
        document.getElementById('kpiTotalOutstanding').textContent = HenuOsReportEngine.formatINR(totalOut);
        kpiStrip.style.display = 'flex';
      }

      renderLettersHTML(society, data, letters, container);
      HenuOsReportEngine.applyDesignToDOM(activeDesign);
    } catch (err) {
      console.error('[Balance Confirmation] Error loading letters:', err);
      HenuOsReportEngine.renderError(container, 'Unable to load confirmation letters from server.', () => loadLetters());
      if (kpiStrip) kpiStrip.style.display = 'none';
    }
  }

  function fmtPlain(val) {
    const num = Number(val);
    if (isNaN(num) || Math.abs(num) < 0.005) return '0.00';
    return num.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  function renderLettersHTML(soc, data, letters, container) {
    const socName = soc.SocietyName || soc.societyname || soc.name || 'CO-OPERATIVE HOUSING SOCIETY LTD.';
    const regNo = soc.RegistrationNo || soc.registrationno || '';
    const pan = soc.PANNumber || soc.pannumber || soc.pan || '';
    const addr = soc.Address || soc.address || '';
    const fromStr = data.fromDate ? HenuOsReportEngine.formatDate(data.fromDate) : '';
    const toStr = data.toDate ? HenuOsReportEngine.formatDate(data.toDate) : (data.asOnDate ? HenuOsReportEngine.formatDate(data.asOnDate) : HenuOsReportEngine.formatDate(new Date()));
    const periodText = fromStr ? `${fromStr} to ${toStr}` : `as on ${toStr}`;
    const btLabel = (data.billType && data.billType !== 'ALL') ? ` (${data.billType})` : '';

    let html = '';

    letters.forEach((item, idx) => {
      const isLast = idx === letters.length - 1;
      const mem = item.member || item;
      const closing = item.closingBalance ?? item.closingDue ?? 0;
      const opening = item.openingBalance ?? 0;
      const totalDr = item.totalDebit ?? 0;
      const totalCr = item.totalCredit ?? 0;
      const txs = Array.isArray(item.transactions) ? item.transactions : [];
      const memCode = mem.code || mem.memberCode || mem.flat || mem.flatNo || '-';
      const memName = mem.name || mem.memberName || '-';

      let txRowsHtml = '';
      txs.forEach(t => {
        const partHtml = HenuOsReportEngine.escapeHtml(t.particular || '').replace(/\n/g, '<br>');
        txRowsHtml += `
          <tr>
            <td class="center" style="white-space:nowrap;">${HenuOsReportEngine.formatDate(t.date)}</td>
            <td style="white-space:nowrap; font-weight:600;">${HenuOsReportEngine.escapeHtml(t.typeNo || '-')}</td>
            <td>${partHtml}</td>
            <td class="right">${t.debit > 0 ? fmtPlain(t.debit) : ''}</td>
            <td class="right">${t.credit > 0 ? fmtPlain(t.credit) : ''}</td>
            <td class="right" style="font-weight:600;">${fmtPlain(t.balance)}</td>
          </tr>
        `;
      });

      html += `
        <div class="bac-letter-page ${!isLast ? 'page-break' : ''}">
          <!-- Letterhead -->
          <header class="bac-header">
            <div class="bac-soc-name">${HenuOsReportEngine.escapeHtml(socName)}</div>
            <div class="bac-soc-meta">
              ${regNo ? `Registration No.: <strong>${HenuOsReportEngine.escapeHtml(regNo)}</strong>` : ''}
              ${pan ? ` | PAN: <strong>${HenuOsReportEngine.escapeHtml(pan)}</strong>` : ''}
              ${addr ? `<br>Address: ${HenuOsReportEngine.escapeHtml(addr)}` : ''}
            </div>
          </header>

          <!-- Addressee Member Box -->
          <div style="margin:10px 0 12px 0; font-size:9.5pt; line-height:1.45;">
            <div>To,</div>
            <div style="font-weight:800; color:var(--bac-primary);">
              [ ${HenuOsReportEngine.escapeHtml(memCode)} ] ${HenuOsReportEngine.escapeHtml(memName)}
              ${mem.flat ? `<span style="font-weight:600; color:#475569;"> — Flat/Unit: ${HenuOsReportEngine.escapeHtml(mem.flat)}</span>` : ''}
            </div>
          </div>

          <!-- Subject Line -->
          <div class="bac-subject-line" style="text-align:center; text-decoration:underline; margin-bottom:10px;">
            Subject : Confirmation of Account${HenuOsReportEngine.escapeHtml(btLabel)} for the period ${HenuOsReportEngine.escapeHtml(periodText)}.
          </div>

          <!-- Formal Letter Body -->
          <div class="bac-body-para" style="margin-bottom:10px; line-height:1.5;">
            &nbsp;&nbsp;&nbsp;&nbsp;Given below are the details of your account as standing in society's books of account for the above mentioned period. Kindly return a duplicate copy stating your P.A.N. No. duly signed in confirmation of the same.<br>
            &nbsp;&nbsp;&nbsp;&nbsp;Please Note that if copy is not received from you within 7 days from receipt of this confirmation, it will be assumed that balance shown below is correct.
          </div>

          <!-- Chronological Statement Table -->
          <table class="bac-summary-table" style="font-size:8.2pt;">
            <thead>
              <tr>
                <th class="center" style="width:78px;">Date</th>
                <th style="width:115px;">Type - No.</th>
                <th>Particular</th>
                <th class="right" style="width:82px;">Debit</th>
                <th class="right" style="width:82px;">Credit</th>
                <th class="right" style="width:88px;">Balance</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td></td>
                <td></td>
                <td style="font-weight:600;">Opening Balance ..........</td>
                <td class="right"></td>
                <td class="right"></td>
                <td class="right" style="font-weight:700;">${fmtPlain(opening)}</td>
              </tr>
              ${txRowsHtml || `
                <tr>
                  <td colspan="6" class="center" style="color:#64748b; padding:10px;">No transactions during this period.</td>
                </tr>
              `}
              <tr class="closing-row" style="border-top:2px solid #0f172a; border-bottom:2px solid #0f172a;">
                <td></td>
                <td></td>
                <td style="font-weight:800;">Closing Balance ..........</td>
                <td class="right" style="font-weight:800;">${fmtPlain(totalDr)}</td>
                <td class="right" style="font-weight:800;">${fmtPlain(totalCr)}</td>
                <td class="right" style="font-weight:800;">${fmtPlain(closing)}</td>
              </tr>
            </tbody>
          </table>

          <!-- Confirmation & Signatures -->
          <div style="margin-top:14px; font-size:8.5pt;">
            <div style="font-weight:600; margin-bottom:14px;">I / We hereby confirm that the above is correct</div>
            <div style="display:flex; justify-content:space-between; align-items:flex-end; margin-top:18px;">
              <div style="line-height:1.8;">
                <div>Signature : ___________________________</div>
                <div>Place &nbsp;&nbsp;&nbsp;&nbsp;&nbsp; : ___________________________</div>
                <div>Date &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; : ___________________________</div>
                <div>P.A.N. No. : ___________________________</div>
              </div>
              <div style="text-align:right; line-height:1.8;">
                <div style="font-weight:700;">For ${HenuOsReportEngine.escapeHtml(socName)}</div>
                <div style="margin-top:28px; font-weight:600;">Hon. Chairman / Secretary / Treasurer</div>
              </div>
            </div>
          </div>
        </div>
      `;
    });

    container.innerHTML = html;
  }
})();
