using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ItemCategoryCreateRequest(
    string? Code,
    string? Name,
    Guid? ParentCategoryId,
    string? DefaultTrackingPolicy,
    string? DefaultReceiptStockStatus);

internal sealed record ItemCategoryUpdateRequest(
    string? Name,
    JsonElement ParentCategoryId,
    string? DefaultTrackingPolicy,
    string? DefaultReceiptStockStatus);

internal static class CategoryHierarchy
{
    internal static async Task EnsureNoCycleAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Guid categoryId,
        Guid parentId,
        CancellationToken cancellationToken)
    {
        Guid? cursor = parentId;

        while (cursor is { } current)
        {
            if (current == categoryId)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_CATEGORY_CYCLE,
                    "A category cannot be its own ancestor.",
                    new Dictionary<string, string> { ["parentCategoryId"] = parentId.ToString() });
            }

            cursor = await database.ItemCategories
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == current)
                .Select(x => x.ParentId)
                .SingleOrDefaultAsync(cancellationToken);
        }
    }
}

internal static class ItemCategoriesListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = httpContext.Request.Limit();

        var query = database.ItemCategories
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows.Select(MasterDataSupport.CategoryView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new ItemCategoryPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class ItemCategoriesCreateEndpoint
{
    internal static async Task<IResult> Handle(
        ItemCategoryCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.CategoryManage);

        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name, 200);
        var defaultTrackingPolicy = string.IsNullOrWhiteSpace(request.DefaultTrackingPolicy)
            ? TrackingPolicies.None
            : MasterDataSupport.TrackingPolicy(request.DefaultTrackingPolicy);
        var defaultReceiptStockStatus = string.IsNullOrWhiteSpace(request.DefaultReceiptStockStatus)
            ? ReceiptStockStatuses.Available
            : MasterDataSupport.ReceiptStockStatus(request.DefaultReceiptStockStatus);

        if (request.ParentCategoryId is { } parentId)
        {
            await MasterDataSupport.RequireCategory(database, tenantId, parentId, cancellationToken);
        }

        var category = new ItemCategory
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            ParentId = request.ParentCategoryId,
            DefaultTrackingPolicy = defaultTrackingPolicy,
            DefaultReceiptStockStatus = defaultReceiptStockStatus,
            IsActive = true,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.ItemCategories.Add(category);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry("item-category.create", "item_category", category.Id, Guid.Empty, null, MasterDataSupport.CategoryView(category)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/item-categories/{category.Id}", MasterDataSupport.CategoryView(category));
    }
}

internal static class ItemCategoriesUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid categoryId,
        ItemCategoryUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.CategoryManage);
        var category = await database.ItemCategories
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == categoryId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item category does not exist.");

        var (hasParent, requestedParentId) = MasterDataSupport.OptionalGuid(request.ParentCategoryId, "parentCategoryId");

        if (request.Name is null
            && !hasParent
            && request.DefaultTrackingPolicy is null
            && request.DefaultReceiptStockStatus is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["name"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, category.Version);
        var name = request.Name is null ? category.Name : MasterDataSupport.Name(request.Name, 200);
        var parentId = category.ParentId;

        if (hasParent)
        {
            if (requestedParentId is { } newParentId)
            {
                await MasterDataSupport.RequireCategory(database, tenantId, newParentId, cancellationToken);
                await CategoryHierarchy.EnsureNoCycleAsync(database, tenantId, categoryId, newParentId, cancellationToken);
                parentId = newParentId;
            }
            else
            {
                parentId = null;
            }
        }

        var defaultTrackingPolicy = request.DefaultTrackingPolicy is null
            ? category.DefaultTrackingPolicy
            : MasterDataSupport.TrackingPolicy(request.DefaultTrackingPolicy);
        var defaultReceiptStockStatus = request.DefaultReceiptStockStatus is null
            ? category.DefaultReceiptStockStatus
            : MasterDataSupport.ReceiptStockStatus(request.DefaultReceiptStockStatus);

        if (name == category.Name
            && parentId == category.ParentId
            && defaultTrackingPolicy == category.DefaultTrackingPolicy
            && defaultReceiptStockStatus == category.DefaultReceiptStockStatus)
        {
            httpContext.SetVersionHeader(category.Version);
            return Results.Ok(MasterDataSupport.CategoryView(category));
        }

        var after = category with
        {
            Name = name,
            ParentId = parentId,
            DefaultTrackingPolicy = defaultTrackingPolicy,
            DefaultReceiptStockStatus = defaultReceiptStockStatus,
            Version = category.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.ItemCategories
            .Where(x => x.Id == categoryId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Name, name)
                    .SetProperty(x => x.ParentId, parentId)
                    .SetProperty(x => x.DefaultTrackingPolicy, defaultTrackingPolicy)
                    .SetProperty(x => x.DefaultReceiptStockStatus, defaultReceiptStockStatus)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {category.Version}.",
                new Dictionary<string, string> { ["version"] = category.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "item-category.update",
                "item_category",
                category.Id,
                Guid.Empty,
                MasterDataSupport.CategoryView(category),
                MasterDataSupport.CategoryView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.CategoryView(after));
    }
}

internal static class ItemCategoriesDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid categoryId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.CategoryManage);
        var category = await database.ItemCategories
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == categoryId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item category does not exist.");

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, category.Version);

        if (!category.IsActive)
        {
            httpContext.SetVersionHeader(category.Version);
            return Results.Ok(MasterDataSupport.CategoryView(category));
        }

        var after = category with
        {
            IsActive = false,
            Version = category.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.ItemCategories
            .Where(x => x.Id == categoryId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {category.Version}.",
                new Dictionary<string, string> { ["version"] = category.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "item-category.deactivate",
                "item_category",
                category.Id,
                Guid.Empty,
                MasterDataSupport.CategoryView(category),
                MasterDataSupport.CategoryView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.CategoryView(after));
    }
}
