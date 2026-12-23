using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> CloseChecklist(
        Guid fiscalPeriodId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        PeriodCloseService closeService,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var period = await database.FiscalPeriods
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == fiscalPeriodId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No fiscal period matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, period.LegalEntityId, cancellationToken);

        var entity = await legalEntities.GetForTenant(tenantId, period.LegalEntityId, cancellationToken);
        var report = await closeService.ReconcileAsync(tenantId, entity, period, cancellationToken);
        httpContext.SetVersionHeader(period.Version);
        return Results.Ok(closeService.BuildChecklist(period, report).View);
    }
}
