using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static Task<IResult> Accept(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        AcceptCurrent(
            quotationId,
            database,
            scopeAuthorizer,
            legalEntities,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            context,
            cancellationToken);
}
