// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — Opening Bank Reconciliation JS
// Live REST API Integration, Bank Account Querying & Grid Traversal
// ═══════════════════════════════════════════════════════════

(function () {
  'use strict';

  function obrApiBase() {
    if (window.API_BASE_URL) return window.API_BASE_URL;
    if (window.AppConfig && window.AppConfig.apiBase) return window.AppConfig.apiBase;
    return 'http://localhost:5002';
  }

  function getAuthHeaders() {
    const headers = { 'Content-Type': 'application/json' };
    const token = (typeof Auth !== 'undefined' && Auth.getToken)
      ? Auth.getToken()
      : (sessionStorage.getItem('jwtToken') || localStorage.getItem('jwtToken'));
    if (token) headers['Authorization'] = 'Bearer ' + token;
    return headers;
  }

  let bankAccounts = [];
  let vouchers = [];
  let selectedIdx = 0;
  let multiMode = false;

  function toast(m, ok) {
    if (typeof window.toast === 'function') {
      window.toast(m, ok !== false ? 'success' : 'error');
    } else {
      const d = document.createElement('div');
      d.style.cssText = 'position:fixed;top:12px;right:12px;z-index:100000;padding:10px 18px;font-size:12px;font-weight:700;color:#FFF;border-radius:4px;box-shadow:0 4px 12px rgba(0,0,0,0.2);background:' + (ok !== false ? '#2E7D32' : '#C62828') + ';';
      d.textContent = m;
      document.body.appendChild(d);
      setTimeout(() => d.remove(), 2500);
    }
  }

  function getActiveSocietyId() {
    if (window.Auth && typeof window.Auth.getSocietyId === 'function') {
      const s = window.Auth.getSocietyId();
      if (s && parseInt(s, 10) > 0) return parseInt(s, 10);
    }
    const raw = sessionStorage.getItem('activeSocietyId') || localStorage.getItem('activeSocietyId');
    return (raw && parseInt(raw, 10) > 0) ? parseInt(raw, 10) : 1;
  }

  function getActiveFyCode() {
    const label = (typeof Auth !== 'undefined' && Auth.getFYLabel)
      ? Auth.getFYLabel()
      : (sessionStorage.getItem('activeFYLabel') || localStorage.getItem('activeFYLabel') || '');
    return (label || '').trim();
  }

  function obrQuery() {
    const qs = new URLSearchParams({ societyId: String(getActiveSocietyId()) });
    const fy = getActiveFyCode();
    if (fy) qs.set('fyCode', fy);
    return qs.toString();
  }

  function obrEscHtml(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function obrCheckViewOnly() {
    const isViewOnly = (typeof Auth !== 'undefined' && typeof Auth.isViewOnly === 'function')
      ? Auth.isViewOnly()
      : (() => {
          const prim = sessionStorage.getItem('primaryActiveSocietyId') || localStorage.getItem('primaryActiveSocietyId');
          const curr = sessionStorage.getItem('activeSocietyId') || localStorage.getItem('activeSocietyId');
          return !!(prim && curr && String(prim) !== String(curr));
        })();

    if (isViewOnly) {
      const socName = (typeof Auth !== 'undefined' && Auth.getSocietyName)
        ? Auth.getSocietyName()
        : (sessionStorage.getItem('activeSocietyName') || 'this society');

      if (typeof WorkspaceBridge !== 'undefined' && WorkspaceBridge.showViewOnlyModal) {
        WorkspaceBridge.showViewOnlyModal(socName);
      } else if (window.parent && window.parent.WorkspaceManager && window.parent.WorkspaceManager.showViewOnlyModal) {
        window.parent.WorkspaceManager.showViewOnlyModal(socName);
      } else {
        alert(`[READ-ONLY VIEW MODE]\n\nYou are viewing "${socName}" in View-Only mode.\nTo make changes, switch to this society from Society Master.`);
      }
      return true;
    }
    return false;
  }

  async function loadBankAccounts() {
    try {
      const res = await fetch(`${obrApiBase()}/api/opening-bank-reco/banks?${obrQuery()}`, { headers: getAuthHeaders() });
      if (res.ok) {
        const json = await res.json();
        if (json.success && Array.isArray(json.data)) {
          bankAccounts = json.data;
        }
      }
    } catch (e) {
      console.warn("Failed to load bank accounts from API:", e);
    }
    OBR.populateBanks();
  }

  async function loadFromServer() {
    try {
      const res = await fetch(`${obrApiBase()}/api/opening-bank-reco?${obrQuery()}`, { headers: getAuthHeaders() });
      if (res.ok) {
        const json = await res.json();
        if (json.success && Array.isArray(json.data)) {
          vouchers = json.data;
        } else {
          vouchers = [];
        }
      } else {
        vouchers = [];
      }
    } catch (e) {
      vouchers = [];
    }
    OBR.renderGrid();
  }

  window.OBR = {
    renderGrid: function () {
      const fieldEl = document.getElementById('obr-search-field');
      const kwEl = document.getElementById('obr-search-kw');
      const field = fieldEl ? fieldEl.value : 'all';
      const kw = kwEl ? kwEl.value.toLowerCase().trim() : '';

      const filtered = vouchers.filter(v => {
        if (!kw) return true;
        if (field === 'all') {
          return ((v.vchNo || '') + (v.chqNo || '') + (v.bank || '') + (v.amount || '') + (v.paidTo || '') + (v.vchDate || '')).toLowerCase().indexOf(kw) >= 0;
        } else {
          const val = (v[field] || '').toString().toLowerCase();
          return val.indexOf(kw) >= 0;
        }
      });

      if (selectedIdx < 0) selectedIdx = 0;
      if (selectedIdx >= filtered.length) selectedIdx = Math.max(0, filtered.length - 1);

      const chkAll = document.getElementById('obr-chk-all');
      if (chkAll) chkAll.style.display = multiMode ? 'inline' : 'none';

      const thCheckbox = document.getElementById('obr-th-checkbox');
      if (thCheckbox) thCheckbox.style.display = multiMode ? '' : 'none';

      const tbody = document.getElementById('obr-tbody');
      if (!tbody) return;

      let html = '';
      if (filtered.length === 0) {
        html = '<tr><td colspan="11" style="text-align:center; padding:30px; color:#9E9E9E; font-weight:bold;">No vouchers found in database. Click ADD to create a voucher.</td></tr>';
      } else {
        filtered.forEach((v, idx) => {
          const isSelected = (idx === selectedIdx);
          const trClass = isSelected ? 'selected' : '';
          let tr = `<tr class="${trClass}" onclick="OBR.selectRow(${idx})" ondblclick="OBR.openAlter()">`;
          if (multiMode) {
            tr += `<td style="text-align:center;"><input type="checkbox" ${v.checked ? 'checked' : ''} onclick="OBR.checkRow(${v.id}, this.checked); event.stopPropagation();" style="accent-color:#1565C0;"></td>`;
          } else {
            tr += `<td style="display:none;"></td>`;
          }
          tr += `<td style="font-family:monospace; font-weight:bold; color:#1565C0;">${obrEscHtml(v.vchNo)}</td>`;
          tr += `<td style="font-family:monospace;">${obrEscHtml(v.vchDate || '')}</td>`;
          tr += `<td style="font-family:monospace; font-weight:bold; color:#1565C0;">${obrEscHtml(v.bank || '')}</td>`;
          tr += `<td style="text-align:right; font-family:monospace; font-weight:bold; color:#1565C0;">${parseFloat(v.amount || 0).toFixed(2)}</td>`;
          tr += `<td style="font-family:monospace;">${obrEscHtml(v.chqNo || '')}</td>`;
          tr += `<td style="font-family:monospace;">${obrEscHtml(v.chqDate || '')}</td>`;
          tr += `<td style="font-family:monospace;">${obrEscHtml(v.billNo || '')}</td>`;
          tr += `<td style="font-family:monospace;">${obrEscHtml(v.paidTo || '')}</td>`;
          tr += `<td style="font-family:monospace; color:#616161;">${obrEscHtml(v.part1 || '')}</td>`;
          tr += `<td style="font-family:monospace; color:#616161;">${obrEscHtml(v.part2 || '')}</td>`;
          tr += `</tr>`;
          html += tr;
        });
      }
      tbody.innerHTML = html;

      const countEl = document.getElementById('obr-status-count');
      if (countEl) countEl.textContent = filtered.length + ' Vouchers';

      OBR.currentFiltered = filtered;
    },

    selectRow: function (idx) {
      selectedIdx = idx;
      OBR.renderGrid();
    },

    checkRow: function (id, val) {
      const v = vouchers.find(x => x.id === id);
      if (v) v.checked = val;
    },

    toggleAll: function (val) {
      if (OBR.currentFiltered) {
        OBR.currentFiltered.forEach(v => v.checked = val);
        OBR.renderGrid();
      }
    },

    populateBanks: function () {
      const selForm = document.getElementById('obr-f-bank');
      const selBulk = document.getElementById('obr-mc-bank');
      if (!selForm) return;

      let html = '';
      if (bankAccounts.length > 0) {
        bankAccounts.forEach(b => {
          html += `<option value="${obrEscHtml(b.accName)}" data-acc-id="${b.accountId || ''}">${b.accCode ? '[' + obrEscHtml(b.accCode) + '] ' : ''}${obrEscHtml(b.accName)}</option>`;
        });
      } else {
        html = '<option value="">-- No Bank Accounts Found --</option>';
      }

      selForm.innerHTML = html;
      if (selBulk) selBulk.innerHTML = '<option value="">-- No Change --</option>' + html;
    },

    openAdd: function () {
      if (obrCheckViewOnly()) return;
      document.getElementById('obr-f-id').value = '0';

      // Auto-sequence next voucher number while keeping input fully editable (BOTH Auto & Manual)
      const maxSeq = vouchers.reduce((acc, curr) => {
        const num = parseInt((curr.vchNo || '').replace(/[^0-9]/g, '')) || 0;
        return Math.max(acc, num);
      }, 1000);
      document.getElementById('obr-f-vchno').value = 'OBR-' + (maxSeq + 1);

      document.getElementById('obr-f-vchdate').value = new Date().toISOString().split('T')[0];
      if (document.getElementById('obr-f-bank').options.length > 0) {
        document.getElementById('obr-f-bank').selectedIndex = 0;
      }
      document.getElementById('obr-f-amt').value = '0.00';
      document.getElementById('obr-f-chqno').value = '';
      document.getElementById('obr-f-chqdate').value = '';
      document.getElementById('obr-f-billno').value = '';
      document.getElementById('obr-f-paidto').value = '';
      document.getElementById('obr-f-narration').value = '';
      document.getElementById('obr-f-part1').value = '';
      document.getElementById('obr-f-part2').value = '';

      document.getElementById('obr-modal-title').innerHTML = '<i class="bi bi-file-earmark-text-fill"></i> New Opening Bank Reco';
      document.getElementById('obr-entry-modal').classList.add('active');
    },

    openAlter: function () {
      if (obrCheckViewOnly()) return;
      if (!OBR.currentFiltered || OBR.currentFiltered.length === 0) return;
      const v = OBR.currentFiltered[selectedIdx];
      if (!v) return;

      document.getElementById('obr-f-id').value = v.id;
      document.getElementById('obr-f-vchno').value = v.vchNo;
      document.getElementById('obr-f-vchdate').value = v.vchDate || '';
      document.getElementById('obr-f-bank').value = v.bank || '';
      document.getElementById('obr-f-amt').value = v.amount || 0;
      document.getElementById('obr-f-chqno').value = v.chqNo || '';
      document.getElementById('obr-f-chqdate').value = v.chqDate || '';
      document.getElementById('obr-f-billno').value = v.billNo || '';
      document.getElementById('obr-f-paidto').value = v.paidTo || '';
      document.getElementById('obr-f-narration').value = v.narration || '';
      document.getElementById('obr-f-part1').value = v.part1 || '';
      document.getElementById('obr-f-part2').value = v.part2 || '';

      document.getElementById('obr-modal-title').innerHTML = '<i class="bi bi-pencil-square"></i> Alter Voucher: ' + v.vchNo;
      document.getElementById('obr-entry-modal').classList.add('active');
    },

    saveVoucher: async function () {
      if (obrCheckViewOnly()) return;
      const id = parseInt(document.getElementById('obr-f-id').value) || 0;
      const bankSel = document.getElementById('obr-f-bank');
      const bankName = bankSel ? bankSel.value : '';
      const selOpt = bankSel && bankSel.selectedOptions && bankSel.selectedOptions[0];
      const optAccId = selOpt && selOpt.dataset && selOpt.dataset.accId ? parseInt(selOpt.dataset.accId, 10) : 0;
      const matchedBank = bankAccounts.find(b => b.accName === bankName);
      const accountId = optAccId || (matchedBank ? matchedBank.accountId : 0) || null;

      const newV = {
        fyCode: getActiveFyCode() || null,
        accountId: accountId,
        vchNo: document.getElementById('obr-f-vchno').value,
        vchDate: document.getElementById('obr-f-vchdate').value,
        bank: bankName,
        amount: parseFloat(document.getElementById('obr-f-amt').value) || 0,
        chqNo: document.getElementById('obr-f-chqno').value,
        chqDate: document.getElementById('obr-f-chqdate').value,
        billNo: document.getElementById('obr-f-billno').value,
        paidTo: document.getElementById('obr-f-paidto').value,
        part1: document.getElementById('obr-f-part1').value,
        part2: document.getElementById('obr-f-part2').value,
        narration: document.getElementById('obr-f-narration').value,
        isCleared: false
      };

      let url = `${obrApiBase()}/api/opening-bank-reco`;
      let method = 'POST';
      if (id !== 0) {
        url += '/' + id;
        method = 'PUT';
      }
      url += '?' + obrQuery();

      try {
        const res = await fetch(url, {
          method: method,
          headers: getAuthHeaders(),
          body: JSON.stringify(newV)
        });
        const json = await res.json();
        if (res.ok && json.success) {
          toast(id === 0 ? 'Opening bank reco voucher saved.' : 'Reco voucher updated.', true);
          document.getElementById('obr-entry-modal').classList.remove('active');
          loadFromServer();
        } else {
          alert(json.message || 'Save failed');
        }
      } catch (e) {
        alert('Save Error: ' + e.message);
      }
    },

    deleteSingle: async function () {
      if (obrCheckViewOnly()) return;
      if (multiMode) {
        const toDel = vouchers.filter(v => v.checked);
        if (toDel.length === 0) { toast('No vouchers checked.', false); return; }
        if (!confirm('Delete ' + toDel.length + ' selected vouchers permanently?')) return;

        try {
          const q = obrQuery();
          const promises = toDel.map(v => fetch(`${obrApiBase()}/api/opening-bank-reco/${v.id}?${q}`, { method: 'DELETE', headers: getAuthHeaders() }));
          await Promise.all(promises);
          multiMode = false;
          toast(toDel.length + ' vouchers deleted.', true);
          loadFromServer();
        } catch (e) {
          toast('Failed to delete some vouchers.', false);
        }
      } else {
        if (!OBR.currentFiltered || OBR.currentFiltered.length === 0) return;
        const v = OBR.currentFiltered[selectedIdx];
        if (!v) return;
        if (!confirm('Delete voucher ' + v.vchNo + ' permanently?')) return;

        try {
          const res = await fetch(`${obrApiBase()}/api/opening-bank-reco/${v.id}?${obrQuery()}`, { method: 'DELETE', headers: getAuthHeaders() });
          const json = await res.json();
          if (res.ok && json.success) {
            toast('Voucher deleted from reconciliation list.', true);
            loadFromServer();
          } else {
            alert(json.message || 'Delete failed');
          }
        } catch (e) {
          alert('Error: ' + e.message);
        }
      }
    },

    viewVoucher: function () {
      OBR.openAlter();
    },

    printRegister: function () {
      const w = window.open('', '_blank');
      let html = `<html><head><title>Opening Bank Reco Register</title><style>body{font-family:"Segoe UI",sans-serif;font-size:10px;margin:20px;}table{width:100%;border-collapse:collapse;}th,td{border:1px solid #808080;padding:4px;text-align:left;}th{background:#F5F5F5;font-weight:bold;text-align:center;}h2{text-align:center;}</style></head><body><h2>Opening Bank Reconciliation Register</h2><table><thead><tr><th>Voucher No</th><th>Date</th><th>Bank Ledger</th><th>Chq No</th><th>Chq Date</th><th>Paid To / Recd From</th><th style="text-align:right;">Amount</th></tr></thead><tbody>`;

      let tot = 0;
      (OBR.currentFiltered || vouchers).forEach(v => {
        tot += parseFloat(v.amount) || 0;
        html += `<tr><td>${v.vchNo}</td><td>${v.vchDate || ''}</td><td>${v.bank || ''}</td><td>${v.chqNo || ''}</td><td>${v.chqDate || ''}</td><td>${v.paidTo || ''}</td><td style="text-align:right;">${parseFloat(v.amount || 0).toFixed(2)}</td></tr>`;
      });
      html += `<tr><td colspan="6" style="text-align:right;font-weight:bold;">Total Uncleared Sum</td><td style="text-align:right;font-weight:bold;color:#1565C0;">${tot.toFixed(2)}</td></tr>`;
      html += '</tbody></table></body></html>';
      w.document.write(html); w.document.close();
      setTimeout(() => w.print(), 300);
    },

    multiDeleteMode: function () {
      if (obrCheckViewOnly()) return;
      multiMode = !multiMode;
      vouchers.forEach(v => v.checked = false);
      OBR.renderGrid();
      toast(multiMode ? 'Multi Delete mode active.' : 'Multi Delete deactivated.', true);
    },

    multiChangeMode: function () {
      if (obrCheckViewOnly()) return;
      const checked = vouchers.filter(v => v.checked);
      if (!multiMode || checked.length === 0) {
        multiMode = true;
        OBR.renderGrid();
        toast('Select vouchers first using checkboxes, then click Bulk Change.', true);
        return;
      }
      document.getElementById('obr-mc-modal').classList.add('active');
    },

    applyMultiChange: async function () {
      if (obrCheckViewOnly()) return;
      const nb = document.getElementById('obr-mc-bank').value;
      const nd = document.getElementById('obr-mc-date').value;
      const st = document.getElementById('obr-mc-status').value;

      const checked = vouchers.filter(v => v.checked);
      const q = obrQuery();
      const nbAcc = nb ? bankAccounts.find(b => b.accName === nb) : null;
      try {
        const promises = checked.map(v => {
          const updated = Object.assign({}, v);
          if (nb) {
            updated.bank = nb;
            if (nbAcc && nbAcc.accountId) updated.accountId = nbAcc.accountId;
          }
          if (nd) updated.chqDate = nd;
          if (st === 'cleared') updated.isCleared = true;
          if (st === 'uncleared') updated.isCleared = false;
          updated.fyCode = getActiveFyCode() || null;
          return fetch(`${obrApiBase()}/api/opening-bank-reco/${v.id}?${q}`, {
            method: 'PUT',
            headers: getAuthHeaders(),
            body: JSON.stringify(updated)
          });
        });
        await Promise.all(promises);
        document.getElementById('obr-mc-modal').classList.remove('active');
        multiMode = false;
        vouchers.forEach(v => v.checked = false);
        toast('Bulk change applied successfully.', true);
        loadFromServer();
      } catch (e) {
        toast('Failed to apply some updates.', false);
      }
    },

    importData: function () {
      if (obrCheckViewOnly()) return;
      let inp = document.getElementById('obr-import-file');
      if (!inp) {
        inp = document.createElement('input');
        inp.type = 'file';
        inp.id = 'obr-import-file';
        inp.accept = '.csv';
        inp.style.display = 'none';
        document.body.appendChild(inp);
      }
      inp.value = '';
      inp.onchange = async (e) => {
        const file = e.target.files && e.target.files[0];
        if (!file) return;
        try {
          const text = (await file.text()).replace(/^\uFEFF/, '');
          const lines = text.split(/\r?\n/).filter(l => l.trim().length > 0);
          if (lines.length < 2) { toast('CSV needs header and data rows.', false); return; }
          const parseRow = (line) => {
            const res = []; let cur = '', q = false;
            for (let i = 0; i < line.length; i++) {
              const ch = line[i];
              if (ch === '"') { if (q && line[i + 1] === '"') { cur += '"'; i++; } else q = !q; }
              else if (ch === ',' && !q) { res.push(cur.trim()); cur = ''; }
              else cur += ch;
            }
            res.push(cur.trim());
            return res;
          };
          const hdr = parseRow(lines[0]).map(h => h.toLowerCase().replace(/[^a-z0-9]/g, ''));
          const col = (r, names) => { const i = hdr.findIndex(h => names.includes(h)); return i >= 0 && i < r.length ? r[i] : ''; };
          const q = obrQuery();
          let okCount = 0, failCount = 0;
          for (let i = 1; i < lines.length; i++) {
            const row = parseRow(lines[i]);
            const bankName = col(row, ['bank', 'bankledger', 'accountname']);
            const matched = bankAccounts.find(b => b.accName.toLowerCase() === bankName.toLowerCase()) || bankAccounts[0];
            if (!matched) { failCount++; continue; }
            const payload = {
              fyCode: getActiveFyCode() || null,
              accountId: matched.accountId,
              bank: matched.accName,
              vchNo: col(row, ['vchno', 'voucherno']) || ('OBR-' + (1000 + i)),
              vchDate: col(row, ['vchdate', 'date', 'voucherdate']) || new Date().toISOString().slice(0, 10),
              amount: parseFloat(col(row, ['amount'])) || 0,
              chqNo: col(row, ['chqno', 'chequeno']),
              chqDate: col(row, ['chqdate', 'chequedate']),
              billNo: col(row, ['billno']),
              paidTo: col(row, ['paidto']),
              part1: col(row, ['part1', 'particular1']),
              part2: col(row, ['part2', 'particular2']),
              narration: col(row, ['narration']),
              isCleared: false
            };
            const res = await fetch(`${obrApiBase()}/api/opening-bank-reco?${q}`, {
              method: 'POST',
              headers: getAuthHeaders(),
              body: JSON.stringify(payload)
            });
            if (res.ok) okCount++; else failCount++;
          }
          toast(`Imported ${okCount} voucher(s)${failCount ? `, ${failCount} skipped` : ''}.`, okCount > 0);
          loadFromServer();
        } catch (err) {
          toast('Import error: ' + err.message, false);
        }
      };
      inp.click();
    },

    exportData: function () {
      const list = OBR.currentFiltered || vouchers;
      if (!list || list.length === 0) { toast('No vouchers to export.', false); return; }
      const esc = v => `"${String(v ?? '').replace(/"/g, '""')}"`;
      let csv = 'Voucher No,Date,Bank,Amount,Chq No,Chq Date,Bill No,Paid To,Part 1,Part 2,Narration,Cleared\r\n';
      list.forEach(v => {
        csv += [v.vchNo, v.vchDate, v.bank, parseFloat(v.amount || 0).toFixed(2), v.chqNo, v.chqDate, v.billNo, v.paidTo, v.part1, v.part2, v.narration, v.isCleared ? 'Yes' : 'No'].map(esc).join(',') + '\r\n';
      });
      const blob = new Blob(['\uFEFF' + csv], { type: 'text/csv;charset=utf-8;' });
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `opening-bank-reco-${new Date().toISOString().slice(0, 10)}.csv`;
      document.body.appendChild(a);
      a.click();
      document.body.removeChild(a);
      URL.revokeObjectURL(a.href);
      toast('Opening Bank Reco exported.', true);
    },

    exit: function () {
      if (typeof window.WorkspaceBridge !== 'undefined') {
        window.WorkspaceBridge.closeTab('opening-bank-reco');
      }
    }
  };

  // Keyboard navigation
  document.addEventListener('keydown', function (e) {
    const p = document.getElementById('obr-panel');
    if (!p || p.offsetWidth === 0 || p.offsetHeight === 0) return;

    if (e.key === 'ArrowDown') { e.preventDefault(); selectedIdx = Math.min(selectedIdx + 1, (OBR.currentFiltered || vouchers).length - 1); OBR.renderGrid(); }
    if (e.key === 'ArrowUp') { e.preventDefault(); selectedIdx = Math.max(selectedIdx - 1, 0); OBR.renderGrid(); }
    if (e.key === 'Escape') { e.preventDefault(); OBR.exit(); }
  });

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', async () => {
      await loadBankAccounts();
      await loadFromServer();
    });
  } else {
    loadBankAccounts();
    loadFromServer();
  }

})();
