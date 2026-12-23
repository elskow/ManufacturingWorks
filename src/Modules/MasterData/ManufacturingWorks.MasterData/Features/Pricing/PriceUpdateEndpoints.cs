using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal sealed record PriceListEntryUpdateRequest(
    Guid? ItemId,
    string? UomCode,
    decimal? UnitPrice,
    DateOnly? EffectiveFrom,
    JsonElement EffectiveTo,
    bool? IsActive,
    JsonElement Breaks);

internal sealed record SupplierItemPriceUpdateRequest(
    Guid? SupplierId,
    Guid? ItemId,
    string? UomCode,
    decimal? UnitPrice,
    string? CurrencyCode,
    DateOnly? EffectiveFrom,
    JsonElement EffectiveTo,
    bool? IsActive);

internal static class PriceListEntriesUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid priceListId,
        Guid entryId,
        PriceListEntryUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var priceList = await database.PriceLists
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == priceListId && x.TenantId == tenantId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The price list does not exist.");

        var entity = await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            priceList.LegalEntityId,
            MasterDataPermissions.ItemManage,
            cancellationToken);

        var entry = await database.PriceListEntries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == entryId && x.TenantId == tenantId && x.PriceListId == priceListId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The price-list entry does not exist.");

        var (hasEffectiveTo, requestedEffectiveTo) = MasterDataSupport.OptionalDate(request.EffectiveTo, "effectiveTo");
        var (hasBreaks, requestedBreaks) = MasterDataSupport.OptionalPriceBreaks(request.Breaks, "breaks");

        if (request.ItemId is null
            && request.UomCode is null
            && request.UnitPrice is null
            && request.EffectiveFrom is null
            && !hasEffectiveTo
            && request.IsActive is null
            && !hasBreaks)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["unitPrice"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, entry.Version);
        var existingBreaks = await database.PriceBreaks
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PriceListEntryId == entryId)
            .OrderBy(x => x.MinimumQuantity)
            .ToListAsync(cancellationToken);
        var existingBreakValues = existingBreaks
            .Select(x => new PriceBreakValue(x.MinimumQuantity, x.UnitPrice))
            .ToList();

        if (!priceList.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The price list is inactive.",
                new Dictionary<string, string> { ["priceListId"] = "Inactive." });
        }

        var listCurrency = await CurrencyCatalog.RequireActiveAsync(
            database,
            tenantId,
            priceList.CurrencyCode,
            "currencyCode",
            cancellationToken);

        if (listCurrency != entity.BaseCurrency)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"The price-list currency must equal the legal entity base currency {entity.BaseCurrency}.",
                new Dictionary<string, string> { ["currencyCode"] = $"Must equal {entity.BaseCurrency}." });
        }

        var itemId = request.ItemId ?? entry.ItemId;

        if (itemId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "An item is required.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = "Inactive." });
        }

        var price = MasterDataSupport.PositivePrice(request.UnitPrice ?? entry.UnitPrice, "unitPrice");
        var itemChanged = itemId != entry.ItemId;
        var requestedUom = request.UomCode ?? (itemChanged ? null : entry.UomCode);
        var (uomCode, unitPrice) = await MasterDataSupport.NormalizePriceAsync(
            database,
            tenantId,
            item,
            requestedUom,
            price,
            cancellationToken);
        var effectiveFrom = request.EffectiveFrom is null
            ? entry.EffectiveFrom
            : MasterDataSupport.Date(request.EffectiveFrom, "effectiveFrom");
        var effectiveTo = hasEffectiveTo ? requestedEffectiveTo : entry.EffectiveTo;
        MasterDataSupport.ValidateDateRange(effectiveFrom, effectiveTo);
        var isActive = request.IsActive ?? entry.IsActive;

        if (isActive)
        {
            var overlaps = await database.PriceListEntries
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.PriceListId == priceListId
                        && x.Id != entryId
                        && x.ItemId == itemId
                        && x.UomCode == uomCode
                        && x.IsActive
                        && (x.EffectiveTo == null || x.EffectiveTo >= effectiveFrom)
                        && (effectiveTo == null || x.EffectiveFrom <= effectiveTo.Value),
                    cancellationToken);

            if (overlaps)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP,
                    "An active price-list entry already covers this item and date range.",
                    new Dictionary<string, string>
                    {
                        ["effectiveFrom"] = "The date range overlaps an active entry.",
                        ["effectiveTo"] = "The date range overlaps an active entry.",
                    });
            }
        }

        var normalizedRequestedBreaks = hasBreaks
            ? await MasterDataSupport.NormalizePriceBreaksForUnitAsync(
                database,
                tenantId,
                item,
                requestedUom,
                requestedBreaks,
                "breaks",
                cancellationToken)
            : null;
        var finalBreaks = hasBreaks
            ? normalizedRequestedBreaks ?? []
            : existingBreakValues;
        var breaksChanged = hasBreaks
            && (finalBreaks.Count != existingBreakValues.Count
                || finalBreaks.Where((value, index) =>
                    value.MinimumQuantity != existingBreakValues[index].MinimumQuantity
                    || value.UnitPrice != existingBreakValues[index].UnitPrice).Any());

        if (itemId == entry.ItemId
            && uomCode == entry.UomCode
            && unitPrice == entry.UnitPrice
            && effectiveFrom == entry.EffectiveFrom
            && effectiveTo == entry.EffectiveTo
            && isActive == entry.IsActive
            && !breaksChanged)
        {
            httpContext.SetVersionHeader(entry.Version);
            return Results.Ok(MasterDataSupport.PriceListEntryView(entry, existingBreaks));
        }

        var after = entry with
        {
            ItemId = itemId,
            UomCode = uomCode,
            UnitPrice = unitPrice,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            IsActive = isActive,
            Version = entry.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;
        var afterBreakRows = breaksChanged
            ? finalBreaks
                .Select(value => new PriceBreak
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    PriceListEntryId = entryId,
                    MinimumQuantity = value.MinimumQuantity,
                    UnitPrice = value.UnitPrice,
                    Version = 1,
                    CreatedAt = now,
                    UpdatedAt = now,
                })
                .ToList()
            : existingBreaks;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        int updated;

        try
        {
            updated = await database.PriceListEntries
                .Where(x => x.Id == entryId && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.ItemId, after.ItemId)
                        .SetProperty(x => x.UomCode, after.UomCode)
                        .SetProperty(x => x.UnitPrice, after.UnitPrice)
                        .SetProperty(x => x.EffectiveFrom, after.EffectiveFrom)
                        .SetProperty(x => x.EffectiveTo, after.EffectiveTo)
                        .SetProperty(x => x.IsActive, after.IsActive)
                        .SetProperty(x => x.Version, after.Version),
                    cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsExclusionViolation(exception, "price_list_entries_active_range_excl"))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP,
                "An active price-list entry already covers this item and date range.",
                new Dictionary<string, string>
                {
                    ["effectiveFrom"] = "The date range overlaps an active entry.",
                    ["effectiveTo"] = "The date range overlaps an active entry.",
                });
        }

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {entry.Version}.",
                new Dictionary<string, string> { ["version"] = entry.Version.ToString() });
        }

        if (breaksChanged)
        {
            await database.PriceBreaks
                .Where(x => x.TenantId == tenantId && x.PriceListEntryId == entryId)
                .ExecuteDeleteAsync(cancellationToken);
            database.PriceBreaks.AddRange(afterBreakRows);
            await database.SaveChangesAsync(cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                "price-list.entry.update",
                "price_list_entry",
                entry.Id,
                priceList.LegalEntityId,
                MasterDataSupport.PriceListEntryView(entry, existingBreaks),
                MasterDataSupport.PriceListEntryView(after, afterBreakRows)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.PriceListEntryView(after, afterBreakRows));
    }
}

internal static class SupplierItemPricesUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid supplierItemPriceId,
        SupplierItemPriceUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var price = await database.SupplierItemPrices
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == supplierItemPriceId && x.TenantId == tenantId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The supplier item price does not exist.");

        var entity = await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            price.LegalEntityId,
            MasterDataPermissions.ItemManage,
            cancellationToken);
        var (hasEffectiveTo, requestedEffectiveTo) = MasterDataSupport.OptionalDate(request.EffectiveTo, "effectiveTo");

        if (request.SupplierId is null
            && request.ItemId is null
            && request.UomCode is null
            && request.UnitPrice is null
            && request.CurrencyCode is null
            && request.EffectiveFrom is null
            && !hasEffectiveTo
            && request.IsActive is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["unitPrice"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, price.Version);
        var supplierId = request.SupplierId ?? price.SupplierId;

        if (supplierId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A supplier is required.",
                new Dictionary<string, string> { ["supplierId"] = "Required." });
        }

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, supplierId, cancellationToken);

        if (!partner.IsSupplier)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_PROFILE_REQUIRED,
                "The partner does not carry the supplier role.",
                new Dictionary<string, string> { ["supplierId"] = "Set the supplier flag on the partner first." });
        }

        if (!partner.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_INACTIVE,
                $"The business partner {partner.Code} is inactive.",
                new Dictionary<string, string> { ["supplierId"] = "Inactive." });
        }

        var hasProfile = await database.SupplierProfiles
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.PartnerId == supplierId
                    && x.LegalEntityId == price.LegalEntityId
                    && x.IsActive,
                cancellationToken);

        if (!hasProfile)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_PROFILE_REQUIRED,
                "The supplier has no active profile for the legal entity.",
                new Dictionary<string, string> { ["supplierId"] = "Create the supplier profile for this legal entity first." });
        }

        var itemId = request.ItemId ?? price.ItemId;

        if (itemId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "An item is required.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = "Inactive." });
        }

        var requestedCurrency = string.IsNullOrWhiteSpace(request.CurrencyCode)
            ? price.CurrencyCode
            : request.CurrencyCode;
        var currencyCode = await CurrencyCatalog.RequireActiveAsync(
            database,
            tenantId,
            requestedCurrency,
            "currencyCode",
            cancellationToken);

        if (currencyCode != entity.BaseCurrency)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"The supplier price currency must equal the legal entity base currency {entity.BaseCurrency}.",
                new Dictionary<string, string> { ["currencyCode"] = $"Must equal {entity.BaseCurrency}." });
        }

        var unitPriceInput = MasterDataSupport.PositivePrice(request.UnitPrice ?? price.UnitPrice, "unitPrice");
        var itemChanged = itemId != price.ItemId;
        var requestedUom = request.UomCode ?? (itemChanged ? null : price.UomCode);
        var (uomCode, unitPrice) = await MasterDataSupport.NormalizePriceAsync(
            database,
            tenantId,
            item,
            requestedUom,
            unitPriceInput,
            cancellationToken);
        var effectiveFrom = request.EffectiveFrom is null
            ? price.EffectiveFrom
            : MasterDataSupport.Date(request.EffectiveFrom, "effectiveFrom");
        var effectiveTo = hasEffectiveTo ? requestedEffectiveTo : price.EffectiveTo;
        MasterDataSupport.ValidateDateRange(effectiveFrom, effectiveTo);
        var isActive = request.IsActive ?? price.IsActive;

        if (isActive)
        {
            var overlaps = await database.SupplierItemPrices
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == price.LegalEntityId
                        && x.Id != supplierItemPriceId
                        && x.SupplierId == supplierId
                        && x.ItemId == itemId
                        && x.UomCode == uomCode
                        && x.IsActive
                        && (x.EffectiveTo == null || x.EffectiveTo >= effectiveFrom)
                        && (effectiveTo == null || x.EffectiveFrom <= effectiveTo.Value),
                    cancellationToken);

            if (overlaps)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP,
                    "An active supplier price already covers this item and date range.",
                    new Dictionary<string, string>
                    {
                        ["effectiveFrom"] = "The date range overlaps an active price.",
                        ["effectiveTo"] = "The date range overlaps an active price.",
                    });
            }
        }

        if (supplierId == price.SupplierId
            && itemId == price.ItemId
            && uomCode == price.UomCode
            && unitPrice == price.UnitPrice
            && currencyCode == price.CurrencyCode
            && effectiveFrom == price.EffectiveFrom
            && effectiveTo == price.EffectiveTo
            && isActive == price.IsActive)
        {
            httpContext.SetVersionHeader(price.Version);
            return Results.Ok(MasterDataSupport.SupplierItemPriceView(price));
        }

        var after = price with
        {
            SupplierId = supplierId,
            ItemId = itemId,
            UomCode = uomCode,
            UnitPrice = unitPrice,
            CurrencyCode = currencyCode,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            IsActive = isActive,
            Version = price.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        int updated;

        try
        {
            updated = await database.SupplierItemPrices
                .Where(x => x.Id == supplierItemPriceId && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.SupplierId, after.SupplierId)
                        .SetProperty(x => x.ItemId, after.ItemId)
                        .SetProperty(x => x.UomCode, after.UomCode)
                        .SetProperty(x => x.UnitPrice, after.UnitPrice)
                        .SetProperty(x => x.CurrencyCode, after.CurrencyCode)
                        .SetProperty(x => x.EffectiveFrom, after.EffectiveFrom)
                        .SetProperty(x => x.EffectiveTo, after.EffectiveTo)
                        .SetProperty(x => x.IsActive, after.IsActive)
                        .SetProperty(x => x.Version, after.Version),
                    cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsExclusionViolation(exception, "supplier_item_prices_active_range_excl"))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP,
                "An active supplier price already covers this item and date range.",
                new Dictionary<string, string>
                {
                    ["effectiveFrom"] = "The date range overlaps an active price.",
                    ["effectiveTo"] = "The date range overlaps an active price.",
                });
        }

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {price.Version}.",
                new Dictionary<string, string> { ["version"] = price.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "supplier-item-price.update",
                "supplier_item_price",
                price.Id,
                price.LegalEntityId,
                MasterDataSupport.SupplierItemPriceView(price),
                MasterDataSupport.SupplierItemPriceView(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.SupplierItemPriceView(after));
    }
}
