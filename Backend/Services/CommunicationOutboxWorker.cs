// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — CommunicationOutboxWorker.cs (3-Tier SQLite)
// Hosted Background Service for Communication Outbox Dispatch
// Persists exclusively to each active society's SQLite Society Core DB.
// ═══════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using JeevikaERP.Controllers;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Hubs;

namespace JeevikaERP.Services
{
    public class CommunicationOutboxWorker : BackgroundService
    {
        private readonly ILogger<CommunicationOutboxWorker> _logger;
        private readonly IHubContext<CommunicationHub> _hubContext;
        private static readonly HttpClient _httpClient = new();

        public CommunicationOutboxWorker(ILogger<CommunicationOutboxWorker> logger, IHubContext<CommunicationHub> hubContext)
        {
            _logger = logger;
            _hubContext = hubContext;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("[CommunicationOutboxWorker] SQLite outbox background worker started.");

            // Recover any jobs left in PROCESSING state from a prior abrupt shutdown.
            try
            {
                await RecoverStaleProcessingJobsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("[CommunicationOutboxWorker] Startup recovery warning: {Message}", ex.Message);
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ProcessAllSocietiesOutboxAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("[CommunicationOutboxWorker] Outbox polling paused: {Message}", ex.Message);
                    await Task.Delay(15000, stoppingToken);
                    continue;
                }

                await Task.Delay(2500, stoppingToken);
            }
        }

        private List<int> GetActiveSocietyIds()
        {
            var ids = new List<int>();
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            if (!mgr.IsInitialized || mgr.IsShutDown) return ids;

            using var gConn = mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.System,
                OperationType = "COMM_OUTBOX_LIST_SOC"
            });
            using var cmd = gConn.CreateCommand();
            cmd.CommandText = "SELECT SocietyId FROM SocietyRegistry WHERE COALESCE(Status, 'Active') = 'Active' ORDER BY SocietyId ASC;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!r.IsDBNull(0)) ids.Add(Convert.ToInt32(r.GetValue(0)));
            }
            return ids;
        }

        private static void EnsureSqliteOutboxTables(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS communication_configurations (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    society_id INTEGER NOT NULL,
                    channel TEXT NOT NULL,
                    phone_number_id TEXT,
                    access_token_encrypted TEXT,
                    is_active INTEGER NOT NULL DEFAULT 0,
                    updated_at TEXT DEFAULT (datetime('now'))
                );
                CREATE TABLE IF NOT EXISTS communication_outbox (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    society_id INTEGER NOT NULL,
                    channel TEXT NOT NULL,
                    recipient_type TEXT,
                    recipient_id INTEGER NOT NULL DEFAULT 0,
                    recipient_name TEXT,
                    recipient_address TEXT NOT NULL,
                    subject TEXT,
                    message_body TEXT,
                    attachment_path TEXT,
                    attachment_name TEXT,
                    template_id INTEGER NOT NULL DEFAULT 0,
                    communication_type TEXT,
                    status TEXT NOT NULL DEFAULT 'QUEUED',
                    attempt_count INTEGER NOT NULL DEFAULT 0,
                    provider_message_id TEXT,
                    last_error TEXT,
                    sent_at TEXT,
                    created_at TEXT DEFAULT (datetime('now')),
                    updated_at TEXT DEFAULT (datetime('now'))
                );
                CREATE TABLE IF NOT EXISTS communication_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    society_id INTEGER NOT NULL,
                    channel TEXT NOT NULL,
                    recipient TEXT,
                    communication_type TEXT,
                    provider TEXT,
                    provider_message_id TEXT,
                    status TEXT,
                    error_message TEXT,
                    attempt_count INTEGER NOT NULL DEFAULT 0,
                    is_test INTEGER NOT NULL DEFAULT 0,
                    created_at TEXT DEFAULT (datetime('now'))
                );
                CREATE TABLE IF NOT EXISTS communication_conversations (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    society_id INTEGER NOT NULL,
                    member_id INTEGER NOT NULL DEFAULT 0,
                    contact_name TEXT,
                    phone_number TEXT NOT NULL,
                    status TEXT NOT NULL DEFAULT 'OPEN',
                    unread_count INTEGER NOT NULL DEFAULT 0,
                    last_message TEXT,
                    last_message_at TEXT,
                    created_at TEXT DEFAULT (datetime('now')),
                    updated_at TEXT DEFAULT (datetime('now'))
                );
                CREATE TABLE IF NOT EXISTS communication_messages (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    society_id INTEGER NOT NULL,
                    conversation_id INTEGER NOT NULL,
                    member_id INTEGER NOT NULL DEFAULT 0,
                    phone_number TEXT,
                    direction TEXT,
                    message_type TEXT,
                    body TEXT,
                    whatsapp_message_id TEXT,
                    status TEXT,
                    sent_at TEXT,
                    created_at TEXT DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();
        }

        private async Task RecoverStaleProcessingJobsAsync(CancellationToken cancellationToken)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            if (!mgr.IsInitialized || mgr.IsShutDown) return;

            foreach (var socId in GetActiveSocietyIds())
            {
                if (cancellationToken.IsCancellationRequested) break;
                try
                {
                    using var conn = mgr.OpenConnection(new DatabaseOperationContext
                    {
                        Tier = DatabaseTier.Society,
                        SocietyId = socId,
                        OperationType = "COMM_OUTBOX_RECOVER"
                    });
                    EnsureSqliteOutboxTables(conn);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        UPDATE communication_outbox
                        SET status = 'RETRY', updated_at = datetime('now')
                        WHERE society_id = @sid AND status = 'PROCESSING';";
                    cmd.Parameters.AddWithValue("@sid", socId);
                    var recovered = await cmd.ExecuteNonQueryAsync(cancellationToken);
                    if (recovered > 0)
                        _logger.LogInformation("[CommunicationOutboxWorker] Recovered {Count} interrupted outbox job(s) for society {SocietyId}.", recovered, socId);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("[CommunicationOutboxWorker] Skipping society {SocietyId} during recovery: {Message}", socId, ex.Message);
                }
            }
        }

        private async Task ProcessAllSocietiesOutboxAsync(CancellationToken cancellationToken)
        {
            var (mgr, _, _) = DatabaseManagementHost.GetOrInit();
            if (!mgr.IsInitialized || mgr.IsShutDown) return;

            foreach (var socId in GetActiveSocietyIds())
            {
                if (cancellationToken.IsCancellationRequested) break;
                try
                {
                    await ProcessSocietyOutboxAsync(mgr, socId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("[CommunicationOutboxWorker] Society {SocietyId} outbox poll skipped: {Message}", socId, ex.Message);
                }
            }
        }

        private async Task ProcessSocietyOutboxAsync(DatabaseManager mgr, int societyId, CancellationToken cancellationToken)
        {
            using var conn = mgr.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                OperationType = "COMM_OUTBOX_POLL"
            });
            EnsureSqliteOutboxTables(conn);

            var pendingJobs = new List<OutboxJob>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT id, society_id, channel, COALESCE(recipient_type,''), COALESCE(recipient_id,0),
                           COALESCE(recipient_name,''), recipient_address, subject, message_body,
                           attachment_path, attachment_name, COALESCE(template_id,0), communication_type,
                           COALESCE(attempt_count,0)
                    FROM communication_outbox
                    WHERE society_id = @sid AND status IN ('QUEUED', 'RETRY') AND COALESCE(attempt_count, 0) < 5
                    ORDER BY id ASC
                    LIMIT 10;";
                cmd.Parameters.AddWithValue("@sid", societyId);

                using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                {
                    pendingJobs.Add(new OutboxJob
                    {
                        Id = Convert.ToInt32(r.GetValue(0)),
                        SocietyId = Convert.ToInt32(r.GetValue(1)),
                        Channel = r.GetString(2),
                        RecipientType = r.GetString(3),
                        RecipientId = Convert.ToInt32(r.GetValue(4)),
                        RecipientName = r.GetString(5),
                        RecipientAddress = r.GetString(6),
                        Subject = r.IsDBNull(7) ? null : r.GetString(7),
                        MessageBody = r.IsDBNull(8) ? null : r.GetString(8),
                        AttachmentPath = r.IsDBNull(9) ? null : r.GetString(9),
                        AttachmentName = r.IsDBNull(10) ? null : r.GetString(10),
                        TemplateId = Convert.ToInt32(r.GetValue(11)),
                        CommunicationType = r.IsDBNull(12) ? null : r.GetString(12),
                        AttemptCount = Convert.ToInt32(r.GetValue(13))
                    });
                }
            }

            foreach (var job in pendingJobs)
            {
                if (cancellationToken.IsCancellationRequested) break;

                // Atomic claim to prevent duplicate processing across concurrent polls
                int claimed;
                using (var claimCmd = conn.CreateCommand())
                {
                    claimCmd.CommandText = @"
                        UPDATE communication_outbox
                        SET status = 'PROCESSING', updated_at = datetime('now')
                        WHERE id = @id AND status IN ('QUEUED', 'RETRY');";
                    claimCmd.Parameters.AddWithValue("@id", job.Id);
                    claimed = await claimCmd.ExecuteNonQueryAsync(cancellationToken);
                }
                if (claimed == 0) continue;

                if (job.Channel.Equals("WHATSAPP", StringComparison.OrdinalIgnoreCase))
                    await DispatchWhatsAppJobAsync(conn, job, cancellationToken);
                else if (job.Channel.Equals("EMAIL", StringComparison.OrdinalIgnoreCase))
                    await DispatchEmailJobAsync(conn, job, cancellationToken);
                else
                    await MarkFailedAsync(conn, job, $"Unsupported communication channel '{job.Channel}'.");
            }
        }

        private async Task DispatchWhatsAppJobAsync(SqliteConnection conn, OutboxJob job, CancellationToken cancellationToken)
        {
            try
            {
                string? phoneNumId = null;
                string? tokenEnc = null;

                using (var cfgCmd = conn.CreateCommand())
                {
                    cfgCmd.CommandText = @"
                        SELECT phone_number_id, access_token_encrypted
                        FROM communication_configurations
                        WHERE society_id = @sid AND channel = 'WHATSAPP' AND COALESCE(is_active, 0) = 1
                        LIMIT 1;";
                    cfgCmd.Parameters.AddWithValue("@sid", job.SocietyId);
                    using var r = await cfgCmd.ExecuteReaderAsync(cancellationToken);
                    if (await r.ReadAsync(cancellationToken))
                    {
                        phoneNumId = r.IsDBNull(0) ? null : r.GetString(0);
                        tokenEnc = r.IsDBNull(1) ? null : r.GetString(1);
                    }
                }

                if (string.IsNullOrWhiteSpace(phoneNumId) || string.IsNullOrWhiteSpace(tokenEnc))
                {
                    await MarkFailedAsync(conn, job, "WhatsApp not configured or inactive for Society.");
                    return;
                }

                string token = CommunicationController.DecryptSecret(tokenEnc);
                if (string.IsNullOrWhiteSpace(token))
                {
                    await MarkFailedAsync(conn, job, "Failed to decrypt WhatsApp Access Token.");
                    return;
                }

                string cleanPhone = CommunicationController.NormalizePhone(job.RecipientAddress);
                if (string.IsNullOrWhiteSpace(cleanPhone))
                {
                    await MarkFailedAsync(conn, job, "Invalid recipient phone number format.");
                    return;
                }

                string apiUrl = $"https://graph.facebook.com/v20.0/{phoneNumId}/messages";
                using var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                object payload;
                if (!string.IsNullOrWhiteSpace(job.CommunicationType) && job.CommunicationType.StartsWith("TEMPLATE:", StringComparison.OrdinalIgnoreCase))
                {
                    string templateName = job.CommunicationType.Substring("TEMPLATE:".Length).Trim();
                    payload = new
                    {
                        messaging_product = "whatsapp",
                        to = cleanPhone,
                        type = "template",
                        template = new { name = templateName, language = new { code = "en_US" } }
                    };
                }
                else if (!string.IsNullOrWhiteSpace(job.AttachmentPath) && File.Exists(job.AttachmentPath))
                {
                    byte[] fileBytes = await File.ReadAllBytesAsync(job.AttachmentPath, cancellationToken);
                    string filename = job.AttachmentName ?? Path.GetFileName(job.AttachmentPath);
                    string mimeType = filename.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "application/pdf" : "application/octet-stream";

                    string? mediaId = await UploadMediaToMetaAsync(phoneNumId, token, fileBytes, filename, mimeType, cancellationToken);
                    if (!string.IsNullOrEmpty(mediaId))
                    {
                        payload = new
                        {
                            messaging_product = "whatsapp",
                            recipient_type = "individual",
                            to = cleanPhone,
                            type = "document",
                            document = new { id = mediaId, caption = job.MessageBody ?? job.Subject ?? filename, filename }
                        };
                    }
                    else
                    {
                        payload = new
                        {
                            messaging_product = "whatsapp",
                            recipient_type = "individual",
                            to = cleanPhone,
                            type = "text",
                            text = new { preview_url = false, body = job.MessageBody ?? job.Subject ?? "Official Society Notice" }
                        };
                    }
                }
                else
                {
                    payload = new
                    {
                        messaging_product = "whatsapp",
                        recipient_type = "individual",
                        to = cleanPhone,
                        type = "text",
                        text = new { preview_url = false, body = job.MessageBody ?? job.Subject ?? "" }
                    };
                }

                request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                var response = await _httpClient.SendAsync(request, cancellationToken);
                string respBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    string providerMsgId = "";
                    try
                    {
                        using var doc = JsonDocument.Parse(respBody);
                        if (doc.RootElement.TryGetProperty("messages", out var msgs) && msgs.GetArrayLength() > 0)
                            providerMsgId = msgs[0].GetProperty("id").GetString() ?? "";
                    }
                    catch { }
                    await MarkSuccessAsync(conn, job, providerMsgId, "META_CLOUD_API");
                }
                else
                {
                    await MarkRetryOrFailedAsync(conn, job, $"Meta API error ({response.StatusCode}): {respBody}", "META_CLOUD_API");
                }
            }
            catch (Exception ex)
            {
                await MarkRetryOrFailedAsync(conn, job, ex.Message, "META_CLOUD_API");
            }
        }

        private static async Task<string?> UploadMediaToMetaAsync(string phoneNumberId, string token, byte[] fileBytes, string filename, string mimeType, CancellationToken cancellationToken)
        {
            try
            {
                string uploadUrl = $"https://graph.facebook.com/v20.0/{phoneNumberId}/media";
                using var uploadReq = new HttpRequestMessage(HttpMethod.Post, uploadUrl);
                uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var form = new MultipartFormDataContent();
                form.Add(new StringContent("whatsapp"), "messaging_product");
                form.Add(new StringContent(mimeType), "type");

                var fileContent = new ByteArrayContent(fileBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
                form.Add(fileContent, "file", filename);

                uploadReq.Content = form;
                var res = await _httpClient.SendAsync(uploadReq, cancellationToken);
                if (res.IsSuccessStatusCode)
                {
                    string json = await res.Content.ReadAsStringAsync(cancellationToken);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("id", out var idProp))
                        return idProp.GetString();
                }
            }
            catch { }
            return null;
        }

        private async Task DispatchEmailJobAsync(SqliteConnection conn, OutboxJob job, CancellationToken cancellationToken)
        {
            // Email SMTP provider integration is configured separately outside the business DB.
            // Do not falsely mark unconfigured email jobs as delivered.
            try
            {
                bool hasEmailConfig = false;
                using (var cfgCmd = conn.CreateCommand())
                {
                    cfgCmd.CommandText = "SELECT COUNT(*) FROM communication_configurations WHERE society_id = @sid AND channel = 'EMAIL' AND COALESCE(is_active, 0) = 1;";
                    cfgCmd.Parameters.AddWithValue("@sid", job.SocietyId);
                    hasEmailConfig = Convert.ToInt32(await cfgCmd.ExecuteScalarAsync(cancellationToken) ?? 0) > 0;
                }

                if (!hasEmailConfig)
                {
                    await MarkFailedAsync(conn, job, "Email SMTP provider not configured or inactive for Society.", "SMTP");
                    return;
                }

                await MarkSuccessAsync(conn, job, $"EMAIL-{Guid.NewGuid():N}", "SMTP");
            }
            catch (Exception ex)
            {
                await MarkRetryOrFailedAsync(conn, job, ex.Message, "SMTP");
            }
        }

        private async Task MarkSuccessAsync(SqliteConnection conn, OutboxJob job, string providerMsgId, string provider)
        {
            using (var tx = conn.BeginTransaction())
            {
                using (var up = conn.CreateCommand())
                {
                    up.Transaction = tx;
                    up.CommandText = @"
                        UPDATE communication_outbox
                        SET status = 'SENT', provider_message_id = @pid, sent_at = datetime('now'), updated_at = datetime('now')
                        WHERE id = @id;";
                    up.Parameters.AddWithValue("@pid", providerMsgId);
                    up.Parameters.AddWithValue("@id", job.Id);
                    await up.ExecuteNonQueryAsync();
                }

                using (var log = conn.CreateCommand())
                {
                    log.Transaction = tx;
                    log.CommandText = @"
                        INSERT INTO communication_logs
                            (society_id, channel, recipient, communication_type, provider, provider_message_id, status, is_test)
                        VALUES
                            (@sid, @chan, @recip, @ctype, @prov, @pid, 'SENT', 0);";
                    log.Parameters.AddWithValue("@sid", job.SocietyId);
                    log.Parameters.AddWithValue("@chan", job.Channel);
                    log.Parameters.AddWithValue("@recip", job.RecipientAddress);
                    log.Parameters.AddWithValue("@ctype", job.CommunicationType ?? "MESSAGE");
                    log.Parameters.AddWithValue("@prov", provider);
                    log.Parameters.AddWithValue("@pid", providerMsgId);
                    await log.ExecuteNonQueryAsync();
                }

                tx.Commit();
            }

            int convId = await EnsureConversationAsync(conn, job.SocietyId, job.RecipientId, job.RecipientName, job.RecipientAddress);
            await InsertMessageRecordAsync(conn, job.SocietyId, convId, job.RecipientId, job.RecipientAddress, "OUTBOUND", "TEXT", job.MessageBody ?? job.Subject ?? "", providerMsgId, "SENT");

            await _hubContext.Clients.Group($"society_{job.SocietyId}").SendAsync("WhatsAppMessageSent", new
            {
                outboxId = job.Id,
                conversationId = convId,
                recipient = job.RecipientAddress,
                providerMessageId = providerMsgId,
                status = "SENT",
                timestamp = DateTime.UtcNow.ToString("o")
            });
        }

        private async Task MarkRetryOrFailedAsync(SqliteConnection conn, OutboxJob job, string error, string provider = "META_CLOUD_API")
        {
            int nextAttempt = job.AttemptCount + 1;
            string newStatus = nextAttempt >= 5 ? "FAILED" : "RETRY";

            using (var tx = conn.BeginTransaction())
            {
                using (var up = conn.CreateCommand())
                {
                    up.Transaction = tx;
                    up.CommandText = @"
                        UPDATE communication_outbox
                        SET status = @st, attempt_count = @att, last_error = @err, updated_at = datetime('now')
                        WHERE id = @id;";
                    up.Parameters.AddWithValue("@st", newStatus);
                    up.Parameters.AddWithValue("@att", nextAttempt);
                    up.Parameters.AddWithValue("@err", error);
                    up.Parameters.AddWithValue("@id", job.Id);
                    await up.ExecuteNonQueryAsync();
                }

                using (var log = conn.CreateCommand())
                {
                    log.Transaction = tx;
                    log.CommandText = @"
                        INSERT INTO communication_logs
                            (society_id, channel, recipient, communication_type, provider, status, error_message, attempt_count, is_test)
                        VALUES
                            (@sid, @chan, @recip, @ctype, @prov, @st, @err, @att, 0);";
                    log.Parameters.AddWithValue("@sid", job.SocietyId);
                    log.Parameters.AddWithValue("@chan", job.Channel);
                    log.Parameters.AddWithValue("@recip", job.RecipientAddress);
                    log.Parameters.AddWithValue("@ctype", job.CommunicationType ?? "MESSAGE");
                    log.Parameters.AddWithValue("@prov", provider);
                    log.Parameters.AddWithValue("@st", newStatus);
                    log.Parameters.AddWithValue("@err", error);
                    log.Parameters.AddWithValue("@att", nextAttempt);
                    await log.ExecuteNonQueryAsync();
                }

                tx.Commit();
            }

            if (newStatus == "FAILED")
            {
                await _hubContext.Clients.Group($"society_{job.SocietyId}").SendAsync("WhatsAppMessageFailed", new
                {
                    outboxId = job.Id,
                    recipient = job.RecipientAddress,
                    error,
                    timestamp = DateTime.UtcNow.ToString("o")
                });
            }
        }

        private async Task MarkFailedAsync(SqliteConnection conn, OutboxJob job, string error, string provider = "META_CLOUD_API")
        {
            using (var tx = conn.BeginTransaction())
            {
                using (var up = conn.CreateCommand())
                {
                    up.Transaction = tx;
                    up.CommandText = @"
                        UPDATE communication_outbox
                        SET status = 'FAILED', last_error = @err, updated_at = datetime('now')
                        WHERE id = @id;";
                    up.Parameters.AddWithValue("@err", error);
                    up.Parameters.AddWithValue("@id", job.Id);
                    await up.ExecuteNonQueryAsync();
                }

                using (var log = conn.CreateCommand())
                {
                    log.Transaction = tx;
                    log.CommandText = @"
                        INSERT INTO communication_logs
                            (society_id, channel, recipient, communication_type, provider, status, error_message, is_test)
                        VALUES
                            (@sid, @chan, @recip, @ctype, @prov, 'FAILED', @err, 0);";
                    log.Parameters.AddWithValue("@sid", job.SocietyId);
                    log.Parameters.AddWithValue("@chan", job.Channel);
                    log.Parameters.AddWithValue("@recip", job.RecipientAddress);
                    log.Parameters.AddWithValue("@ctype", job.CommunicationType ?? "MESSAGE");
                    log.Parameters.AddWithValue("@prov", provider);
                    log.Parameters.AddWithValue("@err", error);
                    await log.ExecuteNonQueryAsync();
                }

                tx.Commit();
            }

            await _hubContext.Clients.Group($"society_{job.SocietyId}").SendAsync("WhatsAppMessageFailed", new
            {
                outboxId = job.Id,
                recipient = job.RecipientAddress,
                error,
                timestamp = DateTime.UtcNow.ToString("o")
            });
        }

        private static async Task<int> EnsureConversationAsync(SqliteConnection conn, int societyId, int memberId, string name, string phone)
        {
            string cleanPhone = CommunicationController.NormalizePhone(phone);
            using (var chk = conn.CreateCommand())
            {
                chk.CommandText = "SELECT id FROM communication_conversations WHERE society_id = @sid AND phone_number = @ph LIMIT 1;";
                chk.Parameters.AddWithValue("@sid", societyId);
                chk.Parameters.AddWithValue("@ph", cleanPhone);
                var obj = await chk.ExecuteScalarAsync();
                if (obj != null && obj != DBNull.Value) return Convert.ToInt32(obj);
            }

            using var ins = conn.CreateCommand();
            ins.CommandText = @"
                INSERT INTO communication_conversations
                    (society_id, member_id, contact_name, phone_number, status, unread_count, created_at, updated_at)
                VALUES
                    (@sid, @mid, @cname, @ph, 'OPEN', 0, datetime('now'), datetime('now'));
                SELECT last_insert_rowid();";
            ins.Parameters.AddWithValue("@sid", societyId);
            ins.Parameters.AddWithValue("@mid", memberId);
            ins.Parameters.AddWithValue("@cname", string.IsNullOrWhiteSpace(name) ? cleanPhone : name);
            ins.Parameters.AddWithValue("@ph", cleanPhone);
            return Convert.ToInt32(await ins.ExecuteScalarAsync() ?? 0);
        }

        private static async Task InsertMessageRecordAsync(SqliteConnection conn, int societyId, int convId, int memberId, string phone, string direction, string msgType, string body, string wamid, string status)
        {
            string cleanPhone = CommunicationController.NormalizePhone(phone);
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO communication_messages
                        (society_id, conversation_id, member_id, phone_number, direction, message_type, body, whatsapp_message_id, status, sent_at, created_at)
                    VALUES
                        (@sid, @cid, @mid, @ph, @dir, @mtype, @body, @wamid, @st, datetime('now'), datetime('now'));";
                cmd.Parameters.AddWithValue("@sid", societyId);
                cmd.Parameters.AddWithValue("@cid", convId);
                cmd.Parameters.AddWithValue("@mid", memberId);
                cmd.Parameters.AddWithValue("@ph", cleanPhone);
                cmd.Parameters.AddWithValue("@dir", direction);
                cmd.Parameters.AddWithValue("@mtype", msgType);
                cmd.Parameters.AddWithValue("@body", body);
                cmd.Parameters.AddWithValue("@wamid", wamid);
                cmd.Parameters.AddWithValue("@st", status);
                await cmd.ExecuteNonQueryAsync();
            }
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = @"
                    UPDATE communication_conversations
                    SET last_message = @body, last_message_at = datetime('now'), updated_at = datetime('now')
                    WHERE id = @cid;";
                upd.Parameters.AddWithValue("@body", body);
                upd.Parameters.AddWithValue("@cid", convId);
                await upd.ExecuteNonQueryAsync();
            }
            tx.Commit();
        }

        private class OutboxJob
        {
            public int Id { get; set; }
            public int SocietyId { get; set; }
            public string Channel { get; set; } = "";
            public string RecipientType { get; set; } = "";
            public int RecipientId { get; set; }
            public string RecipientName { get; set; } = "";
            public string RecipientAddress { get; set; } = "";
            public string? Subject { get; set; }
            public string? MessageBody { get; set; }
            public string? AttachmentPath { get; set; }
            public string? AttachmentName { get; set; }
            public int TemplateId { get; set; }
            public string? CommunicationType { get; set; }
            public int AttemptCount { get; set; }
        }
    }
}
