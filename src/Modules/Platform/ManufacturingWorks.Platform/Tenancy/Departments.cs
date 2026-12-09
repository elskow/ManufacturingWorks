using Microsoft.AspNetCore.Http;
using System.Security.Claims;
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
        ClaimsPrincipal principal,
        HttpContext http,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureManage);
        var tenantId = session.RequiredTenantId;

        var legalEntityExists = await database.LegalEntities
            .AnyAsync(x => x.TenantId == tenantId && x.Id == request.LegalEntityId, cancellationToken);

        if (!legalEntityExists)
        {
            throw new Rejection(
                "PLATFORM_HIERARCHY_INVALID",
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
                    "PLATFORM_HIERARCHY_INVALID",
                    "The facility does not belong to the legal entity.",
                    new Dictionary<string, string> { ["facilityId"] = facilityId.ToString() });
            }
        }

        var code = TenancySupport.Code(request.Code);
        var name = TenancySupport.Name(request.Name);
        var costCenterCode = NormalizeCostCenter(request.CostCenterCode);

        var duplicate = await database.Departments
            .AnyAsync(x => x.TenantId == tenantId && x.LegalEntityId == request.LegalEntityId && x.Code == code, cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                "PLATFORM_CODE_CONFLICT",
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
            Status = "active",
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Departments.Add(department);
        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);
        await TenancySupport.AuditAsync(database, services, http, tenantId, department.LegalEntityId, TenancySupport.Actor(principal), "department", department.Id, "created", "Department", department.Id, null, department, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/departments/{department.Id}", DepartmentView.From(department));
    }

    private static string? NormalizeCostCenter(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();

        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        if (code.Length > 32)
        {
            throw new Rejection(
                "PLATFORM_CODE_INVALID",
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
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureRead);
        var tenantId = session.RequiredTenantId;

        var limit = TenancySupport.Limit(request);
        var cursor = TenancySupport.Cursor(request);

        var query = database.Departments.AsNoTracking().Where(x => x.TenantId == tenantId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await TenancySupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(hasMore ? TenancySupport.EncodeCursor(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<DepartmentView>(items.Select(DepartmentView.From).ToList(), page));
    }
}

internal static class DeactivateDepartment
{
    internal static async Task<IResult> Handle(
        Guid departmentId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureManage);
        var tenantId = session.RequiredTenantId;

        var department = await database.Departments
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == departmentId, cancellationToken);

        if (department is null)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No department matches the identifier.");
        }

        if (department.Status == "inactive")
        {
            return Results.Ok(DepartmentView.From(department));
        }

        var updated = department with
        {
            Status = "inactive",
            DeactivatedAt = DateTimeOffset.UtcNow,
            Version = department.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await TenancySupport.AuditAsync(database, services, http, tenantId, department.LegalEntityId, TenancySupport.Actor(principal), "department", departmentId, "deactivated", "Department", departmentId, department, updated, cancellationToken);
        database.Entry(department).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.Response.Headers.ETag = updated.Version.ToString();

        return Results.Ok(DepartmentView.From(updated));
    }
}
