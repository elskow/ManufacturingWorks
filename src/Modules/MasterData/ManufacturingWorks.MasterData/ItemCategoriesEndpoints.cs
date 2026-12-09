using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ItemCategoryCreateRequest(string? Code, string? Name, Guid? ParentCategoryId);

internal static class ItemCategoriesListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = MasterDataSupport.Limit(httpContext.Request);

        var query = database.ItemCategories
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

        var items = rows.Select(MasterDataSupport.CategoryView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? MasterDataSupport.EncodeCursor(rows[^1].Id) : null;

        return Results.Ok(new ItemCategoryPageResponse(items, new PageMetadata(nextCursor, hasMore)));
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

        if (request.ParentCategoryId is { } parentId)
        {
            var parentExists = await database.ItemCategories
                .AsNoTracking()
                .AnyAsync(x => x.Id == parentId && x.TenantId == tenantId && x.IsActive, cancellationToken);

            if (!parentExists)
            {
                throw new Rejection(
                    "MASTERDATA_CATEGORY_NOT_FOUND",
                    "The parent category does not exist in the tenant catalog.",
                    new Dictionary<string, string> { ["parentCategoryId"] = parentId.ToString() });
            }
        }

        var category = new ItemCategory
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            ParentId = request.ParentCategoryId,
            IsActive = true,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.ItemCategories.Add(category);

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
            new AuditEntry("item-category.create", "item_category", category.Id, Guid.Empty, null, MasterDataSupport.CategoryView(category)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/item-categories/{category.Id}", MasterDataSupport.CategoryView(category));
    }
}
