using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal sealed record ItemPatchRequest(
    string? Name,
    string? Description,
    string? ItemType,
    string? BaseUom,
    Guid? CategoryId,
    bool? ExpiryRequired);

internal static class ItemsPatchEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        ItemPatchRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        IItemStockMovementReader stockMovements,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, item.Version);

        if (request.Name is null
            && request.Description is null
            && request.ItemType is null
            && request.BaseUom is null
            && request.CategoryId is null
            && request.ExpiryRequired is null)
        {
            throw new Rejection(RejectionCodes.MASTERDATA_VALUE_INVALID, "An item update carries at least one field.");
        }

        var name = request.Name is null ? item.Name : MasterDataSupport.Name(request.Name, 200);
        var description = request.Description is null ? item.Description : MasterDataSupport.Description(request.Description);
        var itemType = request.ItemType is null ? item.ItemType : MasterDataSupport.ItemType(request.ItemType);
        var categoryId = request.CategoryId ?? item.CategoryId;

        if (request.CategoryId is { } requestedCategoryId && requestedCategoryId != item.CategoryId)
        {
            await MasterDataSupport.RequireCategory(database, tenantId, requestedCategoryId, cancellationToken);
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
            }
        }

        var expiryRequired = request.ExpiryRequired ?? item.ExpiryRequired;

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
            || expiryRequired != item.ExpiryRequired;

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
