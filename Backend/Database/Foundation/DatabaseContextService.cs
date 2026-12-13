using System;
using System.Threading;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Tracks and validates the active Society / Financial-Year database context per async execution flow.
    /// </summary>
    public sealed class DatabaseContextService
    {
        private static readonly AsyncLocal<DatabaseOperationContext?> _current = new();

        public void SetContext(DatabaseOperationContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.Validate();
            _current.Value = context;
        }

        public DatabaseOperationContext? GetCurrentContext() => _current.Value;

        public DatabaseOperationContext RequireContext(DatabaseTier expectedTier)
        {
            var ctx = _current.Value
                ?? throw new DatabaseContextException($"No active database context set for {expectedTier} operation.");
            if (ctx.Tier != expectedTier)
                throw new DatabaseContextException($"Expected {expectedTier} context, but active context is {ctx.Tier}.");
            ctx.Validate();
            return ctx;
        }

        public void ClearContext() => _current.Value = null;
    }
}
