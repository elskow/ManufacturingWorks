using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static Task<IResult> Reject(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        RejectCurrent(
            quotationId,
            database,
            scopeAuthorizer,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            context,
            cancellationToken);
}
