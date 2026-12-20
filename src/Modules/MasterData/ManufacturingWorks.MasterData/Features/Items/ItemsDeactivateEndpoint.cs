using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class ItemsDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        IStockAvailabilityReader stockAvailability,
        IOpenPurchaseOrderLineReader openPurchaseOrders,
        IOpenSalesOrderLineReader openSalesOrders,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, item.Version);

        if (!item.IsActive)
        {
            httpContext.SetVersionHeader(item.Version);
            return Results.Ok(MasterDataSupport.View(item));
        }

        if (await MasterDataSupport.HasStockOnHandAsync(database, stockAvailability, tenantId, itemId, cancellationToken))
        {
            throw new Rejection(
                MasterDataRejections.ItemInUse,
                "The item holds stock and cannot be deactivated.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        if (await openPurchaseOrders.HasOpenLines(tenantId, itemId, cancellationToken)
            || await openSalesOrders.HasOpenLines(tenantId, itemId, cancellationToken))
        {
            throw new Rejection(
                MasterDataRejections.ItemInUse,
                "The item is referenced by an open purchase or sales order line.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        var now = DateTimeOffset.UtcNow;
        var after = item with
        {
            IsActive = false,
            Version = item.Version + 1,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Items
            .Where(x => x.Id == itemId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version)
                    .SetProperty(x => x.UpdatedAt, after.UpdatedAt),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {item.Version}.",
                new Dictionary<string, string> { ["version"] = item.Version.ToString() });
        }

        var eventId = Guid.NewGuid();
        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "ItemDeactivated",
            MasterDataSupport.ItemEvent(eventId, tenantId, after, item),
            now,
            httpContext.TraceIdentifier);

        await database.SaveChangesAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry("item.deactivate", "item", item.Id, Guid.Empty, MasterDataSupport.View(item), MasterDataSupport.View(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.View(after));
    }
}
