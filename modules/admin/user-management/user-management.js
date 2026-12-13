const UserMgmt = (() => {
  let users = [];
  let roles = [];
  let toastTimer = null;

  function esc(val) {
    return String(val ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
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
          status: resp.status,
          message: data.message || (resp.status === 401 ? 'Session expired — please log in again.' : resp.status === 403 ? 'Admin permission required.' : `HTTP ${resp.status}: ${resp.statusText}`)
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
    const tbody = document.getElementById('mainTableBody');
    if (tbody) tbody.innerHTML = '<tr><td colspan="7" class="td-center" style="padding:28px;color:#64748b;">Loading users...</td></tr>';

    const [uRes, rRes] = await Promise.all([req('/users'), req('/roles')]);
    if (rRes.success) {
      roles = rRes.roles || [];
      populateRoleDropdown();
    }
    if (!uRes.success) {
      if (tbody) tbody.innerHTML = `<tr><td colspan="7" class="td-center" style="padding:28px;color:#b91c1c;font-weight:600;">${esc(uRes.message)}</td></tr>`;
      toast(uRes.message || 'Failed to load users.', 'error');
      return;
    }

    users = uRes.users || [];
    updateKpis();
    renderTable();
  }

  function populateRoleDropdown() {
    const sel = document.getElementById('umRole');
    if (!sel) return;
    if (roles.length === 0) {
      sel.innerHTML = '<option value="ADMIN" data-rid="">Administrator</option><option value="ACCOUNTANT" data-rid="">Accountant</option><option value="OPERATOR" data-rid="">Operator</option><option value="VIEWER" data-rid="">Viewer</option>';
      return;
    }
    sel.innerHTML = roles.map(r => `<option value="${esc(r.roleCode)}" data-rid="${esc(r.roleId)}">${esc(r.roleName)} (${esc(r.roleCode)})</option>`).join('');
  }

  function updateKpis() {
    const active = users.filter(u => u.isActive).length;
    const admins = users.filter(u => String(u.userType || '').toUpperCase() === 'ADMIN' || String(u.role || '').toUpperCase() === 'ADMIN').length;
    document.getElementById('kpiTotalUsers').textContent = String(users.length);
    document.getElementById('kpiActiveUsers').textContent = String(active);
    document.getElementById('kpiAdminUsers').textContent = String(admins);
    document.getElementById('kpiDisabledUsers').textContent = String(users.length - active);
    document.getElementById('recordCount').textContent = `Total: ${users.length}`;
  }

  function renderTable() {
    const tbody = document.getElementById('mainTableBody');
    if (!tbody) return;
    if (users.length === 0) {
      tbody.innerHTML = '<tr><td colspan="7" class="td-center" style="padding:28px;color:#64748b;">No user accounts found. Click <strong>Add User</strong> to create one.</td></tr>';
      return;
    }

    tbody.innerHTML = users.map(u => {
      const roleLabel = u.roleName || u.role || 'StandardUser';
      const statusBadge = u.isActive
        ? '<span class="adm-badge adm-ok">ACTIVE</span>'
        : '<span class="adm-badge adm-off">DISABLED</span>';
      const safeName = esc(u.userName).replace(/'/g, "\\'");
      return `<tr>
        <td class="td-center">${esc(u.userId)}</td>
        <td><strong>${esc(u.userName)}</strong></td>
        <td><span class="adm-badge adm-role">${esc(roleLabel)}</span></td>
        <td class="td-center">${esc(u.userType)}</td>
        <td class="td-center">${statusBadge}</td>
        <td style="font-size:12px;color:#475569;">${esc(fmtDate(u.updatedAt || u.createdAt))}</td>
        <td class="td-center">
          <div class="adm-actions">
            <button class="adm-btn adm-btn-secondary adm-btn-sm" onclick="UserMgmt.openEditModal(${u.userId})"><i class="bi bi-pencil"></i> Edit</button>
            <button class="adm-btn adm-btn-secondary adm-btn-sm" onclick="UserMgmt.openResetPassword(${u.userId})"><i class="bi bi-key"></i> Password</button>
            <button class="adm-btn adm-btn-danger adm-btn-sm" title="Delete User" onclick="UserMgmt.deleteUser(${u.userId}, '${safeName}')"><i class="bi bi-trash"></i></button>
          </div>
        </td>
      </tr>`;
    }).join('');
    filterTable();
  }

  function filterTable() {
    const q = (document.getElementById('searchInput')?.value || '').toLowerCase().trim();
    const rows = document.querySelectorAll('#mainTableBody tr');
    let visible = 0;
    rows.forEach(tr => {
      const match = !q || tr.innerText.toLowerCase().includes(q);
      tr.style.display = match ? '' : 'none';
      if (match) visible++;
    });
    const rc = document.getElementById('recordCount');
    if (rc) rc.textContent = q ? `Showing: ${visible} / ${users.length}` : `Total: ${users.length}`;
  }

  function openCreateModal() {
    document.getElementById('userModalTitle').innerHTML = '<i class="bi bi-person-plus-fill" style="color:#1565C0;"></i> Add New User';
    document.getElementById('umUserId').value = '';
    const un = document.getElementById('umUserName');
    un.value = '';
    un.disabled = false;
    document.getElementById('umPassword').value = '';
    document.getElementById('umPasswordRow').style.display = 'block';
    document.getElementById('umActive').checked = true;
    populateRoleDropdown();
    document.getElementById('userModal').classList.add('open');
    un.focus();
  }

  function openEditModal(userId) {
    const u = users.find(x => x.userId === userId);
    if (!u) return;
    document.getElementById('userModalTitle').innerHTML = `<i class="bi bi-pencil-square" style="color:#1565C0;"></i> Edit User: ${esc(u.userName)}`;
    document.getElementById('umUserId').value = String(u.userId);
    const un = document.getElementById('umUserName');
    un.value = u.userName;
    un.disabled = true;
    document.getElementById('umPasswordRow').style.display = 'none';
    document.getElementById('umActive').checked = !!u.isActive;
    populateRoleDropdown();
    const sel = document.getElementById('umRole');
    if (sel) {
      const opt = Array.from(sel.options).find(o => o.value.toUpperCase() === String(u.role || '').toUpperCase() || String(o.dataset.rid) === String(u.roleId || ''));
      if (opt) sel.value = opt.value;
    }
    document.getElementById('userModal').classList.add('open');
  }

  async function saveUser() {
    const userId = document.getElementById('umUserId').value.trim();
    const userName = document.getElementById('umUserName').value.trim();
    const password = document.getElementById('umPassword').value;
    const roleSel = document.getElementById('umRole');
    const role = roleSel.value;
    const ridRaw = roleSel.options[roleSel.selectedIndex]?.dataset?.rid || '';
    const roleId = ridRaw ? parseInt(ridRaw, 10) : null;
    const isActive = !!document.getElementById('umActive').checked;

    let res;
    if (!userId) {
      if (!userName) { toast('Username is required.', 'error'); return; }
      if (!password || password.trim().length < 6) { toast('Password must be at least 6 characters.', 'error'); return; }
      res = await req('/users', 'POST', { userName, password, role, roleId, isActive });
    } else {
      res = await req(`/users/${userId}`, 'PUT', { role, roleId, isActive });
    }

    if (!res.success) { toast(res.message || 'Unable to save user.', 'error'); return; }
    toast(res.message || 'User saved.', 'success');
    closeModals();
    refresh();
  }

  function openResetPassword(userId) {
    const u = users.find(x => x.userId === userId);
    if (!u) return;
    document.getElementById('pwUserId').value = String(u.userId);
    document.getElementById('pwUserName').textContent = u.userName;
    document.getElementById('pwNew').value = '';
    document.getElementById('pwConfirm').value = '';
    document.getElementById('pwModal').classList.add('open');
    document.getElementById('pwNew').focus();
  }

  async function savePasswordReset() {
    const userId = document.getElementById('pwUserId').value;
    const p1 = document.getElementById('pwNew').value;
    const p2 = document.getElementById('pwConfirm').value;
    if (!p1 || p1.trim().length < 6) { toast('New password must be at least 6 characters.', 'error'); return; }
    if (p1 !== p2) { toast('Passwords do not match.', 'error'); return; }

    const res = await req(`/users/${userId}/reset-password`, 'POST', { newPassword: p1 });
    if (!res.success) { toast(res.message || 'Password reset failed.', 'error'); return; }
    toast(res.message || 'Password reset successfully.', 'success');
    closeModals();
    refresh();
  }

  async function deleteUser(userId, userName) {
    if (!confirm(`Disable and delete user "${userName}"? Audit history will be preserved.`)) return;
    const res = await req(`/users/${userId}`, 'DELETE');
    if (!res.success) { toast(res.message || 'Unable to delete user.', 'error'); return; }
    toast(res.message || 'User removed.', 'success');
    refresh();
  }

  function closeModals() {
    document.getElementById('userModal')?.classList.remove('open');
    document.getElementById('pwModal')?.classList.remove('open');
  }

  document.addEventListener('DOMContentLoaded', refresh);

  return { refresh, filterTable, openCreateModal, openEditModal, saveUser, openResetPassword, savePasswordReset, deleteUser, closeModals };
})();
