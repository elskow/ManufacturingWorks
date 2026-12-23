using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class ItemCatalog(MasterDataDbContext database) : IItemCatalog
{
    public async Task<ItemSnapshot> Get(Guid tenantId, Guid itemId, CancellationToken cancellationToken)
    {
        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item does not exist.");

        return Snapshot(item);
    }

    public async Task<IReadOnlyList<ItemSnapshot>> GetMany(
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

    public async Task<IReadOnlyDictionary<string, ItemSnapshot>> GetByCodes(
        Guid tenantId,
        IReadOnlyCollection<string> codes,
        CancellationToken cancellationToken)
    {
        var normalized = codes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalized.Length == 0)
        {
            return new Dictionary<string, ItemSnapshot>(StringComparer.Ordinal);
        }

        var items = await database.Items
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && normalized.Contains(x.Code))
            .ToListAsync(cancellationToken);

        return items.ToDictionary(x => x.Code, Snapshot, StringComparer.Ordinal);
    }

    public async Task<ItemCompanySettings> GetCompanySettings(
        Guid tenantId,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var settings = await GetCompanySettingsMany(tenantId, [itemId], legalEntityId, cancellationToken);
        return settings[0];
    }

    public async Task<IReadOnlyList<ItemCompanySettings>> GetCompanySettingsMany(
        Guid tenantId,
        IReadOnlyCollection<Guid> itemIds,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToArray();

        if (ids.Length == 0)
        {
            return [];
        }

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
        new TrackingPolicy(item.LotTracked, item.SerialTracked, item.ExpiryRequired),
        item.ShelfLifeDays);
}

public sealed class UomConverter(MasterDataDbContext database) : IUomConverter
{
    private readonly Dictionary<(Guid TenantId, Guid ItemId), string> _baseUoms = [];
    private readonly Dictionary<(Guid TenantId, Guid ItemId, string Uom), decimal> _factors = [];

    public async Task<decimal> Convert(
        Guid tenantId,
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

        var baseKey = (tenantId, id);

        if (!_baseUoms.TryGetValue(baseKey, out var baseUom))
        {
            var item = await database.Items
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND, "The item does not exist.");

            baseUom = item.BaseUomCode.Trim().ToUpperInvariant();
            _baseUoms[baseKey] = baseUom;
        }

        if (from != baseUom && to != baseUom)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED,
                "A conversion is only possible between the item base unit and one alternate unit.");
        }

        var alternate = from == baseUom ? to : from;
        var key = (tenantId, id, alternate);

        if (!_factors.TryGetValue(key, out var factor))
        {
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
