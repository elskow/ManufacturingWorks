using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionDefinitionsEndpoints
{
    internal static async Task<IResult> List(
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? itemId,
        Guid? legalEntityId,
        string? productionModel,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var explicitEntity = legalEntityId is { } scopeEntityId && scopeEntityId != Guid.Empty;
        if (explicitEntity)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.Read, legalEntityId!.Value, cancellationToken);
        }
        else
        {
            session.Demand(ManufacturingPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var query = database.ProductionDefinitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (explicitEntity)
        {
            query = query.Where(x => x.LegalEntityId == legalEntityId!.Value || x.LegalEntityId == null);
        }
        else
        {
            var candidates = await query
                .Where(x => x.LegalEntityId != null)
                .Select(x => x.LegalEntityId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntities = await scopeAuthorizer.AllowedLegalEntityIds(
                ManufacturingPermissions.Read,
                candidates,
                cancellationToken);
            query = query.Where(x => x.LegalEntityId == null || allowedEntities.Contains(x.LegalEntityId.Value));
        }

        if (!string.IsNullOrWhiteSpace(productionModel))
        {
            var model = productionModel.Trim().ToLowerInvariant();
            query = query.Where(x => x.ProductionModel == model);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        var (rows, page) = await ManufacturingQueries.PageByIdAsync(query, request, cancellationToken);

        return Results.Ok(new PageView<ProductionDefinitionView>(
            rows.Select(x => ProductionDefinitionQueries.View(x, [])).ToList(),
            page));
    }
}
