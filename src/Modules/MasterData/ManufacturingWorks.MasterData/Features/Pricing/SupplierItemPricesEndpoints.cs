using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record SupplierItemPriceCreateRequest(
    Guid LegalEntityId,
    Guid SupplierId,
    Guid ItemId,
    string? UomCode,
    decimal? UnitPrice,
    string? CurrencyCode,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    bool? IsActive);

internal static class SupplierItemPricesListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid? legalEntityId,
        Guid? supplierId,
        Guid? itemId,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);

        if (legalEntityId is { } entityId)
        {
            await MasterDataSupport.AuthorizeLegalEntity(
                legalEntities,
                scopeAuthorizer,
                tenantId,
                entityId,
                MasterDataPermissions.ItemRead,
                cancellationToken);
        }

        var limit = httpContext.Request.Limit();
        var query = database.SupplierItemPrices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } requestedEntityId)
        {
            query = query.Where(x => x.LegalEntityId == requestedEntityId);
        }

        if (supplierId is { } requestedSupplierId)
        {
            query = query.Where(x => x.SupplierId == requestedSupplierId);
        }

        if (itemId is { } requestedItemId)
        {
            query = query.Where(x => x.ItemId == requestedItemId);
        }

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var visible = rows;

        if (legalEntityId is null && rows.Count > 0)
        {
            var visibility = new Dictionary<Guid, bool>();

            foreach (var rowEntityId in rows.Select(x => x.LegalEntityId).Distinct())
            {
                visibility[rowEntityId] = await scopeAuthorizer.Allows(
                    MasterDataPermissions.ItemRead,
                    rowEntityId,
                    cancellationToken);
            }

            visible = rows.Where(x => visibility[x.LegalEntityId]).ToList();
        }

        var items = visible.Select(MasterDataSupport.SupplierItemPriceView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new SupplierItemPricePageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class SupplierItemPricesCreateEndpoint
{
    internal static async Task<IResult> Handle(
        SupplierItemPriceCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var entity = await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            request.LegalEntityId,
            MasterDataPermissions.ItemManage,
            cancellationToken);

        if (request.SupplierId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A supplier is required.",
                new Dictionary<string, string> { ["supplierId"] = "Required." });
        }

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, request.SupplierId, cancellationToken);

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
                    && x.PartnerId == request.SupplierId
                    && x.LegalEntityId == request.LegalEntityId
                    && x.IsActive,
                cancellationToken);

        if (!hasProfile)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_PROFILE_REQUIRED,
                "The supplier has no active profile for the legal entity.",
                new Dictionary<string, string> { ["supplierId"] = "Create the supplier profile for this legal entity first." });
        }

        if (request.ItemId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "An item is required.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var item = await MasterDataSupport.RequireItem(database, tenantId, request.ItemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = "Inactive." });
        }

        var requestedCurrency = string.IsNullOrWhiteSpace(request.CurrencyCode)
            ? entity.BaseCurrency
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

        var price = MasterDataSupport.PositivePrice(request.UnitPrice, "unitPrice");
        var (uomCode, unitPrice) = await MasterDataSupport.NormalizePriceAsync(
            database,
            tenantId,
            item,
            request.UomCode,
            price,
            cancellationToken);
        var effectiveFrom = MasterDataSupport.Date(request.EffectiveFrom, "effectiveFrom");
        var effectiveTo = request.EffectiveTo;
        MasterDataSupport.ValidateDateRange(effectiveFrom, effectiveTo);
        var isActive = request.IsActive ?? true;

        if (isActive)
        {
            var overlaps = await database.SupplierItemPrices
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == request.LegalEntityId
                        && x.SupplierId == request.SupplierId
                        && x.ItemId == request.ItemId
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

        var supplierPrice = new SupplierItemPrice
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            Version = 1,
            SupplierId = request.SupplierId,
            ItemId = request.ItemId,
            UomCode = uomCode,
            UnitPrice = unitPrice,
            CurrencyCode = currencyCode,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            IsActive = isActive,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.SupplierItemPrices.Add(supplierPrice);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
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

        await auditTrail.Append(
            new AuditEntry(
                "supplier-item-price.create",
                "supplier_item_price",
                supplierPrice.Id,
                supplierPrice.LegalEntityId,
                null,
                MasterDataSupport.SupplierItemPriceView(supplierPrice)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(supplierPrice.Version);
        return Results.Created(
            $"/api/v1/supplier-item-prices/{supplierPrice.Id}",
            MasterDataSupport.SupplierItemPriceView(supplierPrice));
    }
}

internal static class SupplierItemPricesDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid supplierItemPriceId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var supplierPrice = await database.SupplierItemPrices
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == supplierItemPriceId && x.TenantId == tenantId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The supplier item price does not exist.");

        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            supplierPrice.LegalEntityId,
            MasterDataPermissions.ItemManage,
            cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, supplierPrice.Version);

        if (!supplierPrice.IsActive)
        {
            httpContext.SetVersionHeader(supplierPrice.Version);
            return Results.Ok(MasterDataSupport.SupplierItemPriceView(supplierPrice));
        }

        var after = supplierPrice with
        {
            IsActive = false,
            Version = supplierPrice.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.SupplierItemPrices
            .Where(x => x.Id == supplierItemPriceId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {supplierPrice.Version}.",
                new Dictionary<string, string> { ["version"] = supplierPrice.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "supplier-item-price.deactivate",
                "supplier_item_price",
                supplierPrice.Id,
                supplierPrice.LegalEntityId,
                MasterDataSupport.SupplierItemPriceView(supplierPrice),
                MasterDataSupport.SupplierItemPriceView(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.SupplierItemPriceView(after));
    }
}
