using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static partial class StockTransfers
{
    internal static async Task<IResult> List(
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        bool? overdue,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(InventoryPermissions.StockRead, entityId, cancellationToken);
        }
        else
        {
            session.Demand(InventoryPermissions.StockRead);
        }

        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var query = database.StockTransfers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (overdue == true)
        {
            query = query.Where(x => x.Status == "in_transit" && x.PlannedArrivalAt < now);
        }

        var limit = request.Limit();
        var cursor = request.Cursor();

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

        var transferIds = rows.Select(x => x.Id).ToList();
        var lines = await database.StockTransferLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && transferIds.Contains(x.TransferId))
            .ToDictionaryAsync(x => x.TransferId, cancellationToken);

        return Results.Ok(new PageView<StockTransferView>(
            rows.Select(header => View(new TransferDocument(header, lines[header.Id]))).ToList(),
            page));
    }

}
