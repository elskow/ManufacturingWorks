using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class CreateDepartment
{
    internal sealed record Request(
        Guid LegalEntityId,
        Guid? FacilityId,
        string? Code,
        string? Name,
        string? CostCenterCode);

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

        var legalEntityExists = await database.LegalEntities
            .AnyAsync(x => x.TenantId == tenantId && x.Id == request.LegalEntityId, cancellationToken);

        if (!legalEntityExists)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                "The legal entity does not belong to this tenant.",
                new Dictionary<string, string> { ["legalEntityId"] = request.LegalEntityId.ToString() });
        }

        if (request.FacilityId is { } facilityId)
        {
            var facilityMatches = await database.Facilities
                .AnyAsync(x => x.TenantId == tenantId && x.Id == facilityId && x.LegalEntityId == request.LegalEntityId, cancellationToken);

            if (!facilityMatches)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                    "The facility does not belong to the legal entity.",
                    new Dictionary<string, string> { ["facilityId"] = facilityId.ToString() });
            }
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

        if (!permitted && request.FacilityId is { } facilityScopeId)
        {
            permitted = (await evaluator.Evaluate(
                new PermissionRequest(TenancySupport.StructureManage, ScopeType.Facility, facilityScopeId),
                cancellationToken)).Permitted;
        }

        if (!permitted)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                "The assignment does not cover the legal entity or facility for department management.");
        }

        var code = TenancySupport.Code(request.Code);
        var name = TenancySupport.Name(request.Name);
        var costCenterCode = NormalizeCostCenter(request.CostCenterCode);

        var duplicate = await database.Departments
            .AnyAsync(x => x.TenantId == tenantId && x.LegalEntityId == request.LegalEntityId && x.Code == code, cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
                $"The code {code} already exists in this legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            FacilityId = request.FacilityId,
            Version = 1,
            Code = code,
            Name = name,
            CostCenterCode = costCenterCode,
            Status = PlatformStatuses.Active,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Departments.Add(department);
        TenancySupport.AddStructureEvent(database, http, tenantId, "department", department.Id, department.FacilityId ?? department.LegalEntityId, "created", department.LegalEntityId, department.CreatedAt);
        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);
        await TenancySupport.AuditAsync(database, http, tenantId, department.LegalEntityId, TenancySupport.Actor(principal), "department", department.Id, "created", "Department", department.Id, null, department, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/departments/{department.Id}", DepartmentView.From(department));
    }

    internal static string? NormalizeCostCenter(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();

        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        if (code.Length > 32)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_INVALID,
                "A cost center code may not exceed 32 characters.",
                new Dictionary<string, string> { ["costCenterCode"] = "At most 32 characters." });
        }

        return code;
    }
}

internal static class ListDepartments
{
    internal static async Task<IResult> Handle(
        PlatformDbContext database,
        IPermissionEvaluator evaluator,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? facilityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureRead);
        var tenantId = session.RequiredTenantId;

        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.Departments.AsNoTracking().Where(x => x.TenantId == tenantId);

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
            var entityIds = await database.Departments
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId)
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowed = new List<Guid>();

            foreach (var departmentEntityId in entityIds)
            {
                var decision = await evaluator.Evaluate(
                    new PermissionRequest(TenancySupport.StructureRead, ScopeType.LegalEntity, departmentEntityId),
                    cancellationToken);

                if (decision.Permitted)
                {
                    allowed.Add(departmentEntityId);
                }
            }

            query = query.Where(x => allowed.Contains(x.LegalEntityId));
        }

        if (facilityId is { } filterFacilityId)
        {
            var facilityExists = await database.Facilities
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.Id == filterFacilityId, cancellationToken);

            if (!facilityExists)
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No facility matches the identifier.");
            }

            query = query.Where(x => x.FacilityId == filterFacilityId);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<DepartmentView>(items.Select(DepartmentView.From).ToList(), page));
    }
}

internal static class DeactivateDepartment
{
    internal static async Task<IResult> Handle(
        Guid departmentId,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var department = await database.Departments
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == departmentId, cancellationToken);

        if (department is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No department matches the identifier.");
        }

        await scopeAuthorizer.Demand(TenancySupport.StructureManage, department.LegalEntityId, cancellationToken);
        var version = http.Request.RequireVersion(department.Version);

        if (department.Status == PlatformStatuses.Inactive)
        {
            http.SetVersionHeader(department.Version);
            return Results.Ok(DepartmentView.From(department));
        }

        var updated = department with
        {
            Status = PlatformStatuses.Inactive,
            DeactivatedAt = DateTimeOffset.UtcNow,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        TenancySupport.AddStructureEvent(database, http, tenantId, "department", departmentId, department.FacilityId ?? department.LegalEntityId, "deactivated", department.LegalEntityId, updated.DeactivatedAt ?? DateTimeOffset.UtcNow);
        await TenancySupport.AuditAsync(database, http, tenantId, department.LegalEntityId, TenancySupport.Actor(principal), "department", departmentId, "deactivated", "Department", departmentId, department, updated, cancellationToken);
        database.Entry(department).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(DepartmentView.From(updated));
    }
}

internal static class PatchDepartment
{
    internal sealed class Request
    {
        public string? Name { get; init; }
        public string? CostCenterCode { get; init; }
        public string? Status { get; init; }
        public object? FacilityId { get; init; } = TenancySupport.Unset;
    }

    internal static async Task<IResult> Handle(
        Guid departmentId,
        Request request,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var department = await database.Departments
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == departmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No department matches the identifier.");

        await scopeAuthorizer.Demand(TenancySupport.StructureManage, department.LegalEntityId, cancellationToken);
        var version = http.Request.RequireVersion(department.Version);
        var name = request.Name is null ? department.Name : TenancySupport.Name(request.Name);
        var costCenterCode = request.CostCenterCode is null
            ? department.CostCenterCode
            : CreateDepartment.NormalizeCostCenter(request.CostCenterCode);
        var facilityId = department.FacilityId;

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
                    .AnyAsync(x => x.TenantId == tenantId && x.Id == parsedFacilityId && x.LegalEntityId == department.LegalEntityId, cancellationToken);

                if (!facilityMatches)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                        "The facility does not belong to the department's legal entity.",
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
        var status = request.Status is null ? department.Status : DepartmentStatus(request.Status);
        var deactivatedAt = status == PlatformStatuses.Inactive
            ? department.Status == PlatformStatuses.Inactive ? department.DeactivatedAt : now
            : null;

        if (name == department.Name
            && costCenterCode == department.CostCenterCode
            && facilityId == department.FacilityId
            && status == department.Status
            && deactivatedAt == department.DeactivatedAt)
        {
            http.SetVersionHeader(department.Version);
            return Results.Ok(DepartmentView.From(department));
        }

        var updated = department with
        {
            Name = name,
            CostCenterCode = costCenterCode,
            FacilityId = facilityId,
            Status = status,
            DeactivatedAt = deactivatedAt,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var changeType = status == department.Status
            ? "updated"
            : status == PlatformStatuses.Active ? "reactivated" : "deactivated";
        TenancySupport.AddStructureEvent(database, http, tenantId, "department", departmentId, department.FacilityId ?? department.LegalEntityId, changeType, department.LegalEntityId, now);
        await TenancySupport.AuditAsync(database, http, tenantId, department.LegalEntityId, TenancySupport.Actor(principal), "department", departmentId, "updated", "Department", departmentId, department, updated, cancellationToken);
        database.Entry(department).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(DepartmentView.From(updated));
    }

    private static string DepartmentStatus(string status) => status.Trim().ToLowerInvariant() switch
    {
        PlatformStatuses.Active => PlatformStatuses.Active,
        PlatformStatuses.Inactive => PlatformStatuses.Inactive,
        _ => throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "status must be active or inactive.",
            new Dictionary<string, string> { ["status"] = "active or inactive." }),
    };
}
