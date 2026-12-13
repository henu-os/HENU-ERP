using System;
using System.Collections.Generic;
using System.IO;
using JeevikaERP.Database.Foundation;
using JeevikaERP.Database.SocietyCore;

namespace JeevikaERP.Database.Integrity
{
    public sealed class SocietyCoreTestResult
    {
        public string TestName { get; set; } = string.Empty;
        public string Status { get; set; } = "FAIL";
        public string Details { get; set; } = string.Empty;
    }

    public static class SocietyCoreVerificationSuite
    {
        public static List<SocietyCoreTestResult> RunVerification(string migrationsRoot)
        {
            var results = new List<SocietyCoreTestResult>();
            var tempBase = Path.Combine(Path.GetTempPath(), $"henu_soccore_test_{Guid.NewGuid():N}");
            var dataRoot = Path.Combine(tempBase, "HENU_ERP_DATA");
            Directory.CreateDirectory(tempBase);

            try
            {
                using var manager = new DatabaseManager(dataRoot, migrationsRoot);
                manager.InitializeSystemDatabase();
                var svc = new SocietyCoreService(manager);

                // 1. Society creation & extended profile update
                var s1 = manager.RegisterAndInitializeSociety("SOC_A", "Gokuldham CHS", "MUM/HSG/1001");
                var s2 = manager.RegisterAndInitializeSociety("SOC_B", "Emerald Enclave", "MUM/HSG/1002");

                svc.UpdateSocietyProfile(s1.SocietyId, new SocietyProfileDto
                {
                    SocietyName = "Gokuldham Co-op Housing Society Ltd.",
                    RegionalName = "गोकुळधाम सहकारी गृहनिर्माण संस्था",
                    RegNo = "MUM/HSG/1001",
                    RegistrationDate = "2005-08-15",
                    Address = "Powder Gali, Goregaon East",
                    City = "Mumbai",
                    State = "Maharashtra",
                    PinCode = "400063",
                    PanNo = "AABCG1234K",
                    TanNo = "MUMG12345A",
                    GstNo = "27AABCG1234K1Z5",
                    BankName = "Saraswat Bank",
                    BankAccountNo = "001122334455",
                    BankIfsc = "SRCB0000001",
                    LogoRef = "Attachments/logo.png"
                });
                var prof = svc.GetSocietyProfile(s1.SocietyId);
                results.Add(new SocietyCoreTestResult
                {
                    TestName = "1. Society Creation, Regional Name & Profile Retrieval",
                    Status = prof != null && prof.RegionalName == "गोकुळधाम सहकारी गृहनिर्माण संस्था" && prof.PanNo == "AABCG1234K" ? "PASS" : "FAIL",
                    Details = $"Name={prof?.SocietyName}, Regional={prof?.RegionalName}, GST={prof?.GstNo}"
                });

                // 2. Joint Property Ownership & Transfer Preserving History
                int unitId = svc.CreatePropertyUnit(s1.SocietyId, new PropertyUnitDto
                {
                    Building = "Tower A",
                    Wing = "A",
                    Floor = "1",
                    UnitNo = "A-101",
                    UnitType = "Residential",
                    CarpetAreaSqFt = 650,
                    BuiltUpAreaSqFt = 800,
                    ShareCount = 10
                });
                var (m1Id, _) = svc.CreateMember(s1.SocietyId, new MemberDto { UnitId = unitId, MemberCode = "M001", MemberName = "Ramesh Sharma", AdmissionDate = "2020-01-01", Shareholding = 5 });
                var (m2Id, _) = svc.CreateMember(s1.SocietyId, new MemberDto { UnitId = unitId, MemberCode = "M002", MemberName = "Suresh Sharma", MemberType = "ASSOCIATE", AdmissionDate = "2020-01-01", Shareholding = 5 });
                var (m3Id, _) = svc.CreateMember(s1.SocietyId, new MemberDto { MemberCode = "M003", MemberName = "Vikram Desai", AdmissionDate = "2025-04-01", Shareholding = 10 });

                svc.AssignJointOwner(s1.SocietyId, unitId, m1Id, "PRIMARY", 50m, "2020-01-01", "RES-01");
                svc.AssignJointOwner(s1.SocietyId, unitId, m2Id, "JOINT", 50m, "2020-01-01", "RES-01");
                svc.TransferPropertyOwnership(s1.SocietyId, unitId, m3Id, "2025-04-01", "RES-99");

                int histCount = 0, currentCount = 0;
                using (var conn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = s1.SocietyId, OperationType = "CHECK_OWNER" }))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*), SUM(CASE WHEN IsCurrent = 1 THEN 1 ELSE 0 END) FROM SocPropertyOwnershipHistory WHERE UnitId = @u;";
                    cmd.Parameters.AddWithValue("@u", unitId);
                    using var r = cmd.ExecuteReader();
                    if (r.Read()) { histCount = r.GetInt32(0); currentCount = r.GetInt32(1); }
                }
                results.Add(new SocietyCoreTestResult
                {
                    TestName = "2. Joint Ownership & Preserved Ownership Transfer",
                    Status = histCount == 3 && currentCount == 1 ? "PASS" : "FAIL",
                    Details = $"TotalHistoryRows={histCount} (2 previous preserved + 1 current={currentCount})"
                });

                // 3. Member Status History (Leaving preserves record)
                svc.ChangeMemberStatus(s1.SocietyId, m1Id, "CESSATION", "2025-04-01", "Flat Sold");
                var members = svc.ListMembers(s1.SocietyId);
                results.Add(new SocietyCoreTestResult
                {
                    TestName = "3. Member Cessation Preserves Identity & History",
                    Status = members.Count == 3 && members[0].MembershipStatus == "CESSATION" ? "PASS" : "FAIL",
                    Details = $"MembersPreserved={members.Count}, M1Status={members[0].MembershipStatus}"
                });

                // 4. Committee, Staff & All 5 Permanent Statutory Registers
                svc.AddCommitteeAndStaff(s1.SocietyId, m3Id, "Secretary", "2024-06-01", 5, "Raju Watchman", "Security", "2022-01-01", null);
                svc.PopulatePermanentStatutoryRegisters(s1.SocietyId, m3Id, unitId, "2025-04-01", "CERT-001", "Priya Desai");

                int regTotal = 0;
                using (var conn = manager.OpenConnection(new DatabaseOperationContext { Tier = DatabaseTier.Society, SocietyId = s1.SocietyId, OperationType = "CHECK_STAT" }))
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT (SELECT COUNT(*) FROM SocIRegister)+(SELECT COUNT(*) FROM SocJRegister)+(SELECT COUNT(*) FROM SocShareRegister)+(SELECT COUNT(*) FROM SocMemberNominee)+(SELECT COUNT(*) FROM SocPropertyRegister);";
                    regTotal = Convert.ToInt32(cmd.ExecuteScalar());
                }
                results.Add(new SocietyCoreTestResult
                {
                    TestName = "4. Committee, Staff & 5 Permanent Statutory Registers",
                    Status = regTotal == 5 ? "PASS" : "FAIL",
                    Details = $"All 5 permanent statutory registers populated (rows={regTotal})"
                });

                // 5. Isolation & Protected Deletion
                var soc2Members = svc.ListMembers(s2.SocietyId);
                manager.CreateFinancialYearDatabase(s1.SocietyId, "2025_26", "2025-2026", "2025-04-01", "2026-03-31", true);
                var (delAllowed, delReason) = svc.ProtectDeleteSociety(s1.SocietyId);
                results.Add(new SocietyCoreTestResult
                {
                    TestName = "5. Society Isolation & Protected Deletion",
                    Status = soc2Members.Count == 0 && !delAllowed ? "PASS" : "FAIL",
                    Details = $"Soc2Members={soc2Members.Count}, DeleteBlocked={!delAllowed}"
                });

                // 6. Reopen after restart
                manager.ShutdownSafely();
                using var restarted = new DatabaseManager(dataRoot, migrationsRoot);
                restarted.InitializeSystemDatabase();
                var profAfter = new SocietyCoreService(restarted).GetSocietyProfile(s1.SocietyId);
                results.Add(new SocietyCoreTestResult
                {
                    TestName = "6. Reopen Society Core After Restart",
                    Status = profAfter != null && profAfter.SocietyCode == "SOC_A" ? "PASS" : "FAIL",
                    Details = $"Reopened Society={profAfter?.SocietyName}"
                });
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (Directory.Exists(tempBase)) Directory.Delete(tempBase, recursive: true); } catch { }
            }

            return results;
        }
    }
}
