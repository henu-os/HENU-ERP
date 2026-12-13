const EasyDataUI = (() => {
  let explorerTree = [];
  let initialized = false;
  let currentTableMeta = null;
  let currentColumns = [];
  let currentRows = [];
  let sortColumn = '';
  let sortDir = 'ASC';
  let page = 1;
  let pageSize = 50;
  let totalRows = 0;
  let pendingEdits = new Map(); // pkValue -> { colName: newValue }
  let activeEditCell = null;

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
      const text = await resp.text();
      let data = {};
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

  function setBanner(kind, message) {
    const el = document.getElementById('edmBanner');
    if (!el) return;
    el.className = 'edm-banner ' + (kind === 'rw' ? 'edm-banner-rw' : kind === 'err' ? 'edm-banner-err' : 'edm-banner-ro');
    el.innerHTML = `<span>${esc(message)}</span>`;
  }

  function updateDirtyUI() {
    let cellCount = 0;
    pendingEdits.forEach(fields => { cellCount += Object.keys(fields).length; });
    const badge = document.getElementById('edmUnsavedBadge');
    const saveBtn = document.getElementById('edmSaveBtn');
    const cancelBtn = document.getElementById('edmCancelBtn');
    if (badge) {
      badge.style.display = cellCount > 0 ? 'inline-block' : 'none';
      badge.textContent = `${cellCount} unsaved cell${cellCount === 1 ? '' : 's'}`;
    }
    if (saveBtn) saveBtn.disabled = cellCount === 0;
    if (cancelBtn) cancelBtn.disabled = cellCount === 0;
  }

  function confirmDiscardIfDirty() {
    if (pendingEdits.size === 0) return true;
    return confirm('You have unsaved changes in Easy Data Management. Discard them and continue?');
  }

  function getSelectedContext() {
    const tier = (document.getElementById('edmTierSelect')?.value || 'FY').toUpperCase();
    const socRaw = document.getElementById('edmSocSelect')?.value;
    const societyId = tier === 'SYSTEM' ? null : (socRaw ? parseInt(socRaw, 10) : null);
    const fyCode = tier === 'FY' ? (document.getElementById('edmFySelect')?.value || null) : null;
    return { tier, societyId, fyCode };
  }

  function toggleContextSelectors() {
    const tier = (document.getElementById('edmTierSelect')?.value || 'FY').toUpperCase();
    const socGroup = document.getElementById('edmSocGroup');
    const fyGroup = document.getElementById('edmFyGroup');
    if (socGroup) socGroup.style.display = tier === 'SYSTEM' ? 'none' : 'flex';
    if (fyGroup) fyGroup.style.display = tier === 'FY' ? 'flex' : 'none';
  }

  async function init() {
    if (initialized) return;
    initialized = true;
    toggleContextSelectors();
    await loadSocieties();
    await loadTables();
  }

  async function loadSocieties() {
    const socSel = document.getElementById('edmSocSelect');
    if (!socSel) return;
    const res = await apiCall('/explorer');
    if (!res.success) {
      socSel.innerHTML = '<option value="">Failed to load societies</option>';
      setBanner('err', res.message || 'Unable to load societies from /explorer.');
      return;
    }
    explorerTree = Array.isArray(res.societies) ? res.societies
      : (Array.isArray(res.Societies) ? res.Societies
      : (Array.isArray(res.tree) ? res.tree : []));
    if (explorerTree.length === 0) {
      socSel.innerHTML = '<option value="">No registered societies</option>';
      populateFys();
      return;
    }
    socSel.innerHTML = explorerTree.map(s => {
      const id = s.societyId ?? s.SocietyId;
      const code = s.societyCode ?? s.SocietyCode ?? '';
      const name = s.societyName ?? s.SocietyName ?? '';
      return `<option value="${esc(id)}">${esc(name)} (${esc(code)})</option>`;
    }).join('');
    populateFys();
  }

  function populateFys() {
    const fySel = document.getElementById('edmFySelect');
    const socId = parseInt(document.getElementById('edmSocSelect')?.value || '0', 10);
    if (!fySel) return;
    const soc = explorerTree.find(s => (s.societyId ?? s.SocietyId) === socId);
    const fys = soc ? (soc.financialYears ?? soc.FinancialYears ?? []) : [];
    if (fys.length === 0) {
      fySel.innerHTML = '<option value="">No financial years</option>';
      return;
    }
    fySel.innerHTML = fys.map(f => {
      const code = f.fyCode ?? f.FYCode ?? '';
      const label = f.fyLabel ?? f.FYLabel ?? code;
      const active = (f.isActive ?? f.IsActive) ? ' [ACTIVE]' : '';
      return `<option value="${esc(code)}">${esc(label)}${active}</option>`;
    }).join('');
  }

  async function loadTables() {
    const tblSel = document.getElementById('edmTableSelect');
    if (!tblSel) return;
    const { tier, societyId, fyCode } = getSelectedContext();
    if (tier !== 'SYSTEM' && !societyId) {
      tblSel.innerHTML = '<option value="">Select a society first</option>';
      renderEmptyGrid('Select a society to list tables.');
      return;
    }
    if (tier === 'FY' && !fyCode) {
      tblSel.innerHTML = '<option value="">Select a financial year first</option>';
      renderEmptyGrid('Select a financial year to list tables.');
      return;
    }

    const params = new URLSearchParams({ tier });
    if (societyId) params.set('societyId', String(societyId));
    if (fyCode) params.set('fyCode', fyCode);

    tblSel.innerHTML = '<option value="">Loading tables...</option>';
    const res = await apiCall(`/easy-data/tables?${params.toString()}`);
    if (!res.success) {
      tblSel.innerHTML = '<option value="">Error loading tables</option>';
      setBanner('err', res.message || 'Failed to load tables.');
      renderEmptyGrid(res.message || 'Failed to load tables.');
      return;
    }

    const tables = Array.isArray(res.tables) ? res.tables : [];
    if (tables.length === 0) {
      tblSel.innerHTML = '<option value="">No tables found</option>';
      renderEmptyGrid('No tables found in this database tier.');
      return;
    }

    tblSel.innerHTML = '<option value="">-- Select a table --</option>' + tables.map(t => {
      const name = t.tableName ?? t.TableName ?? '';
      const cnt = t.rowCount ?? t.RowCount ?? 0;
      const ed = (t.isEditable ?? t.IsEditable) ? 'EDITABLE' : 'READ-ONLY';
      return `<option value="${esc(name)}">${esc(name)} (${cnt} rows — ${ed})</option>`;
    }).join('');
    setBanner('ro', `Loaded ${tables.length} tables from ${tier}. Choose a table to view records.`);
    renderEmptyGrid('Choose a table above to load data.');
  }

  async function queryGrid() {
    const tableName = document.getElementById('edmTableSelect')?.value || '';
    if (!tableName) {
      currentTableMeta = null;
      renderEmptyGrid('Choose a table above to load data.');
      return;
    }

    const { tier, societyId, fyCode } = getSelectedContext();
    const search = document.getElementById('edmSearchInput')?.value || '';
    setBanner('ro', `Loading ${tableName}...`);

    const res = await apiCall('/easy-data/query', 'POST', {
      tier,
      societyId,
      fyCode,
      tableName,
      search,
      sortColumn: sortColumn || null,
      sortDir,
      page,
      pageSize
    });

    if (!res.success) {
      setBanner('err', res.message || 'Query failed.');
      renderEmptyGrid(res.message || 'Query failed.');
      return;
    }

    currentTableMeta = {
      tier: res.tier,
      tableName: res.tableName,
      primaryKeyColumn: res.primaryKeyColumn || '',
      isEditable: !!res.isEditable,
      protectionReason: res.protectionReason || ''
    };
    currentColumns = Array.isArray(res.columns) ? res.columns : [];
    currentRows = Array.isArray(res.rows) ? res.rows : [];
    totalRows = Number(res.totalRows || 0);
    page = Number(res.page || 1);
    pageSize = Number(res.pageSize || 50);

    const badge = document.getElementById('edmModeBadge');
    if (badge) {
      badge.textContent = currentTableMeta.isEditable ? 'EDITABLE' : 'READ-ONLY';
      badge.className = 'badge ' + (currentTableMeta.isEditable ? 'badge-ok' : 'badge-warn');
    }

    if (currentTableMeta.isEditable) {
      setBanner('rw', `EDITABLE: ${currentTableMeta.tableName} — double-click any editable cell to modify. Press Enter to stage or Escape to cancel, then click Save Changes.`);
    } else {
      setBanner('ro', `READ-ONLY: ${currentTableMeta.tableName} — ${currentTableMeta.protectionReason || 'Protected table.'}`);
    }

    const refreshed = document.getElementById('edmRefreshedAt');
    if (refreshed && res.refreshedAtUtc) {
      const dt = new Date(res.refreshedAtUtc);
      refreshed.textContent = `Updated: ${dt.toLocaleTimeString()}`;
    }

    renderGrid();
    updatePager();
    updateDirtyUI();
  }

  function renderEmptyGrid(msg) {
    const tbl = document.getElementById('edmGridTable');
    if (!tbl) return;
    tbl.innerHTML = `<thead><tr><th class="edm-rownum-hdr">#</th><th>Easy Data Grid</th></tr></thead><tbody><tr><td class="edm-rownum">-</td><td style="color:#64748b;padding:18px;">${esc(msg)}</td></tr></tbody>`;
    const pageInfo = document.getElementById('edmPageInfo');
    if (pageInfo) pageInfo.textContent = 'Rows: 0';
    const refreshed = document.getElementById('edmRefreshedAt');
    if (refreshed) refreshed.textContent = '';
    const prev = document.getElementById('edmPrevBtn');
    const next = document.getElementById('edmNextBtn');
    if (prev) prev.disabled = true;
    if (next) next.disabled = true;
  }

  function renderGrid() {
    const tbl = document.getElementById('edmGridTable');
    if (!tbl) return;

    const pkCol = currentTableMeta?.primaryKeyColumn || '';
    const theadCols = currentColumns.map(c => {
      const name = c.name ?? c.Name;
      const isPk = c.isPrimaryKey ?? c.IsPrimaryKey;
      const isRed = c.isRedacted ?? c.IsRedacted;
      const arrow = sortColumn.toLowerCase() === name.toLowerCase() ? (sortDir === 'ASC' ? ' ▲' : ' ▼') : '';
      const pkTag = isPk ? ' 🔑' : '';
      const clickAttr = isRed ? '' : `onclick="EasyDataUI.toggleSort('${esc(name).replace(/'/g, "\\'")}')"`;
      return `<th ${clickAttr} title="${esc(c.type ?? c.Type ?? '')}">${esc(name)}${pkTag}${arrow}</th>`;
    }).join('');

    const offset = (page - 1) * pageSize;
    let tbody = '';
    if (currentRows.length === 0) {
      tbody = `<tr><td class="edm-rownum">-</td><td colspan="${Math.max(1, currentColumns.length)}" style="color:#64748b;padding:18px;">No matching rows found.</td></tr>`;
    } else {
      tbody = currentRows.map((row, rIdx) => {
        const pkVal = pkCol ? String(getFieldCI(row, pkCol) ?? '') : '';
        const stagedRow = pkVal ? pendingEdits.get(pkVal) : null;

        const tds = currentColumns.map(c => {
          const name = c.name ?? c.Name;
          const isRed = c.isRedacted ?? c.IsRedacted;
          const isEd = c.isEditable ?? c.IsEditable;
          let val = getFieldCI(row, name);
          let isDirty = false;
          if (stagedRow && Object.prototype.hasOwnProperty.call(stagedRow, name)) {
            val = stagedRow[name];
            isDirty = true;
          }

          const classes = [];
          if (isRed) classes.push('edm-redacted');
          else if (val === null || val === undefined) classes.push('edm-null');
          if (isEd) classes.push('edm-editable');
          if (isDirty) classes.push('edm-dirty');

          const display = isRed ? '[REDACTED]' : (val === null || val === undefined ? 'NULL' : String(val));
          const dblAttr = isEd ? `ondblclick="EasyDataUI.startEditCell(this, ${rIdx}, '${esc(name).replace(/'/g, "\\'")}')"` : '';
          return `<td class="${classes.join(' ')}" title="${esc(display)}" ${dblAttr}>${esc(display)}</td>`;
        }).join('');

        return `<tr><td class="edm-rownum">${offset + rIdx + 1}</td>${tds}</tr>`;
      }).join('');
    }

    tbl.innerHTML = `<thead><tr><th class="edm-rownum-hdr">#</th>${theadCols}</tr></thead><tbody>${tbody}</tbody>`;
  }

  function getFieldCI(obj, name) {
    if (!obj) return undefined;
    if (Object.prototype.hasOwnProperty.call(obj, name)) return obj[name];
    const lower = name.toLowerCase();
    for (const k of Object.keys(obj)) {
      if (k.toLowerCase() === lower) return obj[k];
    }
    return undefined;
  }

  function startEditCell(td, rowIndex, colName) {
    if (!currentTableMeta?.isEditable) return;
    if (activeEditCell) return;

    const row = currentRows[rowIndex];
    const pkCol = currentTableMeta.primaryKeyColumn;
    const pkVal = pkCol ? String(getFieldCI(row, pkCol) ?? '') : '';
    if (!pkVal) return;

    const staged = pendingEdits.get(pkVal);
    const origVal = getFieldCI(row, colName);
    const currentVal = staged && Object.prototype.hasOwnProperty.call(staged, colName) ? staged[colName] : origVal;

    const input = document.createElement('input');
    input.type = 'text';
    input.className = 'edm-cell-input';
    input.value = (currentVal === null || currentVal === undefined) ? '' : String(currentVal);
    activeEditCell = { td, input };

    td.innerHTML = '';
    td.appendChild(input);
    input.focus();
    input.select();

    const commit = () => {
      if (!activeEditCell) return;
      const newVal = input.value;
      activeEditCell = null;
      const origStr = (origVal === null || origVal === undefined) ? '' : String(origVal);

      if (newVal === origStr) {
        if (pendingEdits.has(pkVal)) {
          delete pendingEdits.get(pkVal)[colName];
          if (Object.keys(pendingEdits.get(pkVal)).length === 0) pendingEdits.delete(pkVal);
        }
      } else {
        if (!pendingEdits.has(pkVal)) pendingEdits.set(pkVal, {});
        pendingEdits.get(pkVal)[colName] = newVal;
      }
      renderGrid();
      updateDirtyUI();
    };

    const cancel = () => {
      if (!activeEditCell) return;
      activeEditCell = null;
      renderGrid();
    };

    input.addEventListener('keydown', e => {
      if (e.key === 'Enter') { e.preventDefault(); commit(); }
      else if (e.key === 'Escape') { e.preventDefault(); cancel(); }
    });
    input.addEventListener('blur', commit);
  }

  function updatePager() {
    const start = totalRows === 0 ? 0 : (page - 1) * pageSize + 1;
    const end = Math.min(totalRows, page * pageSize);
    const totalPages = Math.max(1, Math.ceil(totalRows / pageSize));
    const info = document.getElementById('edmPageInfo');
    if (info) info.textContent = `Showing ${start}–${end} of ${totalRows} rows (Page ${page} / ${totalPages})`;
    const prev = document.getElementById('edmPrevBtn');
    const next = document.getElementById('edmNextBtn');
    if (prev) prev.disabled = page <= 1;
    if (next) next.disabled = page >= totalPages;
  }

  async function saveChanges() {
    if (!currentTableMeta?.isEditable || pendingEdits.size === 0) return;
    const changes = [];
    pendingEdits.forEach((updatedFields, primaryKeyValue) => {
      changes.push({ primaryKeyValue, updatedFields });
    });

    const { tier, societyId, fyCode } = getSelectedContext();
    if (!confirm(`Save ${changes.length} modified row(s) to ${currentTableMeta.tableName}? This runs inside a single SQLite transaction.`)) return;

    setBanner('ro', `Saving ${changes.length} row(s) to ${currentTableMeta.tableName}...`);
    const res = await apiCall('/easy-data/save', 'POST', {
      tier,
      societyId,
      fyCode,
      tableName: currentTableMeta.tableName,
      changes
    });

    if (!res.success) {
      setBanner('err', res.message || 'Save failed and was rolled back.');
      return;
    }

    pendingEdits.clear();
    updateDirtyUI();
    await queryGrid();
    setBanner('rw', res.message || `Saved ${res.updatedRows} row(s) successfully.`);
  }

  function discardChanges() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear();
    updateDirtyUI();
    renderGrid();
  }

  async function exportExcel() {
    if (!currentTableMeta) {
      setBanner('err', 'Select and load a table before exporting.');
      return;
    }
    const { societyId, fyCode } = getSelectedContext();
    const res = await apiCall('/exports/execute', 'POST', {
      societyId: societyId || 0,
      fyCode: fyCode || null,
      module: 'EasyDataManagement',
      submodule: currentTableMeta.tableName,
      format: 'xlsx',
      records: currentRows
    });
    if (!res.success) {
      setBanner('err', res.message || 'Export failed.');
      return;
    }
    setBanner('rw', `Exported current page (${currentRows.length} rows) to Excel: ${res.fileName || res.relativePath || 'archived'}`);
  }

  function onTierChange() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    toggleContextSelectors();
    page = 1; sortColumn = ''; sortDir = 'ASC';
    loadTables();
  }

  function onSocietyChange() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    populateFys();
    page = 1; sortColumn = ''; sortDir = 'ASC';
    loadTables();
  }

  function onFyChange() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    page = 1; sortColumn = ''; sortDir = 'ASC';
    loadTables();
  }

  function onTableChange() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    page = 1; sortColumn = ''; sortDir = 'ASC';
    queryGrid();
  }

  function toggleSort(colName) {
    if (sortColumn.toLowerCase() === colName.toLowerCase()) {
      sortDir = sortDir === 'ASC' ? 'DESC' : 'ASC';
    } else {
      sortColumn = colName;
      sortDir = 'ASC';
    }
    page = 1;
    queryGrid();
  }

  function applySearch() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    page = 1;
    queryGrid();
  }

  function clearSearch() {
    const inp = document.getElementById('edmSearchInput');
    if (inp) inp.value = '';
    applySearch();
  }

  function onPageSizeChange() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    pageSize = parseInt(document.getElementById('edmPageSizeSelect')?.value || '50', 10);
    page = 1;
    queryGrid();
  }

  function prevPage() {
    if (page <= 1 || !confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    page--;
    queryGrid();
  }

  function nextPage() {
    const totalPages = Math.max(1, Math.ceil(totalRows / pageSize));
    if (page >= totalPages || !confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    page++;
    queryGrid();
  }

  function refreshGrid() {
    if (!confirmDiscardIfDirty()) return;
    pendingEdits.clear(); updateDirtyUI();
    queryGrid();
  }

  document.addEventListener('DOMContentLoaded', () => {
    const btn = document.querySelector('.db-nav-btn[data-sec="easy-data"]');
    if (btn) btn.addEventListener('click', init);
  });

  window.addEventListener('beforeunload', e => {
    if (pendingEdits.size > 0) {
      e.preventDefault();
      e.returnValue = '';
    }
  });

  return {
    init,
    onTierChange,
    onSocietyChange,
    onFyChange,
    onTableChange,
    toggleSort,
    applySearch,
    clearSearch,
    onPageSizeChange,
    prevPage,
    nextPage,
    refreshGrid,
    startEditCell,
    saveChanges,
    discardChanges,
    exportExcel
  };
})();
