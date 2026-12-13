using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JeevikaERP.Database.Storage;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/storage-attachments")]
    [Authorize]
    public class StorageAttachmentController : ControllerBase
    {
        [HttpPost("upload")]
        public IActionResult Upload([FromBody] UploadBase64Dto dto)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var svc = new AttachmentManagerService(mgr);
            var meta = svc.UploadAttachment(new AttachmentUploadRequest
            {
                SocietyId = dto.SocietyId,
                FYCode = dto.FYCode,
                Module = dto.Module,
                EntityType = dto.EntityType,
                EntityId = dto.EntityId,
                OriginalFileName = dto.FileName,
                Content = Convert.FromBase64String(dto.Base64Content)
            });
            return Ok(new { success = true, attachment = meta });
        }

        [HttpGet("{societyId}/{attachmentUid}/download")]
        public IActionResult Download(int societyId, string attachmentUid, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var bytes = new AttachmentManagerService(mgr).DownloadAttachment(societyId, fyCode, attachmentUid);
            return File(bytes, "application/octet-stream");
        }

        [HttpGet("{societyId}/verify")]
        public IActionResult VerifyAll(int societyId, [FromQuery] string? fyCode = null)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            var (total, missing, corrupt) = new AttachmentManagerService(mgr).VerifyAllAttachments(societyId, fyCode);
            return Ok(new { success = missing == 0 && corrupt == 0, totalActive = total, missingFiles = missing, corruptedChecksums = corrupt });
        }

        public sealed class UploadBase64Dto
        {
            public int SocietyId { get; set; }
            public string? FYCode { get; set; }
            public string Module { get; set; } = "Transaction";
            public string EntityType { get; set; } = "Voucher";
            public int EntityId { get; set; }
            public string FileName { get; set; } = string.Empty;
            public string Base64Content { get; set; } = string.Empty;
        }
    }
}
