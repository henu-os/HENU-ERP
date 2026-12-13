using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JeevikaERP.Database.SocietyCore;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/society-core")]
    [Authorize]
    public class SocietyCoreController : ControllerBase
    {
        private string CurrentUser => User?.Identity?.Name ?? "ADMIN";

        [HttpGet("{societyId}/profile")]
        public IActionResult GetProfile(int societyId)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var profile = new SocietyCoreService(mgr).GetSocietyProfile(societyId);
            return profile == null ? NotFound(new { success = false }) : Ok(new { success = true, profile });
        }

        [HttpPut("{societyId}/profile")]
        public IActionResult UpdateProfile(int societyId, [FromBody] SocietyProfileDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            new SocietyCoreService(mgr).UpdateSocietyProfile(societyId, dto, CurrentUser);
            return Ok(new { success = true });
        }

        [HttpGet("{societyId}/members")]
        public IActionResult ListMembers(int societyId)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var members = new SocietyCoreService(mgr).ListMembers(societyId);
            return Ok(new { success = true, members });
        }

        [HttpPost("{societyId}/members")]
        public IActionResult CreateMember(int societyId, [FromBody] MemberDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (id, uid) = new SocietyCoreService(mgr).CreateMember(societyId, dto, CurrentUser);
            return Ok(new { success = true, memberId = id, memberUid = uid });
        }

        [HttpPost("{societyId}/properties")]
        public IActionResult CreateProperty(int societyId, [FromBody] PropertyUnitDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var id = new SocietyCoreService(mgr).CreatePropertyUnit(societyId, dto, CurrentUser);
            return Ok(new { success = true, unitId = id });
        }

        [HttpPost("{societyId}/properties/{unitId}/transfer")]
        public IActionResult TransferOwnership(int societyId, int unitId, [FromBody] TransferDto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            new SocietyCoreService(mgr).TransferPropertyOwnership(societyId, unitId, dto.NewMemberId, dto.TransferDate, dto.ResolutionNo, CurrentUser);
            return Ok(new { success = true });
        }

        [HttpDelete("{societyId}")]
        public IActionResult DeleteSociety(int societyId)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (allowed, reason) = new SocietyCoreService(mgr).ProtectDeleteSociety(societyId);
            if (!allowed) return BadRequest(new { success = false, message = reason });
            return Ok(new { success = true, message = reason });
        }

        public sealed class TransferDto
        {
            public int NewMemberId { get; set; }
            public string TransferDate { get; set; } = "";
            public string ResolutionNo { get; set; } = "";
        }
    }
}
