using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
        if (legalEntityId is { } scopeEntityId && scopeEntityId != Guid.Empty)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.Read, scopeEntityId, cancellationToken);
        }
        else
        {
            session.Demand(ManufacturingPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.ProductionDefinitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity || x.LegalEntityId == null);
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

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ProductionDefinitionView>(
            rows.Select(x => ProductionDefinitionQueries.View(x, [])).ToList(),
            page));
    }
}
