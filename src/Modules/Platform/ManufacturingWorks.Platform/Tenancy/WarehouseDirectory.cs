using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal sealed class WarehouseDirectory(PlatformDbContext database, IHttpContextAccessor accessor) : IWarehouseDirectory
{
    public async Task<WarehouseSnapshot?> Find(Guid warehouseId, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == warehouseId && x.TenantId == tenantId, cancellationToken);

        if (warehouse is null)
        {
            return null;
        }

        var defaultLocationId = await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouseId
                && x.IsDefault
                && x.Status == PlatformStatuses.Active)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return new WarehouseSnapshot(
            warehouse.Id,
            warehouse.TenantId,
            warehouse.LegalEntityId,
            defaultLocationId,
            warehouse.Status == PlatformStatuses.Active);
    }

    public async Task<WarehouseSnapshot?> FindByCode(
        Guid tenantId,
        Guid legalEntityId,
        string code,
        CancellationToken cancellationToken)
    {
        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && x.Code == code,
                cancellationToken);

        if (warehouse is null)
        {
            return null;
        }

        var defaultLocationId = await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouse.Id
                && x.IsDefault
                && x.Status == PlatformStatuses.Active)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return new WarehouseSnapshot(
            warehouse.Id,
            warehouse.TenantId,
            warehouse.LegalEntityId,
            defaultLocationId,
            warehouse.Status == PlatformStatuses.Active);
    }

    public async Task<StorageLocationSnapshot?> FindLocation(Guid storageLocationId, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var location = await database.StorageLocations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == storageLocationId && x.TenantId == tenantId, cancellationToken);

        return location is null
            ? null
            : new StorageLocationSnapshot(
                location.Id,
                location.WarehouseId,
                location.IsDefault,
                location.Status == PlatformStatuses.Active,
                location.Zone,
                location.CapacityQuantity,
                location.PutawayPriority,
                location.PickPriority,
                location.Code,
                location.Name);
    }

    public async Task<StorageLocationSnapshot?> FindLocationByCode(
        Guid tenantId,
        Guid warehouseId,
        string code,
        CancellationToken cancellationToken)
    {
        var location = await database.StorageLocations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.WarehouseId == warehouseId && x.Code == code,
                cancellationToken);

        return location is null
            ? null
            : new StorageLocationSnapshot(
                location.Id,
                location.WarehouseId,
                location.IsDefault,
                location.Status == PlatformStatuses.Active,
                location.Zone,
                location.CapacityQuantity,
                location.PutawayPriority,
                location.PickPriority,
                location.Code,
                location.Name);
    }

    public async Task<IReadOnlyList<StorageLocationSnapshot>> ListLocationsAsync(
        Guid warehouseId,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var locations = await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.WarehouseId == warehouseId)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);

        return locations
            .Select(location => new StorageLocationSnapshot(
                location.Id,
                location.WarehouseId,
                location.IsDefault,
                location.Status == PlatformStatuses.Active,
                location.Zone,
                location.CapacityQuantity,
                location.PutawayPriority,
                location.PickPriority,
                location.Code,
                location.Name))
            .ToList();
    }

    public async Task<WarehouseLocationSnapshot?> FindDefault(
        Guid legalEntityId,
        Guid? facilityId,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var warehouses = await database.Warehouses
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == PlatformStatuses.Active)
            .ToListAsync(cancellationToken);

        if (warehouses.Count == 0)
        {
            return null;
        }

        var warehouse = warehouses
                .Where(x => facilityId is { } facility && x.FacilityId == facility)
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ThenBy(x => x.Id)
                .FirstOrDefault()
            ?? warehouses
                .Where(x => x.FacilityId is null)
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ThenBy(x => x.Id)
                .FirstOrDefault()
            ?? warehouses
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ThenBy(x => x.Id)
                .First();

        var defaultLocationId = await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouse.Id
                && x.IsDefault
                && x.Status == PlatformStatuses.Active)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return new WarehouseLocationSnapshot(
            warehouse.Id,
            warehouse.TenantId,
            warehouse.LegalEntityId,
            true,
            defaultLocationId,
            null);
    }

    public async Task<WarehouseLocationSnapshot?> Resolve(
        Guid warehouseId,
        Guid? storageLocationId,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var warehouse = await database.Warehouses
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == warehouseId && x.TenantId == tenantId, cancellationToken);

        if (warehouse is null)
        {
            return null;
        }

        var defaultLocationId = await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouseId
                && x.IsDefault
                && x.Status == PlatformStatuses.Active)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        StorageLocationSnapshot? requestedLocation = null;

        if (storageLocationId is { } requestedId && requestedId != Guid.Empty)
        {
            var location = await database.StorageLocations
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == requestedId, cancellationToken);

            if (location is not null)
            {
                requestedLocation = new StorageLocationSnapshot(
                    location.Id,
                    location.WarehouseId,
                    location.IsDefault,
                    location.Status == PlatformStatuses.Active,
                    location.Zone,
                    location.CapacityQuantity,
                    location.PutawayPriority,
                    location.PickPriority,
                    location.Code,
                    location.Name);
            }
        }

        return new WarehouseLocationSnapshot(
            warehouse.Id,
            warehouse.TenantId,
            warehouse.LegalEntityId,
            warehouse.Status == PlatformStatuses.Active,
            defaultLocationId,
            requestedLocation);
    }

    private SessionIdentity RequireSession() =>
        accessor.HttpContext?.User.Session()
        ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");
}
