using System;
using System.IO;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.Security;

namespace JeevikaERP.Database.Modules
{
    public sealed class StatutoryAndCommService
    {
        private readonly DatabaseManager _dbManager;

        public StatutoryAndCommService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        // ── STATUTORY FY ──────────────────────────────────────────
        public int AddInvestment(int societyId, string fyCode, string institution, string instrumentNo, string type, decimal principal, decimal rate, string start, string maturity)
        {
            using var conn = OpenFy(societyId, fyCode, "STAT_INV");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocInvestmentRegister (InvUid, InstitutionName, InstrumentNo, InvestmentType, PrincipalAmount, InterestRate, StartDate, MaturityDate)
                VALUES (@uid, @inst, @no, @t, @p, @r, @sd, @md);
                SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@inst", institution);
            cmd.Parameters.AddWithValue("@no", instrumentNo);
            cmd.Parameters.AddWithValue("@t", type);
            cmd.Parameters.AddWithValue("@p", principal);
            cmd.Parameters.AddWithValue("@r", rate);
            cmd.Parameters.AddWithValue("@sd", start);
            cmd.Parameters.AddWithValue("@md", maturity);
            int id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
            return id;
        }

        public void RecordSinkingFundEntry(int societyId, string fyCode, string memberUid, string refNo, string date, decimal crAmount, string narration)
        {
            using var conn = OpenFy(societyId, fyCode, "STAT_SINKING");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocSinkingFundLedger (MemberUid, RefNo, EntryDate, DrAmount, CrAmount, Narration)
                VALUES (@m, @ref, @dt, 0, @cr, @nar);";
            cmd.Parameters.AddWithValue("@m", memberUid);
            cmd.Parameters.AddWithValue("@ref", refNo);
            cmd.Parameters.AddWithValue("@dt", date);
            cmd.Parameters.AddWithValue("@cr", crAmount);
            cmd.Parameters.AddWithValue("@nar", narration);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public void SaveAuditFormEntry(int societyId, string fyCode, string formType, string sectionKey, string label, decimal amount, string? remarks = null)
        {
            using var conn = OpenFy(societyId, fyCode, "STAT_AUDIT_FORM");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocAuditFormEntry (FormType, SectionKey, Label, Amount, Remarks)
                VALUES (@ft, @sk, @lbl, @amt, @rem)
                ON CONFLICT(FormType, SectionKey) DO UPDATE SET Label = @lbl, Amount = @amt, Remarks = @rem, UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now');";
            cmd.Parameters.AddWithValue("@ft", formType);
            cmd.Parameters.AddWithValue("@sk", sectionKey);
            cmd.Parameters.AddWithValue("@lbl", label);
            cmd.Parameters.AddWithValue("@amt", amount);
            cmd.Parameters.AddWithValue("@rem", (object?)remarks ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        // ── COMMUNICATION (Secrets stored outside FY business DB!) ─
        public void ConfigureChannel(int societyId, string fyCode, string channel, string sender, string provider, string apiSecretOrPassword)
        {
            var credRef = $"COMM_{societyId}_{channel.ToUpperInvariant()}";
            var vaultPath = Path.Combine(_dbManager.Paths.RootPath, "System", "Configuration", $"{credRef}.henuenc");
            var tempDir = Path.Combine(Path.GetTempPath(), "HENU_ERP");
            Directory.CreateDirectory(tempDir);
            var tempTxt = Path.Combine(tempDir, $"{credRef}.tmp");
            File.WriteAllText(tempTxt, JsonSerializer.Serialize(new { channel, sender, secret = apiSecretOrPassword }));
            new EncryptionService(_dbManager.Paths.RootPath).EncryptFileAesGcm(tempTxt, vaultPath, "HENU_COMM_VAULT_KEY");
            File.Delete(tempTxt);

            using var conn = OpenFy(societyId, fyCode, "COMM_CONFIG");
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO CommChannelConfig (Channel, SenderAddressOrNumber, ProviderName, CredentialRefKey, IsEnabled)
                VALUES (@ch, @snd, @prv, @cref, 1)
                ON CONFLICT(Channel) DO UPDATE SET SenderAddressOrNumber = @snd, ProviderName = @prv, CredentialRefKey = @cref, UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now');";
            cmd.Parameters.AddWithValue("@ch", channel.ToUpperInvariant());
            cmd.Parameters.AddWithValue("@snd", sender);
            cmd.Parameters.AddWithValue("@prv", provider);
            cmd.Parameters.AddWithValue("@cref", credRef);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        public void SaveTemplateAndLogMessage(int societyId, string fyCode, string channel, string templateCode, string title, string body, string? memberUid, string recipient, string messageText)
        {
            using var conn = OpenFy(societyId, fyCode, "COMM_SEND");
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT OR IGNORE INTO CommTemplate (Channel, TemplateCode, Title, Body) VALUES (@ch, @tc, @tl, @bd);
                    INSERT INTO CommInboxMessage (MemberUid, Channel, Direction, RecipientOrSender, MessageText, DeliveryStatus)
                    VALUES (@muid, @ch, 'OUTBOUND', @rec, @msg, 'SENT');
                    INSERT INTO CommMessageLog (Channel, Recipient, Subject, Status) VALUES (@ch, @rec, @tl, 'SENT');";
                cmd.Parameters.AddWithValue("@ch", channel.ToUpperInvariant());
                cmd.Parameters.AddWithValue("@tc", templateCode);
                cmd.Parameters.AddWithValue("@tl", title);
                cmd.Parameters.AddWithValue("@bd", body);
                cmd.Parameters.AddWithValue("@muid", (object?)memberUid ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@rec", recipient);
                cmd.Parameters.AddWithValue("@msg", messageText);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        private Microsoft.Data.Sqlite.SqliteConnection OpenFy(int societyId, string fyCode, string op) =>
            _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.FinancialYear,
                SocietyId = societyId,
                FYCode = fyCode,
                OperationType = op
            });
    }
}
