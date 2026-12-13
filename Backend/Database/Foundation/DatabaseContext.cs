using System;

namespace JeevikaERP.Database.Foundation
{
    public enum DatabaseTier
    {
        System,
        Society,
        FinancialYear
    }

    /// <summary>
    /// Mandatory execution context for every scoped database operation.
    /// Ensures no financial transaction executes against the wrong society or FY.
    /// </summary>
    public sealed class DatabaseOperationContext
    {
        public DatabaseTier Tier { get; init; }
        public int? SocietyId { get; init; }
        public int? FinancialYearId { get; init; }
        public string? FYCode { get; init; }
        public int? DatabaseId { get; init; }
        public int? SchemaVersion { get; init; }
        public string UserName { get; init; } = "SYSTEM";
        public string OperationType { get; init; } = "READ";

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(OperationType))
                throw new DatabaseContextException("OperationType is required on DatabaseOperationContext.");

            if (Tier == DatabaseTier.Society && (!SocietyId.HasValue || SocietyId.Value <= 0))
                throw new DatabaseContextException("SocietyId is required for Society-tier database operations.");

            if (Tier == DatabaseTier.FinancialYear)
            {
                if (!SocietyId.HasValue || SocietyId.Value <= 0)
                    throw new DatabaseContextException("SocietyId is required for FinancialYear-tier database operations.");
                if (string.IsNullOrWhiteSpace(FYCode))
                    throw new DatabaseContextException("FYCode is required for FinancialYear-tier database operations.");
            }
        }
    }

    public sealed class DatabaseContextException : InvalidOperationException
    {
        public DatabaseContextException(string message) : base(message) { }
    }
}
