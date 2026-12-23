using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class CreateWarehouse
{
    internal sealed record Request(Guid FacilityId, Guid LegalEntityId, string? Code, string? Name);

    internal static async Task<IResult> Handle(
        Request request,
        PlatformDbContext database,
        IPermissionEvaluator evaluator,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var facility = await database.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == request.FacilityId, cancellationToken);

        if (facility is null || facility.Status != PlatformStatuses.Active || facility.LegalEntityId != request.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                "The warehouse must belong to the legal entity of an active facility in this tenant.",
                new Dictionary<string, string>
                {
                    ["facilityId"] = request.FacilityId.ToString(),
                    ["legalEntityId"] = request.LegalEntityId.ToString(),
                });
        }

        if (!session.Holds(TenancySupport.StructureManage))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_PERMISSION_DENIED,
                $"The session does not hold {TenancySupport.StructureManage}.");
        }

        var permitted = (await evaluator.Evaluate(
            new PermissionRequest(TenancySupport.StructureManage, ScopeType.LegalEntity, request.LegalEntityId),
            cancellationToken)).Permitted;

        if (!permitted)
        {
            permitted = (await evaluator.Evaluate(
                new PermissionRequest(TenancySupport.StructureManage, ScopeType.Facility, request.FacilityId),
                cancellationToken)).Permitted;
        }

        if (!permitted)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                "The assignment does not cover the legal entity or facility for warehouse management.");
        }

        var code = TenancySupport.Code(request.Code);
        var name = TenancySupport.Name(request.Name);

        var duplicate = await database.Warehouses
            .AnyAsync(x => x.TenantId == tenantId && x.LegalEntityId == request.LegalEntityId && x.Code == code, cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
                $"The code {code} already exists in this legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var now = DateTimeOffset.UtcNow;
        var warehouse = new Warehouse
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            FacilityId = request.FacilityId,
            Version = 1,
            Code = code,
            Name = name,
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        var defaultLocation = new StorageLocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            WarehouseId = warehouse.Id,
            Version = 1,
            Code = $"{code}-DEFAULT",
            Name = "Default",
            IsDefault = true,
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Warehouses.Add(warehouse);
        database.StorageLocations.Add(defaultLocation);
        TenancySupport.AddStructureEvent(database, http, tenantId, "warehouse", warehouse.Id, warehouse.FacilityId, "created", warehouse.LegalEntityId, warehouse.CreatedAt);
        TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", defaultLocation.Id, defaultLocation.WarehouseId, "created", warehouse.LegalEntityId, defaultLocation.CreatedAt);

        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);

        var actorUserId = TenancySupport.Actor(principal);

        await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, actorUserId, "warehouse", warehouse.Id, "created", "Warehouse", warehouse.Id, null, warehouse, cancellationToken);
        await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, actorUserId, "storage-location", defaultLocation.Id, "created", "StorageLocation", defaultLocation.Id, null, defaultLocation, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created(
            $"/api/v1/warehouses/{warehouse.Id}",
            WarehouseView.From(warehouse, defaultLocation.Id));
    }
}

internal static class ListWarehouses
{
    internal static async Task<IResult> Handle(
        PlatformDbContext database,
        IPermissionEvaluator evaluator,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureRead);
        var tenantId = session.RequiredTenantId;

        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.Warehouses.AsNoTracking().Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            var entityExists = await database.LegalEntities
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.Id == entity, cancellationToken);

            if (!entityExists)
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No legal entity matches the identifier.");
            }

            await scopeAuthorizer.Demand(TenancySupport.StructureRead, entity, cancellationToken);
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var warehouseIds = await database.Warehouses
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
            var allowed = new List<Guid>();

            foreach (var warehouseId in warehouseIds)
            {
                var decision = await evaluator.Evaluate(
                    new PermissionRequest(TenancySupport.StructureRead, ScopeType.Warehouse, warehouseId),
                    cancellationToken);

                if (decision.Permitted)
                {
                    allowed.Add(warehouseId);
                }
            }

            query = query.Where(x => allowed.Contains(x.Id));
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var defaults = await DefaultLocationsAsync(database, items, cancellationToken);
        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<WarehouseView>(
            items.Select(x => WarehouseView.From(x, defaults.GetValueOrDefault(x.Id))).ToList(),
            page));
    }

    private static async Task<Dictionary<Guid, Guid>> DefaultLocationsAsync(
        PlatformDbContext database,
        List<Warehouse> warehouses,
        CancellationToken cancellationToken)
    {
        if (warehouses.Count == 0)
        {
            return [];
        }

        var warehouseIds = warehouses.Select(x => x.Id).ToList();

        return await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.IsDefault && warehouseIds.Contains(x.WarehouseId))
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Id, cancellationToken);
    }
}

internal static class GetWarehouse
{
    internal static async Task<IResult> Handle(
        Guid warehouseId,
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

        if (warehouse is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No warehouse matches the identifier.");
        }

        await scopeAuthorizer.DemandWarehouse(TenancySupport.StructureRead, warehouseId, cancellationToken);
        var defaultLocationId = await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.IsDefault)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        http.SetVersionHeader(warehouse.Version);

        return Results.Ok(WarehouseView.From(warehouse, defaultLocationId));
    }
}

internal static class PatchWarehouse
{
    internal sealed class Request
    {
        public string? Name { get; init; }
        public string? Status { get; init; }
        public object? FacilityId { get; init; } = TenancySupport.Unset;
    }

    internal static async Task<IResult> Handle(
        Guid warehouseId,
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

        var warehouse = await database.Warehouses
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == warehouseId, cancellationToken);

        if (warehouse is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No warehouse matches the identifier.");
        }

        await scopeAuthorizer.DemandWarehouse(TenancySupport.StructureManage, warehouseId, cancellationToken);
        var version = http.Request.RequireVersion(warehouse.Version);
        var name = request.Name is null ? warehouse.Name : TenancySupport.Name(request.Name);
        var status = request.Status is null ? warehouse.Status : WarehouseStatus(request.Status);
        var facilityId = warehouse.FacilityId;

        if (!ReferenceEquals(request.FacilityId, TenancySupport.Unset))
        {
            if (request.FacilityId is null)
            {
                facilityId = null;
            }
            else if (TenancySupport.TryGuid(request.FacilityId, out var parsedFacilityId))
            {
                var facilityMatches = await database.Facilities
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.TenantId == tenantId
                            && x.Id == parsedFacilityId
                            && x.LegalEntityId == warehouse.LegalEntityId
                            && x.Status == PlatformStatuses.Active,
                        cancellationToken);

                if (!facilityMatches)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                        "The facility must be active and belong to the warehouse's legal entity.",
                        new Dictionary<string, string> { ["facilityId"] = parsedFacilityId.ToString() });
                }

                facilityId = parsedFacilityId;
            }
            else
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "facilityId must be a UUID or null.",
                    new Dictionary<string, string> { ["facilityId"] = "A UUID or null." });
            }
        }

        var now = DateTimeOffset.UtcNow;
        var deactivatedAt = status == PlatformStatuses.Inactive
            ? warehouse.Status == PlatformStatuses.Inactive ? warehouse.DeactivatedAt : now
            : null;

        var defaultLocation = await database.StorageLocations
            .FirstOrDefaultAsync(x => x.WarehouseId == warehouseId && x.IsDefault, cancellationToken);

        var defaultLocationId = defaultLocation?.Id;

        if (name == warehouse.Name && facilityId == warehouse.FacilityId && status == warehouse.Status)
        {
            http.SetVersionHeader(warehouse.Version);
            return Results.Ok(WarehouseView.From(warehouse, defaultLocationId));
        }

        if (status == PlatformStatuses.Inactive && warehouse.Status != PlatformStatuses.Inactive)
        {
            await WarehouseDeactivation.EnsureNoActiveLocationsAsync(database, tenantId, warehouseId, cancellationToken);
            await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.Warehouse, warehouseId, cancellationToken);
        }

        var updated = warehouse with
        {
            Name = name,
            FacilityId = facilityId,
            Status = status,
            DeactivatedAt = deactivatedAt,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var changeType = status == warehouse.Status
            ? "updated"
            : status == PlatformStatuses.Active ? "reactivated" : "deactivated";
        TenancySupport.AddStructureEvent(database, http, tenantId, "warehouse", warehouseId, facilityId ?? warehouse.LegalEntityId, changeType, warehouse.LegalEntityId, now);

        if (status == PlatformStatuses.Inactive && warehouse.Status != PlatformStatuses.Inactive)
        {
            var locations = await database.StorageLocations
                .Where(x => x.WarehouseId == warehouseId && x.Status != PlatformStatuses.Inactive)
                .ToListAsync(cancellationToken);

            await WarehouseDeactivation.CascadeAsync(database, http, principal, tenantId, warehouse.LegalEntityId, locations, now, cancellationToken);
        }
        else if (status == PlatformStatuses.Active && warehouse.Status != PlatformStatuses.Active)
        {
            if (defaultLocation is null)
            {
                var createdDefault = new StorageLocation
                {
                    Id = Guid.NewGuid(),
                    TenantId = warehouse.TenantId,
                    WarehouseId = warehouseId,
                    Version = 1,
                    Code = $"{warehouse.Code}-DEFAULT",
                    Name = "Default",
                    IsDefault = true,
                    Status = PlatformStatuses.Active,
                    CreatedAt = now,
                };

                database.StorageLocations.Add(createdDefault);
                defaultLocationId = createdDefault.Id;
                TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", createdDefault.Id, createdDefault.WarehouseId, "created", warehouse.LegalEntityId, now);

                await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "storage-location", createdDefault.Id, "created", "StorageLocation", createdDefault.Id, null, createdDefault, cancellationToken);
            }
            else if (defaultLocation.Status != PlatformStatuses.Active)
            {
                var reactivated = defaultLocation with
                {
                    Status = PlatformStatuses.Active,
                    DeactivatedAt = null,
                    Version = defaultLocation.Version + 1,
                };

                TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", defaultLocation.Id, defaultLocation.WarehouseId, "reactivated", warehouse.LegalEntityId, now);
                await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "storage-location", defaultLocation.Id, "updated", "StorageLocation", defaultLocation.Id, defaultLocation, reactivated, cancellationToken);
                database.Entry(defaultLocation).CurrentValues.SetValues(reactivated);
            }
        }

        await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "warehouse", warehouseId, "updated", "Warehouse", warehouseId, warehouse, updated, cancellationToken);
        database.Entry(warehouse).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(WarehouseView.From(updated, defaultLocationId));
    }

    private static string WarehouseStatus(string status) => status.Trim().ToLowerInvariant() switch
    {
        PlatformStatuses.Active => PlatformStatuses.Active,
        PlatformStatuses.Inactive => PlatformStatuses.Inactive,
        _ => throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "status must be active or inactive.",
            new Dictionary<string, string> { ["status"] = "active or inactive." }),
    };
}

internal static class DeactivateWarehouse
{
    internal static async Task<IResult> Handle(
        Guid warehouseId,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<IOpenScopeTransactionReader> openScopeReaders,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var warehouse = await database.Warehouses
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == warehouseId, cancellationToken);

        if (warehouse is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No warehouse matches the identifier.");
        }

        await scopeAuthorizer.DemandWarehouse(TenancySupport.StructureManage, warehouseId, cancellationToken);
        var version = http.Request.RequireVersion(warehouse.Version);
        var locations = await database.StorageLocations
            .Where(x => x.WarehouseId == warehouseId)
            .ToListAsync(cancellationToken);

        var defaultLocationId = locations.FirstOrDefault(x => x.IsDefault)?.Id;
        var activeLocations = locations.Where(x => x.Status != PlatformStatuses.Inactive).ToList();

        if (warehouse.Status == PlatformStatuses.Inactive && activeLocations.Count == 0)
        {
            http.SetVersionHeader(warehouse.Version);
            return Results.Ok(WarehouseView.From(warehouse, defaultLocationId));
        }

        if (warehouse.Status != PlatformStatuses.Inactive)
        {
            await WarehouseDeactivation.EnsureNoActiveLocationsAsync(database, tenantId, warehouseId, cancellationToken);
            await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.Warehouse, warehouseId, cancellationToken);
        }

        var now = DateTimeOffset.UtcNow;
        var updated = warehouse.Status == PlatformStatuses.Inactive
            ? warehouse
            : warehouse with { Status = PlatformStatuses.Inactive, DeactivatedAt = now, Version = version + 1 };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (warehouse.Status != PlatformStatuses.Inactive)
        {
            TenancySupport.AddStructureEvent(database, http, tenantId, "warehouse", warehouseId, warehouse.FacilityId, "deactivated", warehouse.LegalEntityId, now);
        }

        await WarehouseDeactivation.CascadeAsync(database, http, principal, tenantId, warehouse.LegalEntityId, activeLocations, now, cancellationToken);

        if (warehouse.Status != PlatformStatuses.Inactive)
        {
            await TenancySupport.AuditAsync(database, http, tenantId, warehouse.LegalEntityId, TenancySupport.Actor(principal), "warehouse", warehouseId, "deactivated", "Warehouse", warehouseId, warehouse, updated, cancellationToken);
            database.Entry(warehouse).CurrentValues.SetValues(updated);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(WarehouseView.From(updated, defaultLocationId));
    }
}

internal static class WarehouseDeactivation
{
    internal static async Task EnsureNoActiveLocationsAsync(
        PlatformDbContext database,
        Guid tenantId,
        Guid warehouseId,
        CancellationToken cancellationToken)
    {
        var activeLocation = await database.StorageLocations
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.WarehouseId == warehouseId
                    && !x.IsDefault
                    && x.Status != PlatformStatuses.Inactive,
                cancellationToken);

        if (activeLocation)
        {
            throw TenancySupport.StructureInUse(
                "warehouseId",
                warehouseId,
                "Active storage locations still reference the warehouse.");
        }
    }

    internal static async Task CascadeAsync(
        PlatformDbContext database,
        HttpContext http,
        ClaimsPrincipal principal,
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyList<StorageLocation> locations,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var location in locations)
        {
            var deactivatedLocation = location with
            {
                Status = PlatformStatuses.Inactive,
                DeactivatedAt = now,
                Version = location.Version + 1,
            };

            TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", location.Id, location.WarehouseId, "deactivated", legalEntityId, now);
            await TenancySupport.AuditAsync(database, http, tenantId, legalEntityId, TenancySupport.Actor(principal), "storage-location", location.Id, "deactivated", "StorageLocation", location.Id, location, deactivatedLocation, cancellationToken);
            database.Entry(location).CurrentValues.SetValues(deactivatedLocation);
        }
    }
}
