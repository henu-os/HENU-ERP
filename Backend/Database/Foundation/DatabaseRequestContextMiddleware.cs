using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace JeevikaERP.Database.Foundation
{
    /// <summary>
    /// Request-scoped middleware that binds X-Society-Id and X-FY-Code (or X-FY-Id) headers
    /// into AsyncLocal DatabaseContextService for the duration of an HTTP request.
    /// Avoids mutable singleton ActiveSocietyId / ActiveFYCode state across concurrent requests.
    /// </summary>
    public sealed class DatabaseRequestContextMiddleware
    {
        private readonly RequestDelegate _next;

        public DatabaseRequestContextMiddleware(RequestDelegate next)
        {
            _next = next ?? throw new ArgumentNullException(nameof(next));
        }

        public async Task InvokeAsync(HttpContext httpContext)
        {
            var contextService = new DatabaseContextService();
            int? societyId = null;
            int? fyId = null;
            string? fyCode = null;

            if (httpContext.Request.Headers.TryGetValue("X-Society-Id", out var socVal) &&
                int.TryParse(socVal.ToString(), out var parsedSoc) && parsedSoc > 0)
            {
                societyId = parsedSoc;
            }

            if (httpContext.Request.Headers.TryGetValue("X-FY-Id", out var fyIdVal) &&
                int.TryParse(fyIdVal.ToString(), out var parsedFyId) && parsedFyId > 0)
            {
                fyId = parsedFyId;
            }

            if (httpContext.Request.Headers.TryGetValue("X-FY-Code", out var fyCodeVal) &&
                !string.IsNullOrWhiteSpace(fyCodeVal.ToString()))
            {
                fyCode = fyCodeVal.ToString().Trim();
            }

            var userName = httpContext.User?.Identity?.Name ?? "ANONYMOUS";

            DatabaseOperationContext opCtx;
            if (societyId.HasValue && !string.IsNullOrWhiteSpace(fyCode))
            {
                opCtx = new DatabaseOperationContext
                {
                    Tier = DatabaseTier.FinancialYear,
                    SocietyId = societyId,
                    FinancialYearId = fyId,
                    FYCode = fyCode,
                    UserName = userName,
                    OperationType = $"{httpContext.Request.Method}:{httpContext.Request.Path}"
                };
            }
            else if (societyId.HasValue)
            {
                opCtx = new DatabaseOperationContext
                {
                    Tier = DatabaseTier.Society,
                    SocietyId = societyId,
                    FinancialYearId = fyId,
                    UserName = userName,
                    OperationType = $"{httpContext.Request.Method}:{httpContext.Request.Path}"
                };
            }
            else
            {
                opCtx = new DatabaseOperationContext
                {
                    Tier = DatabaseTier.System,
                    UserName = userName,
                    OperationType = $"{httpContext.Request.Method}:{httpContext.Request.Path}"
                };
            }

            contextService.SetContext(opCtx);
            try
            {
                await _next(httpContext);
            }
            finally
            {
                contextService.ClearContext();
            }
        }
    }
}
