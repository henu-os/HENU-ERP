const RolePerms = (() => {
  let roles = [];
  let selectedRole = null;
  let permissions = [];
  let toastTimer = null;

  function esc(val) {
    return String(val ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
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
    const box = document.getElementById('rolesList');
    if (box) box.innerHTML = '<div style="padding:14px;color:#64748b;font-size:12.5px;">Loading roles...</div>';

    const res = await req('/roles');
    if (!res.success) {
      if (box) box.innerHTML = `<div style="padding:14px;color:#b91c1c;font-weight:600;font-size:12.5px;">${esc(res.message)}</div>`;
      toast(res.message || 'Failed to load roles.', 'error');
      return;
    }
    roles = res.roles || [];
    document.getElementById('roleCount').textContent = String(roles.length);
    renderRoles();

    if (roles.length > 0) {
      const keep = selectedRole ? roles.find(r => r.roleId === selectedRole.roleId) : null;
      selectRole((keep || roles[0]).roleId);
    }
  }

  function renderRoles() {
    const box = document.getElementById('rolesList');
    if (!box) return;
    if (roles.length === 0) {
      box.innerHTML = '<div style="padding:14px;color:#64748b;font-size:12.5px;">No roles found.</div>';
      return;
    }
    box.innerHTML = roles.map(r => {
      const active = selectedRole && selectedRole.roleId === r.roleId ? 'active' : '';
      const safeName = esc(r.roleName).replace(/'/g, "\\'");
      const delBtn = !r.isSystemRole
        ? `<button class="adm-btn adm-btn-danger adm-btn-sm" title="Delete Role" onclick="event.stopPropagation();RolePerms.deleteRole(${r.roleId}, '${safeName}')"><i class="bi bi-trash"></i></button>`
        : `<span style="font-size:10px;font-weight:700;color:#475569;background:#e2e8f0;padding:2px 7px;border-radius:10px;">SYS</span>`;
      return `<div class="rp-role-item ${active}" onclick="RolePerms.selectRole(${r.roleId})">
        <div>
          <div style="font-size:13px;font-weight:700;color:#0f172a;">${esc(r.roleName)}</div>
          <div style="font-size:11px;color:#64748b;">${esc(r.roleCode)} &bull; ${r.userCount || 0} user(s)</div>
        </div>
        ${delBtn}
      </div>`;
    }).join('');
  }

  async function selectRole(roleId) {
    selectedRole = roles.find(r => r.roleId === roleId) || null;
    renderRoles();
    if (!selectedRole) return;

    document.getElementById('selectedRoleTitle').textContent = `${selectedRole.roleName} (${selectedRole.roleCode})`;
    document.getElementById('selectedRoleMeta').textContent = selectedRole.isSystemRole ? 'Built-in system role' : 'Custom role';
    document.getElementById('btnSavePerms').disabled = false;

    const body = document.getElementById('permMatrixBody');
    body.innerHTML = '<tr><td colspan="6" class="td-center" style="padding:24px;color:#64748b;">Loading permissions...</td></tr>';

    const res = await req(`/roles/${roleId}/permissions`);
    if (!res.success) {
      body.innerHTML = `<tr><td colspan="6" class="td-center" style="padding:24px;color:#b91c1c;font-weight:600;">${esc(res.message)}</td></tr>`;
      return;
    }

    permissions = res.permissions || [];
    renderMatrix();
  }

  function renderMatrix() {
    const body = document.getElementById('permMatrixBody');
    if (!body) return;
    body.innerHTML = permissions.map((p, idx) => `<tr>
      <td>
        <div style="font-weight:700;color:#0f172a;">${esc(p.label)}</div>
        <div style="font-size:11.5px;color:#64748b;">${esc(p.description || p.moduleKey)}</div>
      </td>
      <td class="td-center"><input type="checkbox" class="rp-check" ${p.canView ? 'checked' : ''} onchange="RolePerms.toggle(${idx}, 'canView', this.checked)"></td>
      <td class="td-center"><input type="checkbox" class="rp-check" ${p.canCreate ? 'checked' : ''} onchange="RolePerms.toggle(${idx}, 'canCreate', this.checked)"></td>
      <td class="td-center"><input type="checkbox" class="rp-check" ${p.canEdit ? 'checked' : ''} onchange="RolePerms.toggle(${idx}, 'canEdit', this.checked)"></td>
      <td class="td-center"><input type="checkbox" class="rp-check" ${p.canDelete ? 'checked' : ''} onchange="RolePerms.toggle(${idx}, 'canDelete', this.checked)"></td>
      <td class="td-center"><input type="checkbox" class="rp-check" ${p.canExport ? 'checked' : ''} onchange="RolePerms.toggle(${idx}, 'canExport', this.checked)"></td>
    </tr>`).join('');
  }

  function toggle(idx, field, val) {
    if (permissions[idx]) permissions[idx][field] = !!val;
  }

  function setAll(val) {
    if (!permissions.length) return;
    permissions.forEach(p => {
      p.canView = val; p.canCreate = val; p.canEdit = val; p.canDelete = val; p.canExport = val;
    });
    renderMatrix();
  }

  async function savePermissions() {
    if (!selectedRole) return;
    const res = await req(`/roles/${selectedRole.roleId}/permissions`, 'PUT', {
      permissions: permissions.map(p => ({
        moduleKey: p.moduleKey,
        canView: !!p.canView,
        canCreate: !!p.canCreate,
        canEdit: !!p.canEdit,
        canDelete: !!p.canDelete,
        canExport: !!p.canExport
      }))
    });
    if (!res.success) { toast(res.message || 'Save failed.', 'error'); return; }
    toast(res.message || 'Permissions saved.', 'success');
  }

  function openAddRoleModal() {
    document.getElementById('rmCode').value = '';
    document.getElementById('rmName').value = '';
    document.getElementById('roleModal').classList.add('open');
    document.getElementById('rmCode').focus();
  }

  function closeModal() {
    document.getElementById('roleModal').classList.remove('open');
  }

  async function createRole() {
    const roleCode = document.getElementById('rmCode').value.trim();
    const roleName = document.getElementById('rmName').value.trim();
    if (!roleCode || !roleName) { toast('Role code and display name are required.', 'error'); return; }
    const res = await req('/roles', 'POST', { roleCode, roleName });
    if (!res.success) { toast(res.message || 'Failed to create role.', 'error'); return; }
    toast(res.message || 'Role created.', 'success');
    closeModal();
    await refresh();
    if (res.roleId) selectRole(res.roleId);
  }

  async function deleteRole(roleId, roleName) {
    if (!confirm(`Delete custom role "${roleName}"?`)) return;
    const res = await req(`/roles/${roleId}`, 'DELETE');
    if (!res.success) { toast(res.message || 'Failed to delete role.', 'error'); return; }
    toast(res.message || 'Role deleted.', 'success');
    selectedRole = null;
    refresh();
  }

  document.addEventListener('DOMContentLoaded', refresh);

  return { refresh, selectRole, toggle, setAll, savePermissions, openAddRoleModal, closeModal, createRole, deleteRole };
})();
