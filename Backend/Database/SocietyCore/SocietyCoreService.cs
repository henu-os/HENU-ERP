using System;
using System.Collections.Generic;
using System.Text.Json;
using JeevikaERP.Database.Foundation;
using Microsoft.Data.Sqlite;

namespace JeevikaERP.Database.SocietyCore
{
    public sealed class SocietyProfileDto
    {
        public int SocietyId { get; set; }
        public string SocietyUid { get; set; } = string.Empty;
        public string SocietyCode { get; set; } = string.Empty;
        public string SocietyName { get; set; } = string.Empty;
        public string? RegionalName { get; set; }
        public string? RegNo { get; set; }
        public string? RegistrationDate { get; set; }
        public string? Address { get; set; }
        public string? City { get; set; }
        public string? State { get; set; }
        public string? PinCode { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? PanNo { get; set; }
        public string? TanNo { get; set; }
        public string? GstNo { get; set; }
        public string? BankName { get; set; }
        public string? BankAccountNo { get; set; }
        public string? BankIfsc { get; set; }
        public string? LogoRef { get; set; }
        public string Status { get; set; } = "ACTIVE";
    }

    public sealed class PropertyUnitDto
    {
        public int UnitId { get; set; }
        public string? Building { get; set; }
        public string? Wing { get; set; }
        public string? Floor { get; set; }
        public string UnitNo { get; set; } = string.Empty;
        public string UnitType { get; set; } = "Residential";
        public decimal AreaSqFt { get; set; }
        public decimal CarpetAreaSqFt { get; set; }
        public decimal BuiltUpAreaSqFt { get; set; }
        public int ShareCount { get; set; }
        public string PropertyStatus { get; set; } = "OCCUPIED";
    }

    public sealed class MemberDto
    {
        public int MemberId { get; set; }
        public string MemberUid { get; set; } = string.Empty;
        public int? UnitId { get; set; }
        public string MemberCode { get; set; } = string.Empty;
        public string MemberName { get; set; } = string.Empty;
        public string? PreviousName { get; set; }
        public string MemberType { get; set; } = "REGULAR";
        public string? AdmissionDate { get; set; }
        public string MembershipStatus { get; set; } = "ACTIVE";
        public string? Mobile { get; set; }
        public string? Email { get; set; }
        public string? PanNo { get; set; }
        public string? Address { get; set; }
        public int Shareholding { get; set; }
    }

    /// <summary>
    /// Centralized service for Society Profile, Permanent Members, Joint/Historical Properties,
    /// Committee, Staff, and Permanent Statutory Registers inside society-core.sqlite.
    /// </summary>
    public sealed class SocietyCoreService
    {
        private readonly DatabaseManager _dbManager;

        public SocietyCoreService(DatabaseManager dbManager)
        {
            _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        }

        public SocietyProfileDto? GetSocietyProfile(int societyId)
        {
            using var conn = OpenSoc(societyId, "READ_PROFILE");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT SocietyId, SocietyUid, SocietyCode, SocietyName, RegionalName, RegNo, RegistrationDate,
                       Address, City, State, PinCode, Phone, Email, PanNo, TanNo, GstNo,
                       BankName, BankAccountNo, BankIfsc, LogoRef, Status
                FROM SocietyInfo WHERE IsDeleted = 0 LIMIT 1;";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new SocietyProfileDto
            {
                SocietyId = r.GetInt32(0),
                SocietyUid = r.GetString(1),
                SocietyCode = r.GetString(2),
                SocietyName = r.GetString(3),
                RegionalName = r.IsDBNull(4) ? null : r.GetString(4),
                RegNo = r.IsDBNull(5) ? null : r.GetString(5),
                RegistrationDate = r.IsDBNull(6) ? null : r.GetString(6),
                Address = r.IsDBNull(7) ? null : r.GetString(7),
                City = r.IsDBNull(8) ? null : r.GetString(8),
                State = r.IsDBNull(9) ? null : r.GetString(9),
                PinCode = r.IsDBNull(10) ? null : r.GetString(10),
                Phone = r.IsDBNull(11) ? null : r.GetString(11),
                Email = r.IsDBNull(12) ? null : r.GetString(12),
                PanNo = r.IsDBNull(13) ? null : r.GetString(13),
                TanNo = r.IsDBNull(14) ? null : r.GetString(14),
                GstNo = r.IsDBNull(15) ? null : r.GetString(15),
                BankName = r.IsDBNull(16) ? null : r.GetString(16),
                BankAccountNo = r.IsDBNull(17) ? null : r.GetString(17),
                BankIfsc = r.IsDBNull(18) ? null : r.GetString(18),
                LogoRef = r.IsDBNull(19) ? null : r.GetString(19),
                Status = r.GetString(20)
            };
        }

        public void UpdateSocietyProfile(int societyId, SocietyProfileDto dto, string userName = "ADMIN")
        {
            using var conn = OpenSoc(societyId, "UPDATE_PROFILE", userName);
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    UPDATE SocietyInfo SET
                        SocietyName = @name, RegionalName = @rname, RegNo = @reg, RegistrationDate = @rdate,
                        Address = @addr, City = @city, State = @state, PinCode = @pin,
                        Phone = @phone, Email = @email, PanNo = @pan, TanNo = @tan, GstNo = @gst,
                        BankName = @bname, BankAccountNo = @bacc, BankIfsc = @bifsc, LogoRef = @logo,
                        UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                    WHERE SocietyId = @sid;";
                cmd.Parameters.AddWithValue("@name", dto.SocietyName);
                cmd.Parameters.AddWithValue("@rname", (object?)dto.RegionalName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@reg", (object?)dto.RegNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@rdate", (object?)dto.RegistrationDate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@addr", (object?)dto.Address ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@city", (object?)dto.City ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@state", (object?)dto.State ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@pin", (object?)dto.PinCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@phone", (object?)dto.Phone ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@email", (object?)dto.Email ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@pan", (object?)dto.PanNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@tan", (object?)dto.TanNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@gst", (object?)dto.GstNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@bname", (object?)dto.BankName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@bacc", (object?)dto.BankAccountNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@bifsc", (object?)dto.BankIfsc ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@logo", (object?)dto.LogoRef ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@sid", societyId);
                cmd.ExecuteNonQuery();
            }
            LogSocAudit(conn, tx, userName, "UPDATE", "SocietyInfo", societyId.ToString(), dto);
            tx.Commit();
        }

        public int CreatePropertyUnit(int societyId, PropertyUnitDto dto, string userName = "ADMIN")
        {
            using var conn = OpenSoc(societyId, "CREATE_PROPERTY", userName);
            using var tx = conn.BeginTransaction();
            int unitId;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocPropertyUnit (UnitUid, Building, Wing, Floor, UnitNo, UnitType, AreaSqFt, CarpetAreaSqFt, BuiltUpAreaSqFt, ShareCount, PropertyStatus)
                    VALUES (@uid, @bld, @wing, @flr, @uno, @utype, @area, @carp, @built, @shr, @st);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@bld", (object?)dto.Building ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@wing", (object?)dto.Wing ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@flr", (object?)dto.Floor ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@uno", dto.UnitNo);
                cmd.Parameters.AddWithValue("@utype", dto.UnitType);
                cmd.Parameters.AddWithValue("@area", dto.AreaSqFt);
                cmd.Parameters.AddWithValue("@carp", dto.CarpetAreaSqFt);
                cmd.Parameters.AddWithValue("@built", dto.BuiltUpAreaSqFt);
                cmd.Parameters.AddWithValue("@shr", dto.ShareCount);
                cmd.Parameters.AddWithValue("@st", dto.PropertyStatus);
                unitId = Convert.ToInt32(cmd.ExecuteScalar());
            }
            LogSocAudit(conn, tx, userName, "CREATE", "SocPropertyUnit", unitId.ToString(), dto);
            tx.Commit();
            return unitId;
        }

        public (int MemberId, string MemberUid) CreateMember(int societyId, MemberDto dto, string userName = "ADMIN")
        {
            var memberUid = string.IsNullOrWhiteSpace(dto.MemberUid) ? Guid.NewGuid().ToString("D") : dto.MemberUid;
            using var conn = OpenSoc(societyId, "CREATE_MEMBER", userName);
            using var tx = conn.BeginTransaction();
            int memberId;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocMember
                        (MemberUid, UnitId, MemberCode, MemberName, PreviousName, MemberType, MembershipDate, MembershipStatus, Email, Mobile, PanNo, Address, Shareholding)
                    VALUES
                        (@uid, @unit, @code, @name, @prev, @mtype, @adm, @st, @email, @mob, @pan, @addr, @shr);
                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("@uid", memberUid);
                cmd.Parameters.AddWithValue("@unit", (object?)dto.UnitId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@code", dto.MemberCode);
                cmd.Parameters.AddWithValue("@name", dto.MemberName);
                cmd.Parameters.AddWithValue("@prev", (object?)dto.PreviousName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@mtype", dto.MemberType);
                cmd.Parameters.AddWithValue("@adm", (object?)dto.AdmissionDate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@st", dto.MembershipStatus);
                cmd.Parameters.AddWithValue("@email", (object?)dto.Email ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@mob", (object?)dto.Mobile ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@pan", (object?)dto.PanNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@addr", (object?)dto.Address ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@shr", dto.Shareholding);
                memberId = Convert.ToInt32(cmd.ExecuteScalar());
            }

            using (var hCmd = conn.CreateCommand())
            {
                hCmd.Transaction = tx;
                hCmd.CommandText = @"
                    INSERT INTO SocMemberStatusHistory (MemberId, OldStatus, NewStatus, EffectiveDate, Reason, ChangedBy)
                    VALUES (@mid, NULL, @st, @dt, 'Initial Admission', @by);";
                hCmd.Parameters.AddWithValue("@mid", memberId);
                hCmd.Parameters.AddWithValue("@st", dto.MembershipStatus);
                hCmd.Parameters.AddWithValue("@dt", dto.AdmissionDate ?? DateTime.UtcNow.ToString("yyyy-MM-dd"));
                hCmd.Parameters.AddWithValue("@by", userName);
                hCmd.ExecuteNonQuery();
            }

            LogSocAudit(conn, tx, userName, "CREATE", "SocMember", memberId.ToString(), new { dto.MemberCode, dto.MemberName, memberUid });
            tx.Commit();
            return (memberId, memberUid);
        }

        public List<MemberDto> ListMembers(int societyId)
        {
            var list = new List<MemberDto>();
            using var conn = OpenSoc(societyId, "LIST_MEMBERS");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT MemberId, MemberUid, UnitId, MemberCode, MemberName, PreviousName, MemberType, MembershipDate,
                       MembershipStatus, Mobile, Email, PanNo, Address, Shareholding
                FROM SocMember WHERE IsDeleted = 0 ORDER BY MemberId;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new MemberDto
                {
                    MemberId = r.GetInt32(0),
                    MemberUid = r.GetString(1),
                    UnitId = r.IsDBNull(2) ? null : r.GetInt32(2),
                    MemberCode = r.GetString(3),
                    MemberName = r.GetString(4),
                    PreviousName = r.IsDBNull(5) ? null : r.GetString(5),
                    MemberType = r.GetString(6),
                    AdmissionDate = r.IsDBNull(7) ? null : r.GetString(7),
                    MembershipStatus = r.GetString(8),
                    Mobile = r.IsDBNull(9) ? null : r.GetString(9),
                    Email = r.IsDBNull(10) ? null : r.GetString(10),
                    PanNo = r.IsDBNull(11) ? null : r.GetString(11),
                    Address = r.IsDBNull(12) ? null : r.GetString(12),
                    Shareholding = r.GetInt32(13)
                });
            }
            return list;
        }

        public void AssignJointOwner(int societyId, int unitId, int memberId, string role, decimal pct, string fromDate, string? resNo = null, string userName = "ADMIN")
        {
            using var conn = OpenSoc(societyId, "ASSIGN_OWNER", userName);
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocPropertyOwnershipHistory (OwnershipUid, UnitId, MemberId, OwnershipRole, OwnershipPct, FromDate, IsCurrent, ResolutionNo)
                    VALUES (@uid, @unit, @mem, @role, @pct, @from, 1, @res);";
                cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@unit", unitId);
                cmd.Parameters.AddWithValue("@mem", memberId);
                cmd.Parameters.AddWithValue("@role", role);
                cmd.Parameters.AddWithValue("@pct", pct);
                cmd.Parameters.AddWithValue("@from", fromDate);
                cmd.Parameters.AddWithValue("@res", (object?)resNo ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
            LogSocAudit(conn, tx, userName, "ASSIGN_OWNER", "SocPropertyOwnershipHistory", $"{unitId}:{memberId}", new { role, pct, fromDate });
            tx.Commit();
        }

        /// <summary>
        /// Transfers property ownership while preserving all previous ownership history rows (IsCurrent = 0, ToDate set).
        /// </summary>
        public void TransferPropertyOwnership(int societyId, int unitId, int newMemberId, string transferDate, string resolutionNo, string userName = "ADMIN")
        {
            using var conn = OpenSoc(societyId, "TRANSFER_OWNERSHIP", userName);
            using var tx = conn.BeginTransaction();

            // Close current ownership rows (preserve history!)
            using (var closeCmd = conn.CreateCommand())
            {
                closeCmd.Transaction = tx;
                closeCmd.CommandText = "UPDATE SocPropertyOwnershipHistory SET IsCurrent = 0, ToDate = @td WHERE UnitId = @u AND IsCurrent = 1;";
                closeCmd.Parameters.AddWithValue("@td", transferDate);
                closeCmd.Parameters.AddWithValue("@u", unitId);
                closeCmd.ExecuteNonQuery();
            }

            // Insert new current owner
            using (var insCmd = conn.CreateCommand())
            {
                insCmd.Transaction = tx;
                insCmd.CommandText = @"
                    INSERT INTO SocPropertyOwnershipHistory (OwnershipUid, UnitId, MemberId, OwnershipRole, OwnershipPct, FromDate, IsCurrent, ResolutionNo)
                    VALUES (@uid, @unit, @mem, 'PRIMARY', 100.00, @from, 1, @res);";
                insCmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
                insCmd.Parameters.AddWithValue("@unit", unitId);
                insCmd.Parameters.AddWithValue("@mem", newMemberId);
                insCmd.Parameters.AddWithValue("@from", transferDate);
                insCmd.Parameters.AddWithValue("@res", resolutionNo);
                insCmd.ExecuteNonQuery();
            }

            // Record transfer & update member's current UnitId
            using (var trfCmd = conn.CreateCommand())
            {
                trfCmd.Transaction = tx;
                trfCmd.CommandText = @"
                    INSERT INTO SocMemberTransfer (MemberId, FromName, ToName, TransferDate, ResolutionNo, Remarks)
                    VALUES (@mem, 'Previous Owner', (SELECT MemberName FROM SocMember WHERE MemberId = @mem), @dt, @res, 'Preserved Ownership Transfer');
                    UPDATE SocMember SET UnitId = @unit, UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now') WHERE MemberId = @mem;";
                trfCmd.Parameters.AddWithValue("@mem", newMemberId);
                trfCmd.Parameters.AddWithValue("@unit", unitId);
                trfCmd.Parameters.AddWithValue("@dt", transferDate);
                trfCmd.Parameters.AddWithValue("@res", resolutionNo);
                trfCmd.ExecuteNonQuery();
            }

            LogSocAudit(conn, tx, userName, "TRANSFER", "SocPropertyOwnershipHistory", unitId.ToString(), new { newMemberId, transferDate, resolutionNo });
            tx.Commit();
        }

        public void ChangeMemberStatus(int societyId, int memberId, string newStatus, string effectiveDate, string reason, string userName = "ADMIN")
        {
            using var conn = OpenSoc(societyId, "CHANGE_MEMBER_STATUS", userName);
            using var tx = conn.BeginTransaction();

            string? oldStatus;
            using (var getCmd = conn.CreateCommand())
            {
                getCmd.Transaction = tx;
                getCmd.CommandText = "SELECT MembershipStatus FROM SocMember WHERE MemberId = @mid;";
                getCmd.Parameters.AddWithValue("@mid", memberId);
                oldStatus = Convert.ToString(getCmd.ExecuteScalar());
            }

            using (var updCmd = conn.CreateCommand())
            {
                updCmd.Transaction = tx;
                updCmd.CommandText = @"
                    UPDATE SocMember SET MembershipStatus = @st, IsActive = @act, UpdatedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now') WHERE MemberId = @mid;
                    INSERT INTO SocMemberStatusHistory (MemberId, OldStatus, NewStatus, EffectiveDate, Reason, ChangedBy)
                    VALUES (@mid, @old, @st, @dt, @rsn, @by);";
                updCmd.Parameters.AddWithValue("@st", newStatus);
                updCmd.Parameters.AddWithValue("@act", newStatus.Equals("ACTIVE", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
                updCmd.Parameters.AddWithValue("@mid", memberId);
                updCmd.Parameters.AddWithValue("@old", (object?)oldStatus ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("@dt", effectiveDate);
                updCmd.Parameters.AddWithValue("@rsn", reason);
                updCmd.Parameters.AddWithValue("@by", userName);
                updCmd.ExecuteNonQuery();
            }

            LogSocAudit(conn, tx, userName, "STATUS_CHANGE", "SocMember", memberId.ToString(), new { oldStatus, newStatus, reason });
            tx.Commit();
        }

        public void AddCommitteeAndStaff(int societyId, int memberId, string designation, string electionDate, int tenureYears, string staffName, string staffRole, string joinDate, string? relievingDate)
        {
            using var conn = OpenSoc(societyId, "COMMITTEE_STAFF");
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocCommittee (MemberId, Designation, ElectionDate, TenureYears, FromDate, IsActive)
                    VALUES (@mid, @des, @edate, @ten, @edate, 1);
                    INSERT INTO SocStaff (StaffUid, StaffCode, StaffName, Role, Designation, StartDate, RelievingDate, IsActive)
                    VALUES (@suid, 'STF01', @sname, @srole, @srole, @jdate, @rdate, @sact);";
                cmd.Parameters.AddWithValue("@mid", memberId);
                cmd.Parameters.AddWithValue("@des", designation);
                cmd.Parameters.AddWithValue("@edate", electionDate);
                cmd.Parameters.AddWithValue("@ten", tenureYears);
                cmd.Parameters.AddWithValue("@suid", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@sname", staffName);
                cmd.Parameters.AddWithValue("@srole", staffRole);
                cmd.Parameters.AddWithValue("@jdate", joinDate);
                cmd.Parameters.AddWithValue("@rdate", (object?)relievingDate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@sact", string.IsNullOrEmpty(relievingDate) ? 1 : 0);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        public void PopulatePermanentStatutoryRegisters(int societyId, int memberId, int unitId, string admissionDate, string certNo, string nomineeName)
        {
            using var conn = OpenSoc(societyId, "STATUTORY_REGISTERS");
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO SocIRegister (MemberId, UnitId, SerialNo, AdmissionDate, EntranceFee) VALUES (@m, @u, 1, @dt, 100.00);
                    INSERT INTO SocJRegister (MemberId, UnitId, SerialNo, MemberClass, ShareCount) VALUES (@m, @u, 1, 'A', 10);
                    INSERT INTO SocShareRegister (MemberId, CertNo, DistinctiveFrom, DistinctiveTo, FaceValue, IssueDate) VALUES (@m, @cert, 1, 10, 500.00, @dt);
                    INSERT INTO SocMemberNominee (MemberId, NomineeName, Relationship, SharePct, ResolutionNo) VALUES (@m, @nom, 'Spouse', 100.00, 'RES-01');
                    INSERT OR IGNORE INTO SocPropertyRegister (UnitId, SurveyNo, CtsNo, CarpetAreaSqFt, BuiltUpAreaSqFt) VALUES (@u, 'SURV-1', 'CTS-1', 650.00, 800.00);";
                cmd.Parameters.AddWithValue("@m", memberId);
                cmd.Parameters.AddWithValue("@u", unitId);
                cmd.Parameters.AddWithValue("@dt", admissionDate);
                cmd.Parameters.AddWithValue("@cert", certNo);
                cmd.Parameters.AddWithValue("@nom", nomineeName);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        public (bool Allowed, string Reason) ProtectDeleteSociety(int societyId, bool adminOverride = false)
        {
            using var conn = OpenSoc(societyId, "PROTECT_DELETE");
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM FinancialYearIndex;";
            var fyCount = Convert.ToInt32(cmd.ExecuteScalar());
            if (fyCount > 0 && !adminOverride)
                return (false, $"Protected operation: Society {societyId} has {fyCount} Financial Year database(s). Deletion blocked.");

            return (true, "No financial years attached; protected deletion permitted with admin confirmation.");
        }

        private SqliteConnection OpenSoc(int societyId, string opType, string userName = "ADMIN")
        {
            return _dbManager.OpenConnection(new DatabaseOperationContext
            {
                Tier = DatabaseTier.Society,
                SocietyId = societyId,
                UserName = userName,
                OperationType = opType
            });
        }

        private static void LogSocAudit(SqliteConnection conn, SqliteTransaction tx, string user, string action, string entityType, string entityId, object details)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO SocietyCoreAuditLog (EventUid, UserName, Action, EntityType, EntityId, DetailsJson)
                VALUES (@uid, @u, @act, @et, @eid, @det);";
            cmd.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@u", user);
            cmd.Parameters.AddWithValue("@act", action);
            cmd.Parameters.AddWithValue("@et", entityType);
            cmd.Parameters.AddWithValue("@eid", entityId);
            cmd.Parameters.AddWithValue("@det", JsonSerializer.Serialize(details));
            cmd.ExecuteNonQuery();
        }
    }
}
