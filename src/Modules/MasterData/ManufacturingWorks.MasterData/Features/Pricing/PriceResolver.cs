using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class PriceResolver(
    MasterDataDbContext database,
    ILegalEntityDirectory legalEntities,
    IUomConverter uomConverter) : IPriceResolver
{
    public async Task<ResolvedPrice> ResolveSales(PriceQuery query, CancellationToken cancellationToken)
    {
        var item = await RequireItemAsync(query.TenantId, query.ItemId, cancellationToken);
        var settings = await RequireSettingsAsync(query, cancellationToken);
        await EnsureQueryUomAsync(
            string.IsNullOrWhiteSpace(query.Uom) ? settings.SalesUomCode : query.Uom,
            query,
            item,
            cancellationToken);
        var entity = await MasterDataSupport.RequireLegalEntity(
            legalEntities,
            query.TenantId,
            query.LegalEntityId,
            cancellationToken);

        var profile = await database.CustomerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == query.TenantId
                    && x.LegalEntityId == query.LegalEntityId
                    && x.PartnerId == query.PartnerId,
                cancellationToken);

        var candidatePriceLists = new List<Guid>();

        if (profile is { IsActive: true, PriceListId: { } profilePriceListId })
        {
            candidatePriceLists.Add(profilePriceListId);
        }

        if (settings.PriceListId is { } settingsPriceListId
            && !candidatePriceLists.Contains(settingsPriceListId))
        {
            candidatePriceLists.Add(settingsPriceListId);
        }

        foreach (var priceListId in candidatePriceLists)
        {
            var priceList = await database.PriceLists
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.TenantId == query.TenantId
                        && x.Id == priceListId
                        && x.LegalEntityId == query.LegalEntityId
                        && x.IsActive,
                    cancellationToken);

            if (priceList is null)
            {
                continue;
            }

            var entry = await database.PriceListEntries
                .AsNoTracking()
                .Where(x => x.TenantId == query.TenantId
                    && x.PriceListId == priceListId
                    && x.ItemId == query.ItemId
                    && x.IsActive
                    && x.EffectiveFrom <= query.Date
                    && (x.EffectiveTo == null || x.EffectiveTo >= query.Date))
                .OrderByDescending(x => x.EffectiveFrom)
                .ThenByDescending(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (entry is not null)
            {
                var quantity = await QuantityInEntryUomAsync(
                    query,
                    item,
                    settings,
                    entry.UomCode,
                    cancellationToken);
                var selectedBreak = quantity is { } requestedQuantity
                    ? await database.PriceBreaks
                        .AsNoTracking()
                        .Where(x => x.TenantId == query.TenantId
                            && x.PriceListEntryId == entry.Id
                            && x.MinimumQuantity <= requestedQuantity)
                        .OrderByDescending(x => x.MinimumQuantity)
                        .ThenByDescending(x => x.Id)
                        .FirstOrDefaultAsync(cancellationToken)
                    : null;

                return new ResolvedPrice(
                    selectedBreak?.UnitPrice ?? entry.UnitPrice,
                    priceList.CurrencyCode,
                    PriceSources.PriceList,
                    entry.Id,
                    priceList.Code,
                    selectedBreak?.MinimumQuantity);
            }
        }

        if (settings.BaseSalesPrice is { } baseSalesPrice)
        {
            return new ResolvedPrice(
                Amounts.RoundMoney(baseSalesPrice),
                entity.BaseCurrency,
                PriceSources.ItemBase,
                settings.Id);
        }

        throw new Rejection(
            RejectionCodes.SALES_PRICE_NOT_FOUND,
            $"No sales price resolves for item {item.Code} in this legal entity.",
            new Dictionary<string, string>
            {
                ["itemId"] = query.ItemId.ToString(),
                ["legalEntityId"] = query.LegalEntityId.ToString(),
            });
    }

    public async Task<ResolvedPrice> ResolvePurchase(PriceQuery query, CancellationToken cancellationToken)
    {
        var item = await RequireItemAsync(query.TenantId, query.ItemId, cancellationToken);
        var settings = await RequireSettingsAsync(query, cancellationToken);
        await EnsureQueryUomAsync(query.Uom, query, item, cancellationToken);
        var entity = await MasterDataSupport.RequireLegalEntity(
            legalEntities,
            query.TenantId,
            query.LegalEntityId,
            cancellationToken);

        var supplierPrice = await database.SupplierItemPrices
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.SupplierId == query.PartnerId
                && x.ItemId == query.ItemId
                && x.IsActive
                && x.EffectiveFrom <= query.Date
                && (x.EffectiveTo == null || x.EffectiveTo >= query.Date))
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (supplierPrice is not null)
        {
            return new ResolvedPrice(
                supplierPrice.UnitPrice,
                supplierPrice.CurrencyCode,
                PriceSources.Supplier,
                supplierPrice.Id);
        }

        if (settings.BasePurchasePrice is { } basePurchasePrice)
        {
            return new ResolvedPrice(
                Amounts.RoundMoney(basePurchasePrice),
                entity.BaseCurrency,
                PriceSources.ItemDefault,
                settings.Id);
        }

        throw new Rejection(
            RejectionCodes.PROCUREMENT_PRICE_NOT_FOUND,
            $"No purchase price resolves for item {item.Code} in this legal entity.",
            new Dictionary<string, string>
            {
                ["itemId"] = query.ItemId.ToString(),
                ["supplierId"] = query.PartnerId.ToString(),
                ["legalEntityId"] = query.LegalEntityId.ToString(),
            });
    }

    private async Task<Item> RequireItemAsync(Guid tenantId, Guid itemId, CancellationToken cancellationToken)
    {
        return await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item does not exist.");
    }

    private async Task<ItemCompanySetting> RequireSettingsAsync(PriceQuery query, CancellationToken cancellationToken)
    {
        return await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == query.TenantId
                    && x.ItemId == query.ItemId
                    && x.LegalEntityId == query.LegalEntityId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MASTERDATA_ITEM_SETTINGS_MISSING,
                $"Item {query.ItemId} has no company settings for legal entity {query.LegalEntityId}.",
                new Dictionary<string, string>
                {
                    ["itemId"] = query.ItemId.ToString(),
                    ["legalEntityId"] = query.LegalEntityId.ToString(),
                });
    }

    private async Task<decimal?> QuantityInEntryUomAsync(
        PriceQuery query,
        Item item,
        ItemCompanySetting settings,
        string entryUom,
        CancellationToken cancellationToken)
    {
        if (query.Quantity is not { } quantity)
        {
            return null;
        }

        var requested = string.IsNullOrWhiteSpace(query.Uom)
            ? string.IsNullOrWhiteSpace(settings.SalesUomCode)
                ? item.BaseUomCode
                : settings.SalesUomCode.Trim().ToUpperInvariant()
            : query.Uom.Trim().ToUpperInvariant();
        var entryUnit = entryUom.Trim().ToUpperInvariant();

        if (requested == entryUnit)
        {
            return Amounts.RoundQuantity(quantity);
        }

        try
        {
            var converted = await uomConverter.Convert(
                query.TenantId,
                quantity,
                requested,
                entryUnit,
                item.Id,
                cancellationToken);
            return Amounts.RoundQuantity(converted);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_MISSING,
                $"The unit {requested} has no conversion to the price-list entry unit {entryUnit}.",
                new Dictionary<string, string> { ["uom"] = "Requires a conversion to the price-list entry unit." });
        }
    }

    private async Task EnsureQueryUomAsync(string? uom, PriceQuery query, Item item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(uom))
        {
            return;
        }

        var requested = uom.Trim().ToUpperInvariant();

        if (requested == item.BaseUomCode)
        {
            return;
        }

        var hasConversion = await database.ItemUomConversions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == query.TenantId && x.ItemId == item.Id && x.UomCode == requested,
                cancellationToken);

        if (!hasConversion)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_MISSING,
                $"The unit {requested} has no conversion to the base unit {item.BaseUomCode}.",
                new Dictionary<string, string> { ["uom"] = "Requires a conversion to the item base unit." });
        }
    }
}
