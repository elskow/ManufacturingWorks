using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class CreateStorageLocation
{
    internal sealed record Request(string? Code, string? Name);

    internal static async Task<IResult> Handle(
        Guid warehouseId,
        Request request,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureManage);
        var tenantId = session.RequiredTenantId;

        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == warehouseId, cancellationToken);

        if (warehouse is null || warehouse.Status != "active")
        {
            throw new Rejection(
                "PLATFORM_HIERARCHY_INVALID",
                "The storage location requires an active warehouse in this tenant.",
                new Dictionary<string, string> { ["warehouseId"] = warehouseId.ToString() });
        }

        var code = TenancySupport.Code(request.Code);
        var name = string.IsNullOrWhiteSpace(request.Name) ? code : TenancySupport.Name(request.Name);

        var duplicate = await database.StorageLocations
            .AnyAsync(x => x.WarehouseId == warehouseId && x.Code == code, cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                "PLATFORM_CODE_CONFLICT",
                $"The code {code} already exists in this warehouse.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var location = new StorageLocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Version = 1,
            Code = code,
            Name = name,
            IsDefault = false,
            Status = "active",
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.StorageLocations.Add(location);
        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);
        await TenancySupport.AuditAsync(database, services, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "storage-location", location.Id, "created", "StorageLocation", location.Id, null, location, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created(
            $"/api/v1/warehouses/{warehouseId}/storage-locations/{location.Id}",
            StorageLocationView.From(location));
    }
}

internal static class ListStorageLocations
{
    internal static async Task<IResult> Handle(
        Guid warehouseId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureRead);
        var tenantId = session.RequiredTenantId;

        var warehouseExists = await database.Warehouses
            .AnyAsync(x => x.TenantId == tenantId && x.Id == warehouseId, cancellationToken);

        if (!warehouseExists)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No warehouse matches the identifier.");
        }

        var limit = TenancySupport.Limit(request);
        var cursor = TenancySupport.Cursor(request);

        var query = database.StorageLocations.AsNoTracking().Where(x => x.WarehouseId == warehouseId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await TenancySupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(hasMore ? TenancySupport.EncodeCursor(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<StorageLocationView>(items.Select(StorageLocationView.From).ToList(), page));
    }
}

internal static class DeactivateStorageLocation
{
    internal static async Task<IResult> Handle(
        Guid storageLocationId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureManage);
        var tenantId = session.RequiredTenantId;

        var location = await database.StorageLocations
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == storageLocationId, cancellationToken);

        if (location is null)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No storage location matches the identifier.");
        }

        if (location.IsDefault)
        {
            var warehouseStatus = await database.Warehouses
                .Where(x => x.Id == location.WarehouseId)
                .Select(x => x.Status)
                .FirstAsync(cancellationToken);

            if (warehouseStatus != "inactive")
            {
                throw new Rejection(
                    "PLATFORM_DEFAULT_LOCATION_REQUIRED",
                    "The default storage location of an active warehouse cannot be deactivated.",
                    new Dictionary<string, string> { ["storageLocationId"] = storageLocationId.ToString() });
            }
        }

        if (location.Status == "inactive")
        {
            return Results.Ok(StorageLocationView.From(location));
        }

        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstAsync(x => x.Id == location.WarehouseId, cancellationToken);

        var updated = location with
        {
            Status = "inactive",
            DeactivatedAt = DateTimeOffset.UtcNow,
            Version = location.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await TenancySupport.AuditAsync(database, services, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "storage-location", location.Id, "deactivated", "StorageLocation", location.Id, location, updated, cancellationToken);
        database.Entry(location).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(StorageLocationView.From(updated));
    }
}
