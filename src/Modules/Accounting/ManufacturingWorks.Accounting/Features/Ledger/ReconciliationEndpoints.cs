using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class ReconciliationEndpoints
{
    internal static async Task<IResult> Get(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        PeriodCloseService closeService,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        string? periodMonth,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entityId, cancellationToken);

        if (string.IsNullOrWhiteSpace(periodMonth))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "periodMonth is required.",
                new Dictionary<string, string> { ["periodMonth"] = "Required." });
        }

        var (year, month) = FiscalPeriodsEndpoints.ParseMonth(periodMonth);
        var entity = await legalEntities.Get(entityId, cancellationToken);
        var period = await database.FiscalPeriods
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == entityId
                    && x.Year == year
                    && x.Month == month,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No fiscal period matches the period month.",
                new Dictionary<string, string> { ["periodMonth"] = AccountingFormat.PeriodMonth(year, month) });

        var report = await closeService.ReconcileAsync(tenantId, entity, period, cancellationToken);
        return Results.Ok(closeService.BuildReconciliationView(period, report));
    }
}
