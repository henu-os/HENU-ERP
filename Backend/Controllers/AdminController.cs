using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/admin")]
    public class AdminController : ControllerBase
    {
        private static readonly DateTime ProcessStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();

        private static readonly (string Key, string Label, string Description)[] CanonicalModules =
        {
            ("DASHBOARD", "Dashboard", "Summary KPIs, society snapshot & quick status"),
            ("MASTERS", "Masters", "Society, Group, Account, Member, Billing & Config masters"),
            ("TRANSACTIONS", "Transactions", "Bills, Receipts, Notes, Vouchers, PO, FD & Bank Reco"),
            ("MEMBER_REPORTS", "Member Reports", "Bill formats, Receipts, Notes, Ledgers & Registers"),
            ("ACCOUNT_REPORTS", "Account Reports", "Cash/Bank book, Trial Balance, P&L & Balance Sheet"),
            ("ADDITIONAL_REPORTS", "Additional Reports", "Voucher checks, Transfers & analytical summaries"),
            ("UTILITIES", "Utilities", "Data imports, tools & maintenance utilities"),
            ("COMMUNICATION", "Communication", "Email, WhatsApp, templates & delivery history"),
            ("BILLING_UTILITIES", "Billing Utilities", "Bulk bill helpers, interest & adjustments"),
            ("STATUTORY", "Statutory", "Form I/J, Share Register, Audit Forms & Statutory reports"),
            ("ADMIN", "Admin & Database", "Users, Roles, Audit Logs, Health & Database Management")
        };

        private bool IsPrivilegedAdmin()
        {
            var role = User.FindFirstValue(ClaimTypes.Role) ?? string.Empty;
            var userType = User.FindFirstValue("userType") ?? string.Empty;
            return role.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                || role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
                || role.Equals("Administrator", StringComparison.OrdinalIgnoreCase)
                || userType.Equals("ADMIN", StringComparison.OrdinalIgnoreCase)
                || userType.Equals("SUPERADMIN", StringComparison.OrdinalIgnoreCase);
        }

        private string CurrentUserName() => User?.Identity?.Name ?? "ADMIN";

        private int? CurrentUserId()
        {
            var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(raw, out var id) ? id : null;
        }

        private SqliteConnection OpenGlobal(DatabaseManager mgr, string op) =>
            mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.System,
                OperationType = op
            });

        private static void EnsureDefaultRoles(SqliteConnection conn)
        {
            using var chk = conn.CreateCommand();
            chk.CommandText = "SELECT COUNT(*) FROM SysRole;";
            long count = Convert.ToInt64(chk.ExecuteScalar() ?? 0L);
            if (count > 0) return;

            var defaults = new[]
            {
                ("ADMIN", "Administrator", 1),
                ("ACCOUNTANT", "Accountant", 1),
                ("OPERATOR", "Data Entry Operator", 1),
                ("VIEWER", "Read-Only Viewer", 1)
            };

            using var tx = conn.BeginTransaction();
            foreach (var (code, name, sys) in defaults)
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR IGNORE INTO SysRole (RoleCode, RoleName, IsSystemRole) VALUES (@c, @n, @s);";
                ins.Parameters.AddWithValue("@c", code);
                ins.Parameters.AddWithValue("@n", name);
                ins.Parameters.AddWithValue("@s", sys);
                ins.ExecuteNonQuery();

                using var get = conn.CreateCommand();
                get.Transaction = tx;
                get.CommandText = "SELECT RoleId FROM SysRole WHERE RoleCode = @c LIMIT 1;";
                get.Parameters.AddWithValue("@c", code);
                var roleId = Convert.ToInt32(get.ExecuteScalar());

                foreach (var mod in CanonicalModules)
                {
                    int view = 1;
                    int create = code == "ADMIN" || (code == "ACCOUNTANT" && mod.Key != "ADMIN") || (code == "OPERATOR" && (mod.Key == "MASTERS" || mod.Key == "TRANSACTIONS" || mod.Key == "COMMUNICATION")) ? 1 : 0;
                    int edit = code == "ADMIN" || (code == "ACCOUNTANT" && mod.Key != "ADMIN") || (code == "OPERATOR" && (mod.Key == "MASTERS" || mod.Key == "TRANSACTIONS")) ? 1 : 0;
                    int del = code == "ADMIN" || (code == "ACCOUNTANT" && mod.Key == "TRANSACTIONS") ? 1 : 0;
                    int exp = code == "ADMIN" || code == "ACCOUNTANT" || code == "VIEWER" ? 1 : 0;

                    using var perm = conn.CreateCommand();
                    perm.Transaction = tx;
                    perm.CommandText = @"
                        INSERT OR IGNORE INTO SysPermission (RoleId, ModuleKey, CanView, CanCreate, CanEdit, CanDelete, CanExport)
                        VALUES (@rid, @mk, @v, @cr, @e, @d, @ex);";
                    perm.Parameters.AddWithValue("@rid", roleId);
                    perm.Parameters.AddWithValue("@mk", mod.Key);
                    perm.Parameters.AddWithValue("@v", view);
                    perm.Parameters.AddWithValue("@cr", create);
                    perm.Parameters.AddWithValue("@e", edit);
                    perm.Parameters.AddWithValue("@d", del);
                    perm.Parameters.AddWithValue("@ex", exp);
                    perm.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }

        private void RecordAudit(DatabaseManager mgr, string action, string submodule, string recordRef, object? after = null)
        {
            try
            {
                new AuditLogService(mgr, new OperationalLogService(mgr.Paths.RootPath)).RecordEvent(new AuditEventRecord
                {
                    UserId = CurrentUserId(),
                    UserName = CurrentUserName(),
                    Operation = action,
                    Module = "Admin",
                    Submodule = submodule,
                    RecordRef = recordRef,
                    AfterValues = after == null ? null : new Dictionary<string, object?> { ["data"] = after }
                });
            }
            catch { }
        }

        // ══════════════════════════════════════════════════════════
        // 1. USER & PASSWORD SETUP
        // ══════════════════════════════════════════════════════════

        [HttpGet("users")]
        public IActionResult GetUsers()
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_USERS_LIST");
                EnsureDefaultRoles(conn);

                var users = new List<object>();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT u.UserId, u.UserUid, u.UserName, u.UserType, u.UserLevel, u.Role, u.RoleId,
                           u.IsActive, u.CreatedAt, u.UpdatedAt, r.RoleName
                    FROM SoftUser u
                    LEFT JOIN SysRole r ON r.RoleId = u.RoleId
                    WHERE u.IsDeleted = 0
                    ORDER BY u.UserId ASC;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    users.Add(new
                    {
                        userId = r.GetInt32(0),
                        userUid = r.IsDBNull(1) ? "" : r.GetString(1),
                        userName = r.GetString(2),
                        userType = r.IsDBNull(3) ? "USER" : r.GetString(3),
                        userLevel = r.IsDBNull(4) ? "1" : r.GetString(4),
                        role = r.IsDBNull(5) ? "StandardUser" : r.GetString(5),
                        roleId = r.IsDBNull(6) ? (int?)null : r.GetInt32(6),
                        isActive = r.GetInt32(7) == 1,
                        createdAt = r.IsDBNull(8) ? "" : r.GetString(8),
                        updatedAt = r.IsDBNull(9) ? "" : r.GetString(9),
                        roleName = r.IsDBNull(10) ? "" : r.GetString(10)
                    });
                }

                return Ok(new { success = true, count = users.Count, users });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("users")]
        public IActionResult CreateUser([FromBody] CreateUserDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            if (string.IsNullOrWhiteSpace(dto.UserName))
                return BadRequest(new { success = false, message = "Username is required." });
            if (string.IsNullOrWhiteSpace(dto.Password) || dto.Password.Trim().Length < 6)
                return BadRequest(new { success = false, message = "Password must be at least 6 characters." });

            var cleanName = dto.UserName.Trim();
            var role = string.IsNullOrWhiteSpace(dto.Role) ? "StandardUser" : dto.Role.Trim();
            var userType = role.Equals("Admin", StringComparison.OrdinalIgnoreCase) || role.Equals("Administrator", StringComparison.OrdinalIgnoreCase) || role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
                ? "ADMIN"
                : (string.IsNullOrWhiteSpace(dto.UserType) ? "USER" : dto.UserType.Trim().ToUpperInvariant());
            var level = string.IsNullOrWhiteSpace(dto.UserLevel) ? (userType == "ADMIN" ? "0" : "1") : dto.UserLevel.Trim();

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_USER_CREATE");
                EnsureDefaultRoles(conn);

                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = "SELECT COUNT(*) FROM SoftUser WHERE UPPER(UserName) = @u;";
                    chk.Parameters.AddWithValue("@u", cleanName.ToUpperInvariant());
                    if (Convert.ToInt64(chk.ExecuteScalar() ?? 0L) > 0)
                        return Conflict(new { success = false, message = $"Username '{cleanName}' already exists." });
                }

                var hash = BCrypt.Net.BCrypt.HashPassword(dto.Password.Trim());
                var uid = Guid.NewGuid().ToString("D");

                int newId;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SoftUser (UserUid, UserName, PasswordHash, UserType, UserLevel, Role, RoleId, IsActive, IsDeleted)
                        VALUES (@uid, @un, @pw, @ut, @ul, @role, @rid, @act, 0);
                        SELECT last_insert_rowid();";
                    cmd.Parameters.AddWithValue("@uid", uid);
                    cmd.Parameters.AddWithValue("@un", cleanName);
                    cmd.Parameters.AddWithValue("@pw", hash);
                    cmd.Parameters.AddWithValue("@ut", userType);
                    cmd.Parameters.AddWithValue("@ul", level);
                    cmd.Parameters.AddWithValue("@role", role);
                    cmd.Parameters.AddWithValue("@rid", (object?)dto.RoleId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@act", dto.IsActive ? 1 : 0);
                    newId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                RecordAudit(mgr, "USER_CREATE", "UserManagement", cleanName, new { userId = newId, role, userType, isActive = dto.IsActive });
                return Ok(new { success = true, userId = newId, message = $"User '{cleanName}' created successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("users/{userId:int}")]
        public IActionResult UpdateUser(int userId, [FromBody] UpdateUserDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_USER_UPDATE");

                string existingName;
                string existingType;
                using (var get = conn.CreateCommand())
                {
                    get.CommandText = "SELECT UserName, UserType FROM SoftUser WHERE UserId = @id AND IsDeleted = 0;";
                    get.Parameters.AddWithValue("@id", userId);
                    using var r = get.ExecuteReader();
                    if (!r.Read())
                        return NotFound(new { success = false, message = "User not found." });
                    existingName = r.GetString(0);
                    existingType = r.IsDBNull(1) ? "USER" : r.GetString(1);
                }

                if (!dto.IsActive && existingType.Equals("ADMIN", StringComparison.OrdinalIgnoreCase))
                {
                    using var cnt = conn.CreateCommand();
                    cnt.CommandText = "SELECT COUNT(*) FROM SoftUser WHERE IsDeleted = 0 AND IsActive = 1 AND UPPER(UserType) = 'ADMIN' AND UserId <> @id;";
                    cnt.Parameters.AddWithValue("@id", userId);
                    if (Convert.ToInt64(cnt.ExecuteScalar() ?? 0L) == 0)
                        return BadRequest(new { success = false, message = "Cannot deactivate the last active Administrator account." });
                }

                var role = string.IsNullOrWhiteSpace(dto.Role) ? "StandardUser" : dto.Role.Trim();
                var userType = role.Equals("Admin", StringComparison.OrdinalIgnoreCase) || role.Equals("Administrator", StringComparison.OrdinalIgnoreCase) || role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
                    ? "ADMIN"
                    : (string.IsNullOrWhiteSpace(dto.UserType) ? "USER" : dto.UserType.Trim().ToUpperInvariant());
                var level = string.IsNullOrWhiteSpace(dto.UserLevel) ? (userType == "ADMIN" ? "0" : "1") : dto.UserLevel.Trim();

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SoftUser
                        SET UserType = @ut, UserLevel = @ul, Role = @role, RoleId = @rid,
                            IsActive = @act, UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                        WHERE UserId = @id AND IsDeleted = 0;";
                    cmd.Parameters.AddWithValue("@ut", userType);
                    cmd.Parameters.AddWithValue("@ul", level);
                    cmd.Parameters.AddWithValue("@role", role);
                    cmd.Parameters.AddWithValue("@rid", (object?)dto.RoleId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@act", dto.IsActive ? 1 : 0);
                    cmd.Parameters.AddWithValue("@id", userId);
                    cmd.ExecuteNonQuery();
                }

                RecordAudit(mgr, "USER_UPDATE", "UserManagement", existingName, new { userId, role, userType, isActive = dto.IsActive });
                return Ok(new { success = true, message = $"User '{existingName}' updated successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("users/{userId:int}/reset-password")]
        public IActionResult ResetPassword(int userId, [FromBody] ResetPasswordDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            if (string.IsNullOrWhiteSpace(dto.NewPassword) || dto.NewPassword.Trim().Length < 6)
                return BadRequest(new { success = false, message = "New password must be at least 6 characters." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_USER_RESET_PW");

                string existingName;
                using (var get = conn.CreateCommand())
                {
                    get.CommandText = "SELECT UserName FROM SoftUser WHERE UserId = @id AND IsDeleted = 0;";
                    get.Parameters.AddWithValue("@id", userId);
                    var val = get.ExecuteScalar();
                    if (val == null || val == DBNull.Value)
                        return NotFound(new { success = false, message = "User not found." });
                    existingName = Convert.ToString(val) ?? "";
                }

                var hash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword.Trim());
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SoftUser
                        SET PasswordHash = @pw, UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                        WHERE UserId = @id AND IsDeleted = 0;";
                    cmd.Parameters.AddWithValue("@pw", hash);
                    cmd.Parameters.AddWithValue("@id", userId);
                    cmd.ExecuteNonQuery();
                }

                RecordAudit(mgr, "USER_PASSWORD_RESET", "UserManagement", existingName);
                return Ok(new { success = true, message = $"Password reset successfully for '{existingName}'." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("users/{userId:int}")]
        public IActionResult DeleteUser(int userId)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            if (CurrentUserId() == userId)
                return BadRequest(new { success = false, message = "You cannot delete the account you are currently logged in with." });

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_USER_DELETE");

                string existingName;
                string existingType;
                using (var get = conn.CreateCommand())
                {
                    get.CommandText = "SELECT UserName, UserType FROM SoftUser WHERE UserId = @id AND IsDeleted = 0;";
                    get.Parameters.AddWithValue("@id", userId);
                    using var r = get.ExecuteReader();
                    if (!r.Read())
                        return NotFound(new { success = false, message = "User not found." });
                    existingName = r.GetString(0);
                    existingType = r.IsDBNull(1) ? "USER" : r.GetString(1);
                }

                if (existingType.Equals("ADMIN", StringComparison.OrdinalIgnoreCase))
                {
                    using var cnt = conn.CreateCommand();
                    cnt.CommandText = "SELECT COUNT(*) FROM SoftUser WHERE IsDeleted = 0 AND IsActive = 1 AND UPPER(UserType) = 'ADMIN' AND UserId <> @id;";
                    cnt.Parameters.AddWithValue("@id", userId);
                    if (Convert.ToInt64(cnt.ExecuteScalar() ?? 0L) == 0)
                        return BadRequest(new { success = false, message = "Cannot delete the last active Administrator account." });
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        UPDATE SoftUser
                        SET IsDeleted = 1, IsActive = 0, DeletedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                            UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                        WHERE UserId = @id;";
                    cmd.Parameters.AddWithValue("@id", userId);
                    cmd.ExecuteNonQuery();
                }

                RecordAudit(mgr, "USER_DELETE", "UserManagement", existingName);
                return Ok(new { success = true, message = $"User '{existingName}' removed." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ══════════════════════════════════════════════════════════
        // 2. ROLE & ACCESS PERMISSIONS
        // ══════════════════════════════════════════════════════════

        [HttpGet("roles")]
        public IActionResult GetRoles()
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_ROLES_LIST");
                EnsureDefaultRoles(conn);

                var roles = new List<object>();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT r.RoleId, r.RoleCode, r.RoleName, r.IsSystemRole, r.CreatedAt,
                           (SELECT COUNT(*) FROM SoftUser u WHERE u.IsDeleted = 0 AND (u.RoleId = r.RoleId OR UPPER(u.Role) = UPPER(r.RoleCode))) AS UserCount
                    FROM SysRole r
                    ORDER BY r.RoleId ASC;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    roles.Add(new
                    {
                        roleId = r.GetInt32(0),
                        roleCode = r.GetString(1),
                        roleName = r.GetString(2),
                        isSystemRole = r.GetInt32(3) == 1,
                        createdAt = r.IsDBNull(4) ? "" : r.GetString(4),
                        userCount = r.GetInt32(5)
                    });
                }
                return Ok(new { success = true, count = roles.Count, roles });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("roles")]
        public IActionResult CreateRole([FromBody] CreateRoleDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            if (string.IsNullOrWhiteSpace(dto.RoleCode) || string.IsNullOrWhiteSpace(dto.RoleName))
                return BadRequest(new { success = false, message = "Role Code and Role Name are required." });

            var code = dto.RoleCode.Trim().ToUpperInvariant().Replace(" ", "_");
            var name = dto.RoleName.Trim();

            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_ROLE_CREATE");
                EnsureDefaultRoles(conn);

                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = "SELECT COUNT(*) FROM SysRole WHERE UPPER(RoleCode) = @c;";
                    chk.Parameters.AddWithValue("@c", code);
                    if (Convert.ToInt64(chk.ExecuteScalar() ?? 0L) > 0)
                        return Conflict(new { success = false, message = $"Role '{code}' already exists." });
                }

                int roleId;
                using (var tx = conn.BeginTransaction())
                {
                    using (var ins = conn.CreateCommand())
                    {
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO SysRole (RoleCode, RoleName, IsSystemRole) VALUES (@c, @n, 0); SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("@c", code);
                        ins.Parameters.AddWithValue("@n", name);
                        roleId = Convert.ToInt32(ins.ExecuteScalar());
                    }

                    foreach (var mod in CanonicalModules)
                    {
                        using var p = conn.CreateCommand();
                        p.Transaction = tx;
                        p.CommandText = @"
                            INSERT OR IGNORE INTO SysPermission (RoleId, ModuleKey, CanView, CanCreate, CanEdit, CanDelete, CanExport)
                            VALUES (@rid, @mk, 1, 0, 0, 0, 0);";
                        p.Parameters.AddWithValue("@rid", roleId);
                        p.Parameters.AddWithValue("@mk", mod.Key);
                        p.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                RecordAudit(mgr, "ROLE_CREATE", "RolePermissions", code, new { roleId, roleName = name });
                return Ok(new { success = true, roleId, roleCode = code, message = $"Role '{name}' created." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("roles/{roleId:int}")]
        public IActionResult DeleteRole(int roleId)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_ROLE_DELETE");

                string code;
                bool isSys;
                using (var get = conn.CreateCommand())
                {
                    get.CommandText = "SELECT RoleCode, IsSystemRole FROM SysRole WHERE RoleId = @id;";
                    get.Parameters.AddWithValue("@id", roleId);
                    using var r = get.ExecuteReader();
                    if (!r.Read())
                        return NotFound(new { success = false, message = "Role not found." });
                    code = r.GetString(0);
                    isSys = r.GetInt32(1) == 1;
                }

                if (isSys)
                    return BadRequest(new { success = false, message = "System roles cannot be deleted." });

                using (var del = conn.CreateCommand())
                {
                    del.CommandText = "DELETE FROM SysRole WHERE RoleId = @id;";
                    del.Parameters.AddWithValue("@id", roleId);
                    del.ExecuteNonQuery();
                }

                RecordAudit(mgr, "ROLE_DELETE", "RolePermissions", code);
                return Ok(new { success = true, message = $"Role '{code}' deleted." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("roles/{roleId:int}/permissions")]
        public IActionResult GetRolePermissions(int roleId)
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_PERMS_GET");
                EnsureDefaultRoles(conn);

                var existing = new Dictionary<string, (bool v, bool c, bool e, bool d, bool ex)>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT ModuleKey, CanView, CanCreate, CanEdit, CanDelete, CanExport FROM SysPermission WHERE RoleId = @rid;";
                    cmd.Parameters.AddWithValue("@rid", roleId);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        existing[r.GetString(0)] = (
                            r.GetInt32(1) == 1,
                            r.GetInt32(2) == 1,
                            r.GetInt32(3) == 1,
                            r.GetInt32(4) == 1,
                            r.GetInt32(5) == 1
                        );
                    }
                }

                var permissions = CanonicalModules.Select(m =>
                {
                    var val = existing.TryGetValue(m.Key, out var p) ? p : (false, false, false, false, false);
                    return new
                    {
                        moduleKey = m.Key,
                        label = m.Label,
                        description = m.Description,
                        canView = val.Item1,
                        canCreate = val.Item2,
                        canEdit = val.Item3,
                        canDelete = val.Item4,
                        canExport = val.Item5
                    };
                }).ToList();

                return Ok(new { success = true, roleId, permissions });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("roles/{roleId:int}/permissions")]
        public IActionResult SaveRolePermissions(int roleId, [FromBody] SavePermissionsDto dto)
        {
            if (!IsPrivilegedAdmin()) return Forbid();
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_PERMS_SAVE");

                string roleCode;
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = "SELECT RoleCode FROM SysRole WHERE RoleId = @id;";
                    chk.Parameters.AddWithValue("@id", roleId);
                    var val = chk.ExecuteScalar();
                    if (val == null || val == DBNull.Value)
                        return NotFound(new { success = false, message = "Role not found." });
                    roleCode = Convert.ToString(val) ?? "";
                }

                using var tx = conn.BeginTransaction();
                foreach (var p in dto.Permissions ?? new List<PermissionEntryDto>())
                {
                    using var up = conn.CreateCommand();
                    up.Transaction = tx;
                    up.CommandText = @"
                        INSERT INTO SysPermission (RoleId, ModuleKey, CanView, CanCreate, CanEdit, CanDelete, CanExport)
                        VALUES (@rid, @mk, @v, @cr, @e, @d, @ex)
                        ON CONFLICT(RoleId, ModuleKey) DO UPDATE SET
                            CanView = excluded.CanView,
                            CanCreate = excluded.CanCreate,
                            CanEdit = excluded.CanEdit,
                            CanDelete = excluded.CanDelete,
                            CanExport = excluded.CanExport;";
                    up.Parameters.AddWithValue("@rid", roleId);
                    up.Parameters.AddWithValue("@mk", p.ModuleKey.Trim().ToUpperInvariant());
                    up.Parameters.AddWithValue("@v", p.CanView ? 1 : 0);
                    up.Parameters.AddWithValue("@cr", p.CanCreate ? 1 : 0);
                    up.Parameters.AddWithValue("@e", p.CanEdit ? 1 : 0);
                    up.Parameters.AddWithValue("@d", p.CanDelete ? 1 : 0);
                    up.Parameters.AddWithValue("@ex", p.CanExport ? 1 : 0);
                    up.ExecuteNonQuery();
                }
                tx.Commit();

                RecordAudit(mgr, "ROLE_PERMISSIONS_UPDATE", "RolePermissions", roleCode, new { count = dto.Permissions?.Count ?? 0 });
                return Ok(new { success = true, message = $"Permissions saved for role '{roleCode}'." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // ══════════════════════════════════════════════════════════
        // 3. SYSTEM AUDIT LOG & SYSTEM HEALTH
        // ══════════════════════════════════════════════════════════

        [HttpGet("audit-logs")]
        public IActionResult GetAuditLogs([FromQuery] string? search = null, [FromQuery] string? action = null, [FromQuery] int limit = 200)
        {
            limit = Math.Clamp(limit, 10, 1000);
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                using var conn = OpenGlobal(mgr, "ADMIN_AUDIT_LIST");

                var conditions = new List<string>();
                using var cmd = conn.CreateCommand();
                if (!string.IsNullOrWhiteSpace(action))
                {
                    conditions.Add("UPPER(Action) = @act");
                    cmd.Parameters.AddWithValue("@act", action.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(search))
                {
                    conditions.Add("(IFNULL(UserName,'') LIKE @q OR IFNULL(Action,'') LIKE @q OR IFNULL(EntityType,'') LIKE @q OR IFNULL(EntityId,'') LIKE @q OR IFNULL(DetailsJson,'') LIKE @q)");
                    cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");
                }

                var where = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;
                cmd.CommandText = $@"
                    SELECT AuditId, EventUid, UserName, SocietyId, FYCode, Action, EntityType, EntityId, DetailsJson, CreatedAtUtc
                    FROM GlobalAuditLog
                    {where}
                    ORDER BY AuditId DESC
                    LIMIT {limit};";

                var logs = new List<object>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    logs.Add(new
                    {
                        auditId = r.GetInt32(0),
                        eventUid = r.IsDBNull(1) ? "" : r.GetString(1),
                        userName = r.IsDBNull(2) ? "SYSTEM" : r.GetString(2),
                        societyId = r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                        fyCode = r.IsDBNull(4) ? null : r.GetString(4),
                        action = r.IsDBNull(5) ? "" : r.GetString(5),
                        entityType = r.IsDBNull(6) ? "" : r.GetString(6),
                        entityId = r.IsDBNull(7) ? "" : r.GetString(7),
                        detailsJson = r.IsDBNull(8) ? "" : r.GetString(8),
                        createdAtUtc = r.IsDBNull(9) ? "" : r.GetString(9)
                    });
                }

                var distinctActions = new List<string>();
                using (var ac = conn.CreateCommand())
                {
                    ac.CommandText = "SELECT DISTINCT Action FROM GlobalAuditLog WHERE Action IS NOT NULL ORDER BY Action ASC;";
                    using var ar = ac.ExecuteReader();
                    while (ar.Read()) distinctActions.Add(ar.GetString(0));
                }

                return Ok(new { success = true, count = logs.Count, logs, actions = distinctActions });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost("audit-logs/verify")]
        public IActionResult VerifyAuditChain()
        {
            try
            {
                var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
                var svc = new AuditLogService(mgr, new OperationalLogService(mgr.Paths.RootPath));
                var (isValid, totalEntries, tamperDetails) = svc.VerifyAuditChain();
                return Ok(new { success = true, isValid, totalEntries, tamperDetails });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpGet("health")]
        public IActionResult GetSystemHealth()
        {
            try
            {
                var (mgr, cfgSvc, _) = DatabaseManagementHost.GetOrInit();
                var cfg = cfgSvc.LoadOrCreateDefault();
                var rootPath = mgr.Paths.RootPath;
                var sysDbPath = mgr.Paths.SystemDbFullPath;
                long globalDbBytes = System.IO.File.Exists(sysDbPath) ? new FileInfo(sysDbPath).Length : 0L;

                long availableDiskBytes = 0;
                long totalDiskBytes = 0;
                try
                {
                    var driveRoot = Path.GetPathRoot(rootPath);
                    if (!string.IsNullOrEmpty(driveRoot))
                    {
                        var di = new DriveInfo(driveRoot);
                        if (di.IsReady)
                        {
                            availableDiskBytes = di.AvailableFreeSpace;
                            totalDiskBytes = di.TotalSize;
                        }
                    }
                }
                catch { }

                long totalSocieties = 0, totalFys = 0, totalBackups = 0, totalUsers = 0, totalAuditEntries = 0;
                string? lastBackupUtc = null;

                using (var conn = OpenGlobal(mgr, "ADMIN_HEALTH"))
                {
                    totalSocieties = ScalarLong(conn, "SELECT COUNT(*) FROM SocietyRegistry;");
                    totalFys = ScalarLong(conn, "SELECT COUNT(*) FROM DatabaseRegistry WHERE DbTier = 'FY';");
                    totalBackups = ScalarLong(conn, "SELECT COUNT(*) FROM BackupHistory;");
                    totalUsers = ScalarLong(conn, "SELECT COUNT(*) FROM SoftUser WHERE IsDeleted = 0 AND IsActive = 1;");
                    totalAuditEntries = ScalarLong(conn, "SELECT COUNT(*) FROM GlobalAuditLog;");

                    using var lb = conn.CreateCommand();
                    lb.CommandText = "SELECT CreatedAtUtc FROM BackupHistory ORDER BY BackupId DESC LIMIT 1;";
                    var v = lb.ExecuteScalar();
                    if (v != null && v != DBNull.Value) lastBackupUtc = Convert.ToString(v);
                }

                var uptime = DateTime.UtcNow - ProcessStartUtc;
                return Ok(new
                {
                    success = true,
                    status = "HEALTHY",
                    databaseEngine = "SQLite 3 (3-Tier Architecture)",
                    dataRootPath = rootPath,
                    globalDbSizeBytes = globalDbBytes,
                    totalSocieties,
                    totalFinancialYears = totalFys,
                    activeUsers = totalUsers,
                    totalBackups,
                    lastBackupUtc,
                    totalAuditEntries,
                    availableDiskBytes,
                    totalDiskBytes,
                    journalMode = cfg.JournalMode,
                    synchronousMode = cfg.SynchronousMode,
                    busyTimeoutMs = cfg.BusyTimeoutMs,
                    uptimeSeconds = (long)Math.Max(0, uptime.TotalSeconds),
                    dotNetVersion = Environment.Version.ToString(),
                    machineName = Environment.MachineName,
                    serverTimeUtc = DateTime.UtcNow.ToString("O")
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, status = "ERROR", message = ex.Message });
            }
        }

        private static long ScalarLong(SqliteConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        }

        // ── DTOs ──────────────────────────────────────────────────
        public sealed class CreateUserDto
        {
            public string UserName { get; set; } = "";
            public string Password { get; set; } = "";
            public string? Role { get; set; }
            public int? RoleId { get; set; }
            public string? UserType { get; set; }
            public string? UserLevel { get; set; }
            public bool IsActive { get; set; } = true;
        }

        public sealed class UpdateUserDto
        {
            public string? Role { get; set; }
            public int? RoleId { get; set; }
            public string? UserType { get; set; }
            public string? UserLevel { get; set; }
            public bool IsActive { get; set; } = true;
        }

        public sealed class ResetPasswordDto
        {
            public string NewPassword { get; set; } = "";
        }

        public sealed class CreateRoleDto
        {
            public string RoleCode { get; set; } = "";
            public string RoleName { get; set; } = "";
        }

        public sealed class PermissionEntryDto
        {
            public string ModuleKey { get; set; } = "";
            public bool CanView { get; set; }
            public bool CanCreate { get; set; }
            public bool CanEdit { get; set; }
            public bool CanDelete { get; set; }
            public bool CanExport { get; set; }
        }

        public sealed class SavePermissionsDto
        {
            public List<PermissionEntryDto> Permissions { get; set; } = new();
        }
    }
}
