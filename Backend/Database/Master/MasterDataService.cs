using System;
using System.Collections.Generic;
using System.Text.Json;
using JeevikaERP.Database.FinancialYear;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Master
{
    public sealed class PagedResult<T>
    {
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int TotalCount { get; set; }
        public List<T> Items { get; set; } = new();
    }

    public sealed class GroupDto
    {
        public int GroupId { get; set; }
        public string GroupCode { get; set; } = string.Empty;
        public string GroupName { get; set; } = string.Empty;
        public string? RegionalName { get; set; }
        public string? MainGroup { get; set; }
        public int? ParentGroupId { get; set; }
        public string Nature { get; set; } = "ASSET";
        public string GroupType { get; set; } = "SCHEDULE";
        public bool SubtotalFlag { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public sealed class AccountDto
    {
        public int AccountId { get; set; }
        public int GroupId { get; set; }
        public string AccountCode { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string? BalanceSheetName { get; set; }
        public string AccountType { get; set; } = "GENERAL";
        public decimal OpeningBalance { get; set; }
        public string DrCrNature { get; set; } = "DR";
        public string? Address { get; set; }
        public string? Contact1 { get; set; }
        public string? Email { get; set; }
        public string? PanNo { get; set; }
        public string? TanNo { get; set; }
        public string? GstNo { get; set; }
        public bool IsBankOrCash { get; set; }
        public bool IsDefaultAccount { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public sealed class GstMasterDto
    {
        public int GstId { get; set; }
        public string TaxType { get; set; } = "GST";
        public string HsnSacCode { get; set; } = string.Empty;
        public string? Description { get; set; }
        public decimal CgstRate { get; set; }
        public decimal SgstRate { get; set; }
        public decimal IgstRate { get; set; }
        public string? EffectiveFrom { get; set; }
        public string? EffectiveTo { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public sealed class VendorDto
    {
        public int VendorId { get; set; }
        public string VendorCode { get; set; } = string.Empty;
        public string VendorName { get; set; } = string.Empty;
        public string? Category { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? PanNo { get; set; }
        public string? GstNo { get; set; }
        public string? TdsSection { get; set; }
        public decimal TdsRate { get; set; }
        public string? BankName { get; set; }
        public string? BankAccountNo { get; set; }
        public string? BankIfsc { get; set; }
        public string? ContractDetails { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public sealed class FixedAssetDto
    {
        public int AssetId { get; set; }
        public string AssetCode { get; set; } = string.Empty;
        public string AssetName { get; set; } = string.Empty;
        public string? Category { get; set; }
        public int AccountId { get; set; }
        public string? PurchaseDate { get; set; }
        public decimal GrossCost { get; set; }
        public int UsefulLifeYears { get; set; }
        public string DepreciationMethod { get; set; } = "SLM";
        public decimal DepreciationRate { get; set; }
        public decimal AccumulatedDepreciation { get; set; }
        public string? DisposalDate { get; set; }
        public decimal DisposalAmount { get; set; }
        public string Status { get; set; } = "ACTIVE";
    }

    /// <summary>
    /// Centralized Master CRUD, validation, search, filtering, pagination, and auditing
    /// scoped to the active Society + Financial Year database.
    /// </summary>
    public sealed class MasterDataService
    {
        private readonly DatabaseManager _dbManager;
        private readonly FinancialYearLifecycleService _fyLifecycle;

        public MasterDataService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
            _fyLifecycle = new FinancialYearLifecycleService(_dbManager);
        }

        // ── 1. GROUP MASTER ───────────────────────────────────────
        public int CreateGroup(int societyId, string fyCode, GroupDto dto, string userName = "ADMIN")
        {
            if (string.IsNullOrWhiteSpace(dto.GroupCode) || string.IsNullOrWhiteSpace(dto.GroupName))
                throw new ArgumentException("GroupCode and GroupName are required.");

            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);

            using var conn = OpenFy(societyId, fyCode, "MASTER_GROUP_CREATE", userName);
            using var tx = conn.BeginTransaction();
            int id;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocGroup (GroupUid, GroupCode, GroupName, RegionalName, MainGroup, ParentGroupId, Nature, GroupType, SubtotalFlag, IsActive)
                    VALUES (@uid, @code, @name, @rname, @main, @pid, @nat, @gtype, @sub, @act);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@code", dto.GroupCode.Trim());
                cmd.Parameters.AddWithValue("@name", dto.GroupName.Trim());
                cmd.Parameters.AddWithValue("@rname", (object?)dto.RegionalName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@main", (object?)dto.MainGroup ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@pid", (object?)dto.ParentGroupId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@nat", dto.Nature.ToUpperInvariant());
                cmd.Parameters.AddWithValue("@gtype", dto.GroupType);
                cmd.Parameters.AddWithValue("@sub", dto.SubtotalFlag ? 1 : 0);
                cmd.Parameters.AddWithValue("@act", dto.IsActive ? 1 : 0);
                id = Convert.ToInt32(cmd.ExecuteScalar());
            }
            LogAudit(conn, tx, userName, "CREATE", "SocGroup", id.ToString(), null, dto);
            tx.Commit();
            return id;
        }

        // ── 2. ACCOUNT MASTER (with Search, Filter, Pagination & Default Protection) ──
        public int CreateAccount(int societyId, string fyCode, AccountDto dto, string userName = "ADMIN")
        {
            if (string.IsNullOrWhiteSpace(dto.AccountCode) || string.IsNullOrWhiteSpace(dto.AccountName))
                throw new ArgumentException("AccountCode and AccountName are required.");

            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);

            using var conn = OpenFy(societyId, fyCode, "MASTER_ACCOUNT_CREATE", userName);
            using var tx = conn.BeginTransaction();
            int id;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocAccount
                        (AccountUid, GroupId, AccountCode, AccountName, BalanceSheetName, AccountType,
                         OpeningBalance, DrCrNature, Address, Contact1, Email, PanNo, TanNo, GstNo,
                         IsBankOrCash, IsDefaultAccount, IsActive)
                    VALUES
                        (@uid, @gid, @code, @name, @bs, @atype, @op, @drcr, @addr, @c1, @em, @pan, @tan, @gst, @bank, @def, @act);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@gid", dto.GroupId);
                cmd.Parameters.AddWithValue("@code", dto.AccountCode.Trim());
                cmd.Parameters.AddWithValue("@name", dto.AccountName.Trim());
                cmd.Parameters.AddWithValue("@bs", (object?)dto.BalanceSheetName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@atype", dto.AccountType);
                cmd.Parameters.AddWithValue("@op", dto.OpeningBalance);
                cmd.Parameters.AddWithValue("@drcr", dto.DrCrNature);
                cmd.Parameters.AddWithValue("@addr", (object?)dto.Address ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@c1", (object?)dto.Contact1 ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@em", (object?)dto.Email ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@pan", (object?)dto.PanNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@tan", (object?)dto.TanNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@gst", (object?)dto.GstNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@bank", dto.IsBankOrCash ? 1 : 0);
                cmd.Parameters.AddWithValue("@def", dto.IsDefaultAccount ? 1 : 0);
                cmd.Parameters.AddWithValue("@act", dto.IsActive ? 1 : 0);
                id = Convert.ToInt32(cmd.ExecuteScalar());
            }
            LogAudit(conn, tx, userName, "CREATE", "SocAccount", id.ToString(), null, dto);
            tx.Commit();
            return id;
        }

        public PagedResult<AccountDto> SearchAccounts(int societyId, string fyCode, string? search = null, int? groupId = null, int page = 1, int pageSize = 25)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);
            var res = new PagedResult<AccountDto> { Page = page, PageSize = pageSize };

            using var conn = OpenFy(societyId, fyCode, "MASTER_ACCOUNT_SEARCH");
            var where = "WHERE IsDeleted = 0";
            if (!string.IsNullOrWhiteSpace(search)) where += " AND (AccountName LIKE @q OR AccountCode LIKE @q)";
            if (groupId.HasValue) where += " AND GroupId = @gid";

            using (var cntCmd = conn.CreateCommand())
            {
                cntCmd.CommandText = $"SELECT COUNT(*) FROM SocAccount {where};";
                if (!string.IsNullOrWhiteSpace(search)) cntCmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");
                if (groupId.HasValue) cntCmd.Parameters.AddWithValue("@gid", groupId.Value);
                res.TotalCount = Convert.ToInt32(cntCmd.ExecuteScalar());
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $@"
                    SELECT AccountId, GroupId, AccountCode, AccountName, BalanceSheetName, AccountType,
                           OpeningBalance, DrCrNature, IsBankOrCash, IsDefaultAccount, IsActive
                    FROM SocAccount {where}
                    ORDER BY AccountCode ASC
                    LIMIT @lim OFFSET @off;";
                if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");
                if (groupId.HasValue) cmd.Parameters.AddWithValue("@gid", groupId.Value);
                cmd.Parameters.AddWithValue("@lim", pageSize);
                cmd.Parameters.AddWithValue("@off", (page - 1) * pageSize);

                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    res.Items.Add(new AccountDto
                    {
                        AccountId = r.GetInt32(0),
                        GroupId = r.GetInt32(1),
                        AccountCode = r.GetString(2),
                        AccountName = r.GetString(3),
                        BalanceSheetName = r.IsDBNull(4) ? null : r.GetString(4),
                        AccountType = r.GetString(5),
                        OpeningBalance = r.GetDecimal(6),
                        DrCrNature = r.GetString(7),
                        IsBankOrCash = r.GetInt32(8) == 1,
                        IsDefaultAccount = r.GetInt32(9) == 1,
                        IsActive = r.GetInt32(10) == 1
                    });
                }
            }
            return res;
        }

        public void DeleteAccount(int societyId, string fyCode, int accountId, string userName = "ADMIN")
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "MASTER_ACCOUNT_DELETE", userName);
            using var tx = conn.BeginTransaction();

            using (var chk = conn.CreateCommand())
            {
                chk.Transaction = tx;
                chk.CommandText = "SELECT IsDefaultAccount FROM SocAccount WHERE AccountId = @id;";
                chk.Parameters.AddWithValue("@id", accountId);
                var val = chk.ExecuteScalar();
                if (val == null || val == DBNull.Value)
                    throw new KeyNotFoundException($"Account {accountId} not found.");
                if (Convert.ToInt32(val) == 1)
                    throw new InvalidOperationException("System/default accounts are protected and cannot be deleted.");
            }

            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "UPDATE SocAccount SET IsDeleted = 1, IsActive = 0, UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now') WHERE AccountId = @id;";
                del.Parameters.AddWithValue("@id", accountId);
                del.ExecuteNonQuery();
            }

            LogAudit(conn, tx, userName, "SOFT_DELETE", "SocAccount", accountId.ToString(), null, new { IsDeleted = true });
            tx.Commit();
        }

        // ── 3. GST MASTER ─────────────────────────────────────────
        public int CreateGst(int societyId, string fyCode, GstMasterDto dto, string userName = "ADMIN")
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "MASTER_GST_CREATE", userName);
            using var tx = conn.BeginTransaction();
            int id;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocGstMaster (TaxType, HsnSacCode, Description, CgstRate, SgstRate, IgstRate, TotalRate, EffectiveFrom, EffectiveTo, IsActive)
                    VALUES (@tt, @hsn, @desc, @cgst, @sgst, @igst, @tot, @ef, @et, @act);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@tt", dto.TaxType);
                cmd.Parameters.AddWithValue("@hsn", dto.HsnSacCode.Trim());
                cmd.Parameters.AddWithValue("@desc", (object?)dto.Description ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@cgst", dto.CgstRate);
                cmd.Parameters.AddWithValue("@sgst", dto.SgstRate);
                cmd.Parameters.AddWithValue("@igst", dto.IgstRate);
                cmd.Parameters.AddWithValue("@tot", dto.CgstRate + dto.SgstRate);
                cmd.Parameters.AddWithValue("@ef", (object?)dto.EffectiveFrom ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@et", (object?)dto.EffectiveTo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@act", dto.IsActive ? 1 : 0);
                id = Convert.ToInt32(cmd.ExecuteScalar());
            }
            LogAudit(conn, tx, userName, "CREATE", "SocGstMaster", id.ToString(), null, dto);
            tx.Commit();
            return id;
        }

        // ── 4. BILL TYPE & BILLING MATRIX ─────────────────────────
        public int CreateBillTypeAndMatrix(int societyId, string fyCode, string code, string name, int incomeAccountId, decimal rate, string calcMethod = "SQFT", string userName = "ADMIN")
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "MASTER_BILLING_CREATE", userName);
            using var tx = conn.BeginTransaction();
            int btId;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocBillType (BillTypeCode, BillTypeName, IncomeAccountId, SequenceNo, IsActive)
                    VALUES (@c, @n, @acc, 1, 1);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@c", code.Trim());
                cmd.Parameters.AddWithValue("@n", name.Trim());
                cmd.Parameters.AddWithValue("@acc", incomeAccountId);
                btId = Convert.ToInt32(cmd.ExecuteScalar());
            }
            using (var mCmd = conn.CreateCommand())
            {
                mCmd.Transaction = tx;
                mCmd.CommandText = @"
                    INSERT INTO SocBillingMatrix (BillTypeId, AccountId, BillingHead, CalcMethod, Rate, Unit, Frequency, IsActive)
                    VALUES (@bt, @acc, @head, @cm, @rate, @cm, 'MONTHLY', 1);";
                mCmd.Parameters.AddWithValue("@bt", btId);
                mCmd.Parameters.AddWithValue("@acc", incomeAccountId);
                mCmd.Parameters.AddWithValue("@head", name.Trim());
                mCmd.Parameters.AddWithValue("@cm", calcMethod);
                mCmd.Parameters.AddWithValue("@rate", rate);
                mCmd.ExecuteNonQuery();
            }
            LogAudit(conn, tx, userName, "CREATE", "SocBillType", btId.ToString(), null, new { code, name, rate });
            tx.Commit();
            return btId;
        }

        // ── 5. VENDOR MASTER ──────────────────────────────────────
        public int CreateVendor(int societyId, string fyCode, VendorDto dto, string userName = "ADMIN")
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "MASTER_VENDOR_CREATE", userName);
            using var tx = conn.BeginTransaction();
            int id;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocVendor
                        (VendorUid, VendorCode, VendorName, Category, Phone, Email, PanNo, GstNo, TdsSection, TdsRate, BankName, BankAccountNo, BankIfsc, ContractDetails, IsActive)
                    VALUES
                        (@uid, @code, @name, @cat, @ph, @em, @pan, @gst, @tdss, @tdsr, @bn, @ba, @bi, @cd, @act);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@code", dto.VendorCode.Trim());
                cmd.Parameters.AddWithValue("@name", dto.VendorName.Trim());
                cmd.Parameters.AddWithValue("@cat", (object?)dto.Category ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@ph", (object?)dto.Phone ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@em", (object?)dto.Email ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@pan", (object?)dto.PanNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@gst", (object?)dto.GstNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@tdss", (object?)dto.TdsSection ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@tdsr", dto.TdsRate);
                cmd.Parameters.AddWithValue("@bn", (object?)dto.BankName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@ba", (object?)dto.BankAccountNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@bi", (object?)dto.BankIfsc ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@cd", (object?)dto.ContractDetails ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@act", dto.IsActive ? 1 : 0);
                id = Convert.ToInt32(cmd.ExecuteScalar());
            }
            LogAudit(conn, tx, userName, "CREATE", "SocVendor", id.ToString(), null, dto);
            tx.Commit();
            return id;
        }

        // ── 6. FIXED ASSET MASTER ─────────────────────────────────
        public int CreateFixedAsset(int societyId, string fyCode, FixedAssetDto dto, string userName = "ADMIN")
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "MASTER_ASSET_CREATE", userName);
            using var tx = conn.BeginTransaction();
            int id;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocFixedAsset
                        (AssetUid, AssetCode, AssetName, Category, AccountId, PurchaseDate, GrossCost, UsefulLifeYears, DepreciationMethod, DepreciationRate, AccumulatedDepreciation, DisposalDate, DisposalAmount, Status)
                    VALUES
                        (@uid, @code, @name, @cat, @aid, @pdate, @cost, @life, @meth, @rate, @accdep, @ddate, @damt, @st);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@code", dto.AssetCode.Trim());
                cmd.Parameters.AddWithValue("@name", dto.AssetName.Trim());
                cmd.Parameters.AddWithValue("@cat", (object?)dto.Category ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@aid", dto.AccountId);
                cmd.Parameters.AddWithValue("@pdate", (object?)dto.PurchaseDate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@cost", dto.GrossCost);
                cmd.Parameters.AddWithValue("@life", dto.UsefulLifeYears);
                cmd.Parameters.AddWithValue("@meth", dto.DepreciationMethod);
                cmd.Parameters.AddWithValue("@rate", dto.DepreciationRate);
                cmd.Parameters.AddWithValue("@accdep", dto.AccumulatedDepreciation);
                cmd.Parameters.AddWithValue("@ddate", (object?)dto.DisposalDate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@damt", dto.DisposalAmount);
                cmd.Parameters.AddWithValue("@st", dto.Status);
                id = Convert.ToInt32(cmd.ExecuteScalar());
            }
            LogAudit(conn, tx, userName, "CREATE", "SocFixedAsset", id.ToString(), null, dto);
            tx.Commit();
            return id;
        }

        private SqliteConnection OpenFy(int societyId, string fyCode, string opType, string userName = "ADMIN")
        {
            return _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                UserName = userName,
                OperationType = opType
            });
        }

        private static void LogAudit(SqliteConnection conn, SqliteTransaction tx, string user, string action, string entityType, string entityId, object? before, object? after)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO MasterAuditLog (EventUid, UserName, Action, EntityType, EntityId, BeforeJson, AfterJson)
                VALUES (@uid, @u, @act, @et, @eid, @b, @a);";
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@u", user);
            cmd.Parameters.AddWithValue("@act", action);
            cmd.Parameters.AddWithValue("@et", entityType);
            cmd.Parameters.AddWithValue("@eid", entityId);
            cmd.Parameters.AddWithValue("@b", before == null ? DBNull.Value : JsonSerializer.Serialize(before));
            cmd.Parameters.AddWithValue("@a", after == null ? DBNull.Value : JsonSerializer.Serialize(after));
            cmd.ExecuteNonQuery();
        }
    }
}
