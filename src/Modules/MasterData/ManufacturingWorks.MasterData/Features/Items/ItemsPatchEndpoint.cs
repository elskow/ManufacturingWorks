using System.Text.Json;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal sealed record ItemPatchRequest(
    string? Name,
    JsonElement Description,
    string? ItemType,
    string? BaseUom,
    JsonElement CategoryId,
    bool? ExpiryRequired,
    JsonElement ShelfLifeDays);

internal static class ItemsPatchEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        ItemPatchRequest request,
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
        var (hasDescription, requestedDescription) = MasterDataSupport.OptionalString(request.Description, "description");
        var (hasCategory, requestedCategoryId) = MasterDataSupport.OptionalGuid(request.CategoryId, "categoryId");
        var (hasShelfLife, requestedShelfLife) = MasterDataSupport.OptionalInt(request.ShelfLifeDays, "shelfLifeDays");

        if (request.Name is null
            && !hasDescription
            && request.ItemType is null
            && request.BaseUom is null
            && !hasCategory
            && request.ExpiryRequired is null
            && !hasShelfLife)
        {
            throw new Rejection(RejectionCodes.MASTERDATA_VALUE_INVALID, "An item update carries at least one field.");
        }

        var name = request.Name is null ? item.Name : MasterDataSupport.Name(request.Name, 200);
        var description = hasDescription ? MasterDataSupport.Description(requestedDescription) : item.Description;
        var itemType = request.ItemType is null ? item.ItemType : MasterDataSupport.ItemType(request.ItemType);
        var categoryId = item.CategoryId;

        if (hasCategory)
        {
            if (requestedCategoryId is { } category && category != item.CategoryId)
            {
                await MasterDataSupport.RequireCategory(database, tenantId, category, cancellationToken);
            }

            categoryId = requestedCategoryId;
        }

        if (itemType != item.ItemType
            && (await stockMovements.HasAny(tenantId, itemId, cancellationToken)
                || await openPurchaseOrders.HasOpenLines(tenantId, itemId, cancellationToken)
                || await openSalesOrders.HasOpenLines(tenantId, itemId, cancellationToken)))
        {
            throw new Rejection(
                MasterDataRejections.ItemInUse,
                "The item type cannot change while stock or active documents reference the item.",
                new Dictionary<string, string> { ["itemType"] = "The item is referenced by stock or active documents." });
        }

        var baseUom = item.BaseUomCode;

        if (request.BaseUom is not null)
        {
            baseUom = MasterDataSupport.Code(request.BaseUom, "baseUom");

            if (baseUom != item.BaseUomCode)
            {
                await MasterDataSupport.RequireUom(database, tenantId, baseUom, cancellationToken);

                if (await stockMovements.HasAny(tenantId, itemId, cancellationToken))
                {
                    throw new Rejection(
                        RejectionCodes.MASTERDATA_BASE_UOM_LOCKED,
                        "The base unit cannot change once the item has stock movements.",
                        new Dictionary<string, string> { ["baseUom"] = "The item has stock ledger entries." });
                }

                var hasConversions = await database.ItemUomConversions
                    .AsNoTracking()
                    .AnyAsync(x => x.TenantId == tenantId && x.ItemId == itemId, cancellationToken);

                if (hasConversions)
                {
                    throw new Rejection(
                        RejectionCodes.MASTERDATA_BASE_UOM_LOCKED,
                        "The base unit cannot change while item conversions exist.",
                        new Dictionary<string, string> { ["baseUom"] = "Remove the item conversions first." });
                }

                if (await openPurchaseOrders.HasOpenLines(tenantId, itemId, cancellationToken)
                    || await openSalesOrders.HasOpenLines(tenantId, itemId, cancellationToken))
                {
                    throw new Rejection(
                        MasterDataRejections.ItemInUse,
                        "The base unit cannot change while active documents reference the item.",
                        new Dictionary<string, string> { ["baseUom"] = "The item is referenced by active documents." });
                }
            }
        }

        var expiryRequired = request.ExpiryRequired ?? item.ExpiryRequired;
        var shelfLifeDays = hasShelfLife ? MasterDataSupport.ShelfLifeDays(requestedShelfLife) : item.ShelfLifeDays;

        if (expiryRequired != item.ExpiryRequired)
        {
            if (await stockMovements.HasAny(tenantId, itemId, cancellationToken))
            {
                throw new Rejection(
                    MasterDataRejections.TrackingPolicyLocked,
                    "The expiry requirement cannot change once the item has stock movements.",
                    new Dictionary<string, string> { ["expiryRequired"] = "The item has stock ledger entries." });
            }

            if (await openPurchaseOrders.HasOpenLines(tenantId, itemId, cancellationToken)
                || await openSalesOrders.HasOpenLines(tenantId, itemId, cancellationToken))
            {
                throw new Rejection(
                    MasterDataRejections.ItemInUse,
                    "The expiry requirement cannot change while active documents reference the item.",
                    new Dictionary<string, string> { ["expiryRequired"] = "The item is referenced by active documents." });
            }
        }

        if (expiryRequired && !item.LotTracked)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TRACKING_POLICY_INVALID,
                "Required expiry needs lot tracking.",
                new Dictionary<string, string> { ["expiryRequired"] = "Only valid with lot tracking." });
        }

        var changed = name != item.Name
            || description != item.Description
            || itemType != item.ItemType
            || baseUom != item.BaseUomCode
            || categoryId != item.CategoryId
            || expiryRequired != item.ExpiryRequired
            || shelfLifeDays != item.ShelfLifeDays;

        if (!changed)
        {
            httpContext.SetVersionHeader(item.Version);
            return Results.Ok(MasterDataSupport.View(item));
        }

        var now = DateTimeOffset.UtcNow;
        var after = item with
        {
            Name = name,
            Description = description,
            ItemType = itemType,
            BaseUomCode = baseUom,
            CategoryId = categoryId,
            ExpiryRequired = expiryRequired,
            ShelfLifeDays = shelfLifeDays,
            Version = item.Version + 1,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Items
            .Where(x => x.Id == itemId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Name, after.Name)
                    .SetProperty(x => x.Description, after.Description)
                    .SetProperty(x => x.ItemType, after.ItemType)
                    .SetProperty(x => x.BaseUomCode, after.BaseUomCode)
                    .SetProperty(x => x.CategoryId, after.CategoryId)
                    .SetProperty(x => x.ExpiryRequired, after.ExpiryRequired)
                    .SetProperty(x => x.ShelfLifeDays, after.ShelfLifeDays)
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
            new AuditEntry("item.update", "item", item.Id, Guid.Empty, MasterDataSupport.View(item), MasterDataSupport.View(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.View(after));
    }
}
