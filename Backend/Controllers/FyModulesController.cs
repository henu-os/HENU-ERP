using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JeevikaERP.Database.Modules;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/fy-modules")]
    [Authorize]
    public class FyModulesController : ControllerBase
    {
        private string CurrentUser => User?.Identity?.Name ?? "ADMIN";

        [HttpGet("{societyId}/{fyCode}/reports/trial-balance")]
        public IActionResult GetTrialBalance(int societyId, string fyCode, [FromQuery] string? fromDate, [FromQuery] string? toDate)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var rows = new UnifiedReportingService(mgr).GetTrialBalance(societyId, fyCode, fromDate, toDate);
            return Ok(new { success = true, rows });
        }

        [HttpGet("{societyId}/{fyCode}/reports/income-expenditure")]
        public IActionResult GetIncomeExpenditure(int societyId, string fyCode)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (inc, exp, surplus) = new UnifiedReportingService(mgr).GetIncomeAndExpenditure(societyId, fyCode);
            return Ok(new { success = true, totalIncome = inc, totalExpense = exp, surplusOrDeficit = surplus });
        }

        [HttpGet("{societyId}/{fyCode}/reports/balance-sheet")]
        public IActionResult GetBalanceSheet(int societyId, string fyCode)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (assets, liab) = new UnifiedReportingService(mgr).GetBalanceSheetSummary(societyId, fyCode);
            return Ok(new { success = true, totalAssets = assets, totalLiabilitiesIncludingSurplus = liab });
        }

        [HttpGet("{societyId}/{fyCode}/reports/member-outstanding")]
        public IActionResult GetMemberOutstanding(int societyId, string fyCode)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var rows = new UnifiedReportingService(mgr).GetMemberOutstandingReport(societyId, fyCode);
            return Ok(new { success = true, rows });
        }

        [HttpGet("{societyId}/{fyCode}/utilities/check-difference")]
        public IActionResult CheckDifference(int societyId, string fyCode)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (balanced, diff) = new UtilitiesService(mgr).CheckDifference(societyId, fyCode);
            return Ok(new { success = true, isBalanced = balanced, difference = diff });
        }

        [HttpPost("utilities/quick-notes")]
        public IActionResult SaveQuickNote([FromBody] QuickNoteDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var id = new UtilitiesService(mgr).SaveUserQuickNote(CurrentUser, dto.Title, dto.Body);
            return Ok(new { success = true, noteId = id });
        }

        public sealed class QuickNoteDto { public string Title { get; set; } = ""; public string Body { get; set; } = ""; }
    }
}
