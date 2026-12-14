const DbManagerUI = (() => {
  let currentRestoreSessionId = null;

  function getAuthHeaders() {
    const token = sessionStorage.getItem('jwtToken') || localStorage.getItem('jwtToken') || sessionStorage.getItem('token') || localStorage.getItem('token') || '';
    const headers = { 'Content-Type': 'application/json' };
    if (token) headers['Authorization'] = `Bearer ${token}`;
    return headers;
  }

  function esc(val) {
    return String(val ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  async function apiCall(path, method = 'GET', body = null) {
    try {
      const opts = { method, headers: getAuthHeaders() };
      if (body !== null) opts.body = JSON.stringify(body);
      const resp = await fetch(`/api/database-management${path}`, opts);
      let data = null;
      const text = await resp.text();
      try { data = text ? JSON.parse(text) : {}; } catch { data = { message: text || resp.statusText }; }
      if (!resp.ok) {
        return {
          success: false,
          status: resp.status,
          message: (data && data.message) || (resp.status === 401 ? 'Unauthorized — please log in again.' : resp.status === 403 ? 'Permission denied — Admin access required.' : `HTTP ${resp.status}: ${resp.statusText}`),
          ...(data && typeof data === 'object' ? data : {})
        };
      }
      return data;
    } catch (err) {
      return { success: false, message: 'Network error: ' + (err?.message || 'Backend unreachable.') };
    }
  }

  function fmtBytes(b) {
    if (!b) return '0 B';
    const units = ['B', 'KB', 'MB', 'GB'];
    let i = 0;
    while (b >= 1024 && i < units.length - 1) { b /= 1024; i++; }
    return `${b.toFixed(1)} ${units[i]}`;
  }

  function toggleSidebar() {
    const shell = document.getElementById('dbShell');
    const nav = document.getElementById('dbNav');
    if (!shell || !nav) return;
    const isCollapsed = nav.classList.toggle('collapsed');
    shell.classList.toggle('nav-collapsed', isCollapsed);
    try { localStorage.setItem('henu_db_nav_collapsed', isCollapsed ? '1' : '0'); } catch {}
  }

  document.addEventListener('DOMContentLoaded', () => {
    try {
      if (localStorage.getItem('henu_db_nav_collapsed') === '1') {
        document.getElementById('dbNav')?.classList.add('collapsed');
        document.getElementById('dbShell')?.classList.add('nav-collapsed');
      }
    } catch {}
    document.querySelectorAll('.db-nav-btn').forEach(btn => {
      btn.addEventListener('click', () => {
        document.querySelectorAll('.db-nav-btn').forEach(b => b.classList.remove('active'));
        document.querySelectorAll('.db-section').forEach(s => s.classList.remove('active'));
        btn.classList.add('active');
        const secId = btn.dataset.sec;
        const sec = document.getElementById(`sec-${secId}`);
        if (sec) sec.classList.add('active');
        onSectionActivated(secId);
      });
    });
    loadOverview();
  });

  function onSectionActivated(secId) {
    switch (secId) {
      case 'overview':
      case 'storage':
      case 'location':
        loadOverview();
        break;
      case 'explorer':
        loadExplorer();
        break;
      case 'backup':
        loadBackupHistory();
        break;
      case 'encryption':
        loadEncryptionStatus();
        break;
      case 'audit-logs':
        loadAuditLogs();
        break;
      case 'db-logs':
        loadDbLogs();
        break;
      case 'migrations':
        loadMigrations();
        break;
      case 'advanced':
        loadAdvanced();
        break;
    }
  }

  function getDesktopBridge() {
    try {
      if (window.jeevikaDesktop) return window.jeevikaDesktop;
      if (window.parent && window.parent !== window && window.parent.jeevikaDesktop) return window.parent.jeevikaDesktop;
      if (window.top && window.top !== window && window.top.jeevikaDesktop) return window.top.jeevikaDesktop;
    } catch {}
    return null;
  }

  async function openFolder(targetPath) {
    if (!targetPath) { alert('No folder path available.'); return; }
    const bridge = getDesktopBridge();
    if (bridge && typeof bridge.openFolder === 'function') {
      const res = await bridge.openFolder(targetPath);
      if (!res || !res.success) {
        alert(res?.message || `Unable to open path: ${targetPath}`);
      }
      return;
    }
    alert(`Direct Explorer opening requires the restarted desktop app.\n\nPath:\n${targetPath}`);
  }

  async function pickFolder(inputId) {
    const bridge = getDesktopBridge();
    if (bridge && typeof bridge.selectFolder === 'function') {
      const res = await bridge.selectFolder();
      if (!res.canceled && res.path) document.getElementById(inputId).value = res.path;
    } else {
      alert('Running in browser mode — please enter the folder path manually.');
    }
  }

  async function pickPackage(inputId) {
    const bridge = getDesktopBridge();
    if (bridge && typeof bridge.selectPackageFile === 'function') {
      const res = await bridge.selectPackageFile();
      if (!res.canceled && res.path) document.getElementById(inputId).value = res.path;
    } else {
      alert('Running in browser mode — please enter the package path manually.');
    }
  }

  async function loadOverview() {
    const grid = document.getElementById('overviewKpis');
    if (grid) grid.innerHTML = '<div class="badge">Loading database overview...</div>';
    const [data, storage, locStatus] = await Promise.all([apiCall('/overview'), apiCall('/storage/overview'), apiCall('/location/status')]);
    const banner = document.getElementById('locationStartupBanner');
    if (banner && locStatus && locStatus.status) {
      const st = locStatus.status;
      if (st.state === 'PATH_UNAVAILABLE' || st.state === 'ERROR') {
        banner.style.display = 'block';
        banner.innerHTML = `<div class="card" style="border-left:4px solid #dc2626;background:#fef2f2;margin:0;"><strong>Database Location Alert (${esc(st.state)})</strong><p style="margin:6px 0 0;color:#7f1d1d;font-size:12.5px;">${esc(st.message)}<br>No competing empty database was created. Reconnect the drive, click <strong>Recover Root</strong>, or choose a new location below.</p></div>`;
      } else {
        banner.style.display = 'none';
      }
    }
    if (!data.success) { grid.innerHTML = `<div class="badge badge-err">${esc(data.message || 'Failed to load overview')}</div>`; return; }
    const s = storage.success ? storage : {};
    const items = [
      ['Active Root Directory', data.activeRootDirectory],
      ['Total Societies', data.totalSocieties],
      ['Total Financial Years', data.totalFinancialYears],
      ['Active Society / FY', `${data.activeSocietyId ?? '-'} / ${data.activeFYCode ?? '-'}`],
      ['Database Engine', data.databaseEngine],
      ['Schema Version', `v${data.schemaVersion}`],
      ['Total Data Root', fmtBytes(s.totalDataRootBytes ?? data.totalDatabaseStorageBytes)],
      ['Global Storage', fmtBytes(s.globalStorageBytes ?? 0)],
      ['Total DB Storage', fmtBytes(s.databaseStorageBytes ?? data.totalDatabaseStorageBytes)],
      ['Import Storage', fmtBytes(s.importStorageBytes ?? 0)],
      ['Export Storage', fmtBytes(s.exportStorageBytes ?? 0)],
      ['PDF / Doc Storage', fmtBytes(s.pdfStorageBytes ?? 0)],
      ['Attachment Storage', fmtBytes(s.attachmentStorageBytes ?? data.attachmentStorageBytes)],
      ['Backup Storage', fmtBytes(s.backupStorageBytes ?? data.backupStorageBytes)],
      ['Available Disk Space', fmtBytes(s.availableDiskSpaceBytes ?? data.availableDiskSpaceBytes)],
      ['Backup Count', data.backupCount ?? 0],
      ['Last Successful Backup', data.lastSuccessfulBackup || 'None'],
      ['Last Integrity Check', data.lastIntegrityCheck],
      ['Migration Status', data.migrationStatus || 'UP_TO_DATE'],
      ['Encryption Status', data.encryptionStatus],
      ['Database Health', data.databaseHealth]
    ];
    grid.innerHTML = items.map(([k, v]) => `<div class="kpi"><label>${esc(k)}</label><div class="val">${esc(v)}</div></div>`).join('');
    const storageKpis = document.getElementById('storageKpis');
    if (storageKpis) {
      const sItems = [
        ['Total Data Root', fmtBytes(s.totalDataRootBytes ?? 0)],
        ['Global Storage', fmtBytes(s.globalStorageBytes ?? 0)],
        ['System Storage', fmtBytes(s.systemStorageBytes ?? 0)],
        ['Database Storage', fmtBytes(s.databaseStorageBytes ?? 0)],
        ['Import Storage', fmtBytes(s.importStorageBytes ?? 0)],
        ['Export Storage', fmtBytes(s.exportStorageBytes ?? 0)],
        ['PDF / Doc Storage', fmtBytes(s.pdfStorageBytes ?? 0)],
        ['Attachment Storage', fmtBytes(s.attachmentStorageBytes ?? 0)],
        ['Backup Storage', fmtBytes(s.backupStorageBytes ?? 0)],
        ['Available Disk Space', fmtBytes(s.availableDiskSpaceBytes ?? 0)]
      ];
      storageKpis.innerHTML = sItems.map(([k, v]) => `<div class="kpi"><label>${esc(k)}</label><div class="val">${esc(v)}</div></div>`).join('');
    }
    document.getElementById('storageOutput').textContent = JSON.stringify({ overview: data, storage: storage }, null, 2);
    const locInput = document.getElementById('locPathInput');
    if (locInput && !locInput.value && data.activeRootDirectory) {
      locInput.value = data.activeRootDirectory;
    }
    window.__henuActiveDbRoot = data.activeRootDirectory || '';
    const locKpis = document.getElementById('locationKpis');
    if (locKpis) {
      const items = [
        ['Storage Size', fmtBytes(s.totalDataRootBytes ?? data.totalDatabaseStorageBytes)],
        ['Societies', data.totalSocieties ?? 0],
        ['Financial Years', data.totalFinancialYears ?? 0],
        ['Global DB', data.globalDbStatus || data.databaseHealth || 'UNKNOWN'],
        ['Society DBs', data.societyDbStatus || 'UNKNOWN'],
        ['FY DBs', data.fyDbStatus || 'UNKNOWN'],
        ['Migration Status', data.storageMigrationStatus || 'READY'],
        ['Last Verified', data.lastVerifiedAtUtc ? String(data.lastVerifiedAtUtc).slice(0, 19).replace('T', ' ') + ' UTC' : 'Not yet']
      ];
      locKpis.innerHTML = items.map(([k, v]) => `<div class="kpi"><label>${esc(k)}</label><div class="val" style="font-size:14px;">${esc(v)}</div></div>`).join('');
    }
    const locInfo = document.getElementById('locationDefaultInfo');
    if (locInfo) {
      locInfo.innerHTML = `<strong>Current Location:</strong> <code>${esc(data.activeRootDirectory || '—')}</code><br><strong>Default Location:</strong> <code>${esc(data.defaultRootDirectory || '—')}</code>${data.previousRootDirectory ? `<br><strong>Previous Location:</strong> <code>${esc(data.previousRootDirectory)}</code>` : ''}${data.configFilePath ? `<br><strong>Central Config:</strong> <code>${esc(data.configFilePath)}</code>` : ''}`;
    }
    renderStoragePathsList(data.activeRootDirectory);
  }

  function renderStoragePathsList(rootDir) {
    const container = document.getElementById('storagePathsList');
    if (!container) return;
    if (!rootDir) {
      container.innerHTML = '<div class="badge badge-warn">Active root path not reported by backend.</div>';
      return;
    }
    const sep = rootDir.includes('/') && !rootDir.includes('\\') ? '/' : '\\';
    const base = rootDir.replace(/[\\/]+$/, '');
    const rows = [
      ['Root Storage Path', base],
      ['Global Directory (_Global)', `${base}${sep}_Global`],
      ['Societies Directory', `${base}${sep}Societies`],
      ['Backups / Packages Directory', `${base}${sep}Packages`],
      ['System Directory', `${base}${sep}System`],
      ['Logs Directory', `${base}${sep}System${sep}Logs`]
    ];
    container.innerHTML = rows.map(([label, fullPath]) => {
      const jsPath = String(fullPath).replace(/\\/g, '\\\\').replace(/'/g, "\\'");
      return `<div style="display:flex;align-items:center;justify-content:space-between;gap:12px;padding:9px 12px;border:1px solid #e2e8f0;border-radius:6px;background:#f8fafc;flex-wrap:wrap;">
        <div style="min-width:190px;font-size:12.5px;font-weight:700;color:#0f172a;">${esc(label)}</div>
        <div style="flex:1;min-width:220px;font-family:Consolas,monospace;font-size:12px;color:#334155;word-break:break-all;">${esc(fullPath)}</div>
        <button type="button" class="btn btn-secondary" onclick="DbManagerUI.openFolder('${jsPath}')"><i class="bi bi-box-arrow-up-right"></i> Open</button>
      </div>`;
    }).join('');
  }

  let _explorerSocieties = [];

  async function loadExplorer() {
    const c = document.getElementById('explorerContainer');
    const socSel = document.getElementById('expSocSelect');
    const banner = document.getElementById('explorerStatusBanner');
    c.innerHTML = '<p>Loading society &amp; financial-year hierarchy...</p>';
    const data = await apiCall('/explorer');
    if (!data.success) {
      c.innerHTML = `<div class="badge badge-err">${esc(data.message)}</div>`;
      if (socSel) socSel.innerHTML = '<option value="">Error loading societies</option>';
      return;
    }

    _explorerSocieties = data.societies || [];
    if (_explorerSocieties.length === 0) {
      if (socSel) socSel.innerHTML = '<option value="">No societies initialized</option>';
      const fySel = document.getElementById('expFySelect');
      if (fySel) fySel.innerHTML = '<option value="">No financial years</option>';
      if (banner) banner.innerHTML = '<span class="badge badge-warn">No societies have been initialized in local SQLite storage yet.</span>';
      c.innerHTML = '<div class="card" style="background:#f8fafc;"><strong>No societies found in local storage.</strong><p style="margin:6px 0 0;color:#475569;">Create a society through the existing <em>Society Management</em> tab or the main ERP setup workflow to automatically initialize its Society Core database, folders, and metadata.</p></div>';
      return;
    }

    if (socSel) {
      const prev = socSel.value;
      socSel.innerHTML = _explorerSocieties.map(s =>
        `<option value="${s.societyId}">${esc(s.societyCode)} — ${esc(s.societyName)} (${s.backupEligible ? 'Active' : 'DB Unavailable'})</option>`
      ).join('');
      if (prev && _explorerSocieties.some(s => String(s.societyId) === prev)) socSel.value = prev;
    }

    onExplorerSocietyChange();
  }

  async function onExplorerSocietyChange() {
    const socSel = document.getElementById('expSocSelect');
    const fySel = document.getElementById('expFySelect');
    const sid = parseInt(socSel?.value || '0', 10);
    const soc = _explorerSocieties.find(s => s.societyId === sid) || _explorerSocieties[0];
    if (!soc) return;

    const fys = soc.financialYears || [];
    if (fySel) {
      fySel.innerHTML = fys.length
        ? fys.map(fy => `<option value="${esc(fy.fyCode)}">${esc(fy.fyCode)} — ${esc(fy.fyLabel)}${fy.isActive ? ' [Active]' : ''}${fy.isClosed ? ' [Closed]' : ''}</option>`).join('')
        : '<option value="">No financial years created</option>';
    }

    await renderSocietyExplorerTree(soc, fySel?.value || '');
  }

  async function onExplorerFyChange() {
    const socSel = document.getElementById('expSocSelect');
    const fySel = document.getElementById('expFySelect');
    const sid = parseInt(socSel?.value || '0', 10);
    const soc = _explorerSocieties.find(s => s.societyId === sid);
    if (!soc) return;
    const fyCode = fySel?.value || '';
    if (fyCode) {
      await apiCall('/context/switch', 'POST', { societyId: soc.societyId, fyCode });
    }
    await renderSocietyExplorerTree(soc, fyCode);
  }

  async function renderSocietyExplorerTree(soc, selectedFyCode) {
    const c = document.getElementById('explorerContainer');
    const banner = document.getElementById('explorerStatusBanner');
    let missingSet = new Set();
    let consistencyInfo = null;

    if (selectedFyCode) {
      const check = await apiCall(`/modules/consistency?societyId=${soc.societyId}&fyCode=${encodeURIComponent(selectedFyCode)}`);
      if (check.report) {
        consistencyInfo = check.report;
        missingSet = new Set((check.report.missingFolders || []).map(p => p.toLowerCase()));
      }
    }

    if (banner) {
      if (consistencyInfo) {
        banner.innerHTML = consistencyInfo.isConsistent
          ? `<span class="badge badge-ok">Structure Verified: ${consistencyInfo.actualFolders.length}/${consistencyInfo.expectedFolders.length} folders initialized, 0 missing</span>`
          : `<span class="badge badge-warn">${consistencyInfo.missingFolders.length} folder(s) missing — click "Init Missing Folders" to repair safely</span>`;
      } else {
        banner.innerHTML = `<span class="badge badge-ok">${esc(soc.societyName)} — Society Core DB ${fmtBytes(soc.societyDbSizeBytes)}</span>`;
      }
    }

    const fys = soc.financialYears || [];
    const fyHtml = fys.map(fy => {
      const isSelected = fy.fyCode === selectedFyCode;
      const modHtml = (fy.modules || []).map(m => {
        const paths = m.folderPaths || [];
        const subs = (m.submodules || []).map((sub, idx) => {
          const p = (paths[idx] || '').toLowerCase();
          const badge = !fy.backupEligible
            ? '<span class="badge badge-err">DB Unavailable</span>'
            : (isSelected && consistencyInfo && p && missingSet.has(p))
              ? '<span class="badge badge-warn">Folder Missing</span>'
              : (isSelected && consistencyInfo)
                ? '<span class="badge badge-ok">Initialized</span>'
                : '<span class="badge">Registered</span>';
          return `<li style="padding:3px 0;display:flex;justify-content:space-between;gap:8px;"><span>${esc(sub)}</span>${badge}</li>`;
        }).join('');
        return `<details style="margin:4px 0 4px 12px;border-left:2px solid #e2e8f0;padding-left:10px;">
          <summary style="cursor:pointer;font-weight:600;color:#1e293b;">${esc(m.module)} <span style="color:#64748b;font-weight:400;">(${(m.submodules || []).length})</span></summary>
          <ul style="list-style:none;padding:4px 0 4px 10px;margin:0;">${subs}</ul>
        </details>`;
      }).join('');

      return `<details ${isSelected ? 'open' : ''} style="margin:6px 0 6px 14px;border-left:2px solid #cbd5e1;padding-left:10px;">
        <summary style="cursor:pointer;font-weight:700;color:#0f172a;">
          <i class="bi bi-calendar3"></i> ${esc(fy.fyCode)} — ${esc(fy.fyLabel)}
          <span class="badge ${fy.backupEligible ? 'badge-ok' : 'badge-err'}" style="margin-left:6px;">${fy.backupEligible ? fmtBytes(fy.dbSizeBytes) : 'DB Unavailable'}</span>
        </summary>
        ${modHtml}
      </details>`;
    }).join('') || '<p style="margin:6px 0 0 14px;color:#64748b;">No financial years created for this society yet.</p>';

    c.innerHTML = `
      <details open class="card" style="background:#f8fafc;">
        <summary style="cursor:pointer;font-size:14px;font-weight:700;color:#0f172a;">
          <i class="bi bi-buildings"></i> ${esc(soc.societyCode)} — ${esc(soc.societyName)}
          <span class="badge ${soc.backupEligible ? 'badge-ok' : 'badge-err'}" style="margin-left:6px;">Society Core: ${soc.backupEligible ? fmtBytes(soc.societyDbSizeBytes) : 'DB Unavailable'}</span>
        </summary>
        <div style="margin-top:8px;">
          <div style="font-weight:600;color:#334155;margin:4px 0 4px 14px;"><i class="bi bi-folder2"></i> Financial Years (${fys.length})</div>
          ${fyHtml}
        </div>
      </details>`;
  }

  async function verifySelectedStructure() {
    const sid = parseInt(document.getElementById('expSocSelect')?.value || '0', 10);
    const fyCode = document.getElementById('expFySelect')?.value || '';
    const out = document.getElementById('explorerActionOutput');
    if (!sid) { alert('Select a society first.'); return; }
    const res = await apiCall(`/modules/consistency?societyId=${sid}&fyCode=${encodeURIComponent(fyCode)}`);
    out.style.display = 'block';
    out.textContent = JSON.stringify(res, null, 2);
    onExplorerSocietyChange();
  }

  async function initMissingSelectedFolders() {
    const sid = parseInt(document.getElementById('expSocSelect')?.value || '0', 10);
    const fyCode = document.getElementById('expFySelect')?.value || '';
    if (!sid) { alert('Select a society first.'); return; }
    if (!confirm(`Initialize any missing canonical folders for Society ${sid}${fyCode ? ` / ${fyCode}` : ''}? Existing files will NOT be deleted.`)) return;
    const res = await apiCall('/storage/initialize-missing', 'POST', { societyId: sid, fyCode: fyCode || null });
    const out = document.getElementById('explorerActionOutput');
    out.style.display = 'block';
    out.textContent = JSON.stringify(res, null, 2);
    if (!res.success) alert('Failed: ' + (res.message || 'Unknown error'));
    onExplorerSocietyChange();
  }

  async function loadLiveTableSummary(tier = 'FY') {
    const sid = parseInt(document.getElementById('expSocSelect')?.value || '0', 10);
    const fyCode = document.getElementById('expFySelect')?.value || '';
    const out = document.getElementById('explorerActionOutput');
    if (out) { out.style.display = 'block'; out.textContent = `Loading live ${tier} table counts...`; }
    const qs = new URLSearchParams({ tier });
    if (sid) qs.set('societyId', String(sid));
    if (fyCode && tier === 'FY') qs.set('fyCode', fyCode);
    const res = await apiCall(`/tables/summary?${qs.toString()}`);
    if (out) out.textContent = JSON.stringify(res, null, 2);
    return res;
  }

  async function viewHistory(kind) {
    const sid = parseInt(document.getElementById('expSocSelect')?.value || '0', 10);
    const fyCode = document.getElementById('expFySelect')?.value || '';
    if (!sid) { alert('Select a society first.'); return; }
    const out = document.getElementById('explorerActionOutput');
    out.style.display = 'block';
    out.textContent = `Loading ${kind} history...`;
    const res = await apiCall(`/${kind}/history?societyId=${sid}&fyCode=${encodeURIComponent(fyCode)}`);
    out.textContent = JSON.stringify(res, null, 2);
  }

  async function verifyLocation() {
    const res = await apiCall('/location/verify', 'POST', { path: document.getElementById('locPathInput').value });
    document.getElementById('locationOutput').textContent = JSON.stringify(res, null, 2);
  }
  async function moveLocation() {
    const target = document.getElementById('locPathInput').value;
    if (!target || !target.trim()) { alert('Please enter or browse a destination folder.'); return; }
    const res = await apiCall('/location/move', 'POST', { path: target });
    document.getElementById('locationOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
  }
  async function restorePreviousLocation() {
    const res = await apiCall('/location/restore-previous', 'POST', {});
    document.getElementById('locationOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
  }
  async function recoverLocation() {
    const res = await apiCall('/location/recover', 'POST', { path: document.getElementById('locPathInput').value });
    document.getElementById('locationOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
  }
  async function openActiveDbFolder() {
    const root = window.__henuActiveDbRoot || document.getElementById('locPathInput')?.value || '';
    if (!root) { alert('Active database location is not loaded yet.'); return; }
    await openFolder(root);
  }

  async function createSociety() {
    const res = await apiCall('/societies', 'POST', {
      societyCode: document.getElementById('newSocCode').value,
      societyName: document.getElementById('newSocName').value,
      regNo: document.getElementById('newSocReg').value
    });
    document.getElementById('societyOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
  }

  async function createFy() {
    const res = await apiCall('/financial-years', 'POST', {
      societyId: parseInt(document.getElementById('fySocId').value, 10),
      fyCode: document.getElementById('fyCode').value,
      fyLabel: document.getElementById('fyLabel').value,
      fyStart: document.getElementById('fyStart').value,
      fyEnd: document.getElementById('fyEnd').value,
      setActive: true
    });
    document.getElementById('fyOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
  }

  async function switchContext() {
    const res = await apiCall('/context/switch', 'POST', {
      societyId: parseInt(document.getElementById('fySocId').value, 10),
      fyCode: document.getElementById('fyCode').value
    });
    document.getElementById('fyOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
  }

  function onBackupScopeChange() {
    const scope = document.querySelector('input[name="bkpSmartScope"]:checked')?.value || 'ALL';
    const row = document.getElementById('bkpCustomScopeRow');
    if (row) row.style.display = scope === 'CUSTOM' ? 'flex' : 'none';
  }

  function onBackupEncryptionToggle(checkboxId, rowId) {
    const checked = !!document.getElementById(checkboxId)?.checked;
    const row = document.getElementById(rowId);
    if (row) row.style.display = checked ? 'block' : 'none';
  }

  function isEncryptedPath(p) {
    return typeof p === 'string' && p.trim().toLowerCase().endsWith('.henuenc');
  }

  function onRestorePathChange() {
    const p = document.getElementById('rstPkgPath')?.value || '';
    const box = document.getElementById('rstPassContainer');
    if (box) box.style.display = isEncryptedPath(p) ? 'block' : 'none';
    if (!isEncryptedPath(p)) {
      const inp = document.getElementById('rstPassphrase');
      if (inp) inp.value = '';
    }
  }

  async function pickRestorePackage() {
    await pickPackage('rstPkgPath');
    onRestorePathChange();
  }

  async function runSmartBackup() {
    const bkpType = document.querySelector('input[name="bkpSmartType"]:checked')?.value || 'ZIP';
    const scope = document.querySelector('input[name="bkpSmartScope"]:checked')?.value || 'ALL';
    const includeCfg = !!document.getElementById('bkpIncludeConfig')?.checked;
    const encEnabled = !!document.getElementById('bkpEnableEncryption')?.checked;
    const pass = encEnabled ? (document.getElementById('bkpSmartPassphrase')?.value || '') : '';
    const out = document.getElementById('bkpSmartOutput');

    if (encEnabled && pass.length < 8) {
      alert('Encryption is enabled — please enter a backup password (minimum 8 characters).');
      return;
    }

    if (out) { out.textContent = 'Running backup...'; }

    if (bkpType === 'JSON') {
      const sid = parseInt(document.getElementById('bkpSmartSocId')?.value || '1', 10);
      const fy = (document.getElementById('bkpSmartFyCode')?.value || '').trim();
      if (!fy) {
        if (out) out.textContent = 'For JSON Backup, please choose "Customize Backup" and enter a Society ID + FY Code.';
        return;
      }
      const res = await apiCall('/json/export', 'POST', { societyId: sid, fyCode: fy });
      if (out) out.textContent = JSON.stringify(res, null, 2);
      if (res.success) alert(`JSON snapshot exported for Society ${sid} / ${fy}.`);
      else alert(`JSON backup failed: ${res.message || 'Unknown error'}`);
      return;
    }

    let payload;
    if (scope === 'ALL') {
      payload = {
        type: 0,
        scheduleMode: 0,
        includeConfig: includeCfg,
        encryptWithPassphrase: encEnabled ? pass : null
      };
    } else {
      const sid = parseInt(document.getElementById('bkpSmartSocId')?.value || '1', 10);
      const fy = (document.getElementById('bkpSmartFyCode')?.value || '').trim();
      payload = {
        type: fy ? 2 : 1,
        societyIds: [sid],
        financialYearCodes: fy ? [fy] : [],
        autoIncludeRequiredDependencies: includeCfg,
        encryptWithPassphrase: encEnabled ? pass : null
      };
    }

    const res = await apiCall('/backup/create', 'POST', payload);
    if (out) out.textContent = JSON.stringify(res, null, 2);
    if (!res.success) {
      alert(`Backup failed: ${res.message || res.result?.errorDetails || 'Unknown error'}`);
      return;
    }
    alert(`Backup completed${encEnabled ? ' (encrypted)' : ''}: ${res.result?.zipPath || 'Verified'}`);
    loadBackupHistory();
    loadOverview();
  }

  async function restoreFromHistory(zipPath) {
    if (!zipPath) return;
    const rstInput = document.getElementById('rstPkgPath');
    if (rstInput) rstInput.value = zipPath;
    onRestorePathChange();
    const btn = document.querySelector('.db-nav-btn[data-sec="restore"]');
    if (btn) btn.click();
    if (!isEncryptedPath(zipPath)) {
      await previewRestore();
    } else {
      document.getElementById('restoreOutput').textContent = 'Encrypted backup selected. Enter the password above, then click "1. Preview & Validate".';
      document.getElementById('rstPassphrase')?.focus();
    }
  }

  async function runFullBackup() {
    const res = await apiCall('/backup/create', 'POST', { type: 0, scheduleMode: 0 });
    if (!res.success) {
      alert(`Backup failed: ${res.message || res.result?.errorDetails || 'Unknown error'}`);
      return;
    }
    alert(`Backup completed: ${res.result?.zipPath || 'Verified'}`);
    loadBackupHistory();
    loadOverview();
  }

  async function loadBackupHistory() {
    const data = await apiCall('/backup/history');
    const tb = document.querySelector('#backupHistoryTable tbody');
    if (!tb) return;
    if (!data.success) {
      tb.innerHTML = `<tr><td colspan="6" style="color:#991b1b;">${esc(data.message || 'Failed to load backup history.')}</td></tr>`;
      return;
    }
    const rows = data.history || [];
    tb.innerHTML = rows.length
      ? rows.map(h => {
        const zipPath = String(h.zipPath || '');
        const fileName = zipPath.split(/[\\/]/).pop() || (h.backupUid || '').slice(0, 8);
        const jsPath = zipPath.replace(/\\/g, '\\\\').replace(/'/g, "\\'");
        return `<tr>
          <td title="${esc(zipPath)}"><strong>${esc(fileName)}</strong></td>
          <td>${esc(h.createdAtUtc)}</td>
          <td>${esc(h.scope)} / ${esc(h.backupType)}</td>
          <td>${fmtBytes(h.sizeBytes)}</td>
          <td><span class="badge badge-ok">&#10003; Verified</span></td>
          <td style="white-space:nowrap;display:flex;gap:6px;">
            <button class="btn btn-secondary" onclick="DbManagerUI.verifyBackupPath('${jsPath}')">Verify</button>
            <button class="btn btn-secondary" onclick="DbManagerUI.restoreFromHistory('${jsPath}')">Restore</button>
            <button class="btn btn-secondary" onclick="DbManagerUI.openFolder('${jsPath}')"><i class="bi bi-folder2-open"></i> Folder</button>
          </td>
        </tr>`;
      }).join('')
      : '<tr><td colspan="6">No backups recorded yet.</td></tr>';
  }

  async function verifyBackupPath(p) {
    const res = await apiCall('/backup/verify', 'POST', { path: p });
    alert(res.isValid ? 'Backup ZIP SHA-256 verified!' : `Verification failed: ${res.error || res.message}`);
  }

  async function saveSchedule() {
    const modeMap = { Daily: 1, Weekly: 2, Monthly: 3, OnAppClose: 4 };
    const res = await apiCall('/backup/schedule', 'POST', {
      mode: modeMap[document.getElementById('bkpSchedule').value] || 1,
      retentionCount: parseInt(document.getElementById('bkpRetention').value, 10),
      encryptBackups: false,
      isEnabled: true
    });
    alert(res.success ? 'Backup schedule saved.' : `Failed to save schedule: ${res.message || 'Unknown error'}`);
  }

  function buildCustomRequest() {
    const split = (id) => document.getElementById(id).value.split(',').map(s => s.trim()).filter(Boolean);
    const encEnabled = !!document.getElementById('custEnableEncryption')?.checked;
    const pass = encEnabled ? (document.getElementById('custPassphrase')?.value || '') : '';
    if (encEnabled && pass.length < 8) {
      alert('Encryption is enabled — please enter a backup password (minimum 8 characters).');
      return null;
    }
    return {
      type: document.getElementById('custBkpType').selectedIndex + 1,
      societyIds: split('custSocIds').map(Number),
      financialYearCodes: split('custFyCodes'),
      submodules: split('custSubmodules'),
      encryptWithPassphrase: encEnabled ? pass : null,
      autoIncludeRequiredDependencies: true
    };
  }

  async function analyzeCustomBackup() {
    const req = buildCustomRequest();
    if (!req) return;
    const res = await apiCall('/backup/analyze', 'POST', req);
    document.getElementById('customBkpOutput').textContent = JSON.stringify(res, null, 2);
  }
  async function runCustomBackup() {
    const req = buildCustomRequest();
    if (!req) return;
    const res = await apiCall('/backup/create', 'POST', req);
    document.getElementById('customBkpOutput').textContent = JSON.stringify(res, null, 2);
    loadBackupHistory();
  }

  async function previewRestore() {
    const pkgPath = (document.getElementById('rstPkgPath').value || '').trim();
    const enc = isEncryptedPath(pkgPath);
    const passBox = document.getElementById('rstPassContainer');
    const passVal = document.getElementById('rstPassphrase').value || '';
    if (enc && !passVal) {
      if (passBox) passBox.style.display = 'block';
      document.getElementById('restoreOutput').textContent = 'This backup is encrypted (.henuenc). Please enter the backup password above and click "1. Preview & Validate" again.';
      document.getElementById('rstPassphrase')?.focus();
      return;
    }
    const res = await apiCall('/restore/preview', 'POST', {
      packagePath: pkgPath,
      scope: document.getElementById('rstScope').selectedIndex,
      passphrase: enc ? passVal : (passVal || null)
    });
    const msg = String(res.message || res.error || '').toLowerCase();
    if (!res.success && (msg.includes('passphrase') || msg.includes('password') || msg.includes('encrypt'))) {
      if (passBox) passBox.style.display = 'block';
    }
    document.getElementById('restoreOutput').textContent = JSON.stringify(res, null, 2);
    currentRestoreSessionId = res.preview?.sessionId || null;
    document.getElementById('btnCommitRestore').disabled = !(res.success && currentRestoreSessionId);
  }

  async function commitRestore() {
    if (!currentRestoreSessionId || !confirm('Confirm restore? A pre-restore safety backup will be created first.')) return;
    const res = await apiCall('/restore/commit', 'POST', { sessionId: currentRestoreSessionId, userConfirmed: true });
    document.getElementById('restoreOutput').textContent = JSON.stringify(res, null, 2);
    document.getElementById('btnCommitRestore').disabled = true;
    loadOverview();
  }

  async function validatePortability() {
    const res = await apiCall('/portability/validate', 'POST', { path: document.getElementById('portPath').value });
    document.getElementById('portOutput').textContent = JSON.stringify(res, null, 2);
  }
  async function verifyZip() {
    const res = await apiCall('/backup/verify', 'POST', { path: document.getElementById('zipVerifyPath').value });
    document.getElementById('zipOutput').textContent = JSON.stringify(res, null, 2);
  }

  async function exportJson() {
    const res = await apiCall('/json/export', 'POST', {
      societyId: parseInt(document.getElementById('jsonSocId').value, 10),
      fyCode: document.getElementById('jsonFyCode').value
    });
    if (res.success) document.getElementById('jsonPayload').value = JSON.stringify(res.package, null, 2);
    document.getElementById('jsonOutput').textContent = JSON.stringify(res, null, 2);
  }
  async function importJson() {
    let pkg;
    try {
      pkg = JSON.parse(document.getElementById('jsonPayload').value);
    } catch (e) {
      document.getElementById('jsonOutput').textContent = 'Invalid JSON payload: ' + e.message;
      return;
    }
    const res = await apiCall('/json/import', 'POST', {
      societyId: parseInt(document.getElementById('jsonSocId').value, 10),
      fyCode: document.getElementById('jsonFyCode').value,
      package: pkg,
      policy: document.getElementById('jsonPolicy').selectedIndex
    });
    document.getElementById('jsonOutput').textContent = JSON.stringify(res, null, 2);
  }

  async function loadEncryptionStatus() {
    const out = document.getElementById('encOutput');
    if (out) out.textContent = 'Loading encryption status...';
    const res = await apiCall('/security/encryption-status');
    if (out) out.textContent = JSON.stringify(res, null, 2);
  }
  async function configureKey() {
    document.getElementById('encOutput').textContent = JSON.stringify(await apiCall('/security/configure-key', 'POST', { passphrase: document.getElementById('encPass').value }), null, 2);
  }
  async function verifyKey() {
    document.getElementById('encOutput').textContent = JSON.stringify(await apiCall('/security/verify-key', 'POST', { passphrase: document.getElementById('encPass').value }), null, 2);
  }

  async function loadAuditLogs() {
    const tb = document.querySelector('#auditTable tbody');
    if (!tb) return;
    tb.innerHTML = '<tr><td colspan="7">Loading audit logs...</td></tr>';
    const res = await apiCall('/audit-logs');
    if (!res.success) {
      tb.innerHTML = `<tr><td colspan="7" style="color:#991b1b;">${esc(res.message || 'Failed to load audit logs.')}</td></tr>`;
      return;
    }
    const rows = res.logs || [];
    tb.innerHTML = rows.length
      ? rows.map(l =>
        `<tr><td>${esc(l.auditId)}</td><td>${esc(l.userName)}</td><td>${esc(l.societyId ?? '-')}</td><td>${esc(l.fyCode ?? '-')}</td><td>${esc(l.action)}</td><td>${esc(l.entityType)}</td><td>${esc(l.createdAtUtc)}</td></tr>`).join('')
      : '<tr><td colspan="7">No audit log entries found.</td></tr>';
  }
  async function verifyAuditChain() {
    const banner = document.getElementById('auditChainBanner');
    const res = await apiCall('/audit-logs/verify', 'POST', {});
    if (!res.success && res.isValid === undefined) {
      banner.innerHTML = `<span class="badge badge-err">${esc(res.message || 'Verification failed.')}</span>`;
      return;
    }
    banner.innerHTML = res.isValid
      ? `<span class="badge badge-ok">Audit Chain Verified (${esc(res.totalEntries)} entries)</span>`
      : `<span class="badge badge-err">Tampering Detected: ${esc(res.tamperDetails)}</span>`;
  }

  async function loadDbLogs() {
    const out = document.getElementById('dbLogsOutput');
    if (out) out.textContent = 'Loading database logs...';
    const res = await apiCall('/logs/list');
    if (out) out.textContent = JSON.stringify(res, null, 2);
  }
  async function exportLogsZip() {
    document.getElementById('dbLogsOutput').textContent = JSON.stringify(await apiCall('/logs/export-zip', 'POST', { path: '' }), null, 2);
  }
  async function runDiagnostics() {
    const out = document.getElementById('diagOutput');
    if (out) out.textContent = 'Running diagnostics...';
    const res = await apiCall('/diagnostics/run', 'POST', {
      societyId: parseInt(document.getElementById('diagSocId').value, 10),
      fyCode: document.getElementById('diagFyCode').value
    });
    if (out) out.textContent = JSON.stringify(res, null, 2);
  }
  async function loadMigrations() {
    const tb = document.querySelector('#migTable tbody');
    if (!tb) return;
    tb.innerHTML = '<tr><td colspan="4">Loading migration history...</td></tr>';
    const res = await apiCall('/migrations/status');
    if (!res.success) {
      tb.innerHTML = `<tr><td colspan="4" style="color:#991b1b;">${esc(res.message || 'Failed to load migrations.')}</td></tr>`;
      return;
    }
    const rows = res.migrations || [];
    tb.innerHTML = rows.length
      ? rows.map(m =>
        `<tr><td>${esc(m.version)}</td><td>${esc(m.name)}</td><td>${esc(m.status)}</td><td>${esc(m.appliedAt)}</td></tr>`).join('')
      : '<tr><td colspan="4">No migrations recorded.</td></tr>';
  }
  async function loadAdvanced() {
    const out = document.getElementById('advOutput');
    if (out) out.textContent = 'Loading advanced SQLite settings...';
    const res = await apiCall('/settings/advanced');
    if (res.success && res.settings) {
      const s = res.settings;
      if (document.getElementById('advTimeout') && s.busyTimeoutMs) document.getElementById('advTimeout').value = s.busyTimeoutMs;
      if (document.getElementById('advJournal') && s.journalMode) document.getElementById('advJournal').value = s.journalMode;
      if (document.getElementById('advSync') && s.synchronousMode) document.getElementById('advSync').value = s.synchronousMode;
    }
    if (out) out.textContent = JSON.stringify(res, null, 2);
  }
  async function saveAdvanced() {
    const res = await apiCall('/settings/advanced', 'POST', {
      busyTimeoutMs: parseInt(document.getElementById('advTimeout').value, 10),
      journalMode: document.getElementById('advJournal').value,
      synchronousMode: document.getElementById('advSync').value
    });
    document.getElementById('advOutput').textContent = JSON.stringify(res, null, 2);
  }

  async function loadModuleRegistry() { return await apiCall('/modules/registry'); }
  async function loadStorageOverview() { return await apiCall('/storage/overview'); }
  async function runMigrationSweep() { return await apiCall('/migrations/sweep', 'POST', {}); }
  async function previewPostgresMigration() { return await apiCall('/migrate/postgres/preview', 'POST', {}); }
  async function checkExternalChanges(societyId, fyCode) {
    const qs = new URLSearchParams();
    if (societyId) qs.set('societyId', societyId);
    if (fyCode) qs.set('fyCode', fyCode);
    return await apiCall(`/changes/check?${qs.toString()}`);
  }
  async function loadImportHistory(societyId, fyCode) { return await apiCall(`/imports/history?societyId=${encodeURIComponent(societyId)}&fyCode=${encodeURIComponent(fyCode || '')}`); }
  async function loadExportHistory(societyId, fyCode) { return await apiCall(`/exports/history?societyId=${encodeURIComponent(societyId)}&fyCode=${encodeURIComponent(fyCode || '')}`); }
  async function loadDocumentHistory(societyId, fyCode) { return await apiCall(`/documents/history?societyId=${encodeURIComponent(societyId)}&fyCode=${encodeURIComponent(fyCode || '')}`); }

  return {
    toggleSidebar, openFolder, onBackupScopeChange, onBackupEncryptionToggle, onRestorePathChange, pickRestorePackage, runSmartBackup, restoreFromHistory,
    pickFolder, pickPackage, loadOverview, loadExplorer, onExplorerSocietyChange, onExplorerFyChange,
    verifySelectedStructure, initMissingSelectedFolders, viewHistory, loadLiveTableSummary,
    verifyLocation, moveLocation, restorePreviousLocation, recoverLocation, openActiveDbFolder,
    createSociety, createFy, switchContext, runFullBackup, loadBackupHistory, verifyBackupPath,
    saveSchedule, analyzeCustomBackup, runCustomBackup, previewRestore, commitRestore,
    validatePortability, verifyZip, exportJson, importJson, loadEncryptionStatus, configureKey, verifyKey,
    loadAuditLogs, verifyAuditChain, loadDbLogs, exportLogsZip, runDiagnostics, loadMigrations, loadAdvanced, saveAdvanced,
    loadModuleRegistry, loadStorageOverview, runMigrationSweep, previewPostgresMigration, checkExternalChanges,
    loadImportHistory, loadExportHistory, loadDocumentHistory
  };
})();
