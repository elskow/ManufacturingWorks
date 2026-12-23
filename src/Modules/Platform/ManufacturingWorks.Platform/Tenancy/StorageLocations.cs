using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class CreateStorageLocation
{
    internal sealed record Request(
        string? Code,
        string? Name,
        string? Zone = null,
        decimal? CapacityQuantity = null,
        int PutawayPriority = 0,
        int PickPriority = 0);

    internal static async Task<IResult> Handle(
        Guid warehouseId,
        Request request,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == warehouseId, cancellationToken);

        if (warehouse is null || warehouse.Status != PlatformStatuses.Active)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                "The storage location requires an active warehouse in this tenant.",
                new Dictionary<string, string> { ["warehouseId"] = warehouseId.ToString() });
        }

        await scopeAuthorizer.DemandWarehouse(TenancySupport.StructureManage, warehouseId, cancellationToken);
        var code = TenancySupport.Code(request.Code);
        var name = string.IsNullOrWhiteSpace(request.Name) ? code : TenancySupport.Name(request.Name);

        var duplicate = await database.StorageLocations
            .AnyAsync(x => x.WarehouseId == warehouseId && x.Code == code, cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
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
            Zone = TenancySupport.WarehouseZone(request.Zone),
            CapacityQuantity = TenancySupport.CapacityQuantity(request.CapacityQuantity),
            PutawayPriority = TenancySupport.Priority(request.PutawayPriority, "putawayPriority"),
            PickPriority = TenancySupport.Priority(request.PickPriority, "pickPriority"),
            IsDefault = false,
            Status = PlatformStatuses.Active,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.StorageLocations.Add(location);
        TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", location.Id, location.WarehouseId, "created", warehouse.LegalEntityId, location.CreatedAt);
        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);
        await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "storage-location", location.Id, "created", "StorageLocation", location.Id, null, location, cancellationToken);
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
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var warehouseExists = await database.Warehouses
            .AnyAsync(x => x.TenantId == tenantId && x.Id == warehouseId, cancellationToken);

        if (!warehouseExists)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No warehouse matches the identifier.");
        }

        await scopeAuthorizer.DemandWarehouse(TenancySupport.StructureRead, warehouseId, cancellationToken);
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.StorageLocations.AsNoTracking().Where(x => x.WarehouseId == warehouseId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<StorageLocationView>(items.Select(StorageLocationView.From).ToList(), page));
    }
}

internal static class DeactivateStorageLocation
{
    internal static async Task<IResult> Handle(
        Guid storageLocationId,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<IOpenScopeTransactionReader> openScopeReaders,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var location = await database.StorageLocations
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == storageLocationId, cancellationToken);

        if (location is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No storage location matches the identifier.");
        }

        await scopeAuthorizer.DemandWarehouse(TenancySupport.StructureManage, location.WarehouseId, cancellationToken);
        var version = http.Request.RequireVersion(location.Version);

        if (location.IsDefault)
        {
            var warehouseStatus = await database.Warehouses
                .Where(x => x.Id == location.WarehouseId)
                .Select(x => x.Status)
                .FirstAsync(cancellationToken);

            if (warehouseStatus != PlatformStatuses.Inactive)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_DEFAULT_LOCATION_REQUIRED,
                    "The default storage location of an active warehouse cannot be deactivated.",
                    new Dictionary<string, string> { ["storageLocationId"] = storageLocationId.ToString() });
            }
        }

        if (location.Status == PlatformStatuses.Inactive)
        {
            http.SetVersionHeader(location.Version);
            return Results.Ok(StorageLocationView.From(location));
        }

        await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.StorageLocation, storageLocationId, cancellationToken);

        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstAsync(x => x.Id == location.WarehouseId, cancellationToken);

        var updated = location with
        {
            Status = PlatformStatuses.Inactive,
            DeactivatedAt = DateTimeOffset.UtcNow,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", location.Id, location.WarehouseId, "deactivated", warehouse.LegalEntityId, updated.DeactivatedAt ?? DateTimeOffset.UtcNow);
        await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "storage-location", location.Id, "deactivated", "StorageLocation", location.Id, location, updated, cancellationToken);
        database.Entry(location).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(StorageLocationView.From(updated));
    }
}

internal static class PatchStorageLocation
{
    internal sealed record Request(
        string? Name,
        string? Status,
        string? Zone = null,
        decimal? CapacityQuantity = null,
        int? PutawayPriority = null,
        int? PickPriority = null);

    internal static async Task<IResult> Handle(
        Guid storageLocationId,
        Request request,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<IOpenScopeTransactionReader> openScopeReaders,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var location = await database.StorageLocations
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == storageLocationId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No storage location matches the identifier.");

        await scopeAuthorizer.DemandWarehouse(TenancySupport.StructureManage, location.WarehouseId, cancellationToken);
        var version = http.Request.RequireVersion(location.Version);
        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstAsync(x => x.Id == location.WarehouseId, cancellationToken);
        var name = request.Name is null ? location.Name : TenancySupport.Name(request.Name);
        var zone = request.Zone is null ? location.Zone : TenancySupport.WarehouseZone(request.Zone);
        var capacityQuantity = request.CapacityQuantity is null
            ? location.CapacityQuantity
            : TenancySupport.CapacityQuantity(request.CapacityQuantity);
        var putawayPriority = request.PutawayPriority is null
            ? location.PutawayPriority
            : TenancySupport.Priority(request.PutawayPriority.Value, "putawayPriority");
        var pickPriority = request.PickPriority is null
            ? location.PickPriority
            : TenancySupport.Priority(request.PickPriority.Value, "pickPriority");
        var now = DateTimeOffset.UtcNow;
        var status = request.Status is null ? location.Status : LocationStatus(request.Status);
        var deactivatedAt = status == PlatformStatuses.Inactive
            ? location.Status == PlatformStatuses.Inactive ? location.DeactivatedAt : now
            : null;

        if (status == PlatformStatuses.Inactive && location.Status != PlatformStatuses.Inactive)
        {
            if (location.IsDefault && warehouse.Status != PlatformStatuses.Inactive)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_DEFAULT_LOCATION_REQUIRED,
                    "The default storage location of an active warehouse cannot be deactivated.",
                    new Dictionary<string, string> { ["storageLocationId"] = storageLocationId.ToString() });
            }

            await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.StorageLocation, storageLocationId, cancellationToken);
        }

        if (name == location.Name
            && zone == location.Zone
            && capacityQuantity == location.CapacityQuantity
            && putawayPriority == location.PutawayPriority
            && pickPriority == location.PickPriority
            && status == location.Status
            && deactivatedAt == location.DeactivatedAt)
        {
            http.SetVersionHeader(location.Version);
            return Results.Ok(StorageLocationView.From(location));
        }

        var updated = location with
        {
            Name = name,
            Zone = zone,
            CapacityQuantity = capacityQuantity,
            PutawayPriority = putawayPriority,
            PickPriority = pickPriority,
            Status = status,
            DeactivatedAt = deactivatedAt,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var changeType = status == location.Status
            ? "updated"
            : status == PlatformStatuses.Active ? "reactivated" : "deactivated";
        TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", location.Id, location.WarehouseId, changeType, warehouse.LegalEntityId, now);
        await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "storage-location", location.Id, "updated", "StorageLocation", location.Id, location, updated, cancellationToken);
        database.Entry(location).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(StorageLocationView.From(updated));
    }

    private static string LocationStatus(string status) => status.Trim().ToLowerInvariant() switch
    {
        PlatformStatuses.Active => PlatformStatuses.Active,
        PlatformStatuses.Inactive => PlatformStatuses.Inactive,
        _ => throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "status must be active or inactive.",
            new Dictionary<string, string> { ["status"] = "active or inactive." }),
    };
}
