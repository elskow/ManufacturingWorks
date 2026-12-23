using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class CreateFacility
{
    internal sealed record Request(Guid LegalEntityId, string? Code, string? Name, AddressRequest? Address);

    internal static async Task<IResult> Handle(
        Request request,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var legalEntityExists = await database.LegalEntities
            .AnyAsync(x => x.TenantId == tenantId && x.Id == request.LegalEntityId, cancellationToken);

        if (!legalEntityExists)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                "The legal entity does not belong to this tenant.",
                new Dictionary<string, string> { ["legalEntityId"] = request.LegalEntityId.ToString() });
        }

        await scopeAuthorizer.Demand(TenancySupport.StructureManage, request.LegalEntityId, cancellationToken);
        var address = AddressNormalization.Normalize(request.Address);

        var code = TenancySupport.Code(request.Code);
        var name = TenancySupport.Name(request.Name);

        var duplicate = await database.Facilities
            .AnyAsync(x => x.TenantId == tenantId && x.LegalEntityId == request.LegalEntityId && x.Code == code, cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
                $"The code {code} already exists in this legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var facility = new Facility
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            Version = 1,
            Code = code,
            Name = name,
            AddressLine1 = address.Line1,
            AddressLine2 = address.Line2,
            City = address.City,
            PostalCode = address.PostalCode,
            CountryCode = address.CountryCode,
            Status = PlatformStatuses.Active,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Facilities.Add(facility);
        TenancySupport.AddStructureEvent(database, http, tenantId, "facility", facility.Id, facility.LegalEntityId, "created", facility.LegalEntityId, facility.CreatedAt);
        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);
        await TenancySupport.AuditAsync(database, http, tenantId, facility.LegalEntityId, TenancySupport.Actor(principal), "facility", facility.Id, "created", "Facility", facility.Id, null, facility, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/facilities/{facility.Id}", FacilityView.From(facility));
    }
}

internal static class ListFacilities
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

        var query = database.Facilities.AsNoTracking().Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entityId)
        {
            var entityExists = await database.LegalEntities
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.Id == entityId, cancellationToken);

            if (!entityExists)
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No legal entity matches the identifier.");
            }

            await scopeAuthorizer.Demand(TenancySupport.StructureRead, entityId, cancellationToken);
            query = query.Where(x => x.LegalEntityId == entityId);
        }
        else
        {
            var facilityIds = await database.Facilities
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
            var allowed = new List<Guid>();

            foreach (var facilityId in facilityIds)
            {
                var decision = await evaluator.Evaluate(
                    new PermissionRequest(TenancySupport.StructureRead, ScopeType.Facility, facilityId),
                    cancellationToken);

                if (decision.Permitted)
                {
                    allowed.Add(facilityId);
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

        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<FacilityView>(items.Select(FacilityView.From).ToList(), page));
    }
}

internal static class GetFacility
{
    internal static async Task<IResult> Handle(
        Guid facilityId,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var facility = await database.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == facilityId, cancellationToken);

        if (facility is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No facility matches the identifier.");
        }

        await scopeAuthorizer.DemandFacility(TenancySupport.StructureRead, facilityId, cancellationToken);
        http.SetVersionHeader(facility.Version);

        return Results.Ok(FacilityView.From(facility));
    }
}

internal static class PatchFacility
{
    internal sealed record Request(string? Name, AddressRequest? Address, string? Status);

    internal static async Task<IResult> Handle(
        Guid facilityId,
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

        var facility = await database.Facilities
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == facilityId, cancellationToken);

        if (facility is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No facility matches the identifier.");
        }

        await scopeAuthorizer.DemandFacility(TenancySupport.StructureManage, facilityId, cancellationToken);
        var version = http.Request.RequireVersion(facility.Version);
        var name = request.Name is null ? facility.Name : TenancySupport.Name(request.Name);
        var address = request.Address is null
            ? new AddressView(facility.AddressLine1, facility.AddressLine2, facility.City, facility.PostalCode, facility.CountryCode)
            : AddressNormalization.Normalize(request.Address);
        var now = DateTimeOffset.UtcNow;
        var status = request.Status is null ? facility.Status : FacilityStatus(request.Status);
        var deactivatedAt = status == PlatformStatuses.Inactive
            ? facility.Status == PlatformStatuses.Inactive ? facility.DeactivatedAt : now
            : null;

        if (status == PlatformStatuses.Inactive && facility.Status != PlatformStatuses.Inactive)
        {
            await EnsureUnusedAsync(database, tenantId, facilityId, cancellationToken);
            await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.Facility, facilityId, cancellationToken);
        }

        if (name == facility.Name
            && status == facility.Status
            && deactivatedAt == facility.DeactivatedAt
            && address.Line1 == facility.AddressLine1
            && address.Line2 == facility.AddressLine2
            && address.City == facility.City
            && address.PostalCode == facility.PostalCode
            && address.CountryCode == facility.CountryCode)
        {
            http.SetVersionHeader(facility.Version);
            return Results.Ok(FacilityView.From(facility));
        }

        var updated = facility with
        {
            Name = name,
            AddressLine1 = address.Line1,
            AddressLine2 = address.Line2,
            City = address.City,
            PostalCode = address.PostalCode,
            CountryCode = address.CountryCode,
            Status = status,
            DeactivatedAt = deactivatedAt,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var changeType = status == facility.Status
            ? "updated"
            : status == PlatformStatuses.Active ? "reactivated" : "deactivated";
        TenancySupport.AddStructureEvent(database, http, tenantId, "facility", facilityId, facility.LegalEntityId, changeType, facility.LegalEntityId, now);
        await TenancySupport.AuditAsync(database, http, tenantId, facility.LegalEntityId, TenancySupport.Actor(principal), "facility", facilityId, "updated", "Facility", facilityId, facility, updated, cancellationToken);
        database.Entry(facility).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(FacilityView.From(updated));
    }

    private static string FacilityStatus(string status) => status.Trim().ToLowerInvariant() switch
    {
        PlatformStatuses.Active => PlatformStatuses.Active,
        PlatformStatuses.Inactive => PlatformStatuses.Inactive,
        _ => throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "status must be active or inactive.",
            new Dictionary<string, string> { ["status"] = "active or inactive." }),
    };

    internal static async Task EnsureUnusedAsync(
        PlatformDbContext database,
        Guid tenantId,
        Guid facilityId,
        CancellationToken cancellationToken)
    {
        var warehouseInUse = await database.Warehouses
            .AnyAsync(x => x.TenantId == tenantId && x.FacilityId == facilityId && x.Status != PlatformStatuses.Inactive, cancellationToken);

        if (warehouseInUse)
        {
            throw TenancySupport.StructureInUse(
                "facilityId",
                facilityId,
                "An active warehouse still references the facility.");
        }
    }
}

internal static class DeactivateFacility
{
    internal static async Task<IResult> Handle(
        Guid facilityId,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<IOpenScopeTransactionReader> openScopeReaders,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var facility = await database.Facilities
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == facilityId, cancellationToken);

        if (facility is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No facility matches the identifier.");
        }

        await scopeAuthorizer.DemandFacility(TenancySupport.StructureManage, facilityId, cancellationToken);
        var version = http.Request.RequireVersion(facility.Version);

        if (facility.Status == PlatformStatuses.Inactive)
        {
            http.SetVersionHeader(facility.Version);
            return Results.Ok(FacilityView.From(facility));
        }

        await PatchFacility.EnsureUnusedAsync(database, tenantId, facilityId, cancellationToken);
        await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.Facility, facilityId, cancellationToken);

        var updated = facility with
        {
            Status = PlatformStatuses.Inactive,
            DeactivatedAt = DateTimeOffset.UtcNow,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        TenancySupport.AddStructureEvent(database, http, tenantId, "facility", facilityId, facility.LegalEntityId, "deactivated", facility.LegalEntityId, updated.DeactivatedAt ?? DateTimeOffset.UtcNow);
        await TenancySupport.AuditAsync(database, http, tenantId, facility.LegalEntityId, TenancySupport.Actor(principal), "facility", facilityId, "deactivated", "Facility", facilityId, facility, updated, cancellationToken);
        database.Entry(facility).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(FacilityView.From(updated));
    }
}
