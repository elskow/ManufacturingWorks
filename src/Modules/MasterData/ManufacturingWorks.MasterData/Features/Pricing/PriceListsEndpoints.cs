using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record PriceListCreateRequest(
    Guid LegalEntityId,
    string? Code,
    string? Name,
    string? CurrencyCode);

internal static class PriceListsListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid? legalEntityId,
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
        var query = database.PriceLists
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } requestedEntityId)
        {
            query = query.Where(x => x.LegalEntityId == requestedEntityId);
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

        var items = visible.Select(MasterDataSupport.PriceListView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new PriceListPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class PriceListsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        PriceListCreateRequest request,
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
        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name, 200);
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
                $"The price-list currency must equal the legal entity base currency {entity.BaseCurrency}.",
                new Dictionary<string, string> { ["currencyCode"] = $"Must equal {entity.BaseCurrency}." });
        }

        var priceList = new PriceList
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            Version = 1,
            Code = code,
            Name = name,
            CurrencyCode = currencyCode,
            IsActive = true,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.PriceLists.Add(priceList);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The code {code} already exists for this legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "price-list.create",
                "price_list",
                priceList.Id,
                priceList.LegalEntityId,
                null,
                MasterDataSupport.PriceListView(priceList)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(priceList.Version);
        return Results.Created($"/api/v1/price-lists/{priceList.Id}", MasterDataSupport.PriceListView(priceList));
    }
}

internal static class PriceListsDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid priceListId,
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
            .SingleOrDefaultAsync(x => x.Id == priceListId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The price list does not exist.");

        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            priceList.LegalEntityId,
            MasterDataPermissions.ItemManage,
            cancellationToken);
        var expectedVersion = MasterDataSupport.VersionOrCurrent(httpContext.Request, priceList.Version);

        if (!priceList.IsActive)
        {
            httpContext.SetVersionHeader(priceList.Version);
            return Results.Ok(MasterDataSupport.PriceListView(priceList));
        }

        var after = priceList with
        {
            IsActive = false,
            Version = priceList.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.PriceLists
            .Where(x => x.Id == priceListId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {priceList.Version}.",
                new Dictionary<string, string> { ["version"] = priceList.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "price-list.deactivate",
                "price_list",
                priceList.Id,
                priceList.LegalEntityId,
                MasterDataSupport.PriceListView(priceList),
                MasterDataSupport.PriceListView(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.PriceListView(after));
    }
}
