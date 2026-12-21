// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — BillPrintSetupController (SQLite Financial Year)
// Bill Print Layout settings stored in FY SocBillPrintSetup + JSON layout metadata
// Supports 6 A4 Formats:
//   NON_GST_MULTI_RECEIPT, NON_GST_SINGLE_RECEIPT,
//   GST_MULTI_RECEIPT, GST_SINGLE_RECEIPT,
//   MARATHI_NON_GST_SINGLE, MARATHI_NON_GST_MULTI
// (Backward-compatible aliases: GST_DETAILED, GST_RECEIPT, NON_GST, MARATHI)
// ═══════════════════════════════════════════════════════════

using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/bill-print-setup")]
    [AllowAnonymous]
    public class BillPrintSetupController : ControllerBase
    {
        public class BillPrintSetupDto
        {
            [JsonPropertyName("societyId")]
            public int SocietyId { get; set; } = 1;

            [JsonPropertyName("fyCode")]
            public string? FyCode { get; set; }

            [JsonPropertyName("format")]
            public string Format { get; set; } = "GST_DETAILED";

            [JsonPropertyName("heading")]
            public string Heading { get; set; } = "TAX INVOICE";

            [JsonPropertyName("bldg")]
            public bool Bldg { get; set; } = true;

            [JsonPropertyName("srno")]
            public bool Srno { get; set; } = true;

            [JsonPropertyName("newpage")]
            public bool Newpage { get; set; } = false;

            [JsonPropertyName("arrears")]
            public bool Arrears { get; set; } = true;

            [JsonPropertyName("receipt")]
            public bool Receipt { get; set; } = false;

            [JsonPropertyName("blankhead")]
            public bool Blankhead { get; set; } = false;

            [JsonPropertyName("qr")]
            public string Qr { get; set; } = "upi";

            [JsonPropertyName("sign")]
            public string Sign { get; set; } = "sig";

            [JsonPropertyName("upiId")]
            public string? UpiId { get; set; }

            [JsonPropertyName("upiPayeeName")]
            public string? UpiPayeeName { get; set; }

            [JsonPropertyName("bankName")]
            public string? BankName { get; set; }

            [JsonPropertyName("bankAccountNo")]
            public string? BankAccountNo { get; set; }

            [JsonPropertyName("ifscCode")]
            public string? IfscCode { get; set; }

            [JsonPropertyName("showQrLogo")]
            public bool ShowQrLogo { get; set; } = true;

            [JsonPropertyName("notes")]
            public string? Notes { get; set; }

            [JsonPropertyName("logoDataUrl")]
            public string? LogoDataUrl { get; set; }

            [JsonPropertyName("signImageDataUrl")]
            public string? SignImageDataUrl { get; set; }
        }

        [HttpGet]
        public IActionResult GetConfig([FromQuery] int? societyId, [FromQuery] string? fyCode = null)
        {
            int sid = societyId ?? 1;
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, sid, fyCode);
                using var conn = SqliteScopeHelper.OpenFy(mgr, sid, resolvedFy, "BILL_PRINT_GET");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT HeaderTitle, FooterNote, ShowQrCode FROM SocBillPrintSetup ORDER BY SetupId DESC LIMIT 1;";
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    var heading = r.IsDBNull(0) ? "TAX INVOICE" : r.GetString(0);
                    var footerJson = r.IsDBNull(1) ? "" : r.GetString(1);
                    var showQr = !r.IsDBNull(2) && r.GetInt32(2) != 0;

                    BillPrintSetupDto? parsed = null;
                    if (!string.IsNullOrWhiteSpace(footerJson) && footerJson.TrimStart().StartsWith("{"))
                    {
                        try { parsed = JsonSerializer.Deserialize<BillPrintSetupDto>(footerJson); } catch { }
                    }

                    if (parsed != null)
                    {
                        parsed.SocietyId = sid;
                        parsed.FyCode = resolvedFy;
                        parsed.Heading = string.IsNullOrWhiteSpace(heading) ? parsed.Heading : heading;
                        return Ok(parsed);
                    }

                    return Ok(new BillPrintSetupDto
                    {
                        SocietyId = sid,
                        FyCode = resolvedFy,
                        Heading = heading,
                        Qr = showQr ? "upi" : "none"
                    });
                }
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }

            return Ok(new BillPrintSetupDto
            {
                SocietyId = sid,
                FyCode = fyCode,
                Format = "GST_DETAILED",
                Heading = "TAX INVOICE",
                Bldg = true,
                Srno = true,
                Newpage = false,
                Arrears = true,
                Receipt = false,
                Blankhead = false,
                Qr = "upi",
                Sign = "sig"
            });
        }

        [HttpPost]
        public IActionResult SaveConfig([FromBody] BillPrintSetupDto dto)
        {
            if (dto == null) return BadRequest("Invalid configuration payload");
            if (dto.SocietyId <= 0) dto.SocietyId = 1;

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, dto.SocietyId, dto.FyCode);
                dto.FyCode = resolvedFy;
                var payloadJson = JsonSerializer.Serialize(dto);
                int showQr = string.Equals(dto.Qr, "none", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

                using (var conn = SqliteScopeHelper.OpenFy(mgr, dto.SocietyId, resolvedFy, "BILL_PRINT_SAVE"))
                using (var tx = conn.BeginTransaction())
                {
                    int targetBillTypeId = 0;
                    using (var btCmd = conn.CreateCommand())
                    {
                        btCmd.Transaction = tx;
                        btCmd.CommandText = "SELECT BillTypeId FROM SocBillType ORDER BY BillTypeId ASC LIMIT 1;";
                        var obj = btCmd.ExecuteScalar();
                        if (obj != null && obj != DBNull.Value)
                            targetBillTypeId = Convert.ToInt32(obj);
                    }
                    if (targetBillTypeId <= 0)
                    {
                        using var insBt = conn.CreateCommand();
                        insBt.Transaction = tx;
                        insBt.CommandText = "INSERT INTO SocBillType (BillTypeName, IsDefault) VALUES ('Maintenance', 1); SELECT last_insert_rowid();";
                        targetBillTypeId = Convert.ToInt32(insBt.ExecuteScalar());
                    }

                    using (var del = conn.CreateCommand())
                    {
                        del.Transaction = tx;
                        del.CommandText = "DELETE FROM SocBillPrintSetup WHERE BillTypeId = @btId;";
                        del.Parameters.AddWithValue("@btId", targetBillTypeId);
                        del.ExecuteNonQuery();
                    }
                    using (var ins = conn.CreateCommand())
                    {
                        ins.Transaction = tx;
                        ins.CommandText = @"
                            INSERT INTO SocBillPrintSetup (BillTypeId, HeaderTitle, FooterNote, ShowQrCode)
                            VALUES (@btId, @head, @footer, @qr);";
                        ins.Parameters.AddWithValue("@btId", targetBillTypeId);
                        ins.Parameters.AddWithValue("@head", dto.Heading ?? "MAINTENANCE BILL");
                        ins.Parameters.AddWithValue("@footer", payloadJson);
                        ins.Parameters.AddWithValue("@qr", showQr);
                        ins.ExecuteNonQuery();
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, dto.SocietyId, resolvedFy, "MASTERS", "SocBillPrintSetup", "DEFAULT", "UPDATE");
                return Ok(new { success = true, message = "Bill print layout configuration saved successfully.", config = dto });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }
}
