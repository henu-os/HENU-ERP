// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — MemberNoteController (SQLite FY + Society Core)
// Handles Member Debit Note & Credit Note Entries (SocMemberNote + Voucher)
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Controllers
{
    [ApiController]
    [Route("api/member-notes")]
    [Route("api/member-debit-notes")]
    [Route("api/member-credit-notes")]
    [AllowAnonymous]
    public class MemberNoteController : ControllerBase
    {
        [HttpGet]
        [HttpGet("credit")]
        [HttpGet("debit")]
        public IActionResult GetNotes([FromQuery] int societyId, [FromQuery] int fyId = 0, [FromQuery] string? type = null, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0)
                return BadRequest(new { success = false, message = "SocietyId is required." });

            string path = HttpContext.Request.Path.Value?.ToLower() ?? "";
            string noteType = "DEBIT";
            if (path.Contains("credit-note") || path.EndsWith("/credit") || type?.ToLower() == "creditnote" || type?.ToLower() == "credit")
                noteType = "CREDIT";

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var memMap = new Dictionary<string, (int Id, string Code, string Name)>(StringComparer.OrdinalIgnoreCase);
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, societyId, "NOTE_MEMBERS"))
                using (var mCmd = socConn.CreateCommand())
                {
                    mCmd.CommandText = "SELECT MemberId, MemberUid, MemberCode, MemberName FROM SocMember;";
                    using var r = mCmd.ExecuteReader();
                    while (r.Read())
                        memMap[r.GetString(1)] = (r.GetInt32(0), r.IsDBNull(2) ? "" : r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3));
                }

                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                var list = new List<object>();
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "NOTE_LIST"))
                {
                    EnsureNoteColumns(fyConn);
                    using var cmd = fyConn.CreateCommand();
                    cmd.CommandText = @"
                        SELECT NoteId, NoteNo, NoteDate, NoteType, MemberUid, Amount, Reason, TaxAmount, AccountId, VoucherId, Status,
                               COALESCE(DueDate, ''), COALESCE(Period, ''), COALESCE(BillType, 'Maintenance'), COALESCE(Particular2, ''), COALESCE(ItemsJson, '')
                        FROM SocMemberNote
                        WHERE UPPER(NoteType) LIKE @nt || '%' AND UPPER(Status) != 'DELETED'
                        ORDER BY NoteDate DESC, NoteId DESC;";
                    cmd.Parameters.AddWithValue("@nt", noteType);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var nid = r.GetInt32(0);
                        var nNo = r.IsDBNull(1) ? "" : r.GetString(1);
                        var nDt = r.IsDBNull(2) ? "" : r.GetString(2);
                        var mUid = r.IsDBNull(4) ? "" : r.GetString(4);
                        var amt = r.IsDBNull(5) ? 0m : Convert.ToDecimal(r.GetValue(5));
                        var reason = r.IsDBNull(6) ? "" : r.GetString(6);
                        var vid = r.IsDBNull(9) ? 0 : r.GetInt32(9);
                        var status = r.IsDBNull(10) ? "POSTED" : r.GetString(10);
                        var dueDt = r.IsDBNull(11) ? "" : r.GetString(11);
                        var period = r.IsDBNull(12) ? "" : r.GetString(12);
                        var billType = r.IsDBNull(13) || string.IsNullOrWhiteSpace(r.GetString(13)) ? "Maintenance" : r.GetString(13);
                        var part2 = r.IsDBNull(14) ? "" : r.GetString(14);
                        var itemsJson = r.IsDBNull(15) ? "" : r.GetString(15);
                        List<MemberNoteItemModel>? items = null;
                        if (!string.IsNullOrWhiteSpace(itemsJson))
                        {
                            try { items = JsonSerializer.Deserialize<List<MemberNoteItemModel>>(itemsJson); } catch { }
                        }
                        var (mid, mCode, mName) = memMap.TryGetValue(mUid, out var info) ? info : (0, "", "");

                        list.Add(new
                        {
                            noteId = nid,
                            voucherId = vid > 0 ? vid : nid,
                            noteNo = nNo,
                            voucherNo = nNo,
                            dnNo = nNo,
                            cnNo = nNo,
                            dnDate = nDt,
                            cnDate = nDt,
                            noteDate = nDt,
                            voucherDate = nDt,
                            dueDate = dueDt,
                            period,
                            billType,
                            memberId = mid,
                            memberCode = mCode,
                            memberName = mName,
                            personName = mName,
                            amount = amt,
                            particular1 = reason,
                            particular2 = part2,
                            narration = reason,
                            items = items ?? new List<MemberNoteItemModel>(),
                            status
                        });
                    }
                }

                return Ok(new { success = true, data = list, count = list.Count, fyCode = resolvedFy });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult CreateNote([FromBody] MemberNoteModel model, [FromQuery] string? fyCode = null)
        {
            if (model == null || model.SocietyId <= 0 || model.Amount <= 0)
                return BadRequest(new { success = false, message = "SocietyId and positive Amount are required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                string memUid = "";
                using (var socConn = SqliteScopeHelper.OpenSociety(mgr, model.SocietyId, "NOTE_MEM_UID"))
                using (var cmd = socConn.CreateCommand())
                {
                    if (model.MemberId > 0)
                    {
                        cmd.CommandText = "SELECT MemberUid FROM SocMember WHERE MemberId = @id LIMIT 1;";
                        cmd.Parameters.AddWithValue("@id", model.MemberId);
                    }
                    else
                    {
                        cmd.CommandText = "SELECT MemberUid FROM SocMember WHERE LOWER(MemberCode) = LOWER(@q) OR LOWER(MemberName) = LOWER(@q) LIMIT 1;";
                        cmd.Parameters.AddWithValue("@q", (model.MemberCode ?? model.MemberName ?? model.PersonName ?? "").Trim());
                    }
                    memUid = cmd.ExecuteScalar()?.ToString() ?? "";
                }

                if (string.IsNullOrWhiteSpace(memUid))
                    return BadRequest(new { success = false, message = "Valid member not found in society." });

                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, model.SocietyId, fyCode ?? model.FyCode);
                var isCredit = (model.NoteType ?? "").Contains("Credit", StringComparison.OrdinalIgnoreCase);
                var noteType = isCredit ? "CREDIT_NOTE" : "DEBIT_NOTE";
                var noteNo = string.IsNullOrWhiteSpace(model.NoteNo) ? $"{(isCredit ? "CN" : "DN")}/{DateTime.UtcNow:yyyyMMddHHmmss}" : model.NoteNo.Trim();
                int noteId;

                var itemsJson = (model.Items != null && model.Items.Count > 0)
                    ? JsonSerializer.Serialize(model.Items)
                    : "";
                var dueDateStr = string.IsNullOrWhiteSpace(model.DueDate) ? "" : model.DueDate.Trim();

                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, model.SocietyId, resolvedFy, "NOTE_CREATE"))
                {
                    EnsureNoteColumns(fyConn);
                    using var tx = fyConn.BeginTransaction();
                    if (model.NoteId > 0)
                    {
                        using var upd = fyConn.CreateCommand();
                        upd.Transaction = tx;
                        upd.CommandText = @"
                            UPDATE SocMemberNote
                            SET NoteDate = @ndt, DueDate = @ddt, MemberUid = @muid, Amount = @amt,
                                Reason = @reason, Period = @per, BillType = @bt, Particular2 = @p2, ItemsJson = @items
                            WHERE NoteId = @nid AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                        upd.Parameters.AddWithValue("@nid", model.NoteId);
                        upd.Parameters.AddWithValue("@ndt", model.NoteDate.ToString("yyyy-MM-dd"));
                        upd.Parameters.AddWithValue("@ddt", string.IsNullOrEmpty(dueDateStr) ? (object)DBNull.Value : dueDateStr);
                        upd.Parameters.AddWithValue("@muid", memUid);
                        upd.Parameters.AddWithValue("@amt", model.Amount);
                        upd.Parameters.AddWithValue("@reason", (object?)(model.Narration ?? model.Particular1) ?? DBNull.Value);
                        upd.Parameters.AddWithValue("@per", (object?)model.Period ?? DBNull.Value);
                        upd.Parameters.AddWithValue("@bt", (object?)model.BillType ?? DBNull.Value);
                        upd.Parameters.AddWithValue("@p2", (object?)model.Particular2 ?? DBNull.Value);
                        upd.Parameters.AddWithValue("@items", string.IsNullOrEmpty(itemsJson) ? (object)DBNull.Value : itemsJson);
                        upd.ExecuteNonQuery();
                        noteId = model.NoteId;
                    }
                    else
                    {
                        using (var clean = fyConn.CreateCommand())
                        {
                            clean.Transaction = tx;
                            clean.CommandText = "DELETE FROM SocMemberNote WHERE NoteType = @nt AND NoteNo = @nno AND UPPER(COALESCE(Status, '')) = 'DELETED';";
                            clean.Parameters.AddWithValue("@nt", noteType);
                            clean.Parameters.AddWithValue("@nno", noteNo);
                            clean.ExecuteNonQuery();
                        }

                        using (var ins = fyConn.CreateCommand())
                        {
                            ins.Transaction = tx;
                            ins.CommandText = @"
                                INSERT INTO SocMemberNote (NoteUid, NoteType, NoteNo, NoteDate, DueDate, MemberUid, Amount, Reason, Period, BillType, Particular2, ItemsJson, Status)
                                VALUES (@uid, @nt, @nno, @ndt, @ddt, @muid, @amt, @reason, @per, @bt, @p2, @items, 'POSTED');
                                SELECT last_insert_rowid();";
                            ins.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                            ins.Parameters.AddWithValue("@nt", noteType);
                            ins.Parameters.AddWithValue("@nno", noteNo);
                            ins.Parameters.AddWithValue("@ndt", model.NoteDate.ToString("yyyy-MM-dd"));
                            ins.Parameters.AddWithValue("@ddt", string.IsNullOrEmpty(dueDateStr) ? (object)DBNull.Value : dueDateStr);
                            ins.Parameters.AddWithValue("@muid", memUid);
                            ins.Parameters.AddWithValue("@amt", model.Amount);
                            ins.Parameters.AddWithValue("@reason", (object?)(model.Narration ?? model.Particular1) ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@per", (object?)model.Period ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@bt", (object?)model.BillType ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@p2", (object?)model.Particular2 ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@items", string.IsNullOrEmpty(itemsJson) ? (object)DBNull.Value : itemsJson);
                            noteId = Convert.ToInt32(ins.ExecuteScalar());
                        }
                    }
                    tx.Commit();
                }

                SqliteScopeHelper.NotifyCommitted(mgr, model.SocietyId, resolvedFy, "TRANSACTIONS", "SocMemberNote", noteId.ToString(), "CREATE");
                return Ok(new { success = true, message = $"{noteType} Note created successfully.", noteId, noteNo });
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return Conflict(new { success = false, message = "Duplicate note number." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{*id}")]
        public IActionResult DeleteNote(string id, [FromQuery] int societyId = 1, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) societyId = 1;
            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                var decodedId = Uri.UnescapeDataString(id ?? "").Trim();
                int rows = 0;
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "NOTE_DELETE"))
                using (var tx = fyConn.BeginTransaction())
                {
                    var linkedVids = new List<int>();
                    bool isNum = int.TryParse(decodedId, out var numId);
                    using (var findCmd = fyConn.CreateCommand())
                    {
                        findCmd.Transaction = tx;
                        findCmd.CommandText = isNum
                            ? "SELECT COALESCE(VoucherId, 0) FROM SocMemberNote WHERE (NoteId = @id OR VoucherId = @id OR NoteNo = @no) AND UPPER(COALESCE(Status, '')) != 'DELETED';"
                            : "SELECT COALESCE(VoucherId, 0) FROM SocMemberNote WHERE NoteNo = @no AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                        if (isNum) findCmd.Parameters.AddWithValue("@id", numId);
                        findCmd.Parameters.AddWithValue("@no", decodedId);
                        using var r = findCmd.ExecuteReader();
                        while (r.Read())
                        {
                            var vid = r.GetInt32(0);
                            if (vid > 0) linkedVids.Add(vid);
                        }
                    }

                    using (var cmd = fyConn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        if (isNum)
                        {
                            cmd.CommandText = "UPDATE SocMemberNote SET Status = 'DELETED' WHERE (NoteId = @id OR VoucherId = @id OR NoteNo = @no) AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                            cmd.Parameters.AddWithValue("@id", numId);
                            cmd.Parameters.AddWithValue("@no", decodedId);
                        }
                        else
                        {
                            cmd.CommandText = "UPDATE SocMemberNote SET Status = 'DELETED' WHERE NoteNo = @no AND UPPER(COALESCE(Status, '')) != 'DELETED';";
                            cmd.Parameters.AddWithValue("@no", decodedId);
                        }
                        rows = cmd.ExecuteNonQuery();
                    }

                    foreach (var vid in linkedVids)
                    {
                        using var delD = fyConn.CreateCommand();
                        delD.Transaction = tx;
                        delD.CommandText = "DELETE FROM SocVoucherDetail WHERE VoucherId = @vid;";
                        delD.Parameters.AddWithValue("@vid", vid);
                        delD.ExecuteNonQuery();

                        using var delH = fyConn.CreateCommand();
                        delH.Transaction = tx;
                        delH.CommandText = "UPDATE SocVoucherHeader SET Status = 'DELETED', IsDeleted = 1 WHERE VoucherId = @vid;";
                        delH.Parameters.AddWithValue("@vid", vid);
                        delH.ExecuteNonQuery();
                    }

                    tx.Commit();
                }

                if (rows == 0) return NotFound(new { success = false, message = "Note not found." });
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocMemberNote", decodedId, "DELETE");
                return Ok(new { success = true, message = "Note deleted successfully.", rowsAffected = rows });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("purge-all")]
        [HttpPost("purge-all")]
        public IActionResult PurgeAllNotes([FromQuery] int societyId = 0, [FromQuery] string? fyCode = null)
        {
            if (societyId <= 0) return BadRequest(new { success = false, message = "societyId is required." });

            try
            {
                var mgr = SqliteScopeHelper.GetManager();
                var resolvedFy = SqliteScopeHelper.ResolveFyCode(mgr, societyId, fyCode);
                using (var fyConn = SqliteScopeHelper.OpenFy(mgr, societyId, resolvedFy, "NOTE_PURGE"))
                using (var cmd = fyConn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM SocMemberNote;";
                    cmd.ExecuteNonQuery();
                }
                SqliteScopeHelper.NotifyCommitted(mgr, societyId, resolvedFy, "TRANSACTIONS", "SocMemberNote", "PURGE", "DELETE");
                return Ok(new { success = true, message = "All member notes purged successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private static void EnsureNoteColumns(SqliteConnection conn)
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var p = conn.CreateCommand())
            {
                p.CommandText = "PRAGMA table_info(SocMemberNote);";
                using var r = p.ExecuteReader();
                while (r.Read()) existing.Add(r.GetString(1));
            }
            foreach (var col in new[] { "DueDate TEXT", "Period TEXT", "BillType TEXT", "Particular2 TEXT", "ItemsJson TEXT" })
            {
                var name = col.Split(' ')[0];
                if (!existing.Contains(name))
                {
                    using var a = conn.CreateCommand();
                    a.CommandText = $"ALTER TABLE SocMemberNote ADD COLUMN {col};";
                    a.ExecuteNonQuery();
                }
            }
        }
    }

    public class MemberNoteItemModel
    {
        public string? AccountCode { get; set; }
        public string? AccountName { get; set; }
        public decimal Amount { get; set; }
    }

    public class MemberNoteModel
    {
        public int NoteId { get; set; }
        public int SocietyId { get; set; }
        public string? FyCode { get; set; }
        public int FYId { get; set; }
        public int MemberId { get; set; }
        public string? MemberCode { get; set; }
        public string? MemberName { get; set; }
        public string? NoteNo { get; set; }
        public string? NoteType { get; set; }
        public string? BillType { get; set; }
        public int BillTypeId { get; set; }
        public DateTime NoteDate { get; set; } = DateTime.Today;
        public string? DueDate { get; set; }
        public decimal Amount { get; set; } = 0;
        public string? PersonName { get; set; }
        public string? Period { get; set; }
        public string? Particular1 { get; set; }
        public string? Particular2 { get; set; }
        public string? Narration { get; set; }
        public List<MemberNoteItemModel>? Items { get; set; }
    }
}
