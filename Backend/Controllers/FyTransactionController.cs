using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JeevikaERP.Database.Transaction;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/fy-transactions")]
    [Authorize]
    public class FyTransactionController : ControllerBase
    {
        private string CurrentUser => User?.Identity?.Name ?? "ADMIN";

        [HttpPost("{societyId}/{fyCode}/vouchers")]
        public IActionResult PostVoucher(int societyId, string fyCode, [FromBody] VoucherRequestDto req)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new TransactionAccountingService(mgr).PostVoucher(societyId, fyCode, req, CurrentUser);
            return Ok(new { success = true, data = res });
        }

        [HttpPost("{societyId}/{fyCode}/vouchers/{voucherId}/approve")]
        public IActionResult ApproveDraft(int societyId, string fyCode, int voucherId)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            new TransactionAccountingService(mgr).ApproveAndPostDraftVoucher(societyId, fyCode, voucherId, CurrentUser);
            return Ok(new { success = true });
        }

        [HttpPost("{societyId}/{fyCode}/member-bills")]
        public IActionResult PostMemberBill(int societyId, string fyCode, [FromBody] MemberBillRequestDto req)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (bid, bno, vid) = new TransactionAccountingService(mgr).PostMemberBill(societyId, fyCode, req, CurrentUser);
            return Ok(new { success = true, billId = bid, billNo = bno, voucherId = vid });
        }

        [HttpPost("{societyId}/{fyCode}/member-receipts")]
        public IActionResult PostMemberReceipt(int societyId, string fyCode, [FromBody] MemberReceiptRequestDto req)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (rid, rno, adv) = new TransactionAccountingService(mgr).PostMemberReceipt(societyId, fyCode, req, CurrentUser);
            return Ok(new { success = true, receiptId = rid, receiptNo = rno, advanceAmount = adv });
        }
    }
}
