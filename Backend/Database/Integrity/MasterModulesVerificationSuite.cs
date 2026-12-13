using System;
using System.Collections.Generic;
using System.IO;
using JeevikaERP.Database.FinancialYear;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Master;

namespace JeevikaERP.Database.Integrity
{
    public sealed class MasterTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class MasterModulesVerificationSuite
    {
        public static List<MasterTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<MasterTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p5_master_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_M", "Master Test CHS", "REG-M");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                var svc = new MasterDataService(manager);

                // 1. Group & Account CRUD, Search, Pagination, Default Protection
                int gAsset = svc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "G_AST", GroupName = "Current Assets", RegionalName = "चालू मालमत्ता", Nature = "ASSET", SubtotalFlag = true });
                int gInc = svc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "G_INC", GroupName = "Direct Income", Nature = "INCOME" });

                int defCashId = svc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1001", AccountName = "Cash-in-Hand", IsBankOrCash = true, IsDefaultAccount = true });
                int bankId = svc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1002", AccountName = "SBI Bank", BalanceSheetName = "Bank Balances", OpeningBalance = 50000m, IsBankOrCash = true });
                int maintId = svc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gInc, AccountCode = "4001", AccountName = "Maintenance Charges" });

                var paged = svc.SearchAccounts(soc.SocietyId, "FY_2025_26", search: "Bank", page: 1, pageSize: 10);
                bool defaultProtected = false;
                try { svc.DeleteAccount(soc.SocietyId, "FY_2025_26", defCashId); }
                catch (InvalidOperationException) { defaultProtected = true; }

                bool dupBlocked = false;
                try { svc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1001", AccountName = "Dup Cash" }); }
                catch { dupBlocked = true; }

                results.Add(new MasterTestResult
                {
                    TestName = "1. Group/Account CRUD, Search, Pagination & Default Protection",
                    Status = paged.TotalCount == 1 && paged.Items[0].AccountCode == "1002" && defaultProtected && dupBlocked ? "PASS" : "FAIL",
                    Details = $"SearchCount={paged.TotalCount}, DefaultProtected={defaultProtected}, DupBlocked={dupBlocked}"
                });

                // 2. GST, Billing Setup, Vendor, Fixed Asset
                int gstId = svc.CreateGst(soc.SocietyId, "FY_2025_26", new GstMasterDto { HsnSacCode = "9995", Description = "Society Maintenance", CgstRate = 9m, SgstRate = 9m, IgstRate = 18m, EffectiveFrom = "2025-04-01" });
                int btId = svc.CreateBillTypeAndMatrix(soc.SocietyId, "FY_2025_26", "MAINT", "Monthly Maintenance", maintId, 3.50m, "SQFT");
                int vendId = svc.CreateVendor(soc.SocietyId, "FY_2025_26", new VendorDto { VendorCode = "V001", VendorName = "Otis Elevators", TdsSection = "194C", TdsRate = 2m, BankName = "HDFC", BankIfsc = "HDFC0001" });
                int assetId = svc.CreateFixedAsset(soc.SocietyId, "FY_2025_26", new FixedAssetDto { AssetCode = "FA01", AssetName = "Main Lift", Category = "Machinery", AccountId = bankId, PurchaseDate = "2025-04-10", GrossCost = 1200000m, UsefulLifeYears = 15, DepreciationMethod = "SLM", DepreciationRate = 6.67m });

                // 3. Closed FY blocks Master writes + Audit trail check
                new FinancialYearLifecycleService(manager).CloseFinancialYear(soc.SocietyId, "FY_2025_26");
                bool closedBlocked = false;
                try { svc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "G_NEW", GroupName = "Should Fail", Nature = "ASSET" }); }
                catch (InvalidOperationException) { closedBlocked = true; }

                int auditCount = 0;
                using (var conn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = soc.SocietyId, FYCode = "FY_2025_26", OperationType = "AUDIT_CNT" }))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM MasterAuditLog;";
                    auditCount = Convert.ToInt32(cmd.ExecuteScalar());
                }

                results.Add(new MasterTestResult
                {
                    TestName = "2. GST, Billing, Vendor, Fixed Asset, Closed-FY Guard & Audit",
                    Status = gstId > 0 && btId > 0 && vendId > 0 && assetId > 0 && closedBlocked && auditCount >= 8 ? "PASS" : "FAIL",
                    Details = $"GST={gstId}, BillType={btId}, Vendor={vendId}, Asset={assetId}, ClosedBlocked={closedBlocked}, AuditEntries={auditCount}"
                });
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (Directory.Exists(tempBase)) Directory.Delete(tempBase, recursive: true); } catch { }
            }

            return results;
        }
    }
}
