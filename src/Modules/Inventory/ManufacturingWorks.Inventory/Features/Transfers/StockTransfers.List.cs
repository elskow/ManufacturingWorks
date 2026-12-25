using System.Linq.Expressions;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static partial class StockTransfers
{
    internal static async Task<IResult> List(
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IInventorySettingsReader inventorySettings,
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

        var limit = request.Limit();
        var cursor = request.Cursor();
        List<StockTransfer> rows;
        bool hasMore;

        if (overdue == true)
        {
            var entityIds = legalEntityId is { } overdueEntityId
                ? new List<Guid> { overdueEntityId }
                : await query
                    .Where(x => x.Status == "in_transit")
                    .Select(x => x.LegalEntityId)
                    .Distinct()
                    .ToListAsync(cancellationToken);

            if (entityIds.Count == 0)
            {
                return Results.Ok(new PageView<StockTransferView>(
                    [],
                    new PageMetaView(null, false)));
            }

            var timeoutDays = new Dictionary<Guid, int>(entityIds.Count);

            foreach (var settingEntityId in entityIds)
            {
                timeoutDays[settingEntityId] = (await inventorySettings.Get(tenantId, settingEntityId, cancellationToken)).TransitTimeoutDays;
            }

            var parameter = Expression.Parameter(typeof(StockTransfer), "x");
            Expression? body = null;

            foreach (var settingEntityId in entityIds)
            {
                var cutoff = now.AddDays(-timeoutDays[settingEntityId]);
                var entityMatch = Expression.Equal(
                    Expression.Property(parameter, nameof(StockTransfer.LegalEntityId)),
                    Expression.Constant(settingEntityId));
                var issuedMatch = Expression.LessThan(
                    Expression.Property(parameter, nameof(StockTransfer.IssuedAt)),
                    Expression.Constant(cutoff));
                var branch = Expression.AndAlso(entityMatch, issuedMatch);
                body = body is null ? branch : Expression.OrElse(body, branch);
            }

            query = query
                .Where(x => x.Status == "in_transit")
                .Where(Expression.Lambda<Func<StockTransfer, bool>>(body!, parameter));

            if (cursor is { } overdueAfter)
            {
                query = query.Where(x => x.Id > overdueAfter);
            }

            (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
                limit,
                cancellationToken);
        }
        else
        {
            if (cursor is { } after)
            {
                query = query.Where(x => x.Id > after);
            }

            (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
                limit,
                cancellationToken);
        }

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
