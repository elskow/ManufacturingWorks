using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record PriceBreakPayload(decimal? MinimumQuantity, decimal? UnitPrice);

internal sealed record PriceListEntryCreateRequest(
    Guid ItemId,
    string? UomCode,
    decimal? UnitPrice,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    bool? IsActive,
    IReadOnlyList<PriceBreakPayload>? Breaks);

internal static class PriceListEntriesListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid priceListId,
        Guid? itemId,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var priceList = await database.PriceLists
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == priceListId && x.TenantId == tenantId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The price list does not exist.");

        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            priceList.LegalEntityId,
            MasterDataPermissions.ItemRead,
            cancellationToken);

        var limit = httpContext.Request.Limit();
        var query = database.PriceListEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PriceListId == priceListId);

        if (itemId is { } requestedItemId)
        {
            query = query.Where(x => x.ItemId == requestedItemId);
        }

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var entryIds = rows.Select(x => x.Id).ToList();
        var breaks = entryIds.Count == 0
            ? []
            : await database.PriceBreaks
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && entryIds.Contains(x.PriceListEntryId))
                .ToListAsync(cancellationToken);
        var breaksByEntry = breaks.GroupBy(x => x.PriceListEntryId).ToDictionary(x => x.Key, x => x.ToList());
        var items = rows
            .Select(row => MasterDataSupport.PriceListEntryView(row, breaksByEntry.GetValueOrDefault(row.Id, [])))
            .ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new PriceListEntryPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class PriceListEntriesCreateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid priceListId,
        PriceListEntryCreateRequest request,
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
        var breaks = await MasterDataSupport.NormalizePriceBreaksForUnitAsync(
            database,
            tenantId,
            item,
            request.UomCode,
            (request.Breaks ?? [])
                .Select((payload, index) => payload.MinimumQuantity is { } minimumQuantity
                    && payload.UnitPrice is { } breakUnitPrice
                    ? new PriceBreakValue(minimumQuantity, breakUnitPrice)
                    : throw new Rejection(
                        RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                        "Every price break requires numeric minimumQuantity and unitPrice.",
                        new Dictionary<string, string> { [$"breaks[{index}]"] = "Each break requires minimumQuantity and unitPrice." }))
                .ToList(),
            "breaks",
            cancellationToken);
        var now = DateTimeOffset.UtcNow;

        if (isActive)
        {
            var overlaps = await database.PriceListEntries
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.PriceListId == priceListId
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
                    "An active price-list entry already covers this item and date range.",
                    new Dictionary<string, string>
                    {
                        ["effectiveFrom"] = "The date range overlaps an active entry.",
                        ["effectiveTo"] = "The date range overlaps an active entry.",
                    });
            }
        }

        var entry = new PriceListEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PriceListId = priceListId,
            Version = 1,
            ItemId = request.ItemId,
            UomCode = uomCode,
            UnitPrice = unitPrice,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            IsActive = isActive,
        };
        var breakRows = breaks
            .Select(priceBreak => new PriceBreak
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PriceListEntryId = entry.Id,
                MinimumQuantity = priceBreak.MinimumQuantity,
                UnitPrice = priceBreak.UnitPrice,
                Version = 1,
                CreatedAt = now,
                UpdatedAt = now,
            })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.PriceListEntries.Add(entry);
        database.PriceBreaks.AddRange(breakRows);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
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

        await auditTrail.Append(
            new AuditEntry(
                "price-list.entry.create",
                "price_list_entry",
                entry.Id,
                priceList.LegalEntityId,
                null,
                MasterDataSupport.PriceListEntryView(entry, breakRows)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(entry.Version);
        return Results.Created(
            $"/api/v1/price-lists/{priceListId}/entries/{entry.Id}",
            MasterDataSupport.PriceListEntryView(entry, breakRows));
    }
}

internal static class PriceListEntriesDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid priceListId,
        Guid entryId,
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

        await MasterDataSupport.AuthorizeLegalEntity(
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
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, entry.Version);
        var breaks = await database.PriceBreaks
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PriceListEntryId == entry.Id)
            .ToListAsync(cancellationToken);

        if (!entry.IsActive)
        {
            httpContext.SetVersionHeader(entry.Version);
            return Results.Ok(MasterDataSupport.PriceListEntryView(entry, breaks));
        }

        var after = entry with
        {
            IsActive = false,
            Version = entry.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.PriceListEntries
            .Where(x => x.Id == entryId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {entry.Version}.",
                new Dictionary<string, string> { ["version"] = entry.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "price-list.entry.deactivate",
                "price_list_entry",
                entry.Id,
                priceList.LegalEntityId,
                MasterDataSupport.PriceListEntryView(entry, breaks),
                MasterDataSupport.PriceListEntryView(after, breaks)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.PriceListEntryView(after, breaks));
    }
}
