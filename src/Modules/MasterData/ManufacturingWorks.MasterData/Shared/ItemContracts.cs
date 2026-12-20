using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class ItemCatalog(MasterDataDbContext database, IHttpContextAccessor httpContextAccessor) : IItemCatalog
{
    public Task<ItemSnapshot> Get(Guid itemId, CancellationToken cancellationToken) =>
        GetForTenant(MasterDataSupport.RequiredTenant(httpContextAccessor), itemId, cancellationToken);

    public async Task<ItemSnapshot> GetForTenant(Guid tenantId, Guid itemId, CancellationToken cancellationToken)
    {
        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item does not exist.");

        return Snapshot(item);
    }

    public Task<IReadOnlyList<ItemSnapshot>> GetMany(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken) =>
        GetManyForTenant(MasterDataSupport.RequiredTenant(httpContextAccessor), itemIds, cancellationToken);

    public async Task<IReadOnlyList<ItemSnapshot>> GetManyForTenant(
        Guid tenantId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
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
        var settings = await GetCompanySettingsMany([itemId], legalEntityId, cancellationToken);
        return settings[0];
    }

    public async Task<IReadOnlyList<ItemCompanySettings>> GetCompanySettingsMany(
        IReadOnlyCollection<Guid> itemIds,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToArray();

        if (ids.Length == 0)
        {
            return [];
        }

        var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

        var existing = await database.Items
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        if (existing.Count != ids.Length)
        {
            var missing = ids.Except(existing).First();
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, $"The item {missing} does not exist.");
        }

        var rows = await database.ItemCompanySettings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && ids.Contains(x.ItemId))
            .ToListAsync(cancellationToken);

        var byItem = rows.ToDictionary(x => x.ItemId);

        if (byItem.Count != ids.Length)
        {
            var missing = ids.First(id => !byItem.ContainsKey(id));
            throw new Rejection(
                RejectionCodes.MASTERDATA_ITEM_SETTINGS_MISSING,
                $"Item {missing} has no company settings for legal entity {legalEntityId}.");
        }

        return ids.Select(id =>
        {
            var settings = byItem[id];
            return new ItemCompanySettings(
                settings.ItemId,
                settings.LegalEntityId,
                settings.Purchasable,
                settings.Sellable,
                settings.StockManaged,
                settings.DefaultTaxCode,
                settings.PurchasingUomCode,
                settings.PurchasingTaxCode,
                settings.BuyerGroup,
                settings.SalesUomCode,
                settings.PriceListId,
                settings.SalesTaxCode,
                settings.DefaultWarehouseId,
                settings.DefaultStorageLocationId,
                settings.ReceiptStockStatus,
                settings.BaseSalesPrice,
                settings.BasePurchasePrice,
                settings.SafetyStockQuantity,
                settings.MinimumOrderQuantity,
                settings.LotMultipleQuantity);
        }).ToList();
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
    private readonly Dictionary<Guid, string> _baseUoms = [];
    private readonly Dictionary<(Guid ItemId, string Uom), decimal> _factors = [];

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
            throw new Rejection(RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND, "An item is required for a unit conversion.");
        }

        if (!_baseUoms.TryGetValue(id, out var baseUom))
        {
            var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

            var item = await database.Items
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND, "The item does not exist.");

            baseUom = item.BaseUomCode.Trim().ToUpperInvariant();
            _baseUoms[id] = baseUom;
        }

        if (from != baseUom && to != baseUom)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED,
                "A conversion is only possible between the item base unit and one alternate unit.");
        }

        var alternate = from == baseUom ? to : from;
        var key = (id, alternate);

        if (!_factors.TryGetValue(key, out var factor))
        {
            var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

            factor = await database.ItemUomConversions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ItemId == id && x.UomCode == alternate)
                .Select(x => x.Factor)
                .SingleOrDefaultAsync(cancellationToken);

            if (factor == 0m)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND,
                    $"Item {id} has no conversion for unit {alternate}.");
            }

            _factors[key] = factor;
        }

        var converted = from == baseUom
            ? value * factor
            : value / factor;

        return Math.Round(converted, 8, MidpointRounding.AwayFromZero);
    }
}
