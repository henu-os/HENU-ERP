using System;
using JeevikaERP.Database.Foundation;

namespace JeevikaERP.Database.Security
{
    /// <summary>
    /// Manages Role-Based Access Control (SysRole & SysPermission) in system.sqlite.
    /// </summary>
    public sealed class RolePermissionService
    {
        private readonly DatabaseManager _dbManager;

        public RolePermissionService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public void EnsureDefaultRolesAndPermissions()
        {
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.System,
                OperationType = "SEED_ROLES"
            });
            using var tx = conn.BeginTransaction();

            var roles = new[]
            {
                ("SUPER_ADMIN", "SuperAdmin", 1),
                ("ADMIN", "Admin", 1),
                ("ACCOUNTANT", "Accountant", 1),
                ("CLERK", "Clerk", 1),
                ("AUDITOR", "Auditor", 1)
            };

            foreach (var (code, name, isSys) in roles)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT OR IGNORE INTO SysRole (RoleCode, RoleName, IsSystemRole)
                    VALUES (@c, @n, @s);";
                cmd.Parameters.AddWithValue("@c", code);
                cmd.Parameters.AddWithValue("@n", name);
                cmd.Parameters.AddWithValue("@s", isSys);
                cmd.ExecuteNonQuery();
            }

            // Grant full database management permissions to SUPER_ADMIN & ADMIN; read-only to AUDITOR
            using (var permCmd = conn.CreateCommand())
            {
                permCmd.Transaction = tx;
                permCmd.CommandText = @"
                    INSERT OR IGNORE INTO SysPermission (RoleId, ModuleKey, CanView, CanCreate, CanEdit, CanDelete, CanExport)
                    SELECT RoleId, 'SETTINGS_DATABASE', 1, 1, 1, 1, 1 FROM SysRole WHERE RoleCode IN ('SUPER_ADMIN', 'ADMIN');
                    INSERT OR IGNORE INTO SysPermission (RoleId, ModuleKey, CanView, CanCreate, CanEdit, CanDelete, CanExport)
                    SELECT RoleId, 'SETTINGS_DATABASE', 1, 0, 0, 0, 1 FROM SysRole WHERE RoleCode = 'AUDITOR';
                    INSERT OR IGNORE INTO SysPermission (RoleId, ModuleKey, CanView, CanCreate, CanEdit, CanDelete, CanExport)
                    SELECT RoleId, 'SETTINGS_DATABASE', 0, 0, 0, 0, 0 FROM SysRole WHERE RoleCode IN ('ACCOUNTANT', 'CLERK');";
                permCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        public bool HasPermission(string roleCode, string moduleKey, string action)
        {
            using var conn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.System,
                OperationType = "CHECK_PERMISSION"
            });

            var col = action.ToUpperInvariant() switch
            {
                "VIEW" => "CanView",
                "CREATE" => "CanCreate",
                "EDIT" => "CanEdit",
                "DELETE" => "CanDelete",
                "EXPORT" => "CanExport",
                _ => throw new ArgumentException($"Unsupported permission action: {action}")
            };

            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                SELECT COALESCE(p.{col}, 0)
                FROM SysRole r
                LEFT JOIN SysPermission p ON p.RoleId = r.RoleId AND p.ModuleKey = @mod
                WHERE r.RoleCode = @role
                LIMIT 1;";
            cmd.Parameters.AddWithValue("@role", roleCode.ToUpperInvariant());
            cmd.Parameters.AddWithValue("@mod", moduleKey);

            var res = cmd.ExecuteScalar();
            return res != null && res != DBNull.Value && Convert.ToInt32(res) == 1;
        }
    }
}
