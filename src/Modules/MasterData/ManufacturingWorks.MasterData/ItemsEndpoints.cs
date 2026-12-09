using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ItemCreateRequest(
    string? Code,
    string? Name,
    string? Description,
    string? ItemType,
    string? BaseUom,
    Guid? CategoryId,
    string? TrackingPolicy,
    bool? ExpiryRequired);

internal sealed record ItemPatchRequest(
    string? Name,
    string? Description,
    string? ItemType,
    string? BaseUom,
    Guid? CategoryId,
    bool? ExpiryRequired);

internal sealed record ItemTrackingPolicyRequest(string? TrackingPolicy, bool? ExpiryRequired);

internal static class ItemsListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = MasterDataSupport.Limit(httpContext.Request);

        var query = database.Items
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (MasterDataSupport.Cursor(httpContext.Request) is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await MasterDataSupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var items = rows.Select(MasterDataSupport.View).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? MasterDataSupport.EncodeCursor(rows[^1].Id) : null;

        return Results.Ok(new ItemPageResponse(items, new PageMetadata(nextCursor, hasMore)));
    }
}

internal static class ItemsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        ItemCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var now = DateTimeOffset.UtcNow;
        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name, 200);
        var description = MasterDataSupport.Description(request.Description);
        var itemType = MasterDataSupport.ItemType(request.ItemType);
        var baseUom = MasterDataSupport.Code(request.BaseUom, "baseUom");
        var trackingPolicy = MasterDataSupport.TrackingPolicy(request.TrackingPolicy ?? TrackingPolicies.None);
        var expiryRequired = request.ExpiryRequired ?? false;

        if (expiryRequired && trackingPolicy != TrackingPolicies.Lot)
        {
            throw new Rejection(
                "MASTERDATA_TRACKING_POLICY_INVALID",
                "Required expiry needs lot tracking.",
                new Dictionary<string, string> { ["expiryRequired"] = "Only valid with lot tracking." });
        }

        await MasterDataSupport.RequireUom(database, tenantId, baseUom, cancellationToken);

        if (request.CategoryId is { } categoryId)
        {
            await MasterDataSupport.RequireCategory(database, tenantId, categoryId, cancellationToken);
        }

        var item = new Item
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            Description = description,
            ItemType = itemType,
            BaseUomCode = baseUom,
            CategoryId = request.CategoryId,
            LotTracked = trackingPolicy == TrackingPolicies.Lot,
            SerialTracked = trackingPolicy == TrackingPolicies.Serial,
            ExpiryRequired = expiryRequired,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Items.Add(item);
        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "ItemCreated",
            MasterDataSupport.ItemEvent(eventId, tenantId, item),
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (MasterDataSupport.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "MASTERDATA_CODE_DUPLICATE",
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry("item.create", "item", item.Id, Guid.Empty, null, MasterDataSupport.View(item)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{item.Version}\"";
        return Results.Created($"/api/v1/items/{item.Id}", MasterDataSupport.View(item));
    }
}

internal static class ItemsGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);
        ItemCompanySetting? settings = null;

        if (legalEntityId is { } entityId)
        {
            settings = await database.ItemCompanySettings
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == entityId,
                    cancellationToken);
        }

        httpContext.Response.Headers.ETag = $"\"{item.Version}\"";
        return Results.Ok(new ItemReadResponse(
            MasterDataSupport.View(item),
            settings is null ? null : MasterDataSupport.SettingsView(settings)));
    }
}

internal static class ItemsPatchEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        ItemPatchRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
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
            throw new Rejection("MASTERDATA_VALUE_INVALID", "An item update carries at least one field.");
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

                var hasConversions = await database.ItemUomConversions
                    .AsNoTracking()
                    .AnyAsync(x => x.TenantId == tenantId && x.ItemId == itemId, cancellationToken);

                if (hasConversions)
                {
                    throw new Rejection(
                        "MASTERDATA_BASE_UOM_LOCKED",
                        "The base unit cannot change while item conversions exist.",
                        new Dictionary<string, string> { ["baseUom"] = "Remove the item conversions first." });
                }
            }
        }

        var expiryRequired = request.ExpiryRequired ?? item.ExpiryRequired;

        if (expiryRequired && !item.LotTracked)
        {
            throw new Rejection(
                "MASTERDATA_TRACKING_POLICY_INVALID",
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
            httpContext.Response.Headers.ETag = $"\"{item.Version}\"";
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
                "PLATFORM_CONCURRENCY_CONFLICT",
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
            now);

        await database.SaveChangesAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry("item.update", "item", item.Id, Guid.Empty, MasterDataSupport.View(item), MasterDataSupport.View(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{after.Version}\"";
        return Results.Ok(MasterDataSupport.View(after));
    }
}

internal static class ItemsDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);
        var expectedVersion = MasterDataSupport.VersionOrCurrent(httpContext.Request, item.Version);

        if (!item.IsActive)
        {
            httpContext.Response.Headers.ETag = $"\"{item.Version}\"";
            return Results.Ok(MasterDataSupport.View(item));
        }

        var now = DateTimeOffset.UtcNow;
        var after = item with
        {
            IsActive = false,
            Version = item.Version + 1,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Items
            .Where(x => x.Id == itemId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version)
                    .SetProperty(x => x.UpdatedAt, after.UpdatedAt),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                "PLATFORM_CONCURRENCY_CONFLICT",
                $"The record is at version {item.Version}.",
                new Dictionary<string, string> { ["version"] = item.Version.ToString() });
        }

        var eventId = Guid.NewGuid();
        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "ItemDeactivated",
            MasterDataSupport.ItemEvent(eventId, tenantId, after, item),
            now);

        await database.SaveChangesAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry("item.deactivate", "item", item.Id, Guid.Empty, MasterDataSupport.View(item), MasterDataSupport.View(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{after.Version}\"";
        return Results.Ok(MasterDataSupport.View(after));
    }
}

internal static class ItemsTrackingPolicyEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        ItemTrackingPolicyRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);
        var expectedVersion = MasterDataSupport.VersionOrCurrent(httpContext.Request, item.Version);

        var policy = MasterDataSupport.TrackingPolicy(request.TrackingPolicy);
        var expiryRequired = request.ExpiryRequired ?? false;

        if (expiryRequired && policy != TrackingPolicies.Lot)
        {
            throw new Rejection(
                "MASTERDATA_TRACKING_POLICY_INVALID",
                "Required expiry needs lot tracking.",
                new Dictionary<string, string> { ["expiryRequired"] = "Only valid with lot tracking." });
        }

        var lotTracked = policy == TrackingPolicies.Lot;
        var serialTracked = policy == TrackingPolicies.Serial;

        if (lotTracked == item.LotTracked
            && serialTracked == item.SerialTracked
            && expiryRequired == item.ExpiryRequired)
        {
            httpContext.Response.Headers.ETag = $"\"{item.Version}\"";
            return Results.Ok(MasterDataSupport.View(item));
        }

        var now = DateTimeOffset.UtcNow;
        var after = item with
        {
            LotTracked = lotTracked,
            SerialTracked = serialTracked,
            ExpiryRequired = expiryRequired,
            Version = item.Version + 1,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Items
            .Where(x => x.Id == itemId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.LotTracked, lotTracked)
                    .SetProperty(x => x.SerialTracked, serialTracked)
                    .SetProperty(x => x.ExpiryRequired, expiryRequired)
                    .SetProperty(x => x.Version, after.Version)
                    .SetProperty(x => x.UpdatedAt, after.UpdatedAt),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                "PLATFORM_CONCURRENCY_CONFLICT",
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
            now);

        await database.SaveChangesAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry("item.tracking-policy", "item", item.Id, Guid.Empty, MasterDataSupport.View(item), MasterDataSupport.View(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{after.Version}\"";
        return Results.Ok(MasterDataSupport.View(after));
    }
}
