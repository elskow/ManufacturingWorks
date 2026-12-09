using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class CreateOrganization
{
    internal sealed record Request(string? Code, string? Name);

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

        var code = TenancySupport.Code(request.Code);
        var name = TenancySupport.Name(request.Name);

        if (await database.Organizations.AnyAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken))
        {
            throw new Rejection(
                "PLATFORM_CODE_CONFLICT",
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var organization = new Organization
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            Status = "active",
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Organizations.Add(organization);
        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);
        await TenancySupport.AuditAsync(database, services, http, tenantId, null, TenancySupport.Actor(principal), "organization", organization.Id, "created", "Organization", organization.Id, null, organization, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/organizations/{organization.Id}", OrganizationView.From(organization));
    }
}

internal static class ListOrganizations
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

        var query = database.Organizations.AsNoTracking().Where(x => x.TenantId == tenantId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await TenancySupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(hasMore ? TenancySupport.EncodeCursor(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<OrganizationView>(items.Select(OrganizationView.From).ToList(), page));
    }
}
