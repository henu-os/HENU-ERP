const DbManagerUI = (() => {
  let currentRestoreSessionId = null;

  function getAuthHeaders() {
    const token = sessionStorage.getItem('jwtToken') || localStorage.getItem('jwtToken') || sessionStorage.getItem('token') || localStorage.getItem('token') || '';
    const headers = { 'Content-Type': 'application/json' };
    if (token) headers['Authorization'] = `Bearer ${token}`;
    return headers;
  }

  async function apiCall(path, method = 'GET', body = null) {
    const opts = { method, headers: getAuthHeaders() };
    if (body !== null) opts.body = JSON.stringify(body);
    const resp = await fetch(`/api/database-management${path}`, opts);
    return await resp.json();
  }

  function fmtBytes(b) {
    if (!b) return '0 B';
    const units = ['B', 'KB', 'MB', 'GB'];
    let i = 0;
    while (b >= 1024 && i < units.length - 1) { b /= 1024; i++; }
    return `${b.toFixed(1)} ${units[i]}`;
  }

  document.addEventListener('DOMContentLoaded', () => {
    document.querySelectorAll('.db-nav-btn').forEach(btn => {
      btn.addEventListener('click', () => {
        document.querySelectorAll('.db-nav-btn').forEach(b => b.classList.remove('active'));
        document.querySelectorAll('.db-section').forEach(s => s.classList.remove('active'));
        btn.classList.add('active');
        const sec = document.getElementById(`sec-${btn.dataset.sec}`);
        if (sec) sec.classList.add('active');
      });
    });
    loadOverview();
  });

  async function pickFolder(inputId) {
    if (window.jeevikaDesktop && typeof window.jeevikaDesktop.selectFolder === 'function') {
      const res = await window.jeevikaDesktop.selectFolder();
      if (!res.canceled && res.path) document.getElementById(inputId).value = res.path;
    } else {
      alert('Running in browser mode — please enter the folder path manually.');
    }
  }

  async function pickPackage(inputId) {
    if (window.jeevikaDesktop && typeof window.jeevikaDesktop.selectPackageFile === 'function') {
      const res = await window.jeevikaDesktop.selectPackageFile();
      if (!res.canceled && res.path) document.getElementById(inputId).value = res.path;
    } else {
      alert('Running in browser mode — please enter the package path manually.');
    }
  }

  async function loadOverview() {
    const data = await apiCall('/overview');
    const grid = document.getElementById('overviewKpis');
    if (!data.success) { grid.innerHTML = `<div class="badge badge-err">${data.message || 'Error'}</div>`; return; }
    const items = [
      ['Active Root Directory', data.activeRootDirectory],
      ['Total Societies', data.totalSocieties],
      ['Total Financial Years', data.totalFinancialYears],
      ['Active Society / FY', `${data.activeSocietyId ?? '-'} / ${data.activeFYCode ?? '-'}`],
      ['Database Engine', data.databaseEngine],
      ['Schema Version', `v${data.schemaVersion}`],
      ['Total DB Storage', fmtBytes(data.totalDatabaseStorageBytes)],
      ['Attachment Storage', fmtBytes(data.attachmentStorageBytes)],
      ['Backup Storage', fmtBytes(data.backupStorageBytes)],
      ['Available Disk Space', fmtBytes(data.availableDiskSpaceBytes)],
      ['Backup Count', data.backupCount ?? 0],
      ['Last Successful Backup', data.lastSuccessfulBackup || 'None'],
      ['Last Integrity Check', data.lastIntegrityCheck],
      ['Migration Status', data.migrationStatus || 'UP_TO_DATE'],
      ['Encryption Status', data.encryptionStatus],
      ['Database Health', data.databaseHealth]
    ];
    grid.innerHTML = items.map(([k, v]) => `<div class="kpi"><label>${k}</label><div class="val">${v}</div></div>`).join('');
    document.getElementById('storageOutput').textContent = JSON.stringify(data, null, 2);
  }

  async function loadExplorer() {
    const data = await apiCall('/explorer');
    const c = document.getElementById('explorerContainer');
    if (!data.success) { c.innerHTML = data.message; return; }
    c.innerHTML = (data.societies || []).map(s => `
      <div class="card">
        <strong>${s.societyCode} — ${s.societyName}</strong> (DB: ${fmtBytes(s.societyDbSizeBytes)})
        <ul>${(s.financialYears || []).map(fy => `
          <li><strong>${fy.fyCode}</strong> (${fy.fyLabel}) — ${fmtBytes(fy.dbSizeBytes)}
            <ul>${(fy.modules || []).map(m => `<li>${m.module}: ${m.submodules.join(', ')}</li>`).join('')}</ul>
          </li>`).join('')}
        </ul>
      </div>`).join('') || '<p>No societies registered yet.</p>';
  }

  async function verifyLocation() {
    const res = await apiCall('/location/verify', 'POST', { path: document.getElementById('locPathInput').value });
    document.getElementById('locationOutput').textContent = JSON.stringify(res, null, 2);
  }
  async function moveLocation() {
    const res = await apiCall('/location/move', 'POST', { path: document.getElementById('locPathInput').value });
    document.getElementById('locationOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
  }
  async function recoverLocation() {
    const res = await apiCall('/location/recover', 'POST', { path: document.getElementById('locPathInput').value });
    document.getElementById('locationOutput').textContent = JSON.stringify(res, null, 2);
    loadOverview();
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

  async function runFullBackup() {
    await apiCall('/backup/create', 'POST', { type: 0, scheduleMode: 0 });
    loadBackupHistory();
    loadOverview();
  }

  async function loadBackupHistory() {
    const data = await apiCall('/backup/history');
    const tb = document.querySelector('#backupHistoryTable tbody');
    tb.innerHTML = (data.history || []).map(h => `
      <tr><td>${h.backupUid.slice(0, 8)}</td><td>${h.scope}</td><td>${h.backupType}</td><td>${fmtBytes(h.sizeBytes)}</td><td>${h.createdAtUtc}</td>
      <td><button class="btn btn-secondary" onclick="DbManagerUI.verifyBackupPath('${h.zipPath.replace(/\\/g, '\\\\')}')">Verify</button></td></tr>`).join('');
  }

  async function verifyBackupPath(p) {
    const res = await apiCall('/backup/verify', 'POST', { path: p });
    alert(res.isValid ? 'Backup ZIP SHA-256 verified!' : `Verification failed: ${res.error}`);
  }

  async function saveSchedule() {
    const modeMap = { Daily: 1, Weekly: 2, Monthly: 3, OnAppClose: 4 };
    await apiCall('/backup/schedule', 'POST', {
      mode: modeMap[document.getElementById('bkpSchedule').value] || 1,
      retentionCount: parseInt(document.getElementById('bkpRetention').value, 10),
      encryptBackups: false,
      isEnabled: true
    });
    alert('Backup schedule saved.');
  }

  function buildCustomRequest() {
    const split = (id) => document.getElementById(id).value.split(',').map(s => s.trim()).filter(Boolean);
    return {
      type: document.getElementById('custBkpType').selectedIndex + 1,
      societyIds: split('custSocIds').map(Number),
      financialYearCodes: split('custFyCodes'),
      submodules: split('custSubmodules'),
      encryptWithPassphrase: document.getElementById('custPassphrase').value || null,
      autoIncludeRequiredDependencies: true
    };
  }

  async function analyzeCustomBackup() {
    const res = await apiCall('/backup/analyze', 'POST', buildCustomRequest());
    document.getElementById('customBkpOutput').textContent = JSON.stringify(res, null, 2);
  }
  async function runCustomBackup() {
    const res = await apiCall('/backup/create', 'POST', buildCustomRequest());
    document.getElementById('customBkpOutput').textContent = JSON.stringify(res, null, 2);
    loadBackupHistory();
  }

  async function previewRestore() {
    const res = await apiCall('/restore/preview', 'POST', {
      packagePath: document.getElementById('rstPkgPath').value,
      scope: document.getElementById('rstScope').selectedIndex,
      passphrase: document.getElementById('rstPassphrase').value || null
    });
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
    const pkg = JSON.parse(document.getElementById('jsonPayload').value);
    const res = await apiCall('/json/import', 'POST', {
      societyId: parseInt(document.getElementById('jsonSocId').value, 10),
      fyCode: document.getElementById('jsonFyCode').value,
      package: pkg,
      policy: document.getElementById('jsonPolicy').selectedIndex
    });
    document.getElementById('jsonOutput').textContent = JSON.stringify(res, null, 2);
  }

  async function loadEncryptionStatus() {
    document.getElementById('encOutput').textContent = JSON.stringify(await apiCall('/security/encryption-status'), null, 2);
  }
  async function configureKey() {
    document.getElementById('encOutput').textContent = JSON.stringify(await apiCall('/security/configure-key', 'POST', { passphrase: document.getElementById('encPass').value }), null, 2);
  }
  async function verifyKey() {
    document.getElementById('encOutput').textContent = JSON.stringify(await apiCall('/security/verify-key', 'POST', { passphrase: document.getElementById('encPass').value }), null, 2);
  }

  async function loadAuditLogs() {
    const res = await apiCall('/audit-logs');
    document.querySelector('#auditTable tbody').innerHTML = (res.logs || []).map(l =>
      `<tr><td>${l.auditId}</td><td>${l.userName}</td><td>${l.societyId ?? '-'}</td><td>${l.fyCode ?? '-'}</td><td>${l.action}</td><td>${l.entityType}</td><td>${l.createdAtUtc}</td></tr>`).join('');
  }
  async function verifyAuditChain() {
    const res = await apiCall('/audit-logs/verify', 'POST', {});
    document.getElementById('auditChainBanner').innerHTML = res.isValid
      ? `<span class="badge badge-ok">Audit Chain Verified (${res.totalEntries} entries)</span>`
      : `<span class="badge badge-err">Tampering Detected: ${res.tamperDetails}</span>`;
  }

  async function loadDbLogs() {
    document.getElementById('dbLogsOutput').textContent = JSON.stringify(await apiCall('/logs/list'), null, 2);
  }
  async function exportLogsZip() {
    document.getElementById('dbLogsOutput').textContent = JSON.stringify(await apiCall('/logs/export-zip', 'POST', { path: '' }), null, 2);
  }
  async function runDiagnostics() {
    const res = await apiCall('/diagnostics/run', 'POST', {
      societyId: parseInt(document.getElementById('diagSocId').value, 10),
      fyCode: document.getElementById('diagFyCode').value
    });
    document.getElementById('diagOutput').textContent = JSON.stringify(res, null, 2);
  }
  async function loadMigrations() {
    const res = await apiCall('/migrations/status');
    document.querySelector('#migTable tbody').innerHTML = (res.migrations || []).map(m =>
      `<tr><td>${m.version}</td><td>${m.name}</td><td>${m.status}</td><td>${m.appliedAt}</td></tr>`).join('');
  }
  async function saveAdvanced() {
    const res = await apiCall('/settings/advanced', 'POST', {
      busyTimeoutMs: parseInt(document.getElementById('advTimeout').value, 10),
      journalMode: document.getElementById('advJournal').value,
      synchronousMode: document.getElementById('advSync').value
    });
    document.getElementById('advOutput').textContent = JSON.stringify(res, null, 2);
  }

  return {
    pickFolder, pickPackage, loadOverview, loadExplorer, verifyLocation, moveLocation, recoverLocation,
    createSociety, createFy, switchContext, runFullBackup, loadBackupHistory, verifyBackupPath,
    saveSchedule, analyzeCustomBackup, runCustomBackup, previewRestore, commitRestore,
    validatePortability, verifyZip, exportJson, importJson, loadEncryptionStatus, configureKey, verifyKey,
    loadAuditLogs, verifyAuditChain, loadDbLogs, exportLogsZip, runDiagnostics, loadMigrations, saveAdvanced
  };
})();
