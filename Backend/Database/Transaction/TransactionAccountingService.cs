using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using JeevikaERP.Database.FinancialYear;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.Transaction
{
    public sealed class VoucherLineDto
    {
        public int AccountId { get; set; }
        public string? MemberUid { get; set; }
        public decimal DrAmount { get; set; }
        public decimal CrAmount { get; set; }
        public string? Narration { get; set; }
        public string? InstrumentNo { get; set; }
        public string? InstrumentDate { get; set; }
        public decimal TdsAmount { get; set; }
        public decimal GstAmount { get; set; }
    }

    public sealed class VoucherRequestDto
    {
        public string VoucherType { get; set; } = "JV";
        public string VoucherDate { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-dd");
        public string? ReferenceNo { get; set; }
        public string? Narration { get; set; }
        public string? IdempotencyKey { get; set; }
        public bool SaveAsDraft { get; set; }
        public List<VoucherLineDto> Lines { get; set; } = new();
    }

    public sealed class VoucherResultDto
    {
        public int VoucherId { get; set; }
        public string VoucherNo { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public bool WasIdempotentHit { get; set; }
    }

    public sealed class MemberBillRequestDto
    {
        public int BillTypeId { get; set; }
        public string MemberUid { get; set; } = string.Empty;
        public string? PropertyUid { get; set; }
        public string BillingPeriod { get; set; } = string.Empty;
        public string BillDate { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-dd");
        public string? DueDate { get; set; }
        public int MemberReceivableAccountId { get; set; }
        public List<(int IncomeAccountId, decimal Amount, decimal TaxAmount)> Heads { get; set; } = new();
        public decimal InterestAmount { get; set; }
        public int? InterestAccountId { get; set; }
        public string? IdempotencyKey { get; set; }
    }

    public sealed class MemberReceiptRequestDto
    {
        public string MemberUid { get; set; } = string.Empty;
        public string ReceiptDate { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-dd");
        public string PaymentMode { get; set; } = "BANK";
        public int CashBankAccountId { get; set; }
        public int MemberReceivableAccountId { get; set; }
        public string? InstrumentNo { get; set; }
        public string? InstrumentDate { get; set; }
        public string? ReferenceNo { get; set; }
        public decimal ReceivedAmount { get; set; }
        public List<(int BillId, decimal AllocateAmount)> Allocations { get; set; } = new();
        public string? IdempotencyKey { get; set; }
    }

    /// <summary>
    /// Double-entry accounting transaction engine for Financial-Year SQLite databases.
    /// Enforces fixed-precision decimal math, atomic posting, draft isolation, posted immutability,
    /// idempotency, concurrency-safe FY numbering, and cross-DB MemberUid validation.
    /// </summary>
    public sealed class TransactionAccountingService
    {
        private readonly DatabaseManager _dbManager;
        private readonly FinancialYearLifecycleService _fyLifecycle;

        public TransactionAccountingService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
            _fyLifecycle = new FinancialYearLifecycleService(_dbManager);
        }

        // ── 1. ACCOUNTING VOUCHERS (PAYMENT, RECEIPT, CONTRA, JV, OTHER_RECEIPT) ──
        public VoucherResultDto PostVoucher(int societyId, string fyCode, VoucherRequestDto req, string userName = "ADMIN", bool simulateMidFailure = false)
        {
            if (req.Lines == null || req.Lines.Count < 2)
                throw new ArgumentException("A double-entry voucher requires at least 2 lines.");

            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);

            // Fixed-precision decimal validation
            decimal totalDr = 0m, totalCr = 0m;
            foreach (var line in req.Lines)
            {
                if (line.DrAmount < 0m || line.CrAmount < 0m)
                    throw new ArgumentException("Negative amounts are not allowed on voucher lines.");
                if (line.DrAmount > 0m && line.CrAmount > 0m)
                    throw new ArgumentException("A single voucher line cannot have both Debit and Credit amounts.");
                totalDr += decimal.Round(line.DrAmount, 2, MidpointRounding.AwayFromZero);
                totalCr += decimal.Round(line.CrAmount, 2, MidpointRounding.AwayFromZero);
            }

            if (totalDr <= 0m || totalDr != totalCr)
                throw new InvalidOperationException($"Voucher is unbalanced: Total Dr ({totalDr:F2}) must equal Total Cr ({totalCr:F2}) and be > 0.");

            var fyDbPath = _dbManager.Paths.ResolveFullPath(
                _dbManager.Registry.GetDatabaseEntry(DatabaseTier.FinancialYear, societyId, DatabasePathResolver.NormalizeFyCode(fyCode))!.RelativeDbPath);

            return _dbManager.Locks.ExecuteLocked(fyDbPath, () =>
            {
                using var conn = OpenFy(societyId, fyCode, $"TX_{req.VoucherType}", userName);

                // Idempotency check
                if (!string.IsNullOrWhiteSpace(req.IdempotencyKey))
                {
                    using var idemCmd = conn.CreateCommand();
                    idemCmd.CommandText = "SELECT VoucherId, VoucherNo, Status, TotalAmount FROM SocVoucherHeader WHERE IdempotencyKey = @ik LIMIT 1;";
                    idemCmd.Parameters.AddWithValue("@ik", req.IdempotencyKey);
                    using var r = idemCmd.ExecuteReader();
                    if (r.Read())
                    {
                        return new VoucherResultDto
                        {
                            VoucherId = r.GetInt32(0),
                            VoucherNo = r.GetString(1),
                            Status = r.GetString(2),
                            TotalAmount = r.GetDecimal(3),
                            WasIdempotentHit = true
                        };
                    }
                }

                using var tx = conn.BeginTransaction();
                try
                {
                    var voucherNo = GenerateNextDocNo(conn, tx, req.VoucherType);
                    var status = req.SaveAsDraft ? "DRAFT" : "POSTED";

                    int voucherId;
                    using (var hCmd = conn.CreateCommand())
                    {
                        hCmd.Transaction = tx;
                        hCmd.CommandText = @"
                            INSERT INTO SocVoucherHeader
                                (VoucherUid, VoucherType, VoucherNo, VoucherDate, EntryDate, ReferenceNo, Narration, TotalAmount, Status, IdempotencyKey, CreatedBy, PostedBy, PostedAtUtc)
                            VALUES
                                (@uid, @vt, @vno, @vdt, @edt, @ref, @nar, @tot, @st, @ik, @cb, @pb, @pat);
                            SELECT last_insert_rowid();";
                        hCmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                        hCmd.Parameters.AddWithValue("@vt", req.VoucherType.ToUpperInvariant());
                        hCmd.Parameters.AddWithValue("@vno", voucherNo);
                        hCmd.Parameters.AddWithValue("@vdt", req.VoucherDate);
                        hCmd.Parameters.AddWithValue("@edt", DateTime.UtcNow.ToString("yyyy-MM-dd"));
                        hCmd.Parameters.AddWithValue("@ref", (object?)req.ReferenceNo ?? DBNull.Value);
                        hCmd.Parameters.AddWithValue("@nar", (object?)req.Narration ?? DBNull.Value);
                        hCmd.Parameters.AddWithValue("@tot", totalDr);
                        hCmd.Parameters.AddWithValue("@st", status);
                        hCmd.Parameters.AddWithValue("@ik", (object?)req.IdempotencyKey ?? DBNull.Value);
                        hCmd.Parameters.AddWithValue("@cb", userName);
                        hCmd.Parameters.AddWithValue("@pb", status == "POSTED" ? userName : DBNull.Value);
                        hCmd.Parameters.AddWithValue("@pat", status == "POSTED" ? DateTime.UtcNow.ToString("O") : DBNull.Value);
                        voucherId = Convert.ToInt32(hCmd.ExecuteScalar());
                    }

                    int lineNo = 1;
                    foreach (var line in req.Lines)
                    {
                        if (simulateMidFailure && lineNo == 2)
                            throw new InvalidOperationException("Simulated mid-posting failure to verify atomic rollback.");

                        using var dCmd = conn.CreateCommand();
                        dCmd.Transaction = tx;
                        dCmd.CommandText = @"
                            INSERT INTO SocVoucherDetail
                                (VoucherId, LineNo, AccountId, MemberUid, DrAmount, CrAmount, Narration, InstrumentNo, InstrumentDate, TdsAmount, GstAmount)
                            VALUES
                                (@vid, @ln, @aid, @muid, @dr, @cr, @nar, @ino, @idt, @tds, @gst);";
                        dCmd.Parameters.AddWithValue("@vid", voucherId);
                        dCmd.Parameters.AddWithValue("@ln", lineNo++);
                        dCmd.Parameters.AddWithValue("@aid", line.AccountId);
                        dCmd.Parameters.AddWithValue("@muid", (object?)line.MemberUid ?? DBNull.Value);
                        dCmd.Parameters.AddWithValue("@dr", decimal.Round(line.DrAmount, 2, MidpointRounding.AwayFromZero));
                        dCmd.Parameters.AddWithValue("@cr", decimal.Round(line.CrAmount, 2, MidpointRounding.AwayFromZero));
                        dCmd.Parameters.AddWithValue("@nar", (object?)line.Narration ?? DBNull.Value);
                        dCmd.Parameters.AddWithValue("@ino", (object?)line.InstrumentNo ?? DBNull.Value);
                        dCmd.Parameters.AddWithValue("@idt", (object?)line.InstrumentDate ?? DBNull.Value);
                        dCmd.Parameters.AddWithValue("@tds", decimal.Round(line.TdsAmount, 2, MidpointRounding.AwayFromZero));
                        dCmd.Parameters.AddWithValue("@gst", decimal.Round(line.GstAmount, 2, MidpointRounding.AwayFromZero));
                        dCmd.ExecuteNonQuery();
                    }

                    LogTxAudit(conn, tx, userName, status == "DRAFT" ? "SAVE_DRAFT" : "POST", req.VoucherType, voucherNo, new { voucherId, totalDr });
                    tx.Commit();

                    return new VoucherResultDto
                    {
                        VoucherId = voucherId,
                        VoucherNo = voucherNo,
                        Status = status,
                        TotalAmount = totalDr
                    };
                }
                catch
                {
                    try { tx.Rollback(); } catch { }
                    throw;
                }
            });
        }

        public void ApproveAndPostDraftVoucher(int societyId, string fyCode, int voucherId, string approverName)
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "TX_APPROVE_DRAFT", approverName);
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    UPDATE SocVoucherHeader
                    SET Status = 'POSTED', IsChecked = 1, ApprovedBy = @by, ApprovedAtUtc = @ts, PostedBy = @by, PostedAtUtc = @ts
                    WHERE VoucherId = @vid AND Status = 'DRAFT';";
                cmd.Parameters.AddWithValue("@by", approverName);
                cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValue("@vid", voucherId);
                if (cmd.ExecuteNonQuery() == 0)
                    throw new InvalidOperationException($"Voucher {voucherId} is not in DRAFT state.");
            }
            LogTxAudit(conn, tx, approverName, "APPROVE_POST", "VOUCHER", voucherId.ToString(), new { voucherId });
            tx.Commit();
        }

        public void BlockMutationOnPostedVoucher(int societyId, string fyCode, int voucherId)
        {
            using var conn = OpenFy(societyId, fyCode, "TX_CHECK_MUTATION");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Status, VoucherNo FROM SocVoucherHeader WHERE VoucherId = @vid;";
            cmd.Parameters.AddWithValue("@vid", voucherId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new KeyNotFoundException($"Voucher {voucherId} not found.");
            if (string.Equals(r.GetString(0), "POSTED", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Posted voucher '{r.GetString(1)}' is immutable and cannot be edited or deleted. Use a reversal or adjustment voucher.");
        }

        public decimal GetPostedAccountBalance(int societyId, string fyCode, int accountId)
        {
            using var conn = OpenFy(societyId, fyCode, "TX_LEDGER_BAL");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT COALESCE(SUM(d.DrAmount - d.CrAmount), 0)
                FROM SocVoucherDetail d
                JOIN SocVoucherHeader h ON h.VoucherId = d.VoucherId
                WHERE d.AccountId = @aid AND h.Status = 'POSTED';";
            cmd.Parameters.AddWithValue("@aid", accountId);
            return Convert.ToDecimal(cmd.ExecuteScalar());
        }

        // ── 2. MEMBER BILLING ─────────────────────────────────────
        public (int BillId, string BillNo, int VoucherId) PostMemberBill(int societyId, string fyCode, MemberBillRequestDto req, string userName = "ADMIN")
        {
            ValidateMemberExistsInSocietyCore(societyId, req.MemberUid);
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);

            decimal subTotal = 0m, taxTotal = 0m;
            foreach (var h in req.Heads)
            {
                subTotal += decimal.Round(h.Amount, 2, MidpointRounding.AwayFromZero);
                taxTotal += decimal.Round(h.TaxAmount, 2, MidpointRounding.AwayFromZero);
            }
            decimal interest = decimal.Round(req.InterestAmount, 2, MidpointRounding.AwayFromZero);
            decimal grandTotal = subTotal + taxTotal + interest;

            // Build balanced voucher lines
            var vLines = new List<VoucherLineDto>
            {
                new() { AccountId = req.MemberReceivableAccountId, MemberUid = req.MemberUid, DrAmount = grandTotal, Narration = "Member Bill Receivable" }
            };
            foreach (var h in req.Heads)
                vLines.Add(new() { AccountId = h.IncomeAccountId, MemberUid = req.MemberUid, CrAmount = h.Amount + h.TaxAmount, Narration = "Bill Head Income" });
            if (interest > 0m && req.InterestAccountId.HasValue)
                vLines.Add(new() { AccountId = req.InterestAccountId.Value, MemberUid = req.MemberUid, CrAmount = interest, Narration = "Interest Income" });

            var vRes = PostVoucher(societyId, fyCode, new VoucherRequestDto
            {
                VoucherType = "BILL",
                VoucherDate = req.BillDate,
                Narration = $"Member Bill ({req.BillingPeriod})",
                IdempotencyKey = req.IdempotencyKey,
                Lines = vLines
            }, userName);

            using var conn = OpenFy(societyId, fyCode, "TX_MEMBER_BILL", userName);
            using var tx = conn.BeginTransaction();
            var billNo = GenerateNextDocNo(conn, tx, "BILL_DOC");
            int billId;
            using (var bCmd = conn.CreateCommand())
            {
                bCmd.Transaction = tx;
                bCmd.CommandText = @"
                    INSERT INTO SocMemberBill
                        (BillUid, BillTypeId, BillNo, BillDate, DueDate, MemberUid, PropertyUid, BillingPeriod, PrincipalAmount, SubTotal, InterestAmount, TaxAmount, TotalAmount, PaidAmount, Status, VoucherId, CreatedBy)
                    VALUES
                        (@uid, @bt, @bno, @bdt, @ddt, @muid, @puid, @bp, @prin, @sub, @intr, @tax, @tot, 0, 'POSTED', @vid, @cb);
                    SELECT last_insert_rowid();";
                bCmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                bCmd.Parameters.AddWithValue("@bt", req.BillTypeId);
                bCmd.Parameters.AddWithValue("@bno", billNo);
                bCmd.Parameters.AddWithValue("@bdt", req.BillDate);
                bCmd.Parameters.AddWithValue("@ddt", (object?)req.DueDate ?? DBNull.Value);
                bCmd.Parameters.AddWithValue("@muid", req.MemberUid);
                bCmd.Parameters.AddWithValue("@puid", (object?)req.PropertyUid ?? DBNull.Value);
                bCmd.Parameters.AddWithValue("@bp", req.BillingPeriod);
                bCmd.Parameters.AddWithValue("@prin", subTotal);
                bCmd.Parameters.AddWithValue("@sub", subTotal);
                bCmd.Parameters.AddWithValue("@intr", interest);
                bCmd.Parameters.AddWithValue("@tax", taxTotal);
                bCmd.Parameters.AddWithValue("@tot", grandTotal);
                bCmd.Parameters.AddWithValue("@vid", vRes.VoucherId);
                bCmd.Parameters.AddWithValue("@cb", userName);
                billId = Convert.ToInt32(bCmd.ExecuteScalar());
            }

            foreach (var h in req.Heads)
            {
                using var iCmd = conn.CreateCommand();
                iCmd.Transaction = tx;
                iCmd.CommandText = "INSERT INTO SocMemberBillItem (BillId, AccountId, Amount, TaxAmount) VALUES (@bid, @aid, @amt, @tax);";
                iCmd.Parameters.AddWithValue("@bid", billId);
                iCmd.Parameters.AddWithValue("@aid", h.IncomeAccountId);
                iCmd.Parameters.AddWithValue("@amt", h.Amount);
                iCmd.Parameters.AddWithValue("@tax", h.TaxAmount);
                iCmd.ExecuteNonQuery();
            }

            tx.Commit();
            return (billId, billNo, vRes.VoucherId);
        }

        // ── 3. MEMBER RECEIPT & ALLOCATION ────────────────────────
        public (int ReceiptId, string ReceiptNo, decimal AdvanceAmount) PostMemberReceipt(int societyId, string fyCode, MemberReceiptRequestDto req, string userName = "ADMIN")
        {
            ValidateMemberExistsInSocietyCore(societyId, req.MemberUid);
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);

            decimal received = decimal.Round(req.ReceivedAmount, 2, MidpointRounding.AwayFromZero);
            decimal allocated = decimal.Round(req.Allocations.Sum(a => a.AllocateAmount), 2, MidpointRounding.AwayFromZero);
            if (allocated > received)
                throw new InvalidOperationException("Allocated amount cannot exceed received amount.");
            decimal advance = received - allocated;

            var vRes = PostVoucher(societyId, fyCode, new VoucherRequestDto
            {
                VoucherType = "RECEIPT",
                VoucherDate = req.ReceiptDate,
                ReferenceNo = req.ReferenceNo,
                Narration = $"Member Receipt ({req.PaymentMode})",
                IdempotencyKey = req.IdempotencyKey,
                Lines = new()
                {
                    new() { AccountId = req.CashBankAccountId, MemberUid = req.MemberUid, DrAmount = received, InstrumentNo = req.InstrumentNo, InstrumentDate = req.InstrumentDate },
                    new() { AccountId = req.MemberReceivableAccountId, MemberUid = req.MemberUid, CrAmount = received }
                }
            }, userName);

            using var conn = OpenFy(societyId, fyCode, "TX_MEMBER_RECEIPT", userName);
            using var tx = conn.BeginTransaction();
            var rcpNo = GenerateNextDocNo(conn, tx, "MEMBER_RCP");
            int rcpId;
            using (var rCmd = conn.CreateCommand())
            {
                rCmd.Transaction = tx;
                rCmd.CommandText = @"
                    INSERT INTO SocMemberReceipt
                        (ReceiptUid, ReceiptNo, MemberUid, ReceiptDate, PaymentMode, CashBankAccountId, InstrumentNo, InstrumentDate, ReferenceNo, ReceivedAmount, AllocatedAmount, AdvanceAmount, Status, VoucherId, CreatedBy)
                    VALUES
                        (@uid, @rno, @muid, @rdt, @pm, @cbid, @ino, @idt, @ref, @rcv, @alc, @adv, 'POSTED', @vid, @by);
                    SELECT last_insert_rowid();";
                rCmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                rCmd.Parameters.AddWithValue("@rno", rcpNo);
                rCmd.Parameters.AddWithValue("@muid", req.MemberUid);
                rCmd.Parameters.AddWithValue("@rdt", req.ReceiptDate);
                rCmd.Parameters.AddWithValue("@pm", req.PaymentMode);
                rCmd.Parameters.AddWithValue("@cbid", req.CashBankAccountId);
                rCmd.Parameters.AddWithValue("@ino", (object?)req.InstrumentNo ?? DBNull.Value);
                rCmd.Parameters.AddWithValue("@idt", (object?)req.InstrumentDate ?? DBNull.Value);
                rCmd.Parameters.AddWithValue("@ref", (object?)req.ReferenceNo ?? DBNull.Value);
                rCmd.Parameters.AddWithValue("@rcv", received);
                rCmd.Parameters.AddWithValue("@alc", allocated);
                rCmd.Parameters.AddWithValue("@adv", advance);
                rCmd.Parameters.AddWithValue("@vid", vRes.VoucherId);
                rCmd.Parameters.AddWithValue("@by", userName);
                rcpId = Convert.ToInt32(rCmd.ExecuteScalar());
            }

            foreach (var alloc in req.Allocations)
            {
                using var aCmd = conn.CreateCommand();
                aCmd.Transaction = tx;
                aCmd.CommandText = @"
                    INSERT INTO SocReceiptAllocation (ReceiptId, BillId, AllocatedAmount) VALUES (@rid, @bid, @amt);
                    UPDATE SocMemberBill SET PaidAmount = PaidAmount + @amt WHERE BillId = @bid;";
                aCmd.Parameters.AddWithValue("@rid", rcpId);
                aCmd.Parameters.AddWithValue("@bid", alloc.BillId);
                aCmd.Parameters.AddWithValue("@amt", decimal.Round(alloc.AllocateAmount, 2, MidpointRounding.AwayFromZero));
                aCmd.ExecuteNonQuery();
            }

            tx.Commit();
            return (rcpId, rcpNo, advance);
        }

        // ── 4. RECEIPT REVERSAL (Restores Bill Dues & Reverses Ledger) ──
        public int ReverseMemberReceipt(int societyId, string fyCode, int receiptId, string reversalDate, string reason, int cashBankAccountId, int memberReceivableAccountId, decimal chequeReturnCharges = 0m, string userName = "ADMIN")
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            decimal rcvAmt;
            string memberUid;

            using (var conn = OpenFy(societyId, fyCode, "TX_RCP_REV_READ", userName))
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ReceivedAmount, MemberUid, Status FROM SocMemberReceipt WHERE ReceiptId = @rid;";
                cmd.Parameters.AddWithValue("@rid", receiptId);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) throw new KeyNotFoundException($"Receipt {receiptId} not found.");
                if (r.GetString(2) == "REVERSED") throw new InvalidOperationException("Receipt is already reversed.");
                rcvAmt = r.GetDecimal(0);
                memberUid = r.GetString(1);
            }

            var revVch = PostVoucher(societyId, fyCode, new VoucherRequestDto
            {
                VoucherType = "JV",
                VoucherDate = reversalDate,
                Narration = $"Receipt Reversal: {reason}",
                Lines = new()
                {
                    new() { AccountId = memberReceivableAccountId, MemberUid = memberUid, DrAmount = rcvAmt },
                    new() { AccountId = cashBankAccountId, MemberUid = memberUid, CrAmount = rcvAmt }
                }
            }, userName);

            using var wConn = OpenFy(societyId, fyCode, "TX_RCP_REV_WRITE", userName);
            using var tx = wConn.BeginTransaction();
            int revId;
            using (var cmd = wConn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocReceiptReversal (ReversalUid, OriginalReceiptId, ReversalDate, Reason, ReversalAmount, ChequeReturnCharges, ReversalVoucherId, CreatedBy)
                    VALUES (@uid, @rid, @dt, @rsn, @amt, @chg, @vid, @by);
                    UPDATE SocMemberReceipt SET Status = 'REVERSED' WHERE ReceiptId = @rid;
                    UPDATE SocMemberBill SET PaidAmount = MAX(0, PaidAmount - COALESCE((SELECT AllocatedAmount FROM SocReceiptAllocation WHERE ReceiptId = @rid AND BillId = SocMemberBill.BillId), 0))
                    WHERE BillId IN (SELECT BillId FROM SocReceiptAllocation WHERE ReceiptId = @rid);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@rid", receiptId);
                cmd.Parameters.AddWithValue("@dt", reversalDate);
                cmd.Parameters.AddWithValue("@rsn", reason);
                cmd.Parameters.AddWithValue("@amt", rcvAmt);
                cmd.Parameters.AddWithValue("@chg", chequeReturnCharges);
                cmd.Parameters.AddWithValue("@vid", revVch.VoucherId);
                cmd.Parameters.AddWithValue("@by", userName);
                revId = Convert.ToInt32(cmd.ExecuteScalar());
            }
            LogTxAudit(wConn, tx, userName, "REVERSE_RECEIPT", "RECEIPT", receiptId.ToString(), new { rcvAmt, reason, revVch.VoucherId });
            tx.Commit();
            return revId;
        }

        // ── 5. BANK RECO, FIXED DEPOSIT & PURCHASE ORDER ──────────
        public void ReconcileBankEntry(int societyId, string fyCode, int accountId, int voucherDetailId, string statementRef, string bankDate, string bookDate, decimal amount)
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            using var conn = OpenFy(societyId, fyCode, "TX_BANK_RECO");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocBankRecoEntry (AccountId, VoucherDetailId, StatementRef, BankDate, BookDate, Amount, ClearanceStatus, BatchUid)
                VALUES (@aid, @vdid, @sref, @bdt, @bkdt, @amt, 'CLEARED', @buid);
                UPDATE SocVoucherDetail SET ClearedDate = @bdt WHERE DetailId = @vdid;";
            cmd.Parameters.AddWithValue("@aid", accountId);
            cmd.Parameters.AddWithValue("@vdid", voucherDetailId);
            cmd.Parameters.AddWithValue("@sref", statementRef);
            cmd.Parameters.AddWithValue("@bdt", bankDate);
            cmd.Parameters.AddWithValue("@bkdt", bookDate);
            cmd.Parameters.AddWithValue("@amt", amount);
            cmd.Parameters.AddWithValue("@buid", Guid.NewGuid().ToString("D"));
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public int CreateFixedDepositAndAccrue(int societyId, string fyCode, string bankName, string fdNo, decimal principal, decimal rate, string startDate, string maturityDate, int linkedAssetAcctId, int interestIncomeAcctId, decimal accruedInterest)
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            int fdId;
            using (var conn = OpenFy(societyId, fyCode, "TX_FD_CREATE"))
            using (var tx = conn.BeginTransaction())
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocFixedDeposit (FdUid, BankName, FdNumber, PrincipalAmount, InterestRate, StartDate, MaturityDate, InterestType, LinkedAccountId, Status)
                    VALUES (@uid, @bn, @fno, @prin, @rate, @sd, @md, 'CUMULATIVE', @aid, 'ACTIVE');
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@bn", bankName);
                cmd.Parameters.AddWithValue("@fno", fdNo);
                cmd.Parameters.AddWithValue("@prin", principal);
                cmd.Parameters.AddWithValue("@rate", rate);
                cmd.Parameters.AddWithValue("@sd", startDate);
                cmd.Parameters.AddWithValue("@md", maturityDate);
                cmd.Parameters.AddWithValue("@aid", linkedAssetAcctId);
                fdId = Convert.ToInt32(cmd.ExecuteScalar());
                tx.Commit();
            }

            if (accruedInterest > 0m)
            {
                var jv = PostVoucher(societyId, fyCode, new VoucherRequestDto
                {
                    VoucherType = "JV",
                    VoucherDate = maturityDate,
                    Narration = $"FD Accrued Interest ({fdNo})",
                    Lines = new()
                    {
                        new() { AccountId = linkedAssetAcctId, DrAmount = accruedInterest },
                        new() { AccountId = interestIncomeAcctId, CrAmount = accruedInterest }
                    }
                });
                using var conn = OpenFy(societyId, fyCode, "TX_FD_ACCRUAL");
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO SocFdAccruedInterest (FdId, AccrualDate, AccruedAmount, VoucherId) VALUES (@fid, @dt, @amt, @vid);";
                cmd.Parameters.AddWithValue("@fid", fdId);
                cmd.Parameters.AddWithValue("@dt", maturityDate);
                cmd.Parameters.AddWithValue("@amt", accruedInterest);
                cmd.Parameters.AddWithValue("@vid", jv.VoucherId);
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            return fdId;
        }

        public int CreatePurchaseOrder(int societyId, string fyCode, int vendorId, string poDate, string itemName, decimal qty, decimal unitPrice, decimal taxAmount)
        {
            _fyLifecycle.EnsureWritableForTransactions(societyId, fyCode);
            decimal total = decimal.Round((qty * unitPrice) + taxAmount, 2, MidpointRounding.AwayFromZero);
            using var conn = OpenFy(societyId, fyCode, "TX_PO_CREATE");
            using var tx = conn.BeginTransaction();
            var poNo = GenerateNextDocNo(conn, tx, "PO");
            int poId;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocPurchaseOrder (POUid, PONo, PODate, VendorId, TaxAmount, TotalAmount, Status)
                    VALUES (@uid, @no, @dt, @vid, @tax, @tot, 'Approved');
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@no", poNo);
                cmd.Parameters.AddWithValue("@dt", poDate);
                cmd.Parameters.AddWithValue("@vid", vendorId);
                cmd.Parameters.AddWithValue("@tax", taxAmount);
                cmd.Parameters.AddWithValue("@tot", total);
                poId = Convert.ToInt32(cmd.ExecuteScalar());
            }
            using (var iCmd = conn.CreateCommand())
            {
                iCmd.Transaction = tx;
                iCmd.CommandText = "INSERT INTO SocPurchaseOrderItem (POId, ItemName, Qty, UnitPrice, Total) VALUES (@pid, @item, @qty, @up, @tot);";
                iCmd.Parameters.AddWithValue("@pid", poId);
                iCmd.Parameters.AddWithValue("@item", itemName);
                iCmd.Parameters.AddWithValue("@qty", qty);
                iCmd.Parameters.AddWithValue("@up", unitPrice);
                iCmd.Parameters.AddWithValue("@tot", total);
                iCmd.ExecuteNonQuery();
            }
            tx.Commit();
            return poId;
        }

        private void ValidateMemberExistsInSocietyCore(int societyId, string memberUid)
        {
            if (string.IsNullOrWhiteSpace(memberUid))
                throw new ArgumentException("MemberUid is required for member transactions.");
            using var socConn = _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                OperationType = "VALIDATE_MEMBER_REF"
            });
            using var cmd = socConn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM SocMember WHERE MemberUid = @uid AND IsDeleted = 0;";
            cmd.Parameters.AddWithValue("@uid", memberUid);
            if (Convert.ToInt32(cmd.ExecuteScalar()) == 0)
                throw new InvalidOperationException($"Cross-DB validation failed: MemberUid '{memberUid}' does not exist in society-core.sqlite.");
        }

        private static string GenerateNextDocNo(SqliteConnection conn, SqliteTransaction tx, string voucherType)
        {
            var vt = voucherType.ToUpperInvariant();
            using var sel = conn.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT Prefix, NextNumber, Padding FROM TxNumberConfig WHERE VoucherType = @vt LIMIT 1;";
            sel.Parameters.AddWithValue("@vt", vt);
            string prefix = $"{vt}/";
            int nextNum = 1, pad = 4;
            using (var r = sel.ExecuteReader())
            {
                if (r.Read())
                {
                    prefix = r.IsDBNull(0) ? $"{vt}/" : r.GetString(0);
                    nextNum = r.GetInt32(1);
                    pad = r.GetInt32(2);
                }
            }
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = @"
                INSERT INTO TxNumberConfig (VoucherType, Prefix, NextNumber, Padding) VALUES (@vt, @p, @n + 1, @pad)
                ON CONFLICT(VoucherType) DO UPDATE SET NextNumber = NextNumber + 1;";
            upd.Parameters.AddWithValue("@vt", vt);
            upd.Parameters.AddWithValue("@p", prefix);
            upd.Parameters.AddWithValue("@n", nextNum);
            upd.Parameters.AddWithValue("@pad", pad);
            upd.ExecuteNonQuery();

            return $"{prefix}{nextNum.ToString().PadLeft(pad, '0')}";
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

        private static void LogTxAudit(SqliteConnection conn, SqliteTransaction tx, string user, string action, string vType, string docNo, object details)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO TransactionAuditLog (EventUid, UserName, Action, VoucherType, DocumentNo, DetailsJson)
                VALUES (@uid, @u, @act, @vt, @doc, @det);";
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@u", user);
            cmd.Parameters.AddWithValue("@act", action);
            cmd.Parameters.AddWithValue("@vt", vType);
            cmd.Parameters.AddWithValue("@doc", docNo);
            cmd.Parameters.AddWithValue("@det", JsonSerializer.Serialize(details));
            cmd.ExecuteNonQuery();
        }
    }
}
