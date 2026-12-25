using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static partial class MaterialPlanningEndpoints
{
    internal static async Task<IResult> List(
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        if (legalEntityId is { } scopeEntityId && scopeEntityId != Guid.Empty)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.Read, scopeEntityId, cancellationToken);
        }
        else
        {
            session.Demand(ManufacturingPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var query = database.MaterialPlans
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        var (rows, page) = await ManufacturingQueries.PageByIdAsync(query, request, cancellationToken);

        return Results.Ok(new PageView<MaterialPlanView>(
            rows.Select(plan => MaterialPlanQueries.View(plan, [])).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid materialPlanId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var plan = await MaterialPlanQueries.FindAsync(
            database,
            session.RequiredTenantId,
            materialPlanId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material plan matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, plan.LegalEntityId, cancellationToken);

        return Results.Ok(await MaterialPlanQueries.ViewAsync(
            database,
            session.RequiredTenantId,
            plan.Id,
            cancellationToken));
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
