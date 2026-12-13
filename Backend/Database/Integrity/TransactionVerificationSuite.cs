using System;
using System.Collections.Generic;
using System.IO;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Master;
using JeevikaERP.Database.SocietyCore;
using JeevikaERP.Database.Transaction;

namespace JeevikaERP.Database.Integrity
{
    public sealed class TransactionTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class TransactionVerificationSuite
    {
        public static List<TransactionTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<TransactionTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_p6_tx_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var soc = manager.RegisterAndInitializeSociety("SOC_TX", "Transaction Test CHS", "REG-TX");
                manager.CreateFinancialYearDatabase(soc.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);

                var socSvc = new SocietyCoreService(manager);
                var (_, memberUid) = socSvc.CreateMember(soc.SocietyId, new MemberDto { MemberCode = "M001", MemberName = "Neha Joshi" });

                var masterSvc = new MasterDataService(manager);
                int gAsset = masterSvc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "AST", GroupName = "Assets", Nature = "ASSET" });
                int gInc = masterSvc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "INC", GroupName = "Income", Nature = "INCOME" });
                int gExp = masterSvc.CreateGroup(soc.SocietyId, "FY_2025_26", new GroupDto { GroupCode = "EXP", GroupName = "Expenses", Nature = "EXPENSE" });

                int cashId = masterSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1001", AccountName = "Cash", IsBankOrCash = true });
                int bankId = masterSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1002", AccountName = "SBI Bank", IsBankOrCash = true });
                int memRecId = masterSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1101", AccountName = "Member Receivable" });
                int maintId = masterSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gInc, AccountCode = "4001", AccountName = "Maintenance Income" });
                int fdAcctId = masterSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gAsset, AccountCode = "1201", AccountName = "Fixed Deposits" });
                int intIncId = masterSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gInc, AccountCode = "4005", AccountName = "FD Interest Income" });
                int expId = masterSvc.CreateAccount(soc.SocietyId, "FY_2025_26", new AccountDto { GroupId = gExp, AccountCode = "5001", AccountName = "Repairs Expense" });

                int btId = masterSvc.CreateBillTypeAndMatrix(soc.SocietyId, "FY_2025_26", "MAINT", "Maintenance", maintId, 1000m, "FIXED");
                int vendId = masterSvc.CreateVendor(soc.SocietyId, "FY_2025_26", new VendorDto { VendorCode = "V01", VendorName = "ABC Contractors" });

                var txSvc = new TransactionAccountingService(manager);

                // 1. Unbalanced rejection & Atomic Rollback on mid-posting failure
                bool unbalancedRejected = false;
                try
                {
                    txSvc.PostVoucher(soc.SocietyId, "FY_2025_26", new VoucherRequestDto
                    {
                        VoucherType = "JV",
                        Lines = new() { new() { AccountId = cashId, DrAmount = 100m }, new() { AccountId = maintId, CrAmount = 90m } }
                    });
                }
                catch (InvalidOperationException) { unbalancedRejected = true; }

                bool rollbackOk = false;
                try
                {
                    txSvc.PostVoucher(soc.SocietyId, "FY_2025_26", new VoucherRequestDto
                    {
                        VoucherType = "PAYMENT",
                        Lines = new() { new() { AccountId = expId, DrAmount = 500m }, new() { AccountId = cashId, CrAmount = 500m } }
                    }, simulateMidFailure: true);
                }
                catch (InvalidOperationException)
                {
                    rollbackOk = txSvc.GetPostedAccountBalance(soc.SocietyId, "FY_2025_26", expId) == 0m;
                }

                results.Add(new TransactionTestResult
                {
                    TestName = "1. Unbalanced Rejection & Mid-Failure Atomic Rollback",
                    Status = unbalancedRejected && rollbackOk ? "PASS" : "FAIL",
                    Details = $"UnbalancedRejected={unbalancedRejected}, AtomicRollback={rollbackOk}"
                });

                // 2. Draft isolation, Approve/Post, Posted Immutability & Idempotency
                var draft = txSvc.PostVoucher(soc.SocietyId, "FY_2025_26", new VoucherRequestDto
                {
                    VoucherType = "CONTRA",
                    SaveAsDraft = true,
                    IdempotencyKey = "CONTRA-KEY-001",
                    Lines = new() { new() { AccountId = bankId, DrAmount = 2000m }, new() { AccountId = cashId, CrAmount = 2000m } }
                });
                bool draftNotInLedger = txSvc.GetPostedAccountBalance(soc.SocietyId, "FY_2025_26", bankId) == 0m;
                txSvc.ApproveAndPostDraftVoucher(soc.SocietyId, "FY_2025_26", draft.VoucherId, "ADMIN");
                bool postedInLedger = txSvc.GetPostedAccountBalance(soc.SocietyId, "FY_2025_26", bankId) == 2000m;

                var dupHit = txSvc.PostVoucher(soc.SocietyId, "FY_2025_26", new VoucherRequestDto
                {
                    VoucherType = "CONTRA",
                    IdempotencyKey = "CONTRA-KEY-001",
                    Lines = new() { new() { AccountId = bankId, DrAmount = 2000m }, new() { AccountId = cashId, CrAmount = 2000m } }
                });

                bool postedImmutable = false;
                try { txSvc.BlockMutationOnPostedVoucher(soc.SocietyId, "FY_2025_26", draft.VoucherId); }
                catch (InvalidOperationException) { postedImmutable = true; }

                results.Add(new TransactionTestResult
                {
                    TestName = "2. Draft Isolation, Approval, Idempotency & Immutability",
                    Status = draftNotInLedger && postedInLedger && dupHit.WasIdempotentHit && postedImmutable ? "PASS" : "FAIL",
                    Details = $"DraftIsolated={draftNotInLedger}, PostedBal={postedInLedger}, Idempotent={dupHit.WasIdempotentHit}, Immutable={postedImmutable}"
                });

                // 3. Member Bill -> Receipt (Allocation + Advance) -> Receipt Reversal
                var (billId, billNo, _) = txSvc.PostMemberBill(soc.SocietyId, "FY_2025_26", new MemberBillRequestDto
                {
                    BillTypeId = btId,
                    MemberUid = memberUid,
                    BillingPeriod = "Apr-2025",
                    MemberReceivableAccountId = memRecId,
                    Heads = new() { (maintId, 1500m, 0m) }
                });
                var (rcpId, rcpNo, adv) = txSvc.PostMemberReceipt(soc.SocietyId, "FY_2025_26", new MemberReceiptRequestDto
                {
                    MemberUid = memberUid,
                    CashBankAccountId = bankId,
                    MemberReceivableAccountId = memRecId,
                    ReceivedAmount = 2000m,
                    Allocations = new() { (billId, 1500m) }
                });
                txSvc.ReverseMemberReceipt(soc.SocietyId, "FY_2025_26", rcpId, "2025-05-05", "Cheque Bounced", bankId, memRecId);

                decimal billPaidAfterRev = -1m;
                using (var conn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.FinancialYear, SocietyId = soc.SocietyId, FYCode = "FY_2025_26", OperationType = "CHECK_REV" }))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT PaidAmount FROM SocMemberBill WHERE BillId = @b;";
                    cmd.Parameters.AddWithValue("@b", billId);
                    billPaidAfterRev = Convert.ToDecimal(cmd.ExecuteScalar());
                }

                results.Add(new TransactionTestResult
                {
                    TestName = "3. Member Bill, Receipt Allocation/Advance & Reversal",
                    Status = adv == 500m && billPaidAfterRev == 0m ? "PASS" : "FAIL",
                    Details = $"Bill={billNo}, Rcp={rcpNo}, Advance={adv}, PaidAfterReversal={billPaidAfterRev}"
                });

                // 4. Bank Reco, FD + Accrual, Purchase Order & Full Accounting Diagnostics
                txSvc.ReconcileBankEntry(soc.SocietyId, "FY_2025_26", bankId, 1, "STMT-001", "2025-04-10", "2025-04-09", 2000m);
                int fdId = txSvc.CreateFixedDepositAndAccrue(soc.SocietyId, "FY_2025_26", "SBI", "FD-9001", 100000m, 7.25m, "2025-04-01", "2026-03-31", fdAcctId, intIncId, 7250m);
                int poId = txSvc.CreatePurchaseOrder(soc.SocietyId, "FY_2025_26", vendId, "2025-04-15", "Lift AMC", 1m, 25000m, 4500m);

                var diag = new IntegrityDiagnosticsEngine().RunFullDiagnostics(manager, soc.SocietyId, "FY_2025_26");
                results.Add(new TransactionTestResult
                {
                    TestName = "4. Bank Reco, FD Accrual, PO & Full Accounting Diagnostics",
                    Status = fdId > 0 && poId > 0 && diag.IsHealthy ? "PASS" : "FAIL",
                    Details = $"FD={fdId}, PO={poId}, DiagnosticsHealthy={diag.IsHealthy} (Checks={diag.ChecksExecuted})"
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
