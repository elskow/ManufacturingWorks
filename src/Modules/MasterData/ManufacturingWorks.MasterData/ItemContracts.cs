using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class ItemCatalog(MasterDataDbContext database, IHttpContextAccessor httpContextAccessor) : IItemCatalog
{
    public async Task<ItemSnapshot> Get(Guid itemId, CancellationToken cancellationToken)
    {
        var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The item does not exist.");

        return Snapshot(item);
    }

    public async Task<IReadOnlyList<ItemSnapshot>> GetMany(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

        if (itemIds.Count == 0)
        {
            return [];
        }

        var ids = itemIds.Distinct().ToArray();

        var items = await database.Items
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return items.Select(Snapshot).ToList();
    }

    public async Task<ItemCompanySettings> GetCompanySettings(
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

        var itemExists = await database.Items
            .AsNoTracking()
            .AnyAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken);

        if (!itemExists)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The item does not exist.");
        }

        var settings = await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == legalEntityId,
                cancellationToken)
            ?? throw new Rejection(
                "MASTERDATA_ITEM_SETTINGS_MISSING",
                $"Item {itemId} has no company settings for legal entity {legalEntityId}.");

        return new ItemCompanySettings(
            settings.ItemId,
            settings.LegalEntityId,
            settings.Purchasable,
            settings.Sellable,
            settings.StockManaged,
            settings.DefaultTaxCode);
    }

    private static ItemSnapshot Snapshot(Item item) => new(
        item.Id,
        item.Code,
        item.Name,
        item.ItemType,
        item.BaseUomCode,
        item.CategoryId,
        item.IsActive,
        new TrackingPolicy(item.LotTracked, item.SerialTracked, item.ExpiryRequired));
}

public sealed class UomConverter(MasterDataDbContext database, IHttpContextAccessor httpContextAccessor) : IUomConverter
{
    public async Task<decimal> Convert(
        decimal value,
        string fromUom,
        string toUom,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var from = fromUom?.Trim().ToUpperInvariant() ?? "";
        var to = toUom?.Trim().ToUpperInvariant() ?? "";

        if (from == to)
        {
            return value;
        }

        if (itemId is not { } id)
        {
            throw new Rejection("MASTERDATA_CONVERSION_NOT_FOUND", "An item is required for a unit conversion.");
        }

        var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection("MASTERDATA_CONVERSION_NOT_FOUND", "The item does not exist.");

        var baseUom = item.BaseUomCode;

        if (from != baseUom && to != baseUom)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED",
                "A conversion is only possible between the item base unit and one alternate unit.");
        }

        var alternate = from == baseUom ? to : from;

        var conversion = await database.ItemUomConversions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == id && x.UomCode == alternate,
                cancellationToken)
            ?? throw new Rejection(
                "MASTERDATA_CONVERSION_NOT_FOUND",
                $"Item {id} has no conversion for unit {alternate}.");

        var converted = from == baseUom
            ? value * conversion.Factor
            : value / conversion.Factor;

        return Math.Round(converted, 8, MidpointRounding.AwayFromZero);
    }
}
