using System;
using System.Text.Json;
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

        [HttpGet("{societyId}/config-notes")]
        public IActionResult GetConfigNotes(int societyId)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                using var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "CONFIG_NOTES_GET");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT ConfigValue FROM SocConfig WHERE ConfigKey = 'CONFIG_NOTES_JSON' LIMIT 1;";
                var raw = cmd.ExecuteScalar()?.ToString();
                if (string.IsNullOrWhiteSpace(raw))
                    return Ok(new { success = true, data = (object?)null });
                var parsed = JsonSerializer.Deserialize<JsonElement>(raw);
                return Ok(new { success = true, data = parsed });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{societyId}/config-notes")]
        public IActionResult SaveConfigNotes(int societyId, [FromBody] JsonElement body)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var json = body.GetRawText();
                using (var conn = SqliteScopeHelper.OpenSociety(mgr, societyId, "CONFIG_NOTES_SAVE"))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        INSERT INTO SocConfig (ConfigKey, ConfigValue, UpdatedAtUtc)
                        VALUES ('CONFIG_NOTES_JSON', @val, datetime('now'))
                        ON CONFLICT(ConfigKey) DO UPDATE SET
                            ConfigValue = excluded.ConfigValue,
                            UpdatedAtUtc = datetime('now');";
                    cmd.Parameters.AddWithValue("@val", json);
                    cmd.ExecuteNonQuery();
                }
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, null, "SOCIETY_CORE", "SocConfig", "CONFIG_NOTES_JSON", "UPDATE");
                return Ok(new { success = true, message = "Configuration & Notes Master saved." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        public sealed class TransferDto
        {
            public int NewMemberId { get; set; }
            public string TransferDate { get; set; } = "";
            public string ResolutionNo { get; set; } = "";
        }
    }
}
