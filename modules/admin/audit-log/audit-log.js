const AuditHealth = (() => {
  let logs = [];
  let toastTimer = null;

  function esc(val) {
    return String(val ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function fmtBytes(b) {
    const n = Number(b || 0);
    if (!n) return '0 B';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let i = 0, v = n;
    while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
    return `${v.toFixed(1)} ${units[i]}`;
  }

  function fmtUptime(sec) {
    const s = Math.max(0, Number(sec || 0));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const rem = s % 60;
    return h > 0 ? `${h}h ${m}m` : (m > 0 ? `${m}m ${rem}s` : `${rem}s`);
  }

  function fmtDate(iso) {
    if (!iso) return '-';
    const d = new Date(iso);
    return isNaN(d.getTime()) ? String(iso) : d.toLocaleString();
  }

  function getToken() {
    try {
      return sessionStorage.getItem('jwtToken')
        || localStorage.getItem('jwtToken')
        || sessionStorage.getItem('token')
        || localStorage.getItem('token')
        || window.parent?.sessionStorage?.getItem('jwtToken')
        || window.parent?.localStorage?.getItem('jwtToken')
        || '';
    } catch {
      return '';
    }
  }

  async function req(path, method = 'GET', body = null) {
    const token = getToken();
    const headers = { 'Content-Type': 'application/json' };
    if (token) headers['Authorization'] = `Bearer ${token}`;
    const opts = { method, headers };
    if (body !== null) opts.body = JSON.stringify(body);

    const ctrl = new AbortController();
    const timer = setTimeout(() => ctrl.abort(), 12000);
    opts.signal = ctrl.signal;

    try {
      const resp = await fetch(`/api/admin${path}`, opts);
      clearTimeout(timer);
      const txt = await resp.text();
      let data = {};
      try { data = txt ? JSON.parse(txt) : {}; } catch { data = { message: txt || resp.statusText }; }
      if (!resp.ok) {
        return {
          success: false,
          message: data.message || (resp.status === 401 ? 'Session expired — please log in again.' : resp.status === 403 ? 'Admin permission required.' : `HTTP ${resp.status}`)
        };
      }
      return data;
    } catch (err) {
      clearTimeout(timer);
      return { success: false, message: err?.name === 'AbortError' ? 'Request timed out.' : ('Network error: ' + (err?.message || 'Backend unreachable.')) };
    }
  }

  function toast(msg, type = 'info') {
    const el = document.getElementById('admToast');
    if (!el) return;
    el.textContent = msg;
    el.className = `adm-toast show ${type}`;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove('show'), 3200);
  }

  async function refresh() {
    await Promise.all([loadHealth(), loadLogs()]);
  }

  async function loadHealth() {
    const res = await req('/health');
    const st = document.getElementById('hkStatus');
    if (!res.success) {
      if (st) st.innerHTML = `<span class="al-badge al-err" title="${esc(res.message)}">ERROR</span>`;
      return;
    }
    if (st) st.innerHTML = `<span class="al-badge al-ok">${esc(res.status || 'HEALTHY')}</span>`;
    document.getElementById('hkGlobalDb').textContent = fmtBytes(res.globalDbSizeBytes);
    document.getElementById('hkSocFy').textContent = `${res.totalSocieties ?? 0} Soc / ${res.totalFinancialYears ?? 0} FY`;
    document.getElementById('hkUsers').textContent = String(res.activeUsers ?? 0);
    document.getElementById('hkBackups').textContent = String(res.totalBackups ?? 0);
    document.getElementById('hkDisk').textContent = fmtBytes(res.availableDiskBytes);
    document.getElementById('hkMode').textContent = `${res.journalMode || 'WAL'} / ${res.synchronousMode || 'NORMAL'}`;
    document.getElementById('hkUptime').textContent = fmtUptime(res.uptimeSeconds);
  }

  async function loadLogs() {
    const search = (document.getElementById('searchInput')?.value || '').trim();
    const action = (document.getElementById('actionFilter')?.value || '').trim();
    const tbody = document.getElementById('mainTableBody');
    if (tbody) tbody.innerHTML = '<tr><td colspan="8" class="td-center" style="padding:26px;color:#64748b;">Loading audit logs...</td></tr>';

    const qs = new URLSearchParams({ limit: '300' });
    if (search) qs.set('search', search);
    if (action) qs.set('action', action);

    const res = await req(`/audit-logs?${qs.toString()}`);
    if (!res.success) {
      if (tbody) tbody.innerHTML = `<tr><td colspan="8" class="td-center" style="padding:26px;color:#b91c1c;font-weight:600;">${esc(res.message)}</td></tr>`;
      return;
    }

    const sel = document.getElementById('actionFilter');
    if (sel && Array.isArray(res.actions)) {
      const prev = sel.value;
      sel.innerHTML = '<option value="">All Actions</option>' + res.actions.map(a => `<option value="${esc(a)}">${esc(a)}</option>`).join('');
      sel.value = prev;
    }

    logs = res.logs || [];
    document.getElementById('recordCount').textContent = `Total: ${logs.length}`;
    if (logs.length === 0) {
      tbody.innerHTML = '<tr><td colspan="8" class="td-center" style="padding:26px;color:#64748b;">No audit log entries match your filter.</td></tr>';
      return;
    }

    tbody.innerHTML = logs.map((l, idx) => `<tr>
      <td class="td-center">${esc(l.auditId)}</td>
      <td><strong>${esc(l.userName || 'SYSTEM')}</strong></td>
      <td><span class="al-badge al-info">${esc(l.action)}</span></td>
      <td style="font-size:12px;">${esc(l.entityType)}</td>
      <td style="font-size:12px;color:#334155;">${esc(l.entityId || '-')}</td>
      <td class="td-center" style="font-size:11.5px;">${esc(l.societyId ?? '-')} / ${esc(l.fyCode ?? '-')}</td>
      <td style="font-size:11.5px;color:#475569;">${esc(fmtDate(l.createdAtUtc))}</td>
      <td class="td-center"><button class="adm-btn adm-btn-secondary adm-btn-sm" title="View Details" onclick="AuditHealth.viewDetails(${idx})"><i class="bi bi-eye"></i></button></td>
    </tr>`).join('');
  }

  async function verifyChain() {
    const banner = document.getElementById('chainBanner');
    if (banner) banner.innerHTML = '<span class="al-badge al-info">Verifying...</span>';
    const res = await req('/audit-logs/verify', 'POST', {});
    if (!res.success) {
      if (banner) banner.innerHTML = `<span class="al-badge al-err">${esc(res.message || 'Verification failed')}</span>`;
      toast(res.message || 'Verification failed.', 'error');
      return;
    }
    if (res.isValid) {
      if (banner) banner.innerHTML = `<span class="al-badge al-ok"><i class="bi bi-check-circle-fill"></i> Chain Verified (${res.totalEntries})</span>`;
      toast(`Audit chain verified: ${res.totalEntries} entries intact.`, 'success');
    } else {
      if (banner) banner.innerHTML = `<span class="al-badge al-err"><i class="bi bi-exclamation-triangle-fill"></i> Tampering: ${esc(res.tamperDetails)}</span>`;
      toast('Audit chain tampering detected!', 'error');
    }
  }

  function viewDetails(idx) {
    const l = logs[idx];
    if (!l) return;
    document.getElementById('dmMeta').innerHTML = `<strong>ID:</strong> ${esc(l.auditId)} &bull; <strong>User:</strong> ${esc(l.userName)} &bull; <strong>Action:</strong> ${esc(l.action)} &bull; <strong>Time:</strong> ${esc(fmtDate(l.createdAtUtc))}`;
    let pretty = l.detailsJson || '{}';
    try { pretty = JSON.stringify(JSON.parse(pretty), null, 2); } catch {}
    document.getElementById('dmJson').textContent = pretty;
    document.getElementById('detailsModal').classList.add('open');
  }

  function closeModal() {
    document.getElementById('detailsModal').classList.remove('open');
  }

  function exportCsv() {
    if (!logs.length) { toast('No audit rows to export.', 'info'); return; }
    const cols = ['auditId', 'userName', 'action', 'entityType', 'entityId', 'societyId', 'fyCode', 'createdAtUtc', 'detailsJson'];
    const csvCell = v => `"${String(v ?? '').replace(/"/g, '""')}"`;
    const lines = [cols.join(',')].concat(logs.map(l => cols.map(c => csvCell(l[c])).join(',')));
    const blob = new Blob([lines.join('\n')], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `HENU_ERP_AuditLog_${new Date().toISOString().slice(0, 10)}.csv`;
    a.click();
    URL.revokeObjectURL(url);
    toast(`Exported ${logs.length} audit row(s) to CSV.`, 'success');
  }

  document.addEventListener('DOMContentLoaded', refresh);

  return { refresh, loadHealth, loadLogs, verifyChain, viewDetails, closeModal, exportCsv };
})();
