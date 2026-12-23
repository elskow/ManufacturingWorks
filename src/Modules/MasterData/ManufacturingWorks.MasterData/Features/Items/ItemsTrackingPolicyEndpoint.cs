using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal sealed record ItemTrackingPolicyRequest(string? TrackingPolicy, bool? ExpiryRequired);

internal static class ItemsTrackingPolicyEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        ItemTrackingPolicyRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        IItemStockMovementReader stockMovements,
        IOpenPurchaseOrderLineReader openPurchaseOrders,
        IOpenSalesOrderLineReader openSalesOrders,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, item.Version);

        var policy = MasterDataSupport.TrackingPolicy(request.TrackingPolicy);
        var expiryRequired = request.ExpiryRequired ?? false;

        if (expiryRequired && policy != TrackingPolicies.Lot)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TRACKING_POLICY_INVALID,
                "Required expiry needs lot tracking.",
                new Dictionary<string, string> { ["expiryRequired"] = "Only valid with lot tracking." });
        }

        var lotTracked = policy == TrackingPolicies.Lot;
        var serialTracked = policy == TrackingPolicies.Serial;

        if (lotTracked == item.LotTracked
            && serialTracked == item.SerialTracked
            && expiryRequired == item.ExpiryRequired)
        {
            httpContext.SetVersionHeader(item.Version);
            return Results.Ok(MasterDataSupport.View(item));
        }

        if (await stockMovements.HasAny(tenantId, itemId, cancellationToken))
        {
            throw new Rejection(
                MasterDataRejections.TrackingPolicyLocked,
                "The tracking policy cannot change once the item has stock movements.",
                new Dictionary<string, string> { ["trackingPolicy"] = "The item has stock ledger entries." });
        }

        if (await openPurchaseOrders.HasOpenLines(tenantId, itemId, cancellationToken)
            || await openSalesOrders.HasOpenLines(tenantId, itemId, cancellationToken))
        {
            throw new Rejection(
                MasterDataRejections.ItemInUse,
                "The tracking policy cannot change while active documents reference the item.",
                new Dictionary<string, string> { ["trackingPolicy"] = "The item is referenced by active documents." });
        }

        var now = DateTimeOffset.UtcNow;
        var after = item with
        {
            LotTracked = lotTracked,
            SerialTracked = serialTracked,
            ExpiryRequired = expiryRequired,
            Version = item.Version + 1,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Items
            .Where(x => x.Id == itemId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.LotTracked, lotTracked)
                    .SetProperty(x => x.SerialTracked, serialTracked)
                    .SetProperty(x => x.ExpiryRequired, expiryRequired)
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
            "ItemUpdated",
            MasterDataSupport.ItemEvent(eventId, tenantId, after, item),
            now,
            httpContext.TraceIdentifier);

        await database.SaveChangesAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry("item.tracking-policy", "item", item.Id, Guid.Empty, MasterDataSupport.View(item), MasterDataSupport.View(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.View(after));
    }
}
