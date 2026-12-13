-- ============================================================
-- HENU ERP v2 — Tier 3 Migration V4: Complete Transaction Engine
-- Additive-only migration preserving all V1-V3 records.
-- ============================================================

-- 1. Extend SocVoucherHeader
ALTER TABLE SocVoucherHeader ADD COLUMN IdempotencyKey TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN EntryDate TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN ReferenceNo TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN CreatedBy TEXT DEFAULT 'ADMIN';
ALTER TABLE SocVoucherHeader ADD COLUMN UpdatedBy TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN UpdatedAtUtc TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN ApprovedBy TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN ApprovedAtUtc TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN PostedBy TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN PostedAtUtc TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN ReversalOfVoucherId INTEGER;
ALTER TABLE SocVoucherHeader ADD COLUMN ReversalReason TEXT;
ALTER TABLE SocVoucherHeader ADD COLUMN IsChecked INTEGER NOT NULL DEFAULT 0;

CREATE UNIQUE INDEX IF NOT EXISTS uidx_voucher_idempotency ON SocVoucherHeader(IdempotencyKey) WHERE IdempotencyKey IS NOT NULL;

-- 2. Extend SocVoucherDetail
ALTER TABLE SocVoucherDetail ADD COLUMN LineNo INTEGER NOT NULL DEFAULT 1;
ALTER TABLE SocVoucherDetail ADD COLUMN Narration TEXT;
ALTER TABLE SocVoucherDetail ADD COLUMN InstrumentNo TEXT;
ALTER TABLE SocVoucherDetail ADD COLUMN InstrumentDate TEXT;
ALTER TABLE SocVoucherDetail ADD COLUMN TdsAmount NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocVoucherDetail ADD COLUMN GstAmount NUMERIC(18,2) NOT NULL DEFAULT 0;

-- 3. Extend SocMemberBill & SocMemberNote
ALTER TABLE SocMemberBill ADD COLUMN PropertyUid TEXT;
ALTER TABLE SocMemberBill ADD COLUMN BillingPeriod TEXT;
ALTER TABLE SocMemberBill ADD COLUMN PrincipalAmount NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocMemberBill ADD COLUMN IdempotencyKey TEXT;
ALTER TABLE SocMemberBill ADD COLUMN VoucherId INTEGER;
ALTER TABLE SocMemberBill ADD COLUMN CreatedBy TEXT DEFAULT 'ADMIN';
ALTER TABLE SocMemberBill ADD COLUMN CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

ALTER TABLE SocMemberNote ADD COLUMN OriginalBillId INTEGER;
ALTER TABLE SocMemberNote ADD COLUMN TaxAmount NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocMemberNote ADD COLUMN AccountId INTEGER;
ALTER TABLE SocMemberNote ADD COLUMN VoucherId INTEGER;
ALTER TABLE SocMemberNote ADD COLUMN Status TEXT NOT NULL DEFAULT 'POSTED';
ALTER TABLE SocMemberNote ADD COLUMN ApprovedBy TEXT;

-- 4. Member Receipt, Allocation, Reversal & Bill Type Transfer
CREATE TABLE IF NOT EXISTS SocMemberReceipt (
    ReceiptId INTEGER PRIMARY KEY AUTOINCREMENT,
    ReceiptUid TEXT NOT NULL UNIQUE,
    ReceiptNo TEXT NOT NULL UNIQUE,
    MemberUid TEXT NOT NULL,
    ReceiptDate TEXT NOT NULL,
    PaymentMode TEXT NOT NULL DEFAULT 'BANK',
    CashBankAccountId INTEGER NOT NULL,
    InstrumentNo TEXT,
    InstrumentDate TEXT,
    ReferenceNo TEXT,
    ReceivedAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    AllocatedAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    AdvanceAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    Status TEXT NOT NULL DEFAULT 'POSTED',
    VoucherId INTEGER,
    IdempotencyKey TEXT UNIQUE,
    CreatedBy TEXT NOT NULL DEFAULT 'ADMIN',
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (CashBankAccountId) REFERENCES SocAccount(AccountId) ON DELETE RESTRICT,
    FOREIGN KEY (VoucherId) REFERENCES SocVoucherHeader(VoucherId) ON DELETE RESTRICT
);

CREATE TABLE IF NOT EXISTS SocReceiptAllocation (
    AllocationId INTEGER PRIMARY KEY AUTOINCREMENT,
    ReceiptId INTEGER NOT NULL,
    BillId INTEGER NOT NULL,
    AllocatedAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    FOREIGN KEY (ReceiptId) REFERENCES SocMemberReceipt(ReceiptId) ON DELETE CASCADE,
    FOREIGN KEY (BillId) REFERENCES SocMemberBill(BillId) ON DELETE RESTRICT
);

CREATE TABLE IF NOT EXISTS SocReceiptReversal (
    ReversalId INTEGER PRIMARY KEY AUTOINCREMENT,
    ReversalUid TEXT NOT NULL UNIQUE,
    OriginalReceiptId INTEGER NOT NULL UNIQUE,
    ReversalDate TEXT NOT NULL,
    Reason TEXT NOT NULL,
    ReversalAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    ChequeReturnCharges NUMERIC(18,2) NOT NULL DEFAULT 0,
    ReversalVoucherId INTEGER,
    CreatedBy TEXT NOT NULL DEFAULT 'ADMIN',
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (OriginalReceiptId) REFERENCES SocMemberReceipt(ReceiptId) ON DELETE RESTRICT,
    FOREIGN KEY (ReversalVoucherId) REFERENCES SocVoucherHeader(VoucherId) ON DELETE RESTRICT
);

CREATE TABLE IF NOT EXISTS SocBillTypeTransfer (
    TransferId INTEGER PRIMARY KEY AUTOINCREMENT,
    TransferUid TEXT NOT NULL UNIQUE,
    MemberUid TEXT NOT NULL,
    FromBillTypeId INTEGER NOT NULL,
    ToBillTypeId INTEGER NOT NULL,
    Amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    TransferDate TEXT NOT NULL,
    Reason TEXT,
    VoucherId INTEGER,
    FOREIGN KEY (FromBillTypeId) REFERENCES SocBillType(BillTypeId) ON DELETE RESTRICT,
    FOREIGN KEY (ToBillTypeId) REFERENCES SocBillType(BillTypeId) ON DELETE RESTRICT
);

-- 5. Banking, FD & Purchase Orders
CREATE TABLE IF NOT EXISTS SocBankRecoEntry (
    RecoEntryId INTEGER PRIMARY KEY AUTOINCREMENT,
    AccountId INTEGER NOT NULL,
    VoucherDetailId INTEGER,
    StatementRef TEXT,
    BankDate TEXT,
    BookDate TEXT,
    Amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    ClearanceStatus TEXT NOT NULL DEFAULT 'CLEARED',
    BatchUid TEXT NOT NULL,
    FOREIGN KEY (AccountId) REFERENCES SocAccount(AccountId) ON DELETE RESTRICT
);

CREATE TABLE IF NOT EXISTS SocBankStatementImport (
    ImportId INTEGER PRIMARY KEY AUTOINCREMENT,
    AccountId INTEGER NOT NULL,
    FileName TEXT NOT NULL,
    ImportedRows INTEGER NOT NULL DEFAULT 0,
    MatchedRows INTEGER NOT NULL DEFAULT 0,
    ImportedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    FOREIGN KEY (AccountId) REFERENCES SocAccount(AccountId) ON DELETE RESTRICT
);

ALTER TABLE SocFixedDeposit ADD COLUMN InterestType TEXT DEFAULT 'CUMULATIVE';
ALTER TABLE SocFixedDeposit ADD COLUMN LinkedAccountId INTEGER;
ALTER TABLE SocFixedDeposit ADD COLUMN RenewalDetails TEXT;

CREATE TABLE IF NOT EXISTS SocFdAccruedInterest (
    AccrualId INTEGER PRIMARY KEY AUTOINCREMENT,
    FdId INTEGER NOT NULL,
    AccrualDate TEXT NOT NULL,
    AccruedAmount NUMERIC(18,2) NOT NULL DEFAULT 0,
    VoucherId INTEGER,
    FOREIGN KEY (FdId) REFERENCES SocFixedDeposit(FdId) ON DELETE RESTRICT
);

ALTER TABLE SocPurchaseOrder ADD COLUMN ExpectedDeliveryDate TEXT;
ALTER TABLE SocPurchaseOrder ADD COLUMN TaxAmount NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE SocPurchaseOrder ADD COLUMN Terms TEXT;
ALTER TABLE SocPurchaseOrder ADD COLUMN ApprovedBy TEXT;

-- 6. Transaction Audit Log
CREATE TABLE IF NOT EXISTS TransactionAuditLog (
    AuditId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventUid TEXT NOT NULL UNIQUE,
    UserName TEXT NOT NULL DEFAULT 'ADMIN',
    Action TEXT NOT NULL,
    VoucherType TEXT NOT NULL,
    DocumentNo TEXT NOT NULL,
    DetailsJson TEXT,
    CreatedAtUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
