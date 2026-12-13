using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JeevikaERP.Database.Master;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/fy-masters")]
    [Authorize]
    public class MasterDataController : ControllerBase
    {
        private string CurrentUser => User?.Identity?.Name ?? "ADMIN";

        [HttpPost("{societyId}/{fyCode}/groups")]
        public IActionResult CreateGroup(int societyId, string fyCode, [FromBody] GroupDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var id = new MasterDataService(mgr).CreateGroup(societyId, fyCode, dto, CurrentUser);
            return Ok(new { success = true, groupId = id });
        }

        [HttpGet("{societyId}/{fyCode}/accounts")]
        public IActionResult SearchAccounts(int societyId, string fyCode, [FromQuery] string? search, [FromQuery] int? groupId, [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var res = new MasterDataService(mgr).SearchAccounts(societyId, fyCode, search, groupId, page, pageSize);
            return Ok(new { success = true, data = res });
        }

        [HttpPost("{societyId}/{fyCode}/accounts")]
        public IActionResult CreateAccount(int societyId, string fyCode, [FromBody] AccountDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var id = new MasterDataService(mgr).CreateAccount(societyId, fyCode, dto, CurrentUser);
            return Ok(new { success = true, accountId = id });
        }

        [HttpDelete("{societyId}/{fyCode}/accounts/{accountId}")]
        public IActionResult DeleteAccount(int societyId, string fyCode, int accountId)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            new MasterDataService(mgr).DeleteAccount(societyId, fyCode, accountId, CurrentUser);
            return Ok(new { success = true });
        }

        [HttpPost("{societyId}/{fyCode}/gst")]
        public IActionResult CreateGst(int societyId, string fyCode, [FromBody] GstMasterDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var id = new MasterDataService(mgr).CreateGst(societyId, fyCode, dto, CurrentUser);
            return Ok(new { success = true, gstId = id });
        }

        [HttpPost("{societyId}/{fyCode}/vendors")]
        public IActionResult CreateVendor(int societyId, string fyCode, [FromBody] VendorDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var id = new MasterDataService(mgr).CreateVendor(societyId, fyCode, dto, CurrentUser);
            return Ok(new { success = true, vendorId = id });
        }

        [HttpPost("{societyId}/{fyCode}/fixed-assets")]
        public IActionResult CreateFixedAsset(int societyId, string fyCode, [FromBody] FixedAssetDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var id = new MasterDataService(mgr).CreateFixedAsset(societyId, fyCode, dto, CurrentUser);
            return Ok(new { success = true, assetId = id });
        }
    }
}
