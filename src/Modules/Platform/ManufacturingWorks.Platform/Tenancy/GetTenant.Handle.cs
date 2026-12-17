using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Tenancy;

internal static partial class GetTenant
{
    internal static async Task<IResult> Handle(
        Guid tenantId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.tenant.read");

        if (session.TenantId is { } ownTenantId && ownTenantId != tenantId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tenant matches the identifier.");
        }

        if (session.TenantId is null && !session.IsPlatformOperator)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tenant matches the identifier.");
        }

        var tenant = await database.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == tenantId, cancellationToken);

        if (tenant is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tenant matches the identifier.");
        }

        http.SetVersionHeader(tenant.Version);

        return Results.Ok(TenantView.From(tenant));
    }
}
