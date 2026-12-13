using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Master;
using JeevikaERP.Database.Modules;
using JeevikaERP.Database.SocietyCore;
using JeevikaERP.Database.Transaction;

namespace JeevikaERP.Database.Integrity
{
    public sealed class ModulesTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class Prompt7ModulesVerificationSuite
    {
        public static List<ModulesTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<ModulesTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p7m_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_MOD", "Modules Test CHS", "REG-MOD");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                var rptSvc = new UnifiedReportingService(manager);

                // 1. Empty reports must return 0 rows (no fake sample data!)
                var emptyTb = rptSvc.GetTrialBalance(soc.SocietyId, "FY_2025_26");
                var emptyOut = rptSvc.GetMemberOutstandingReport(soc.SocietyId, "FY_2025_26");
                results.Add(new ModulesTestResult
                {
                    TestName = "1. Empty Reports Return Zero Fake Rows",
                    Status = emptyTb.Count == 0 && emptyOut.Count == 0 ? "PASS" : "FAIL",
                    Details = $"EmptyTrialBalance={emptyTb.Count}, EmptyMemberOutstanding={emptyOut.Count}"
                });

                // Seed Society Core + Masters + Transactions
                var (_, m1Uid) = new SocietyCoreService(manager).CreateMember(soc.SocietyId, new MemberDto { MemberCode = "M001", MemberName = "Kiran Rao" });
                var (_, m2Uid) = new SocietyCoreService(manager).CreateMember(soc.SocietyId, new MemberDto { MemberCode = "M002", MemberName = "Anita Verma" });

                var mSvc = new MasterDataService(manager);
                int gAsset = mSvc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "AST", GroupName = "Assets", Nature = "ASSET" });
                int gInc = mSvc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "INC", GroupName = "Income", Nature = "INCOME" });
                int gExp = mSvc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "EXP", GroupName = "Expenses", Nature = "EXPENSE" });

                int bankId = mSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1002", AccountName = "Bank", IsBankOrCash = true });
                int memRecId = mSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1101", AccountName = "Member Receivable" });
                int maintId = mSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gInc, AccountCode = "4001", AccountName = "Maintenance" });
                int expId = mSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gExp, AccountCode = "5001", AccountName = "Electricity" });
                int btId = mSvc.CreateBillTypeAndMatrix(soc.SocietyId, "FY_2025_26", "MAINT", "Monthly Maint", maintId, 1000m, "FIXED");

                // 2. Billing & Interest (reproducible + Zero-Wise exemption)
                var biSvc = new BillingInterestService(manager);
                int schedId = biSvc.CreateBillSchedule(soc.SocietyId, "FY_2025_26", btId, "Apr-2025", "MONTHLY", "2025-04-01", "2025-04-15");
                biSvc.ConfigureInterestRule(soc.SocietyId, "FY_2025_26", "SIMPLE", 21m, 15, "NEAREST_RUPEE");
                biSvc.AddZeroInterestExemption(soc.SocietyId, "FY_2025_26", m2Uid, "2025-04-01", "2026-03-31", "Committee Waiver", "RES-12", "SECRETARY");

                decimal intM1 = biSvc.CalculateAndRecordInterest(soc.SocietyId, "FY_2025_26", m1Uid, null, 10000m, 21m, 30, "2025-05-15");
                decimal intM2 = biSvc.CalculateAndRecordInterest(soc.SocietyId, "FY_2025_26", m2Uid, null, 10000m, 21m, 30, "2025-05-15");
                results.Add(new ModulesTestResult
                {
                    TestName = "2. Billing Schedule & Interest Calculator (with Zero-Wise)",
                    Status = schedId > 0 && intM1 > 0m && intM2 == 0m ? "PASS" : "FAIL",
                    Details = $"SchedId={schedId}, M1Interest={intM1:F2}, M2Exempted={intM2:F2}"
                });

                // 3. Statutory FY & Communication (no plaintext secret in FY DB)
                var scSvc = new StatutoryAndCommService(manager);
                int invId = scSvc.AddInvestment(soc.SocietyId, "FY_2025_26", "Saraswat Bank", "INV-101", "FD", 250000m, 7.1m, "2025-04-01", "2026-04-01");
                scSvc.RecordSinkingFundEntry(soc.SocietyId, "FY_2025_26", m1Uid, "SF-01", "2025-04-05", 500m, "Monthly Sinking Fund");
                scSvc.SaveAuditFormEntry(soc.SocietyId, "FY_2025_26", "FORM_1", "SEC_A", "Cash & Bank", 250000m);
                scSvc.ConfigureChannel(soc.SocietyId, "FY_2025_26", "WHATSAPP", "+919800000000", "MetaCloud", "SUPER_SECRET_WA_TOKEN_999");
                scSvc.SaveTemplateAndLogMessage(soc.SocietyId, "FY_2025_26", "WHATSAPP", "BILL_ALERT", "Bill Ready", "Your bill is ready", m1Uid, "+919811111111", "Your bill is ready");

                string commConfigDump = "";
                using (var c = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = soc.SocietyId, FYCode = "FY_2025_26", OperationType = "CHECK_SEC" }))
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "SELECT CredentialRefKey FROM CommChannelConfig WHERE Channel = 'WHATSAPP';";
                    commConfigDump = Convert.ToString(cmd.ExecuteScalar()) ?? "";
                }
                bool secretProtected = !commConfigDump.Contains("SUPER_SECRET_WA_TOKEN_999") && commConfigDump.StartsWith("COMM_");
                results.Add(new ModulesTestResult
                {
                    TestName = "3. Statutory FY & Secure Communication Config",
                    Status = invId > 0 && secretProtected ? "PASS" : "FAIL",
                    Details = $"InvId={invId}, SecretStoredOutsideBusinessDB={secretProtected}"
                });

                // 4. Real Accounting & Member Reports Reconciliation
                var txSvc = new TransactionAccountingService(manager);
                var (billId, _, _) = txSvc.PostMemberBill(soc.SocietyId, "FY_2025_26", new MemberBillRequestDto
                {
                    BillTypeId = btId,
                    MemberUid = m1Uid,
                    BillingPeriod = "Apr-2025",
                    MemberReceivableAccountId = memRecId,
                    Heads = new() { (maintId, 2000m, 0m) }
                });
                txSvc.PostMemberReceipt(soc.SocietyId, "FY_2025_26", new MemberReceiptRequestDto
                {
                    MemberUid = m1Uid,
                    CashBankAccountId = bankId,
                    MemberReceivableAccountId = memRecId,
                    ReceivedAmount = 1200m,
                    Allocations = new() { (billId, 1200m) }
                });
                txSvc.PostVoucher(soc.SocietyId, "FY_2025_26", new VoucherRequestDto
                {
                    VoucherType = "PAYMENT",
                    Lines = new() { new() { AccountId = expId, DrAmount = 500m, TdsAmount = 10m }, new() { AccountId = bankId, CrAmount = 500m } }
                });

                var tb = rptSvc.GetTrialBalance(soc.SocietyId, "FY_2025_26");
                var sumDr = tb.Sum(x => x.DebitBalance);
                var sumCr = tb.Sum(x => x.CreditBalance);
                var (assets, liabPlusSurplus) = rptSvc.GetBalanceSheetSummary(soc.SocietyId, "FY_2025_26");
                var memOut = rptSvc.GetMemberOutstandingReport(soc.SocietyId, "FY_2025_26");
                var (_, totalTds, _) = rptSvc.GetAdditionalReportSummary(soc.SocietyId, "FY_2025_26");

                // 5. Utilities
                var utilSvc = new UtilitiesService(manager);
                utilSvc.RegisterNewVoucherType(soc.SocietyId, "FY_2025_26", "PETTY", "PC/");
                utilSvc.SetDefaultGroup(soc.SocietyId, "FY_2025_26", "DEFAULT_BANK", gAsset, bankId);
                var (isBal, diff) = utilSvc.CheckDifference(soc.SocietyId, "FY_2025_26");
                int noteId = utilSvc.SaveUserQuickNote("ADMIN", "Audit Note", "Verify April TDS");

                results.Add(new ModulesTestResult
                {
                    TestName = "4. Reports Reconciliation (TB, BS, Member, TDS) & Utilities",
                    Status = sumDr == sumCr && assets == liabPlusSurplus && memOut.Count == 1 && memOut[0].OutstandingAmount == 800m && totalTds == 10m && isBal && noteId > 0 ? "PASS" : "FAIL",
                    Details = $"TB({sumDr:F2}=={sumCr:F2}), BS({assets:F2}=={liabPlusSurplus:F2}), MemOut={memOut[0].OutstandingAmount:F2}, TDS={totalTds:F2}, Diff={diff:F2}"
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
